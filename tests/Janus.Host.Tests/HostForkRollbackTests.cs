using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;
using AhpTurn = Janus.Ahp.Turn;

namespace Janus.Host.Tests;

public class HostForkRollbackTests
{
    [Fact]
    public async Task ForkCopiesPrefixWithNewIdsAndLeavesSourceUnchanged()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-fork-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);

        await using var host = new JanusHost(data, new ImmediateReplyEngine());
        var threadId = host.CreateSession("Demo", workspace);
        await CompleteTurn(host, threadId, "first");
        await CompleteTurn(host, threadId, "second");

        var before = Snapshot(host.FindSession(threadId)!);
        var sourceTurnId = host.FindSession(threadId)!.Turns[0].Id;
        var forkedId = host.ForkSession(threadId, sourceTurnId, out var error);

        Assert.Null(error);
        Assert.False(string.IsNullOrWhiteSpace(forkedId));
        Assert.NotEqual(threadId, forkedId);

        var source = host.FindSession(threadId)!;
        var forked = host.FindSession(forkedId!)!;
        Assert.Equal(before, Snapshot(source));
        Assert.Equal(threadId, forked.ForkedFromOrNull);
        Assert.Null(source.ForkedFromOrNull);
        Assert.Equal(1, forked.Turns.Length);
        Assert.Equal(ItemShapes(source.Turns[0]), ItemShapes(forked.Turns[0]));
        Assert.NotEqual(source.Turns[0].Id, forked.Turns[0].Id);
        Assert.Empty(Ids(source).Intersect(Ids(forked)));

        await CompleteTurn(host, forkedId!, "only on fork");
        Assert.Equal(before, Snapshot(host.FindSession(threadId)!));
        Assert.Equal(2, host.FindSession(forkedId!)!.Turns.Length);

        await using var resumed = new JanusHost(data, new ImmediateReplyEngine());
        var resumedFork = resumed.FindSession(forkedId!)!;
        Assert.Equal(threadId, resumedFork.ForkedFromOrNull);
        Assert.Equal(ItemShapes(host.FindSession(forkedId!)!), ItemShapes(resumedFork));
        Assert.Empty(Ids(resumed.FindSession(threadId)!).Intersect(Ids(resumedFork)));
    }

    [Fact]
    public async Task ForkedFromIsVisibleToBothInProcessClients()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-fork-fanout-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);

        await using var host = new JanusHost(data, new ImmediateReplyEngine());
        using var pair = new DualClient(host);
        var threadId = pair.A.CreateSession("Demo", workspace);
        await CompleteTurn(host, threadId, "first");
        var sourceTurnId = pair.A.FindSession(threadId)!.Turns[0].Id;
        var forkedId = pair.A.ForkSession(threadId, sourceTurnId, out _);

        Assert.Equal(threadId, pair.A.FindSession(forkedId!)!.ForkedFromOrNull);
        pair.AssertSame(forkedId!, thread => thread.ForkedFromOrNull);
        pair.AssertSame(forkedId!, thread => thread.Title);
        pair.AssertSame(threadId, thread => thread.ForkedFromOrNull);
        Assert.Null(pair.A.FindSession(threadId)!.ForkedFromOrNull);
    }

    [Fact]
    public async Task RollbackThenNewHostSeesTruncatedPrefixAndJsonlIsAppendOnly()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-rollback-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        var rollout = Path.Combine(data, "rollout.jsonl");

        string threadId;
        string[] expected;
        string before;
        await using (var host = new JanusHost(data, new ImmediateReplyEngine()))
        {
            threadId = host.CreateSession("Demo", workspace);
            await CompleteTurn(host, threadId, "first");
            await CompleteTurn(host, threadId, "second");
            before = File.ReadAllText(rollout);

            Assert.True(host.RollbackSession(threadId, 1, out var error));
            Assert.Null(error);
            Assert.Equal(1, host.FindSession(threadId)!.Turns.Length);
            expected = ItemShapes(host.FindSession(threadId)!);

            var after = File.ReadAllText(rollout);
            Assert.StartsWith(before, after);
            Assert.True(after.Length > before.Length);
            Assert.Contains("ThreadRolledBack", after, StringComparison.Ordinal);
            Assert.Contains("\"type\":\"TurnStarted\"", before, StringComparison.Ordinal);
        }

        await using var resumed = new JanusHost(data, new ImmediateReplyEngine());
        var thread = resumed.FindSession(threadId)!;
        Assert.Equal(1, thread.Turns.Length);
        Assert.Equal(expected, ItemShapes(thread));
        Assert.Equal("first", FirstUserText(thread.Turns[0]));
    }

    [Fact]
    public async Task ForkAndRollbackFailWhileTurnInProgress()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-busy-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);

        await using var host = new JanusHost(data, new HangEngine());
        var threadId = host.CreateSession("Demo", workspace);
        Assert.True(host.TryStartTurn(threadId, "hang", out _));
        await WaitFor(() => host.FindActiveTurn(threadId) is not null);

        var turnId = host.FindActiveTurn(threadId)!.Id;
        Assert.Null(host.ForkSession(threadId, turnId, out var forkError));
        Assert.Contains("progress", forkError, StringComparison.OrdinalIgnoreCase);
        Assert.False(host.RollbackSession(threadId, 1, out var rollbackError));
        Assert.Contains("progress", rollbackError, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, host.FindSession(threadId)!.Turns.Length);
        Assert.True(host.FindSession(threadId)!.Turns[0].Status.IsInProgress);
    }

    [Fact]
    public async Task ForkRequiresExistingFinishedTurnAndRollbackStopsAtSessionStart()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-bounds-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);

        await using var host = new JanusHost(data, new ImmediateReplyEngine());
        var threadId = host.CreateSession("Demo", workspace);

        Assert.Null(host.ForkSession(threadId, "missing", out var missingTurn));
        Assert.False(string.IsNullOrWhiteSpace(missingTurn));
        Assert.False(host.RollbackSession(threadId, 1, out var pastStart));
        Assert.Contains("start", pastStart, StringComparison.OrdinalIgnoreCase);

        await CompleteTurn(host, threadId, "only");
        Assert.True(host.RollbackSession(threadId, 1, out _));
        Assert.Equal(0, host.FindSession(threadId)!.Turns.Length);
        Assert.False(host.RollbackSession(threadId, 1, out var emptyRollback));
        Assert.Contains("start", emptyRollback, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task CompleteTurn(JanusHost host, string threadId, string text)
    {
        Assert.True(host.TryStartTurn(threadId, text, out var error), error);
        await WaitFor(() => host.FindActiveTurn(threadId) is null);
    }

    private static string Snapshot(Session thread) =>
        thread.Id + "|" + string.Join("||", thread.Turns.Select(turn => turn.Id + ":" + string.Join("|", ItemShapes(turn))));

    private static string[] ItemShapes(Session thread) =>
        [.. thread.Turns.SelectMany(ItemShapes)];

    private static string[] ItemShapes(AhpTurn turn) =>
        [.. turn.Items.Select(item => item switch
        {
            Item.UserMessage user => "U:" + user.text,
            Item.AgentMessage agent => "A:" + agent.text,
            Item.Reasoning reasoning => "R:" + reasoning.text,
            Item.CommandExecution command => $"C:{command.command}:{command.status}:{command.output}",
            Item.FileChange change => $"F:{change.path}:{change.patch}:{change.status}",
            Item.Approval approval => $"P:{approval.kind}:{approval.summary}:{approval.status}",
            _ => item.ToString()
        })];

    private static IEnumerable<string> Ids(Session thread)
    {
        yield return thread.Id;
        foreach (var turn in thread.Turns)
        {
            yield return turn.Id;
            foreach (var item in turn.Items)
            {
                                yield return item switch
                {
                    Item.UserMessage user => user.id,
                    Item.AgentMessage agent => agent.id,
                    Item.Reasoning reasoning => reasoning.id,
                    Item.CommandExecution command => command.id,
                    Item.FileChange change => change.id,
                    Item.Approval approval => approval.id,
                    _ => item.ToString()
                };
            }
        }
    }

    private static string FirstUserText(AhpTurn turn)
    {
        foreach (var item in turn.Items)
        {
            if (item is Item.UserMessage user)
            {
                return user.text;
            }
        }

        throw new InvalidOperationException("No user message.");
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        var start = DateTime.UtcNow;
        while (!condition())
        {
            if (DateTime.UtcNow - start > TimeSpan.FromSeconds(8))
            {
                throw new TimeoutException("Condition not met.");
            }

            await Task.Delay(30);
        }
    }

    private sealed class ImmediateReplyEngine : ITurnEngine
    {
        public async IAsyncEnumerable<RuntimeEvent> RunAsync(
            TurnRequest request,
            ApprovalGate approvals,
            SteerMailbox mailbox,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            _ = approvals;
            _ = mailbox;
            _ = cancellationToken;
            yield return new TurnStartedEvent(request.SessionId, request.TurnId, request.UserText);
            yield return new AgentMessageEvent(
                request.SessionId,
                request.TurnId,
                request.TurnId + ":agent",
                "ok: " + request.UserText);
            yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
            await Task.CompletedTask;
        }
    }

    private sealed class HangEngine : ITurnEngine
    {
        public async IAsyncEnumerable<RuntimeEvent> RunAsync(
            TurnRequest request,
            ApprovalGate approvals,
            SteerMailbox mailbox,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            _ = approvals;
            _ = mailbox;
            yield return new TurnStartedEvent(request.SessionId, request.TurnId, request.UserText);
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
            }

            yield return new TurnAbortedEvent(request.SessionId, request.TurnId);
        }
    }
}


