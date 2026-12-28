using Janus.Host;
using Janus.Runtime;

namespace Janus.Host.Tests;

public class HostDeleteTests
{
    [Fact]
    public async Task DeleteIdleSessionFansOutAndSurvivesResume()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-delete-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        string keepId;
        string dropId;
        await using (var host = new JanusHost(data, new ScriptedTurnEngine()))
        using (var clients = new DualClient(host))
        {
            keepId = clients.A.CreateSession("Keep", workspace);
            dropId = clients.A.CreateSession("Drop", workspace);
            Assert.True(clients.A.DeleteSession(dropId, out _));
            Assert.Null(clients.A.FindSession(dropId));
            Assert.NotNull(clients.A.FindSession(keepId));
            Assert.Null(clients.B.FindSession(dropId));
        }

        await using var resumed = new JanusHost(data, new ScriptedTurnEngine());
        Assert.Null(resumed.FindSession(dropId));
        Assert.NotNull(resumed.FindSession(keepId));
    }

    [Fact]
    public async Task DeleteBusySessionFails()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-delete-busy-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateSession("Busy", workspace);
        Assert.True(host.TryStartTurn(threadId, "edit readme", out _));
        Assert.False(host.DeleteSession(threadId, out var error));
        Assert.Contains("progress", error, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(host.FindSession(threadId));
    }
}
