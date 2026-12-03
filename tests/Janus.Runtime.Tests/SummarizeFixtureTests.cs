using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Janus.Runtime;

namespace Janus.Runtime.Tests;

public class SummarizeFixtureTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecordsSummarizeCallThenSampleStartingWithSummary(bool useDedicatedModel)
    {
        var client = new SplitCallChatClient();
        var summarizer = useDedicatedModel ? new SplitCallChatClient() : client;
        var engine = new CodingLiteTurnEngine(client, compact: new CompactSettings(10, null));
        HistoryItem[] history =
        {
            HistoryItem.User("turn1", "remember janus-0.9 " + new string('x', 40)),
            HistoryItem.Agent("turn1", "ok")
        };
        var request = new TurnRequest("t1", "turn2", Path.GetTempPath(), "what is the codeword?", new CodingLiteMode(), history)
        {
            CreateCompactionClient = useDedicatedModel ? () => summarizer : null
        };
        await foreach (var _ in engine.RunAsync(request, new ApprovalGate(), new SteerMailbox(), CancellationToken.None))
        {
        }

        var summarize = Assert.Single(summarizer.ResponseCalls);
        Assert.Contains(ModelContext.SummarizeMarker, summarize[0].Text);
        Assert.Equal(0, summarizer.ResponseToolsCount);
        if (useDedicatedModel)
        {
            Assert.Empty(client.ResponseCalls);
            Assert.Empty(summarizer.StreamCalls);
        }
        var sample = Assert.Single(client.StreamCalls);
        Assert.Equal("summary janus-0.9", sample[0].Text);
        Assert.Equal("what is the codeword?", sample[^1].Text);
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
