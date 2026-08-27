using System.Runtime.CompilerServices;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;

namespace Janus.Host.Tests;

public class HostErrorTests
{
    [Fact]
    public async Task FailedTurnErrorFansOutAndAllowsNextTurn()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-error-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        await using var host = new JanusHost(data, new FailingTurnEngine());
        using var a = host.Subscribe();
        using var b = host.Subscribe();
        var threadId = a.CreateThread("Demo", workspace);
        Assert.True(a.TryStartTurn(threadId, "hello", out _));
        await WaitFor(() => a.FindActiveTurn(threadId) is null);

        var turnA = a.FindThread(threadId)!.Turns[0];
        Assert.True(turnA.Status.IsFailed);
        Assert.Equal("boom janus-0.12", turnA.ErrorOrNull);
        Assert.Equal(turnA.ErrorOrNull, b.FindThread(threadId)!.Turns[0].ErrorOrNull);

        Assert.True(host.TryStartTurn(threadId, "again", out _));
        await WaitFor(() => host.FindThread(threadId)!.Turns.Length == 2);
        Assert.Equal(2, host.FindThread(threadId)!.Turns.Length);
    }

    [Fact]
    public async Task ResumeKeepsFailedTurnError()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-error-resume-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        string threadId;
        await using (var host = new JanusHost(data, new FailingTurnEngine()))
        {
            threadId = host.CreateThread("Demo", workspace);
            Assert.True(host.TryStartTurn(threadId, "hello", out _));
            await WaitFor(() => host.FindActiveTurn(threadId) is null);
            Assert.Equal("boom janus-0.12", host.FindThread(threadId)!.Turns[0].ErrorOrNull);
        }

        await using var resumed = new JanusHost(data, new FailingTurnEngine());
        Assert.Equal("boom janus-0.12", resumed.FindThread(threadId)!.Turns[0].ErrorOrNull);
        Assert.True(resumed.FindThread(threadId)!.Turns[0].Status.IsFailed);
    }

    private sealed class FailingTurnEngine : ITurnEngine
    {
        public async IAsyncEnumerable<RuntimeEvent> RunAsync(
            TurnRequest request,
            ApprovalGate approvals,
            SteerMailbox mailbox,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            yield return new TurnStartedEvent(request.ThreadId, request.TurnId, request.UserText);
            yield return new TurnFailedEvent(request.ThreadId, request.TurnId, "boom janus-0.12");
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
