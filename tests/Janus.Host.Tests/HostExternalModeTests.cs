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
            await HostExternal.RunTurn(host, threadId, "do 0.6");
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
        HostExternal.ClearPrompts();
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
                await HostExternal.RunTurn(host, threadId, "remember janus-0.27");
                var firstPrompt = HostExternal.LastPrompt();
                Assert.Equal("remember janus-0.27", firstPrompt);
                Assert.DoesNotContain("what is the codeword?", firstPrompt);

                using var observer = host.Subscribe();
                await HostExternal.RunTurn(host, threadId, "what is the codeword?");
                var secondPrompt = HostExternal.LastPrompt();
                Assert.Contains("remember janus-0.27", secondPrompt);
                Assert.Contains("what is the codeword?", secondPrompt);
                Assert.Contains("remember janus-0.27", observer.FindThread(threadId)!.Turns[0].Items.OfType<Item.UserMessage>().First().text);
            }

            HostExternal.ClearPrompts();
            await using var resumed = new JanusHost(data, HostEngines.Create(fake: true));
            await HostExternal.RunTurn(resumed, threadId, "say the codeword again");
            var resumedPrompt = HostExternal.LastPrompt();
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
        HostExternal.ClearPrompts();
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
                await HostExternal.RunTurn(host, threadId, "remember janus-0.29");
                _ = HostExternal.LastPrompt();

                Assert.True(host.TryStartTurn(threadId, "busy", out _));
                await HostTurns.WaitFor(() => HostTurns.HasCommand(host, threadId));
                Assert.False(host.CompactThread(threadId, out _));
                await HostExternal.DrainTurn(host, threadId);
                _ = HostExternal.LastPrompt();

                using var observer = host.Subscribe();
                Assert.True(host.CompactThread(threadId, out _));
                await HostExternal.DrainTurn(host, threadId);
                var compactPrompt = HostExternal.LastPrompt();
                Assert.Contains("summary janus-0.29", compactPrompt);
                Assert.Contains(
                    host.FindThread(threadId)!.Turns.SelectMany(turn => turn.Items).OfType<Item.Compaction>(),
                    item => item.summary.Contains("janus-0.29"));
                Assert.Contains(
                    observer.FindThread(threadId)!.Turns.SelectMany(turn => turn.Items).OfType<Item.Compaction>(),
                    item => item.summary.Contains("janus-0.29"));

                await HostExternal.RunTurn(host, threadId, "after compact");
                var nextPrompt = HostExternal.LastPrompt();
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
}
