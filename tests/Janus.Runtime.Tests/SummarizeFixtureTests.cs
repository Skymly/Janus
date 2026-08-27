using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Janus.Runtime;

namespace Janus.Runtime.Tests;

public class SummarizeFixtureTests
{
    private static readonly SemaphoreSlim EnvLock = new(1, 1);

    [Fact]
    public async Task RecordsSummarizeCallThenSampleStartingWithSummary()
    {
        await EnvLock.WaitAsync();
        var oldChars = Environment.GetEnvironmentVariable("JANUS_COMPACT_CHARS");
        var oldSummary = Environment.GetEnvironmentVariable("JANUS_COMPACT_SUMMARY");
        Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", "10");
        Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", null);
        try
        {
            var client = new SplitCallChatClient();
            var engine = new CodingLiteTurnEngine(client);
            var history = new[]
            {
                new HistoryItem("UserMessage", "remember janus-0.9 " + new string('x', 40), "turn1"),
                new HistoryItem("AgentMessage", "ok", "turn1")
            };
            var request = new TurnRequest("t1", "turn2", Path.GetTempPath(), "what is the codeword?", new CodingLiteMode(), history);
            await foreach (var _ in engine.RunAsync(request, new ApprovalGate(), new SteerMailbox(), CancellationToken.None))
            {
            }

            var summarize = Assert.Single(client.ResponseCalls);
            Assert.Contains(ModelContext.SummarizeMarker, summarize[0].Text);
            Assert.True(client.ResponseToolsCount is 0);
            var sample = Assert.Single(client.StreamCalls);
            Assert.Equal("summary janus-0.9", sample[0].Text);
            Assert.Equal("what is the codeword?", sample[^1].Text);
        }
        finally
        {
            Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", oldChars);
            Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", oldSummary);
            EnvLock.Release();
        }
    }

    private sealed class SplitCallChatClient : IChatClient
    {
        public List<List<ChatMessage>> ResponseCalls { get; } = [];
        public List<List<ChatMessage>> StreamCalls { get; } = [];
        public int ResponseToolsCount { get; private set; } = -1;

        public ChatClientMetadata Metadata { get; } = new("split");

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            ResponseCalls.Add(messages.ToList());
            ResponseToolsCount = options?.Tools?.Count ?? 0;
            return Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, "summary janus-0.9")]));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            StreamCalls.Add(messages.ToList());
            yield return new ChatResponseUpdate(ChatRole.Assistant, "the codeword is janus-0.9");
            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(ChatClientMetadata) ? Metadata : null;

        public void Dispose()
        {
        }
    }
}
