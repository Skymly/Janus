using System.Runtime.CompilerServices;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;

namespace Janus.Host.Tests;

public class HostResumeAbortTests
{
    [Fact]
    public async Task ResumeAbortsLeftoverInProgressAndAllowsNextTurn()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-resume-abort-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        var rollout = Path.Combine(data, "rollout.jsonl");
        string threadId;
        string crashJsonl;
        await using (var host = new JanusHost(data, new HangingTurnEngine()))
        {
            threadId = host.CreateThread("Demo", workspace);
            Assert.True(host.TryStartTurn(threadId, "hello", out _));
            Assert.NotNull(host.FindActiveTurn(threadId));
            crashJsonl = await File.ReadAllTextAsync(rollout);
        }

        await File.WriteAllTextAsync(rollout, crashJsonl);
        await using var resumed = new JanusHost(data, new CompletingTurnEngine());
        var turn = resumed.FindThread(threadId)!.Turns[0];
        Assert.True(turn.Status.IsAborted);
        Assert.Equal("leftover", turn.ErrorOrNull);
        Assert.Null(resumed.FindActiveTurn(threadId));
        Assert.True(resumed.TryStartTurn(threadId, "again", out var error));
        Assert.True(string.IsNullOrWhiteSpace(error));
        await WaitFor(() => resumed.FindThread(threadId)!.Turns.Length == 2);
        Assert.Equal(2, resumed.FindThread(threadId)!.Turns.Length);
    }

    [Fact]
    public async Task ResumeClearsQueuedTextWithoutStartingIt()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-resume-abort-queue-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        var rollout = Path.Combine(data, "rollout.jsonl");
        string threadId;
        string crashJsonl;
        await using (var host = new JanusHost(data, new HangingTurnEngine()))
        {
            threadId = host.CreateThread("Demo", workspace);
            Assert.True(host.TryStartTurn(threadId, "hello", out _));
            Assert.True(host.QueueTurn(threadId, "queued next", out _));
            Assert.Equal("queued next", host.FindThread(threadId)!.QueuedTextOrNull);
            crashJsonl = await File.ReadAllTextAsync(rollout);
        }

        await File.WriteAllTextAsync(rollout, crashJsonl);
        await using var resumed = new JanusHost(data, new CompletingTurnEngine());
        Assert.True(resumed.FindThread(threadId)!.Turns[0].Status.IsAborted);
        Assert.Null(resumed.FindThread(threadId)!.QueuedTextOrNull);
        Assert.Equal(1, resumed.FindThread(threadId)!.Turns.Length);
        Assert.True(resumed.TryStartTurn(threadId, "fresh", out _));
        await WaitFor(() => resumed.FindThread(threadId)!.Turns.Length == 2);
        Assert.DoesNotContain(
            resumed.FindThread(threadId)!.Turns,
            turn => turn.Items.OfType<Item.UserMessage>().Any(item => item.text == "queued next"));
    }

    [Fact]
    public async Task ResumeAbortedTurnIsVisibleToBothInProcessClients()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-resume-abort-fanout-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        var rollout = Path.Combine(data, "rollout.jsonl");
        string threadId;
        string crashJsonl;
        await using (var host = new JanusHost(data, new HangingTurnEngine()))
        {
            threadId = host.CreateThread("Demo", workspace);
            Assert.True(host.TryStartTurn(threadId, "hello", out _));
            crashJsonl = await File.ReadAllTextAsync(rollout);
        }

        await File.WriteAllTextAsync(rollout, crashJsonl);
        await using var resumed = new JanusHost(data, new CompletingTurnEngine());
        using var a = resumed.Subscribe();
        using var b = resumed.Subscribe();
        Assert.True(a.FindThread(threadId)!.Turns[0].Status.IsAborted);
        Assert.True(b.FindThread(threadId)!.Turns[0].Status.IsAborted);
        Assert.Equal("leftover", a.FindThread(threadId)!.Turns[0].ErrorOrNull);
        Assert.Equal(a.FindThread(threadId)!.Turns[0].ErrorOrNull, b.FindThread(threadId)!.Turns[0].ErrorOrNull);
        Assert.Null(a.FindActiveTurn(threadId));
        Assert.Null(b.FindActiveTurn(threadId));
        Assert.Equal(a.FindThread(threadId)!.Turns[0].Id, b.FindThread(threadId)!.Turns[0].Id);
    }

    private sealed class HangingTurnEngine : ITurnEngine
    {
        public async IAsyncEnumerable<RuntimeEvent> RunAsync(
            TurnRequest request,
            ApprovalGate approvals,
            SteerMailbox mailbox,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            yield return new TurnStartedEvent(request.ThreadId, request.TurnId, request.UserText);
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }
    }

    private sealed class CompletingTurnEngine : ITurnEngine
    {
        public async IAsyncEnumerable<RuntimeEvent> RunAsync(
            TurnRequest request,
            ApprovalGate approvals,
            SteerMailbox mailbox,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            yield return new TurnStartedEvent(request.ThreadId, request.TurnId, request.UserText);
            yield return new TurnCompletedEvent(request.ThreadId, request.TurnId);
            await Task.CompletedTask;
        }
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
}
