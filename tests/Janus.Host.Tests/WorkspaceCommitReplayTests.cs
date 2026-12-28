using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Janus.Ahp;
using Janus.Runtime;
using Microsoft.Extensions.AI;

namespace Janus.Host.Tests;

public class WorkspaceCommitReplayTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationBeforeHostProjectionRetainsCommitOrConflict(bool conflict)
    {
        using var files = new KnowledgeFixture();
        var model = new HookTurnTests.HookModel((_, _) =>
        [
            new FunctionCallContent("first", "WriteFile", new Dictionary<string, object?> { ["path"] = "one.txt", ["contents"] = "one" }),
            new FunctionCallContent("second", "WriteFile", new Dictionary<string, object?> { ["path"] = "two.txt", ["contents"] = "two" })
        ]);
        await using var engine = new CodingLiteTurnEngine(model);
        var barrier = new CommitBarrier(new CheckedEdit(engine));
        var target = Path.Combine(files.Workspace, "one.txt");
        string id;
        await using (var host = new JanusHost(files.Data, barrier))
        {
            id = host.CreateSession("cancel", files.Workspace);
            Assert.True(host.TryStartTurn(id, "write", out var error), error);
            await HostTurns.WaitFor(() => host.FindSession(id)!.Turns.Single().Items.OfType<Item.Approval>().Any(a => a.status.IsPending));
            var approval = host.FindSession(id)!.Turns.Single().Items.OfType<Item.Approval>().Single();
            if (conflict) File.WriteAllText(target, "external");
            Assert.True(host.ResolveApproval(id, approval.approvalId, true));
            await barrier.Saved.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Empty(host.Snapshot.Changesets);
            Assert.Equal(conflict ? "external" : "one", File.ReadAllText(target));
            Assert.True(host.Interrupt(id, out error), error);
            await HostTurns.WaitFor(() => !host.IsTurnActive(id));
            Assert.True(host.FindSession(id)!.Turns.Single().Status.IsAborted);
        }
        await using var recovered = new JanusHost(files.Data, new ScriptedTurnEngine());
        Assert.False(File.Exists(Path.Combine(files.Workspace, "two.txt")));
        var thread = recovered.FindSession(id)!;
        if (conflict)
        {
            Assert.Single(thread.Turns.Single().Items.OfType<Item.ToolCall>(), e => e.name == "WriteConflict");
            Assert.Empty(recovered.Snapshot.Changesets);
        }
        else Assert.Equal("one.txt", Assert.Single(Assert.Single(recovered.Snapshot.Changesets).Files).Path);
        var checks = TurnRecovery.Checks(thread);
        Assert.True(checks.Open);
        Assert.Equal(conflict ? 0 : 1, checks.Version);
    }

    private sealed class CommitBarrier(ITurnEngine inner) : ITurnEngine
    {
        internal TaskCompletionSource Saved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async IAsyncEnumerable<RuntimeEvent> RunAsync(TurnRequest request, ApprovalGate approvals, SteerMailbox mailbox,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (var ev in inner.RunAsync(request, approvals, mailbox, cancellationToken))
            {
                if (ev is FileChangeEvent { Status: Janus.Runtime.FileChangeStatus.Applied }
                    or ToolCallEvent { Server: CheckResult.Server, Name: "WriteConflict" })
                {
                    var interrupted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    using var registration = cancellationToken.Register(() => interrupted.TrySetResult());
                    Saved.TrySetResult();
                    await interrupted.Task.WaitAsync(TimeSpan.FromSeconds(15));
                }
                yield return ev;
            }
        }
    }

    private sealed class CheckedEdit(ITurnEngine inner) : ITurnEngine
    {
        public async IAsyncEnumerable<RuntimeEvent> RunAsync(TurnRequest request, ApprovalGate approvals, SteerMailbox mailbox,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var pass = new CheckResult("test", "suite", 0, ["example"], [], true);
            var checks = new VerificationLedger();
            checks.Record(pass);
            yield return new ToolCallEvent(request.SessionId, request.TurnId, "verified:check", CheckResult.Server,
                "Verification", JsonSerializer.Serialize(pass), Janus.Runtime.CommandExecutionStatus.Completed, pass.Summary);
            await foreach (var ev in inner.RunAsync(request with { InitialChecks = checks }, approvals, mailbox, cancellationToken))
                yield return ev;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANewBaselineAfterAnExternalSaveNeverReportsTheSaveAsOurEdit(bool whilePending)
    {
        using var files = new KnowledgeFixture();
        var path = Path.Combine(files.Workspace, "note.txt");
        File.WriteAllText(path, "old\noriginal");
        var results = new List<string?>();
        var model = new HookTurnTests.HookModel((round, messages) =>
        {
            if (round > 0)
                results.Add(messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Last().Result?.ToString());
            if (round == 1 && !whilePending) File.WriteAllText(path, "middle\nexternal");
            if (round == (whilePending ? 3 : 2)) return [new TextContent("done")];
            return [new FunctionCallContent("edit" + round, "EditFile", new Dictionary<string, object?>
                { ["path"] = "note.txt", ["oldText"] = round == 0 ? "old" : "middle", ["newText"] = round == 0 ? "middle" : "new" })];
        });
        string id;
        await using (var host = new JanusHost(files.Data, new CodingLiteTurnEngine(model)))
        {
            id = host.CreateSession("commit", files.Workspace);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var notices = System.Threading.Channels.Channel.CreateUnbounded<string>();
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            host.ActionApplied += (_, action) =>
            {
                if (action is Janus.Ahp.Action.ItemUpserted { item: Item.Approval a } && a.status.IsPending)
                    notices.Writer.TryWrite(a.approvalId);
                if (action.IsTurnCompleted) finished.TrySetResult();
            };
            Assert.True(host.TryStartTurn(id, "edit", out var error), error);
            for (int i = 0; i < (whilePending ? 3 : 2); i++)
            {
                var approval = await notices.Reader.ReadAsync(timeout.Token);
                if (i == 1 && whilePending) File.WriteAllText(path, "middle\nexternal");
                Assert.True(host.ResolveApproval(id, approval, true));
            }
            await finished.Task.WaitAsync(timeout.Token);
        }
        if (whilePending) Assert.Contains("conflict", results[1]);
        Assert.Equal("new\nexternal", File.ReadAllText(path));
        await using var restarted = new JanusHost(files.Data, new ScriptedTurnEngine());
        var thread = restarted.FindSession(id)!;
        var changes = Assert.Single(thread.Turns).Items.OfType<Item.FileChange>().Where(f => f.status.IsApplied).ToList();
        Assert.Equal(2, TurnRecovery.Checks(thread).Version);
        Assert.Equal(2, changes.Count);
        Assert.Contains("-old\n+middle\n original", changes[0].patch);
        Assert.Contains("外部修改", changes[1].patch);
        Assert.Contains("-middle\n+new\n external", changes[1].patch);
        Assert.DoesNotContain("-original", changes[1].patch);
        Assert.DoesNotContain("+external", changes[1].patch);
        Assert.Equal(changes[1].patch, Assert.Single(Assert.Single(restarted.Snapshot.Changesets).Files).Patch);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyCommittedChangesSurviveRestart(bool saveWhilePending)
    {
        await using var files = new KnowledgeFixture();
        var path = Path.Combine(files.Workspace, "note.txt");
        File.WriteAllText(path, saveWhilePending ? "old\noriginal" : "old\nexternal");
        string? result = null;
        var model = new HookTurnTests.HookModel((round, messages) =>
        {
            if (round == 0)
                return [new FunctionCallContent("edit", "EditFile", new Dictionary<string, object?>
                    { ["path"] = "note.txt", ["oldText"] = "old", ["newText"] = "new" })];
            result = messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Last().Result?.ToString();
            return [new TextContent("done")];
        });
        string id;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var engine = new CodingLiteTurnEngine(model,
            harness: new HarnessRuntimeSettings(3, null, null, MaxCompletionNudges: 0));
        await using (var host = new JanusHost(files.Data, new CheckedEdit(engine)))
        {
            id = host.CreateSession("commit", files.Workspace);
            var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            host.SnapshotChanged += (_, _) =>
            {
                var turn = host.FindSession(id)?.Turns.LastOrDefault();
                if (turn?.Items.OfType<Item.Approval>().FirstOrDefault(a => a.status.IsPending) is { } approval)
                    pending.TrySetResult(approval.approvalId);
                if (turn?.Status.IsCompleted == true) finished.TrySetResult();
            };
            Assert.True(host.TryStartTurn(id, "edit", out var error), error);
            var approvalId = await pending.Task.WaitAsync(timeout.Token);
            if (saveWhilePending)
            {
                var save = new ProcessStartInfo(HookTestFiles.PowerShell)
                {
                    WorkingDirectory = files.Workspace, UseShellExecute = false, CreateNoWindow = true,
                    ArgumentList = { "-NoProfile", "-NonInteractive", "-Command",
                        "[IO.File]::WriteAllText('note.txt', \"old`nexternal\")" }
                };
                using var process = Process.Start(save)!;
                await process.WaitForExitAsync(timeout.Token);
                Assert.Equal(0, process.ExitCode);
                Assert.Equal("old\nexternal", File.ReadAllText(path));
            }
            Assert.True(host.ResolveApproval(id, approvalId, true));
            await finished.Task.WaitAsync(timeout.Token);
            Assert.Equal(2, model.Samples);
            Assert.Contains(saveWhilePending ? "conflict" : "Edited", result, StringComparison.OrdinalIgnoreCase);
        }

        await using var restarted = new JanusHost(files.Data, new ScriptedTurnEngine());
        var thread = restarted.FindSession(id)!;
        var changes = Assert.Single(thread.Turns).Items.OfType<Item.FileChange>().Where(f => f.status.IsApplied);
        Assert.Equal(saveWhilePending ? 0 : 1, TurnRecovery.Checks(thread).Version);
        Assert.True(TurnRecovery.Checks(thread).Open);
        Assert.Contains("待复测", TurnRecovery.Checks(thread).Summary);
        if (saveWhilePending)
        {
            Assert.Equal("old\nexternal", File.ReadAllText(path));
            Assert.Empty(changes);
            Assert.Empty(restarted.Snapshot.Changesets);
        }
        else
        {
            Assert.Equal("new\nexternal", File.ReadAllText(path));
            var patch = Assert.Single(changes).patch;
            Assert.Contains("-old\n+new\n external", patch);
            Assert.Equal(patch, Assert.Single(Assert.Single(restarted.Snapshot.Changesets).Files).Patch);
        }
    }
}
