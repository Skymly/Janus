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
        var threadId = a.CreateThread("Thread", workspace);
        Assert.Equal("Thread", a.FindThread(threadId)!.Title);
        Assert.True(a.TryStartTurn(threadId, "remember janus-0.11, do not write a file", out _));
        Assert.Equal("remember janus-0.11, do not write a file", a.FindThread(threadId)!.Title);
        Assert.Equal(a.FindThread(threadId)!.Title, b.FindThread(threadId)!.Title);
        Assert.True(host.Steer(threadId, "extra steer", out _));
        Assert.Equal("remember janus-0.11, do not write a file", host.FindThread(threadId)!.Title);
    }

    [Fact]
    public async Task ResumeKeepsRetitledThread()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-title-resume-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        string threadId;
        await using (var host = new JanusHost(data, new ScriptedTurnEngine()))
        {
            threadId = host.CreateThread("Thread", workspace);
            Assert.True(host.TryStartTurn(threadId, "remember janus-0.11, do not write a file", out _));
            Assert.Equal("remember janus-0.11, do not write a file", host.FindThread(threadId)!.Title);
            host.Interrupt(threadId, out _);
            await WaitFor(() => host.FindActiveTurn(threadId) is null);
        }

        await using var resumed = new JanusHost(data, new ScriptedTurnEngine());
        Assert.Equal("remember janus-0.11, do not write a file", resumed.FindThread(threadId)!.Title);
    }

    [Fact]
    public async Task QueueSecondTurnDoesNotRename()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-title-queue-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateThread("Thread", workspace);
        Assert.True(host.TryStartTurn(threadId, "janus-0.11 first", out _));
        await WaitFor(() => HasWrite(host, threadId));
        Assert.True(host.QueueTurn(threadId, "queued second prompt", out _));
        Assert.True(host.ResolveApproval(threadId, FindWrite(host, threadId), true));
        await WaitFor(() => HasCommand(host, threadId) || host.FindThread(threadId)!.Turns.Length == 2);
        if (HasCommand(host, threadId))
        {
            Assert.True(host.ResolveApproval(threadId, FindCommand(host, threadId), true));
        }

        await WaitFor(() => host.FindThread(threadId)!.Turns.Length == 2 && host.FindThread(threadId)!.QueuedTextOrNull is null);
        Assert.Equal("janus-0.11 first", host.FindThread(threadId)!.Title);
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
            threadId = clients.A.CreateThread("Thread", workspace);
            Assert.True(clients.A.SetThreadTitle(threadId, "janus-0.21", out _));
            Assert.Equal("janus-0.21", clients.A.FindThread(threadId)!.Title);
            clients.AssertSame(threadId, thread => thread.Title);
        }

        await using var resumed = new JanusHost(data, new ScriptedTurnEngine());
        Assert.Equal("janus-0.21", resumed.FindThread(threadId)!.Title);
    }

    [Fact]
    public async Task LaterTurnDoesNotOverwriteSetTitle()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-keep-title-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        await using var host = new JanusHost(data, new FailingTurnEngine());
        var threadId = host.CreateThread("Thread", workspace);
        Assert.True(host.TryStartTurn(threadId, "first prompt", out _));
        await WaitFor(() => host.FindActiveTurn(threadId) is null);
        Assert.Equal("first prompt", host.FindThread(threadId)!.Title);
        Assert.True(host.SetThreadTitle(threadId, "janus-0.21", out _));
        Assert.True(host.TryStartTurn(threadId, "second prompt", out _));
        await WaitFor(() => host.FindThread(threadId)!.Turns.Length == 2);
        Assert.Equal("janus-0.21", host.FindThread(threadId)!.Title);
    }

    [Fact]
    public async Task SetTitleRejectsBlank()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-blank-title-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateThread("Mine", workspace);
        Assert.False(host.SetThreadTitle(threadId, "  \n ", out var error));
        Assert.Contains("blank", error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Mine", host.FindThread(threadId)!.Title);
    }

    private static bool HasWrite(JanusHost host, string threadId) => HasKind(host, threadId, "Write");
    private static bool HasCommand(JanusHost host, string threadId) => HasKind(host, threadId, "RunCommand");
    private static string FindWrite(JanusHost host, string threadId) => FindKind(host, threadId, "Write");
    private static string FindCommand(JanusHost host, string threadId) => FindKind(host, threadId, "RunCommand");

    private static bool HasKind(JanusHost host, string threadId, string kindPart)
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

    private static string FindKind(JanusHost host, string threadId, string kindPart)
    {
        var turn = host.FindActiveTurn(threadId) ?? throw new InvalidOperationException("No active turn.");
        foreach (var item in turn.Items)
        {
            var approval = Codec.tryApproval(item);
            if (approval != null)
            {
                var (approvalId, kind, _) = approval.Value;
                if (kind.Contains(kindPart, StringComparison.OrdinalIgnoreCase))
                {
                    return approvalId;
                }
            }
        }

        throw new InvalidOperationException(kindPart);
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
