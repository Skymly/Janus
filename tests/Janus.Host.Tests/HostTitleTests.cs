using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;

namespace Janus.Host.Tests;

public class HostTitleTests
{
    [Fact]
    public async Task FirstTurnRenamesDefaultTitleForEveryClient()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-title-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        using var a = host.Subscribe();
        using var b = host.Subscribe();
        var threadId = a.CreateSession("Thread", workspace);
        Assert.Equal("Thread", a.FindSession(threadId)!.Title);
        Assert.True(a.TryStartTurn(threadId, "remember janus-0.11, do not write a file", out _));
        Assert.Equal("remember janus-0.11, do not write a file", a.FindSession(threadId)!.Title);
        Assert.Equal(a.FindSession(threadId)!.Title, b.FindSession(threadId)!.Title);
        Assert.True(host.Steer(threadId, "extra steer", out _));
        Assert.Equal("remember janus-0.11, do not write a file", host.FindSession(threadId)!.Title);
    }

    [Fact]
    public async Task ResumeKeepsRetitledSession()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-title-resume-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        string threadId;
        await using (var host = new JanusHost(data, new ScriptedTurnEngine()))
        {
            threadId = host.CreateSession("Thread", workspace);
            Assert.True(host.TryStartTurn(threadId, "remember janus-0.11, do not write a file", out _));
            Assert.Equal("remember janus-0.11, do not write a file", host.FindSession(threadId)!.Title);
            host.Interrupt(threadId, out _);
            await HostTurns.WaitFor(() => host.FindActiveTurn(threadId) is null);
        }

        await using var resumed = new JanusHost(data, new ScriptedTurnEngine());
        Assert.Equal("remember janus-0.11, do not write a file", resumed.FindSession(threadId)!.Title);
    }

    [Fact]
    public async Task QueueSecondTurnDoesNotRename()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-title-queue-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateSession("Thread", workspace);
        Assert.True(host.TryStartTurn(threadId, "janus-0.11 first", out _));
        await HostTurns.WaitFor(() => HostTurns.HasWrite(host, threadId));
        Assert.True(host.QueueTurn(threadId, "queued second prompt", out _));
        Assert.True(host.ResolveApproval(threadId, HostTurns.FindWrite(host, threadId), true));
        await HostTurns.WaitFor(() => HostTurns.HasCommand(host, threadId) || host.FindSession(threadId)!.Turns.Length == 2);
        if (HostTurns.HasCommand(host, threadId))
        {
            Assert.True(host.ResolveApproval(threadId, HostTurns.FindCommand(host, threadId), true));
        }

        await HostTurns.WaitFor(() => host.FindSession(threadId)!.Turns.Length == 2 && host.FindSession(threadId)!.QueuedTextOrNull is null);
        Assert.Equal("janus-0.11 first", host.FindSession(threadId)!.Title);
    }

    [Fact]
    public async Task SetTitleFansOutAndSurvivesResume()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-set-title-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        string threadId;
        await using (var host = new JanusHost(data, new ScriptedTurnEngine()))
        using (var clients = new DualClient(host))
        {
            threadId = clients.A.CreateSession("Thread", workspace);
            Assert.True(clients.A.SetSessionTitle(threadId, "janus-0.21", out _));
            Assert.Equal("janus-0.21", clients.A.FindSession(threadId)!.Title);
            clients.AssertSame(threadId, thread => thread.Title);
        }

        await using var resumed = new JanusHost(data, new ScriptedTurnEngine());
        Assert.Equal("janus-0.21", resumed.FindSession(threadId)!.Title);
    }

    [Fact]
    public async Task LaterTurnDoesNotOverwriteSetTitle()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-keep-title-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        await using var host = new JanusHost(data, new FailingTurnEngine());
        var threadId = host.CreateSession("Thread", workspace);
        Assert.True(host.TryStartTurn(threadId, "first prompt", out _));
        await HostTurns.WaitFor(() => host.FindActiveTurn(threadId) is null);
        Assert.Equal("first prompt", host.FindSession(threadId)!.Title);
        Assert.True(host.SetSessionTitle(threadId, "janus-0.21", out _));
        Assert.True(host.TryStartTurn(threadId, "second prompt", out _));
        await HostTurns.WaitFor(() => host.FindSession(threadId)!.Turns.Length == 2);
        Assert.Equal("janus-0.21", host.FindSession(threadId)!.Title);
    }

    [Fact]
    public async Task SetTitleRejectsBlank()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-blank-title-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateSession("Mine", workspace);
        Assert.False(host.SetSessionTitle(threadId, "  \n ", out var error));
        Assert.Contains("blank", error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Mine", host.FindSession(threadId)!.Title);
    }
}
