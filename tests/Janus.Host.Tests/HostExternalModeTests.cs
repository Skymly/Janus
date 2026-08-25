using Janus.Ahp;
using Janus.Host;
using Janus.Protocols.Acp;
using Janus.Runtime;

namespace Janus.Host.Tests;

public class HostExternalModeTests
{
    [Fact]
    public async Task ExternalModeGoesThroughAcpLoopbackAndReplays()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-ext-host-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        string threadId;
        await using (var host = new JanusHost(data, HostEngines.Create(fake: true)))
        {
            threadId = host.CreateThread("Ext", data, "external");
            Assert.Equal("external", host.FindThread(threadId)!.Mode);
            Assert.True(host.TryStartTurn(threadId, "do 0.6", out _));
            await WaitFor(() => HasApproval(host, threadId));
            Assert.True(host.ResolveApproval(threadId, FindApproval(host, threadId), true));
            await WaitFor(() => host.FindActiveTurn(threadId) is null);
            var text = host.FindThread(threadId)!.Turns[0].Items.OfType<Item.AgentMessage>().Last().text;
            Assert.Equal("janus-0.6", text);
        }

        await using var resumed = new JanusHost(data, HostEngines.Create(fake: true));
        var replayed = resumed.FindThread(threadId)!.Turns[0].Items.OfType<Item.AgentMessage>().Last().text;
        Assert.Equal("janus-0.6", replayed);
    }

    private static bool HasApproval(JanusHost host, string threadId) =>
        host.FindActiveTurn(threadId)?.Items.Any(item => Codec.tryApproval(item) != null) == true;

    private static string FindApproval(JanusHost host, string threadId)
    {
        foreach (var item in host.FindActiveTurn(threadId)!.Items)
        {
            var approval = Codec.tryApproval(item);
            if (approval != null)
            {
                return approval.Value.Item1;
            }
        }

        throw new InvalidOperationException("missing approval");
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        var start = DateTime.UtcNow;
        while (!condition())
        {
            if (DateTime.UtcNow - start > TimeSpan.FromSeconds(8)) throw new TimeoutException();
            await Task.Delay(20);
        }
    }
}
