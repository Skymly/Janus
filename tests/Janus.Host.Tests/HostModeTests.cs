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
        using var a = host.Subscribe();
        using var b = host.Subscribe();
        var coding = a.CreateThread("Repo", workspace, "coding");
        var cowork = a.CreateThread("Notes", workspace, "cowork");

        Assert.Equal("coding", a.FindThread(coding)!.Mode);
        Assert.Equal(a.FindThread(coding)!.Mode, b.FindThread(coding)!.Mode);
        Assert.Equal("cowork", a.FindThread(cowork)!.Mode);
        Assert.Equal(a.FindThread(cowork)!.Mode, b.FindThread(cowork)!.Mode);
        Assert.NotEqual(a.FindThread(coding)!.Mode, a.FindThread(cowork)!.Mode);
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
        public List<WriteWait> Waits { get; } = [];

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
                lock (Waits)
                {
                    Waits.Add(new WriteWait(request.ThreadId, request.Mode.Name, completedSynchronously));
                }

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

                await pending;
            }

            yield return new TurnCompletedEvent(request.ThreadId, request.TurnId);
        }
    }

    private readonly record struct WriteWait(string ThreadId, string ModeName, bool CompletedSynchronously);
}
