using System.Runtime.CompilerServices;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;
using Microsoft.FSharp.Core;

namespace Janus.Host.Tests;

public class HostFocusTests
{
    [Fact]
    public async Task EmptyThreadDoesNotStealFocusFromEitherClient()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-focus-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        await using var host = new JanusHost(data, new CompletingTurnEngine());
        using var a = host.Subscribe();
        using var b = host.Subscribe();
        var threadA = a.CreateThread("A", workspace);
        Assert.True(a.TryStartTurn(threadA, "hello", out _));
        await WaitFor(() => a.FindActiveTurn(threadA) is null);
        var threadB = a.CreateThread("B", workspace);

        Assert.Equal(threadA, FocusedId(a.Snapshot));
        Assert.Equal(threadA, FocusedId(b.Snapshot));
        Assert.Equal(threadB, a.FindThread(threadB)!.Id);
        Assert.Null(a.FindThread(threadB)!.ActiveTurnOrNull);
    }

    [Fact]
    public async Task ResumeKeepsLastTurnThreadWhenEmptyThreadExists()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-focus-resume-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        string threadA;
        string threadB;
        await using (var host = new JanusHost(data, new CompletingTurnEngine()))
        {
            threadA = host.CreateThread("A", workspace);
            Assert.True(host.TryStartTurn(threadA, "hello", out _));
            await WaitFor(() => host.FindActiveTurn(threadA) is null);
            threadB = host.CreateThread("B", workspace);
            Assert.Equal(threadA, FocusedId(host.Snapshot));
        }

        await using var resumed = new JanusHost(data, new CompletingTurnEngine());
        Assert.Equal(threadA, FocusedId(resumed.Snapshot));
        Assert.NotNull(resumed.FindThread(threadB));
        Assert.Equal(0, resumed.FindThread(threadB)!.Turns.Length);
    }

    private static string? FocusedId(Session session) => OptionModule.ToObj(session.FocusedThreadId);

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
