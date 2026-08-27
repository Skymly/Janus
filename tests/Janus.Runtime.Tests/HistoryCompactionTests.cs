using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Janus.Runtime;

namespace Janus.Runtime.Tests;

public class HistoryCompactionTests
{
    private static readonly SemaphoreSlim EnvLock = new(1, 1);

    [Fact]
    public async Task SecondTurnSeesPriorUserAndAgentText()
    {
        var client = new RecordingChatClient("remembered janus-0.7");
        var engine = new CodingLiteTurnEngine(client);
        var history = new[]
        {
            new HistoryItem("UserMessage", "remember the codeword janus-0.7, do not write a file", "turn1"),
            new HistoryItem("AgentMessage", "ok", "turn1")
        };
        var request = new TurnRequest("t1", "turn2", Path.GetTempPath(), "what is the codeword?", new CodingLiteMode(), history);
        var events = new List<RuntimeEvent>();
        await foreach (var ev in engine.RunAsync(request, new ApprovalGate(), new SteerMailbox(), CancellationToken.None))
        {
            events.Add(ev);
        }

        var sent = Assert.Single(client.Calls);
        Assert.Contains(sent, m => m.Role == ChatRole.User && (m.Text ?? "").Contains("janus-0.7"));
        Assert.Contains(sent, m => m.Role == ChatRole.Assistant && (m.Text ?? "").Contains("ok"));
        Assert.Equal("what is the codeword?", sent[^1].Text);
        Assert.DoesNotContain(events, e => e is CompactionEvent);
        Assert.Contains(events, e => e is AgentMessageEvent message && message.Text.Contains("janus-0.7"));
    }

    [Fact]
    public async Task TinyThresholdEmitsCompactionAndDropsPressedPrefix()
    {
        await EnvLock.WaitAsync();
        try
        {
            await RunTinyThreshold();
        }
        finally
        {
            EnvLock.Release();
        }
    }

    private static async Task RunTinyThreshold()
    {
        var oldChars = Environment.GetEnvironmentVariable("JANUS_COMPACT_CHARS");
        var oldSummary = Environment.GetEnvironmentVariable("JANUS_COMPACT_SUMMARY");
        Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", "10");
        Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", "summary janus-0.7");
        try
        {
            var client = new RecordingChatClient("got summary janus-0.7");
            var engine = new CodingLiteTurnEngine(client);
            var history = new[]
            {
                new HistoryItem("UserMessage", new string('x', 40), "turn1"),
                new HistoryItem("AgentMessage", new string('y', 40), "turn1")
            };
            var request = new TurnRequest("t1", "turn2", Path.GetTempPath(), "what was that?", new CodingLiteMode(), history);
            var events = new List<RuntimeEvent>();
            await foreach (var ev in engine.RunAsync(request, new ApprovalGate(), new SteerMailbox(), CancellationToken.None))
            {
                events.Add(ev);
            }

            var compaction = Assert.Single(events.OfType<CompactionEvent>());
            Assert.Equal("summary janus-0.7", compaction.Summary);
            Assert.Equal("turn1", compaction.CompactedThroughTurnId);
            var sent = Assert.Single(client.Calls);
            Assert.Equal("summary janus-0.7", sent[0].Text);
            Assert.DoesNotContain(sent, m => (m.Text ?? "").Contains("xxxx") || (m.Text ?? "").Contains("yyyy"));
            Assert.Equal("what was that?", sent[^1].Text);
        }
        finally
        {
            Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", oldChars);
            Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", oldSummary);
        }
    }

    [Fact]
    public async Task HighThresholdDoesNotCompact()
    {
        await EnvLock.WaitAsync();
        try
        {
            await RunHighThreshold();
        }
        finally
        {
            EnvLock.Release();
        }
    }

    private static async Task RunHighThreshold()
    {
        var oldChars = Environment.GetEnvironmentVariable("JANUS_COMPACT_CHARS");
        var oldSummary = Environment.GetEnvironmentVariable("JANUS_COMPACT_SUMMARY");
        Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", "99999");
        Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", "summary janus-0.7");
        try
        {
            var client = new RecordingChatClient("still has prefix");
            var engine = new CodingLiteTurnEngine(client);
            var history = new[]
            {
                new HistoryItem("UserMessage", "remember janus-0.7", "turn1"),
                new HistoryItem("AgentMessage", "ok", "turn1")
            };
            var request = new TurnRequest("t1", "turn2", Path.GetTempPath(), "again", new CodingLiteMode(), history);
            var events = new List<RuntimeEvent>();
            await foreach (var ev in engine.RunAsync(request, new ApprovalGate(), new SteerMailbox(), CancellationToken.None))
            {
                events.Add(ev);
            }

            Assert.DoesNotContain(events, e => e is CompactionEvent);
            var sent = Assert.Single(client.Calls);
            Assert.Contains(sent, m => (m.Text ?? "").Contains("remember janus-0.7"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", oldChars);
            Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", oldSummary);
        }
    }

    [Fact]
    public async Task ScriptedEngineEmitsCompactionOnCue()
    {
        await EnvLock.WaitAsync();
        try
        {
            await RunScripted();
        }
        finally
        {
            EnvLock.Release();
        }
    }

    private static async Task RunScripted()
    {
        var oldChars = Environment.GetEnvironmentVariable("JANUS_COMPACT_CHARS");
        var oldSummary = Environment.GetEnvironmentVariable("JANUS_COMPACT_SUMMARY");
        Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", "10");
        Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", "summary janus-0.7");
        try
        {
            var workspace = Path.Combine(Path.GetTempPath(), "janus-scripted-compact-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workspace);
            var engine = new ScriptedTurnEngine();
            var approvals = new ApprovalGate();
            approvals.Grant("t1", ApprovalKind.WriteFile);
            approvals.Grant("t1", ApprovalKind.RunCommand);
            var history = new[]
            {
                new HistoryItem("UserMessage", new string('x', 40), "turn0")
            };
            var request = new TurnRequest("t1", "turn1", workspace, "edit readme", new CodingLiteMode(), history);
            var events = new List<RuntimeEvent>();
            await foreach (var ev in engine.RunAsync(request, approvals, new SteerMailbox(), CancellationToken.None))
            {
                events.Add(ev);
            }

            var compaction = Assert.Single(events.OfType<CompactionEvent>());
            Assert.Equal("summary janus-0.7", compaction.Summary);
            Assert.IsType<TurnStartedEvent>(events[0]);
            Assert.IsType<CompactionEvent>(events[1]);
        }
        finally
        {
            Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", oldChars);
            Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", oldSummary);
        }
    }

    [Fact]
    public void SkipsApprovalItemsInMappedHistory()
    {
        var request = new TurnRequest(
            "t1",
            "turn2",
            Path.GetTempPath(),
            "next",
            new CodingLiteMode(),
            [
                new HistoryItem("UserMessage", "hi", "turn1"),
                new HistoryItem("Approval", "write file", "turn1"),
                new HistoryItem("AgentMessage", "done", "turn1")
            ]);
        var (messages, compaction) = ModelContext.Build(request);
        Assert.Null(compaction);
        Assert.DoesNotContain(messages, m => (m.Text ?? "").Contains("write file"));
        Assert.Equal(3, messages.Count);
    }

    private sealed class RecordingChatClient : IChatClient
    {
        private readonly string _reply;

        public RecordingChatClient(string reply) => _reply = reply;

        public List<List<ChatMessage>> Calls { get; } = [];

        public ChatClientMetadata Metadata { get; } = new("recording");

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Calls.Add(messages.ToList());
            return Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, _reply)]));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Calls.Add(messages.ToList());
            yield return new ChatResponseUpdate(ChatRole.Assistant, _reply);
            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(ChatClientMetadata) ? Metadata : null;

        public void Dispose()
        {
        }
    }
}
