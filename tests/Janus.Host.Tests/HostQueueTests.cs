using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;

namespace Janus.Host.Tests;

public class HostQueueTests
{
    [Fact]
    public async Task QueueDuringTurnDoesNotStartSecondTurn()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-queue-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateThread("Demo", workspace);
        Assert.True(host.TryStartTurn(threadId, "edit readme", out _));
        await WaitFor(() => HasWrite(host, threadId));

        Assert.True(host.QueueTurn(threadId, "remember janus-0.8, do not write a file", out _));
        var thread = host.FindThread(threadId)!;
        Assert.Equal(1, thread.Turns.Length);
        Assert.Equal("remember janus-0.8, do not write a file", thread.QueuedTextOrNull);
        Assert.False(host.QueueTurn(threadId, "second queue", out var error));
        Assert.Contains("queued", error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, host.FindThread(threadId)!.Turns.Length);
    }

    [Fact]
    public async Task CompletedTurnConsumesQueue()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-queue-go-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateThread("Demo", workspace);
        Assert.True(host.TryStartTurn(threadId, "edit readme", out _));
        await WaitFor(() => HasWrite(host, threadId));
        Assert.True(host.QueueTurn(threadId, "remember janus-0.8, do not write a file", out _));
        Assert.True(host.Steer(threadId, "also mention CHANGELOG", out _));
        Assert.True(host.ResolveApproval(threadId, FindWrite(host, threadId), true));
        await WaitFor(() => HasCommand(host, threadId) || host.FindThread(threadId)!.Turns.Length == 2);
        if (HasCommand(host, threadId))
        {
            Assert.True(host.ResolveApproval(threadId, FindCommand(host, threadId), true));
        }

        await WaitFor(() => host.FindThread(threadId)!.Turns.Length == 2 && host.FindThread(threadId)!.QueuedTextOrNull is null);
        var second = host.FindThread(threadId)!.Turns[1];
        var user = second.Items.OfType<Item.UserMessage>().First();
        Assert.Contains("janus-0.8", user.text);
    }

    [Fact]
    public async Task InterruptClearsQueueWithoutStarting()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-queue-int-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateThread("Demo", workspace);
        Assert.True(host.TryStartTurn(threadId, "edit readme", out _));
        await WaitFor(() => HasWrite(host, threadId));
        Assert.True(host.QueueTurn(threadId, "remember janus-0.8", out _));
        Assert.True(host.Interrupt(threadId, out _));
        await WaitFor(() => host.FindThread(threadId)!.Turns[0].Status.IsAborted);
        Assert.Equal(1, host.FindThread(threadId)!.Turns.Length);
        Assert.Null(host.FindThread(threadId)!.QueuedTextOrNull);
    }

    [Fact]
    public async Task QueueWithoutActiveTurnStarts()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-queue-idle-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateThread("Demo", workspace);
        Assert.True(host.QueueTurn(threadId, "edit readme", out _));
        Assert.NotNull(host.FindActiveTurn(threadId));
        Assert.Null(host.FindThread(threadId)!.QueuedTextOrNull);
    }

    private static bool HasWrite(JanusHost host, string threadId) => HasKind(host, threadId, "Write");
    private static bool HasCommand(JanusHost host, string threadId) => HasKind(host, threadId, "RunCommand");
    private static string FindWrite(JanusHost host, string threadId) => FindKind(host, threadId, "Write");
    private static string FindCommand(JanusHost host, string threadId) => FindKind(host, threadId, "RunCommand");

    private static bool HasKind(JanusHost host, string threadId, string kindPart)
    {
        var turn = host.FindActiveTurn(threadId);
        if (turn is null) return false;
        foreach (var item in turn.Items)
        {
            var approval = Codec.tryApproval(item);
            if (approval != null)
            {
                var (_, kind, _) = approval.Value;
                if (kind.Contains(kindPart, StringComparison.OrdinalIgnoreCase)) return true;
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
                if (kind.Contains(kindPart, StringComparison.OrdinalIgnoreCase)) return approvalId;
            }
        }
        throw new InvalidOperationException(kindPart);
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        var start = DateTime.UtcNow;
        while (!condition())
        {
            if (DateTime.UtcNow - start > TimeSpan.FromSeconds(8)) throw new TimeoutException("Condition not met.");
            await Task.Delay(30);
        }
    }
}
