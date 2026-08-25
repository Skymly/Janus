using Janus.Runtime;

namespace Janus.Runtime.Tests;

public class ModeTests
{
    [Fact]
    public void CodingModeKeepsEmptyDefaultGrantsAndNoCoworkHome()
    {
        IMode mode = new CodingLiteMode();

        Assert.Equal("coding", mode.Name);
        Assert.Empty(mode.DefaultGrants);
        Assert.Equal(string.Empty, mode.DefaultWorkspace);
        Assert.Contains("coding agent", mode.Instructions, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("coworker", mode.Instructions, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CoWorkModeGrantsWriteFileAndUsesAppDataWorkspace()
    {
        IMode mode = new CoWorkMode();
        var expectedHome = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Janus",
            "cowork");

        Assert.Equal("cowork", mode.Name);
        Assert.Equal(expectedHome, mode.DefaultWorkspace);
        Assert.Equal(new[] { ApprovalKind.WriteFile }, mode.DefaultGrants);
        Assert.DoesNotContain(ApprovalKind.RunCommand, mode.DefaultGrants);
        Assert.Contains("coworker", mode.Instructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not a coding agent", mode.Instructions, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DefaultWriteGrantMakesSecondWaitCompleteSynchronously()
    {
        var gate = new ApprovalGate();
        var mode = new CoWorkMode();
        foreach (var kind in mode.DefaultGrants)
        {
            gate.Grant("cowork-thread", kind);
        }

        var first = gate.WaitAsync("cowork-thread", ApprovalKind.WriteFile, "w1", CancellationToken.None);
        var second = gate.WaitAsync("cowork-thread", ApprovalKind.WriteFile, "w2", CancellationToken.None);
        var command = gate.WaitAsync("cowork-thread", ApprovalKind.RunCommand, "c1", CancellationToken.None);

        Assert.True(first.IsCompleted);
        Assert.True(second.IsCompleted);
        Assert.False(command.IsCompleted);
        Assert.Equal(ApprovalDecision.Accept, await first);
        Assert.Equal(ApprovalDecision.Accept, await second);

        Assert.True(gate.TryResolve("c1", ApprovalDecision.Accept));
        Assert.Equal(ApprovalDecision.Accept, await command);
    }
}

