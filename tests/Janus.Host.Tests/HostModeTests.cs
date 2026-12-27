using System.Collections.Concurrent;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;

namespace Janus.Host.Tests;

public class HostModeTests
{
    [Fact]
    public async Task CoWorkSecondWriteIsGrantedWhileCodingOnSameHostStillAsks()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-mode-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);

        var engine = new TwoWriteEngine();
        await using var host = new JanusHost(data, engine);

        var cowork = host.CreateThread("Notes", workspace, "cowork");
        var coding = host.CreateThread("Repo", workspace, "coding");

        Assert.Equal("cowork", host.FindThread(cowork)!.Mode);
        Assert.Equal("coding", host.FindThread(coding)!.Mode);

        Assert.True(host.TryStartTurn(cowork, "write notes", out _));
        await WaitFor(() => engine.Waits.Count(wait => wait.ThreadId == cowork) >= 2);
        await WaitFor(() => host.FindActiveTurn(cowork) is null);

        var coworkWaits = engine.Waits.Where(wait => wait.ThreadId == cowork).ToList();
        Assert.Equal(2, coworkWaits.Count);
        Assert.All(coworkWaits, wait => Assert.Equal("cowork", wait.ModeName));
        Assert.True(coworkWaits[0].CompletedSynchronously);
        Assert.True(coworkWaits[1].CompletedSynchronously);
        Assert.All(coworkWaits, wait => Assert.Equal(Janus.Runtime.ApprovalDecision.Accept, wait.Decision));

        Assert.True(host.TryStartTurn(coding, "edit readme", out _));
        await WaitFor(() => engine.Waits.Any(wait => wait.ThreadId == coding));

        var codingWait = engine.Waits.First(wait => wait.ThreadId == coding);
        Assert.Equal("coding", codingWait.ModeName);
        Assert.False(codingWait.CompletedSynchronously);
        Assert.True(HasApprovalKind(host, coding, "Write"));
    }

    [Fact]
    public async Task ForkedThreadKeepsSourceMode()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-mode-fork-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);

        await using var host = new JanusHost(data, new ImmediateReplyEngine());
        var sourceId = host.CreateThread("Notes", workspace, "cowork");
        Assert.True(host.TryStartTurn(sourceId, "hello", out _));
        await WaitFor(() => host.FindActiveTurn(sourceId) is null);

        var turnId = host.FindThread(sourceId)!.Turns[0].Id;
        var forkedId = host.ForkThread(sourceId, turnId, out var error);
        Assert.Null(error);
        Assert.Equal("cowork", host.FindThread(sourceId)!.Mode);
        Assert.Equal("cowork", host.FindThread(forkedId!)!.Mode);
    }

    [Fact]
    public async Task ModeIsVisibleToBothInProcessClients()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-mode-fanout-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);

        await using var host = new JanusHost(data, new ImmediateReplyEngine());
        using var pair = new DualClient(host);
        var coding = pair.A.CreateThread("Repo", workspace, "coding");
        var cowork = pair.A.CreateThread("Notes", workspace, "cowork");

        Assert.Equal("coding", pair.A.FindThread(coding)!.Mode);
        pair.AssertSame(coding, thread => thread.Mode);
        Assert.Equal("cowork", pair.A.FindThread(cowork)!.Mode);
        pair.AssertSame(cowork, thread => thread.Mode);
        Assert.NotEqual(pair.A.FindThread(coding)!.Mode, pair.A.FindThread(cowork)!.Mode);
    }

    [Fact]
    public async Task OldThreadCreatedWithoutModeReplaysAsCoding()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-mode-replay-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        await File.WriteAllTextAsync(
            Path.Combine(data, "rollout.jsonl"),
            """{"type":"ThreadCreated","threadId":"legacy","title":"Old","workspace":"ws"}""" + Environment.NewLine);

        await using var host = new JanusHost(data, new ImmediateReplyEngine());
        var thread = host.FindThread("legacy");
        Assert.NotNull(thread);
        Assert.Equal("coding", thread.Mode);
    }

    private static bool HasApprovalKind(JanusHost host, string threadId, string kindPart)
    {
        var turn = host.FindActiveTurn(threadId);
        if (turn is null)
        {
            return false;
        }

        foreach (var item in turn.Items)
        {
            var approval = Codec.tryApproval(item);
            if (approval != null)
            {
                var (_, kind, _) = approval.Value;
                if (kind.Contains(kindPart, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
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
            yield return new TurnStartedEvent(request.ThreadId, request.TurnId, request.UserText);
            yield return new AgentMessageEvent(
                request.ThreadId,
                request.TurnId,
                request.TurnId + ":agent",
                "ok: " + request.UserText);
            yield return new TurnCompletedEvent(request.ThreadId, request.TurnId);
            await Task.CompletedTask;
        }
    }

    private sealed class TwoWriteEngine : ITurnEngine
    {
        public ConcurrentQueue<WriteWait> Waits { get; } = new();

        public async IAsyncEnumerable<RuntimeEvent> RunAsync(
            TurnRequest request,
            ApprovalGate approvals,
            SteerMailbox mailbox,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            _ = mailbox;
            yield return new TurnStartedEvent(request.ThreadId, request.TurnId, request.UserText);

            for (var index = 1; index <= 2; index++)
            {
                var approvalId = request.TurnId + ":w" + index;
                var pending = approvals.WaitAsync(
                    request.ThreadId,
                    ApprovalKind.WriteFile,
                    approvalId,
                    cancellationToken);
                var completedSynchronously = pending.IsCompleted;
                if (!completedSynchronously)
                {
                    yield return new ApprovalRequestedEvent(
                        request.ThreadId,
                        request.TurnId,
                        approvalId,
                        approvalId,
                        ApprovalKind.WriteFile,
                        "Write file " + index);
                }

                // TurnSession awaits the Host projection before resuming this iterator.
                Waits.Enqueue(new WriteWait(request.ThreadId, request.Mode.Name, completedSynchronously, completedSynchronously ? await pending : null));
                await pending;
            }

            yield return new TurnCompletedEvent(request.ThreadId, request.TurnId);
        }
    }

    private readonly record struct WriteWait(string ThreadId, string ModeName, bool CompletedSynchronously, Janus.Runtime.ApprovalDecision? Decision);
}
