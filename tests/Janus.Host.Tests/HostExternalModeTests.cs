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

    [Fact]
    public async Task ExternalSecondTurnPromptIncludesPriorUserText()
    {
        while (LoopbackAcp.PromptTexts.TryDequeue(out _))
        {
        }

        var oldSummary = Environment.GetEnvironmentVariable("JANUS_COMPACT_SUMMARY");
        var oldChars = Environment.GetEnvironmentVariable("JANUS_COMPACT_CHARS");
        Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", null);
        Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", null);
        try
        {
        var data = Path.Combine(Path.GetTempPath(), "janus-ext-prior-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        string threadId;
        await using (var host = new JanusHost(data, HostEngines.Create(fake: true)))
        {
            threadId = host.CreateThread("Ext", data, "external");
            await RunExternalTurn(host, threadId, "remember janus-0.27");
            var firstPrompt = LastPrompt();
            Assert.Equal("remember janus-0.27", firstPrompt);
            Assert.DoesNotContain("what is the codeword?", firstPrompt);

            using var observer = host.Subscribe();
            await RunExternalTurn(host, threadId, "what is the codeword?");
            var secondPrompt = LastPrompt();
            Assert.Contains("remember janus-0.27", secondPrompt);
            Assert.Contains("what is the codeword?", secondPrompt);
            Assert.Contains("remember janus-0.27", observer.FindThread(threadId)!.Turns[0].Items.OfType<Item.UserMessage>().First().text);
        }

        while (LoopbackAcp.PromptTexts.TryDequeue(out _))
        {
        }

        await using var resumed = new JanusHost(data, HostEngines.Create(fake: true));
        await RunExternalTurn(resumed, threadId, "say the codeword again");
        var resumedPrompt = LastPrompt();
        Assert.Contains("remember janus-0.27", resumedPrompt);
        Assert.Contains("say the codeword again", resumedPrompt);
        }
        finally
        {
            Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", oldSummary);
            Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", oldChars);
        }
    }

    [Fact]
    public async Task ExternalCompactWritesCompactionAndNextPromptStartsWithSummary()
    {
        while (LoopbackAcp.PromptTexts.TryDequeue(out _))
        {
        }

        var oldSummary = Environment.GetEnvironmentVariable("JANUS_COMPACT_SUMMARY");
        Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", "summary janus-0.29");
        try
        {
            var data = Path.Combine(Path.GetTempPath(), "janus-ext-compact-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(data);
            string threadId;
            await using (var host = new JanusHost(data, HostEngines.Create(fake: true)))
            {
                threadId = host.CreateThread("Ext", data, "external");
                await RunExternalTurn(host, threadId, "remember janus-0.29");
                _ = LastPrompt();

                Assert.True(host.TryStartTurn(threadId, "busy", out _));
                await WaitFor(() => HasApproval(host, threadId));
                Assert.False(host.CompactThread(threadId, out _));
                Assert.True(host.ResolveApproval(threadId, FindApproval(host, threadId), true));
                await WaitFor(() => host.FindActiveTurn(threadId) is null);
                _ = LastPrompt();

                using var observer = host.Subscribe();
                Assert.True(host.CompactThread(threadId, out _));
                await WaitFor(() => HasApproval(host, threadId));
                Assert.True(host.ResolveApproval(threadId, FindApproval(host, threadId), true));
                await WaitFor(() => host.FindActiveTurn(threadId) is null);
                var compactPrompt = LastPrompt();
                Assert.Contains("summary janus-0.29", compactPrompt);
                Assert.Contains(
                    host.FindThread(threadId)!.Turns.SelectMany(turn => turn.Items).OfType<Item.Compaction>(),
                    item => item.summary.Contains("janus-0.29"));
                Assert.Contains(
                    observer.FindThread(threadId)!.Turns.SelectMany(turn => turn.Items).OfType<Item.Compaction>(),
                    item => item.summary.Contains("janus-0.29"));

                await RunExternalTurn(host, threadId, "after compact");
                var nextPrompt = LastPrompt();
                Assert.StartsWith("summary janus-0.29", nextPrompt);
                Assert.Contains("after compact", nextPrompt);
            }

            await using var resumed = new JanusHost(data, HostEngines.Create(fake: true));
            Assert.Contains(
                resumed.FindThread(threadId)!.Turns.SelectMany(turn => turn.Items).OfType<Item.Compaction>(),
                item => item.summary.Contains("janus-0.29"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", oldSummary);
        }
    }

    private static async Task RunExternalTurn(JanusHost host, string threadId, string text)
    {
        Assert.True(host.TryStartTurn(threadId, text, out _));
        await WaitFor(() => HasApproval(host, threadId));
        Assert.True(host.ResolveApproval(threadId, FindApproval(host, threadId), true));
        await WaitFor(() => host.FindActiveTurn(threadId) is null);
    }

    private static string LastPrompt()
    {
        string? last = null;
        while (LoopbackAcp.PromptTexts.TryDequeue(out var prompt))
        {
            last = prompt;
        }

        return last ?? throw new InvalidOperationException("no loopback prompt");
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
