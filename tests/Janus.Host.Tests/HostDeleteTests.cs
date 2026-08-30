using Janus.Host;
using Janus.Runtime;

namespace Janus.Host.Tests;

public class HostDeleteTests
{
    [Fact]
    public async Task DeleteIdleThreadFansOutAndSurvivesResume()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-delete-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        string keepId;
        string dropId;
        await using (var host = new JanusHost(data, new ScriptedTurnEngine()))
        using (var clients = new DualClient(host))
        {
            keepId = clients.A.CreateThread("Keep", workspace);
            dropId = clients.A.CreateThread("Drop", workspace);
            Assert.True(clients.A.DeleteThread(dropId, out _));
            Assert.Null(clients.A.FindThread(dropId));
            Assert.NotNull(clients.A.FindThread(keepId));
            Assert.Null(clients.B.FindThread(dropId));
        }

        await using var resumed = new JanusHost(data, new ScriptedTurnEngine());
        Assert.Null(resumed.FindThread(dropId));
        Assert.NotNull(resumed.FindThread(keepId));
    }

    [Fact]
    public async Task DeleteBusyThreadFails()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-delete-busy-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateThread("Busy", workspace);
        Assert.True(host.TryStartTurn(threadId, "edit readme", out _));
        Assert.False(host.DeleteThread(threadId, out var error));
        Assert.Contains("progress", error, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(host.FindThread(threadId));
    }
}
