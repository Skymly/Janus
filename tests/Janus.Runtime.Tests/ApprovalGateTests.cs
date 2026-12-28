using Janus.Runtime;

namespace Janus.Runtime.Tests;

public class ApprovalGateTests
{
    [Theory]
    [InlineData(ApprovalDecision.Accept)]
    [InlineData(ApprovalDecision.Decline)]
    [InlineData(ApprovalDecision.AcceptForSession)]
    public async Task EngineWaitObservesAReplyResolvedAfterHostRegistration(ApprovalDecision decision)
    {
        var gate = new ApprovalGate();
        try
        {
            var registered = gate.WaitAsync("thread-a", ApprovalKind.WriteFile, "a1", CancellationToken.None);
            Assert.True(gate.TryResolve("a1", decision));
            Assert.Equal(decision, await registered);
            Assert.False(gate.TryResolve("a1", ApprovalDecision.AcceptForSession));

            var engineWait = gate.WaitAsync("thread-a", ApprovalKind.WriteFile, "a1", CancellationToken.None);
            Assert.True(engineWait.IsCompletedSuccessfully);
            Assert.Equal(decision, await engineWait);
            Assert.Equal(decision == ApprovalDecision.AcceptForSession, gate.IsGranted("thread-a", ApprovalKind.WriteFile));
        }
        finally
        {
            gate.CancelAll();
        }
    }

    [Fact]
    public async Task AcceptForSessionAllowsLaterWaitOnSameSessionAndKind()
    {
        var gate = new ApprovalGate();
        var first = gate.WaitAsync("thread-a", ApprovalKind.WriteFile, "a1", CancellationToken.None);

        Assert.False(first.IsCompleted);
        Assert.True(gate.TryResolve("a1", ApprovalDecision.AcceptForSession));
        Assert.Equal(ApprovalDecision.AcceptForSession, await first);

        var second = gate.WaitAsync("thread-a", ApprovalKind.WriteFile, "a2", CancellationToken.None);
        Assert.True(second.IsCompleted);
        Assert.Equal(ApprovalDecision.Accept, await second);
    }

    [Fact]
    public async Task AcceptForSessionDoesNotCoverADifferentKind()
    {
        var gate = new ApprovalGate();
        var write = gate.WaitAsync("thread-a", ApprovalKind.WriteFile, "a1", CancellationToken.None);
        Assert.True(gate.TryResolve("a1", ApprovalDecision.AcceptForSession));
        await write;

        var command = gate.WaitAsync("thread-a", ApprovalKind.RunCommand, "a2", CancellationToken.None);
        Assert.False(command.IsCompleted);
        Assert.True(gate.TryResolve("a2", ApprovalDecision.Accept));
        Assert.Equal(ApprovalDecision.Accept, await command);
    }

    [Fact]
    public async Task AcceptForSessionDoesNotCoverANewSession()
    {
        var gate = new ApprovalGate();
        var first = gate.WaitAsync("thread-a", ApprovalKind.WriteFile, "a1", CancellationToken.None);
        Assert.True(gate.TryResolve("a1", ApprovalDecision.AcceptForSession));
        await first;

        var otherSession = gate.WaitAsync("thread-b", ApprovalKind.WriteFile, "a2", CancellationToken.None);
        Assert.False(otherSession.IsCompleted);
        Assert.True(gate.TryResolve("a2", ApprovalDecision.Decline));
        Assert.Equal(ApprovalDecision.Decline, await otherSession);
    }

    [Fact]
    public async Task AcceptOnceStillRequiresTheNextApproval()
    {
        var gate = new ApprovalGate();
        var first = gate.WaitAsync("thread-a", ApprovalKind.WriteFile, "a1", CancellationToken.None);
        Assert.True(gate.TryResolve("a1", ApprovalDecision.Accept));
        await first;

        var second = gate.WaitAsync("thread-a", ApprovalKind.WriteFile, "a2", CancellationToken.None);
        Assert.False(second.IsCompleted);
        Assert.True(gate.TryResolve("a2", ApprovalDecision.Accept));
        Assert.Equal(ApprovalDecision.Accept, await second);
    }
}
