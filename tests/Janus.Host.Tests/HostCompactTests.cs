using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;

namespace Janus.Host.Tests;

public class HostCompactTests
{
    [Fact]
    public async Task CompactOnIdleShortSessionEmitsCompaction()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-compact-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        await using var host = new JanusHost(data, new ScriptedTurnEngine(new CompactSettings(CompactSettings.DefaultChars, "summary janus-0.24")));
            using var pair = new DualClient(host);
            var threadId = pair.A.CreateSession("Demo", workspace);
            Assert.True(pair.A.TryStartTurn(threadId, "edit readme", out _));
            await HostTurns.WaitFor(() => HostTurns.HasWrite(host, threadId));
            Assert.False(host.CompactSession(threadId, out var busyError));
            Assert.Contains("progress", busyError, StringComparison.OrdinalIgnoreCase);
            Assert.True(host.ResolveApproval(threadId, HostTurns.FindWrite(host, threadId), true));
            await HostTurns.WaitFor(() => HostTurns.HasCommand(host, threadId) || host.FindActiveTurn(threadId) is null);
            if (HostTurns.HasCommand(host, threadId))
            {
                Assert.True(host.ResolveApproval(threadId, HostTurns.FindCommand(host, threadId), true));
            }

            await HostTurns.WaitFor(() => host.FindActiveTurn(threadId) is null);
            Assert.True(host.CompactSession(threadId, out _));
            await HostTurns.WaitFor(() => host.FindSession(threadId)!.Turns.Length == 2);
            await HostTurns.WaitFor(() => host.FindSession(threadId)!.Turns[1].Items.Any(item => item is Item.Compaction));
            var compaction = host.FindSession(threadId)!.Turns[1].Items.OfType<Item.Compaction>().First();
            Assert.Equal("summary janus-0.24", compaction.summary);
            pair.AssertSame(threadId, thread => thread.Turns.Length);
            Assert.Contains(pair.B.FindSession(threadId)!.Turns[1].Items, item => item is Item.Compaction);
    }

    [Fact]
    public async Task CompactEmptySessionFails()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-compact-empty-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateSession("Demo", workspace);
        Assert.False(host.CompactSession(threadId, out var error));
        Assert.Contains("Nothing to compact", error);
    }
}
