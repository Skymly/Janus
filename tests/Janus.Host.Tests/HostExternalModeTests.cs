using System.Runtime.CompilerServices;
using Janus.Ahp;
using Janus.Host;
using Janus.Protocols.Acp;
using Janus.Runtime;
using Microsoft.Extensions.AI;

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

    [Fact]
    public async Task ExternalCompactWritesCompactionAndNextPromptStartsWithSummary()
    {
        HostExternal.ClearPrompts();
        var compact = new CompactSettings(CompactSettings.DefaultChars, "summary janus-0.29");
        var data = Path.Combine(Path.GetTempPath(), "janus-ext-compact-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        string threadId;
        await using (var host = new JanusHost(data, HostEngines.Create(fake: true, compact: compact)))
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

        await using var resumed = new JanusHost(data, HostEngines.Create(fake: true, compact: compact));
        Assert.Contains(
            resumed.FindThread(threadId)!.Turns.SelectMany(turn => turn.Items).OfType<Item.Compaction>(),
            item => item.summary.Contains("janus-0.29"));
    }

    [Fact]
    public async Task ExternalForceCompactWithoutInjectedSummaryUsesModelSummarize()
    {
        HostExternal.ClearPrompts();
        var summarize = new ExternalForceSummarizeClient("summary janus-force-ext");
        var engine = new CompositeTurnEngine(
            ChatClientFactory.CreateEngine(forceFake: true),
            new ExternalAcpTurnEngine(
                LoopbackAcp.ConnectAsync,
                new CompactSettings(CompactSettings.DefaultChars, null),
                summarize));
        var data = Path.Combine(Path.GetTempPath(), "janus-ext-force-summarize-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        string threadId;
        await using (var host = new JanusHost(data, engine))
        {
            threadId = host.CreateThread("Ext", data, "external");
            await HostExternal.RunTurn(host, threadId, "remember janus-force-ext");
            _ = HostExternal.LastPrompt();

            Assert.True(host.CompactThread(threadId, out _));
            await HostExternal.DrainTurn(host, threadId);
            var compactPrompt = HostExternal.LastPrompt();
            Assert.StartsWith("summary janus-force-ext", compactPrompt);
            Assert.DoesNotContain("Compacted.", compactPrompt);
            var compaction = Assert.Single(
                host.FindThread(threadId)!.Turns.SelectMany(turn => turn.Items).OfType<Item.Compaction>());
            Assert.Equal("summary janus-force-ext", compaction.summary);
            Assert.True(summarize.SawSummarizeMarker);
        }

        await using var resumed = new JanusHost(data, engine);
        Assert.Contains(
            resumed.FindThread(threadId)!.Turns.SelectMany(turn => turn.Items).OfType<Item.Compaction>(),
            item => item.summary == "summary janus-force-ext");
    }

    [Fact]
    public async Task ExternalForceCompactWithoutSummarizeClientSkipsWithoutStub()
    {
        HostExternal.ClearPrompts();
        var engine = new CompositeTurnEngine(
            ChatClientFactory.CreateEngine(forceFake: true),
            new ExternalAcpTurnEngine(
                LoopbackAcp.ConnectAsync,
                new CompactSettings(CompactSettings.DefaultChars, null)));
        var data = Path.Combine(Path.GetTempPath(), "janus-ext-force-skip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        await using var host = new JanusHost(data, engine);
        var threadId = host.CreateThread("Ext", data, "external");
        await HostExternal.RunTurn(host, threadId, "remember skip");
        _ = HostExternal.LastPrompt();

        Assert.True(host.CompactThread(threadId, out _));
        await HostExternal.DrainTurn(host, threadId);
        var compactPrompt = HostExternal.LastPrompt();
        Assert.DoesNotContain("Compacted.", compactPrompt);
        Assert.DoesNotContain(
            host.FindThread(threadId)!.Turns.SelectMany(turn => turn.Items),
            item => item is Item.Compaction);
    }

    [Fact]
    public async Task ExternalAgentMessageIsNotDroppedWhenThePromptResultWins()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-ext-race-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        await using var host = new JanusHost(data, HostEngines.Create(fake: true));
        for (var i = 0; i < 8; i++)
        {
            var threadId = host.CreateThread("Ext" + i, data, "external");
            await HostExternal.RunTurn(host, threadId, "do 0.6");
            var text = host.FindThread(threadId)!.Turns[0].Items.OfType<Item.AgentMessage>().Last().text;
            Assert.Equal("janus-0.6", text);
        }
    }

    private sealed class ExternalForceSummarizeClient : IChatClient
    {
        private readonly string _summary;

        public ExternalForceSummarizeClient(string summary) => _summary = summary;

        public bool SawSummarizeMarker { get; private set; }

        public ChatClientMetadata Metadata { get; } = new("ext-force-summarize");

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var blob = string.Join("\n", messages.Select(m => m.Text ?? ""));
            SawSummarizeMarker = blob.Contains(ModelContext.SummarizeMarker, StringComparison.Ordinal);
            return Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, _summary)]));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, "unused");
            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(ChatClientMetadata) ? Metadata : null;

        public void Dispose()
        {
        }
    }
}
