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
        await EnvLock.WaitAsync();
        var oldChars = Environment.GetEnvironmentVariable("JANUS_COMPACT_CHARS");
        var oldSummary = Environment.GetEnvironmentVariable("JANUS_COMPACT_SUMMARY");
        Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", "99999");
        Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", null);
        try
        {
        var client = new RecordingChatClient("remembered janus-0.7");
        var engine = new CodingLiteTurnEngine(client);
        HistoryItem[] history =
        {
            HistoryItem.User("turn1", "remember the codeword janus-0.7, do not write a file"),
            HistoryItem.Agent("turn1", "ok")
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
        finally
        {
            Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", oldChars);
            Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", oldSummary);
            EnvLock.Release();
        }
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
            HistoryItem[] history =
            {
                HistoryItem.User("turn1", new string('x', 40)),
                HistoryItem.Agent("turn1", new string('y', 40))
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
            HistoryItem[] history =
            {
                HistoryItem.User("turn1", "remember janus-0.7"),
                HistoryItem.Agent("turn1", "ok")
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
            HistoryItem[] history =
            {
                HistoryItem.User("turn0", new string('x', 40))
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
    public void BuildOmitsApprovalPayload()
    {
        var request = new TurnRequest(
            "t1",
            "turn2",
            Path.GetTempPath(),
            "next",
            new CodingLiteMode(),
            [
                HistoryItem.User("turn1", "hi"),
                HistoryItem.Agent("turn1", "done")
            ]);
        var (messages, compaction) = ModelContext.Build(request);
        Assert.Null(compaction);
        Assert.DoesNotContain(messages, m => (m.Text ?? "").Contains("write file"));
        Assert.Equal(3, messages.Count);
    }

    [Fact]
    public async Task ModelSummarizeCompactsWithoutInjectedSummary()
    {
        await EnvLock.WaitAsync();
        try
        {
            var oldChars = Environment.GetEnvironmentVariable("JANUS_COMPACT_CHARS");
            var oldSummary = Environment.GetEnvironmentVariable("JANUS_COMPACT_SUMMARY");
            Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", "10");
            Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", null);
            try
            {
                var client = new RecordingChatClient("summary janus-0.9");
                var engine = new CodingLiteTurnEngine(client);
                HistoryItem[] history =
                {
                    HistoryItem.User("turn1", "remember janus-0.9 " + new string('x', 40)),
                    HistoryItem.Agent("turn1", "ok")
                };
                var request = new TurnRequest("t1", "turn2", Path.GetTempPath(), "what is the codeword?", new CodingLiteMode(), history);
                var events = new List<RuntimeEvent>();
                await foreach (var ev in engine.RunAsync(request, new ApprovalGate(), new SteerMailbox(), CancellationToken.None))
                {
                    events.Add(ev);
                }

                var compaction = Assert.Single(events.OfType<CompactionEvent>());
                Assert.Equal("summary janus-0.9", compaction.Summary);
                var summarize = Assert.Single(client.ResponseCalls);
                Assert.Contains(ModelContext.SummarizeMarker, summarize[0].Text);
                Assert.True(client.ResponseOptions[0] is null || client.ResponseOptions[0]!.Tools is null || client.ResponseOptions[0]!.Tools!.Count == 0);
                var sent = Assert.Single(client.Calls);
                Assert.Equal("summary janus-0.9", sent[0].Text);
                Assert.Equal("what is the codeword?", sent[^1].Text);
            }
            finally
            {
                Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", oldChars);
                Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", oldSummary);
            }
        }
        finally
        {
            EnvLock.Release();
        }
    }

    [Fact]
    public async Task FailedSummarizeSkipsCompaction()
    {
        await EnvLock.WaitAsync();
        try
        {
            var oldChars = Environment.GetEnvironmentVariable("JANUS_COMPACT_CHARS");
            var oldSummary = Environment.GetEnvironmentVariable("JANUS_COMPACT_SUMMARY");
            Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", "10");
            Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", null);
            try
            {
                var client = new RecordingChatClient("kept prefix") { ThrowOnResponse = true };
                var engine = new CodingLiteTurnEngine(client);
                HistoryItem[] history =
                {
                    HistoryItem.User("turn1", new string('x', 40)),
                    HistoryItem.Agent("turn1", "ok")
                };
                var request = new TurnRequest("t1", "turn2", Path.GetTempPath(), "next", new CodingLiteMode(), history);
                var events = new List<RuntimeEvent>();
                await foreach (var ev in engine.RunAsync(request, new ApprovalGate(), new SteerMailbox(), CancellationToken.None))
                {
                    events.Add(ev);
                }

                Assert.DoesNotContain(events, e => e is CompactionEvent);
                var sent = Assert.Single(client.Calls);
                Assert.Contains(sent, m => (m.Text ?? "").Contains("xxxx"));
            }
            finally
            {
                Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", oldChars);
                Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", oldSummary);
            }
        }
        finally
        {
            EnvLock.Release();
        }
    }

    private sealed class RecordingChatClient : IChatClient
    {
        private readonly string _reply;

        public RecordingChatClient(string reply) => _reply = reply;

        public bool ThrowOnResponse { get; init; }

        public List<List<ChatMessage>> Calls { get; } = [];
        public List<List<ChatMessage>> ResponseCalls { get; } = [];
        public List<ChatOptions?> ResponseOptions { get; } = [];

        public ChatClientMetadata Metadata { get; } = new("recording");

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            ResponseCalls.Add(messages.ToList());
            ResponseOptions.Add(options);
            if (ThrowOnResponse)
            {
                throw new InvalidOperationException("summarize failed");
            }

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
