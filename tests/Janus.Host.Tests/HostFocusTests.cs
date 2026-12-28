using System.Runtime.CompilerServices;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;
using Microsoft.FSharp.Core;

namespace Janus.Host.Tests;

public class HostFocusTests
{
    [Fact]
    public async Task EmptySessionDoesNotStealFocusFromEitherClient()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-focus-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        await using var host = new JanusHost(data, new CompletingTurnEngine());
        using var a = host.Subscribe();
        using var b = host.Subscribe();
        var sessionA = a.CreateSession("A", workspace);
        Assert.True(a.TryStartTurn(sessionA, "hello", out _));
        await WaitFor(() => a.FindActiveTurn(sessionA) is null);
        var sessionB = a.CreateSession("B", workspace);

        Assert.Equal(sessionA, FocusedId(a.Snapshot));
        Assert.Equal(sessionA, FocusedId(b.Snapshot));
        Assert.Equal(sessionB, a.FindSession(sessionB)!.Id);
        Assert.Null(a.FindSession(sessionB)!.ActiveTurnOrNull);
    }

    [Fact]
    public async Task ResumeKeepsLastTurnSessionWhenEmptySessionExists()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-focus-resume-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        string sessionA;
        string sessionB;
        await using (var host = new JanusHost(data, new CompletingTurnEngine()))
        {
            sessionA = host.CreateSession("A", workspace);
            Assert.True(host.TryStartTurn(sessionA, "hello", out _));
            await WaitFor(() => host.FindActiveTurn(sessionA) is null);
            sessionB = host.CreateSession("B", workspace);
            Assert.Equal(sessionA, FocusedId(host.Snapshot));
        }

        await using var resumed = new JanusHost(data, new CompletingTurnEngine());
        Assert.Equal(sessionA, FocusedId(resumed.Snapshot));
        Assert.NotNull(resumed.FindSession(sessionB));
        Assert.Equal(0, resumed.FindSession(sessionB)!.Turns.Length);
    }

    private static string? FocusedId(HostState hostState) => OptionModule.ToObj(hostState.FocusedSessionId);

    private sealed class CompletingTurnEngine : ITurnEngine
    {
        public async IAsyncEnumerable<RuntimeEvent> RunAsync(
            TurnRequest request,
            ApprovalGate approvals,
            SteerMailbox mailbox,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            yield return new TurnStartedEvent(request.SessionId, request.TurnId, request.UserText);
            yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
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
