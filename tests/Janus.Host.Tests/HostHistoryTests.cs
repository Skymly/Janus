using System.Runtime.CompilerServices;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;
using Microsoft.Extensions.AI;

namespace Janus.Host.Tests;

public class HostHistoryTests
{
    private static readonly SemaphoreSlim EnvLock = new(1, 1);

    [Fact]
    public async Task SecondTurnCodewordComesFromHistoryNotDisk()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-history-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        var capture = new CapturingEngine(new CodewordChatClient());
        await using var host = new JanusHost(data, capture);
        var threadId = host.CreateThread("Demo", data);

        Assert.True(host.TryStartTurn(threadId, "remember the codeword janus-0.7, do not write a file", out _));
        await WaitFor(() => host.FindActiveTurn(threadId) is null);

        Assert.True(host.TryStartTurn(threadId, "what is the codeword?", out _));
        Assert.DoesNotContain(capture.Last!.Prior, item => item is UserMessageHistory current && current.Text == "what is the codeword?");
        Assert.Contains(capture.Last.Prior, item => item is UserMessageHistory remembered && remembered.Text.Contains("janus-0.7"));
        await WaitFor(() => host.FindActiveTurn(threadId) is null);

        var turn2 = host.FindThread(threadId)!.Turns[1];
        var agent = turn2.Items.OfType<Item.AgentMessage>().Last();
        Assert.Contains("janus-0.7", agent.text);
        Assert.False(Directory.EnumerateFiles(data, "*", SearchOption.AllDirectories).Any(path =>
            Path.GetFileName(path) != "rollout.jsonl" && File.ReadAllText(path).Contains("janus-0.7")));
    }

    [Fact]
    public async Task SmallThresholdCompactionSurvivesRollout()
    {
        await EnvLock.WaitAsync();
        var oldChars = Environment.GetEnvironmentVariable("JANUS_COMPACT_CHARS");
        var oldSummary = Environment.GetEnvironmentVariable("JANUS_COMPACT_SUMMARY");
        Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", "10");
        Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", "summary janus-0.7");
        try
        {
            var data = Path.Combine(Path.GetTempPath(), "janus-host-compact-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(data);
            string threadId;
            await using (var host = new JanusHost(data, new CodingLiteTurnEngine(new CodewordChatClient())))
            {
                threadId = host.CreateThread("Demo", data);
                Assert.True(host.TryStartTurn(threadId, new string('x', 40), out _));
                await WaitFor(() => host.FindActiveTurn(threadId) is null);
                Assert.True(host.TryStartTurn(threadId, "continue", out _));
                await WaitFor(() => host.FindActiveTurn(threadId) is null);

                var compaction = host.FindThread(threadId)!.Turns[1].Items.OfType<Item.Compaction>().Single();
                Assert.Equal("summary janus-0.7", compaction.summary);
            }

            await using var resumed = new JanusHost(data, new CodingLiteTurnEngine(new CodewordChatClient()));
            var replayed = resumed.FindThread(threadId)!.Turns[1].Items.OfType<Item.Compaction>().Single();
            Assert.Equal("summary janus-0.7", replayed.summary);
        }
        finally
        {
            Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", oldChars);
            Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", oldSummary);
            EnvLock.Release();
        }
    }


    [Fact]
    public async Task CompactWithoutInjectedSummarySurvivesRollout()
    {
        await EnvLock.WaitAsync();
        var oldChars = Environment.GetEnvironmentVariable("JANUS_COMPACT_CHARS");
        var oldSummary = Environment.GetEnvironmentVariable("JANUS_COMPACT_SUMMARY");
        Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", "10");
        Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", null);
        try
        {
            var data = Path.Combine(Path.GetTempPath(), "janus-host-summarize-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(data);
            string threadId;
            await using (var host = new JanusHost(data, new CodingLiteTurnEngine(new SummarizingChatClient())))
            {
                threadId = host.CreateThread("Demo", data);
                Assert.True(host.TryStartTurn(threadId, "remember janus-0.9 " + new string('x', 40), out _));
                await WaitFor(() => host.FindActiveTurn(threadId) is null);
                Assert.True(host.TryStartTurn(threadId, "what is the codeword?", out _));
                await WaitFor(() => host.FindActiveTurn(threadId) is null);

                var compaction = host.FindThread(threadId)!.Turns[1].Items.OfType<Item.Compaction>().Single();
                Assert.Equal("summary janus-0.9", compaction.summary);
            }

            await using var resumed = new JanusHost(data, new CodingLiteTurnEngine(new SummarizingChatClient()));
            var replayed = resumed.FindThread(threadId)!.Turns[1].Items.OfType<Item.Compaction>().Single();
            Assert.Equal("summary janus-0.9", replayed.summary);
        }
        finally
        {
            Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", oldChars);
            Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", oldSummary);
            EnvLock.Release();
        }
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        var start = DateTime.UtcNow;
        while (!condition())
        {
            if (DateTime.UtcNow - start > TimeSpan.FromSeconds(8))
            {
                throw new TimeoutException("Condition not met.");
            }

            await Task.Delay(30);
        }
    }

    private sealed class CapturingEngine : ITurnEngine
    {
        private readonly ITurnEngine _inner;

        public CapturingEngine(IChatClient client) => _inner = new CodingLiteTurnEngine(client);

        public TurnRequest? Last { get; private set; }

        public IAsyncEnumerable<RuntimeEvent> RunAsync(
            TurnRequest request,
            ApprovalGate approvals,
            SteerMailbox mailbox,
            CancellationToken cancellationToken)
        {
            Last = request;
            return _inner.RunAsync(request, approvals, mailbox, cancellationToken);
        }
    }

    private sealed class CodewordChatClient : IChatClient
    {
        public ChatClientMetadata Metadata { get; } = new("codeword");

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, Reply(messages))]));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, Reply(messages));
            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(ChatClientMetadata) ? Metadata : null;

        public void Dispose()
        {
        }

        private static string Reply(IEnumerable<ChatMessage> messages)
        {
            var blob = string.Join(" ", messages.Select(message => message.Text ?? ""));
            return blob.Contains("janus-0.7", StringComparison.Ordinal) ? "the codeword is janus-0.7" : "I do not know.";
        }
    }

    private sealed class SummarizingChatClient : IChatClient
    {
        public ChatClientMetadata Metadata { get; } = new("summarize");

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var blob = string.Join(" ", messages.Select(message => message.Text ?? ""));
            var text = blob.Contains(ModelContext.SummarizeMarker, StringComparison.Ordinal)
                ? "summary janus-0.9"
                : "the codeword is janus-0.9";
            return Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, text)]));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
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
