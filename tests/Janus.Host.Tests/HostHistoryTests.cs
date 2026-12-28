using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;
using Microsoft.Extensions.AI;

namespace Janus.Host.Tests;

public class HostHistoryTests
{
    [Theory]
    [InlineData("coding")]
    [InlineData("cowork")]
    [InlineData("external")]
    public async Task StaticRulesSnapshotRefreshesOnlyForBuiltInTurns(string mode)
    {
        var root = Path.Combine(Path.GetTempPath(), "janus-host-rules-" + Guid.NewGuid().ToString("N"));
        var data = Path.Combine(root, "data");
        var workspace = Path.Combine(root, "workspace");
        var globalRules = Path.Combine(data, "customizations", "rules");
        Directory.CreateDirectory(globalRules);
        Directory.CreateDirectory(workspace);
        var globalPath = Path.Combine(globalRules, "global.md");
        var workspacePath = Path.Combine(workspace, "AGENTS.md");
        File.WriteAllText(globalPath, "GLOBAL-RULE-MARKER");
        File.WriteAllText(workspacePath, "FIRST-WORKSPACE-MARKER");
        try
        {
            var capture = new CapturingEngine(new CodewordChatClient());
            await using (var host = new JanusHost(data, capture))
            {
                var threadId = host.CreateSession("Rules", workspace, mode);
                Assert.True(host.TryStartTurn(threadId, "first", out var firstError), firstError);
                await WaitFor(() => capture.Last?.UserText == "first");
                var first = capture.Last!.Rules;
                Assert.Equal(mode == "external" ? "" : "GLOBAL-RULE-MARKER\n\nFIRST-WORKSPACE-MARKER", first.Text);
                Assert.False(first.Truncated);

                File.WriteAllText(workspacePath, "SECOND-WORKSPACE-MARKER");
                await WaitFor(() => host.FindActiveTurn(threadId) is null);
                Assert.True(host.TryStartTurn(threadId, "second", out var secondError), secondError);
                await WaitFor(() => capture.Last?.UserText == "second");
                var second = capture.Last!.Rules;
                Assert.Equal(mode == "external" ? "" : "GLOBAL-RULE-MARKER\n\nSECOND-WORKSPACE-MARKER", second.Text);
                Assert.Equal(mode == "external" ? "" : "GLOBAL-RULE-MARKER\n\nFIRST-WORKSPACE-MARKER", first.Text);
                Assert.False(second.Truncated);
                await WaitFor(() => host.FindActiveTurn(threadId) is null);
            }

            var rollout = File.ReadAllText(Path.Combine(data, "rollout.jsonl"));
            Assert.DoesNotContain("GLOBAL-RULE-MARKER", rollout, StringComparison.Ordinal);
            Assert.DoesNotContain("FIRST-WORKSPACE-MARKER", rollout, StringComparison.Ordinal);
            Assert.DoesNotContain("SECOND-WORKSPACE-MARKER", rollout, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task StaticRulesSnapshotRefreshesOnlyForBuiltInTurnsWhenQueued()
    {
        var root = Path.Combine(Path.GetTempPath(), "janus-host-queued-rules-" + Guid.NewGuid().ToString("N"));
        var data = Path.Combine(root, "data");
        var workspace = Path.Combine(root, "workspace");
        Directory.CreateDirectory(workspace);
        var rulesPath = Path.Combine(workspace, "AGENTS.md");
        File.WriteAllText(rulesPath, "BEFORE");
        try
        {
            var engine = new BlockingCapturingEngine();
            await using (var host = new JanusHost(data, engine))
            {
                var threadId = host.CreateSession("Rules", workspace);
                Assert.True(host.TryStartTurn(threadId, "first", out var firstError), firstError);
                Assert.True(host.QueueTurn(threadId, "queued", out var queueError), queueError);
                File.WriteAllText(rulesPath, "AFTER");
                engine.Release();
                await WaitFor(() => engine.Requests.Count == 2 && host.FindActiveTurn(threadId) is null);
                var requests = engine.Requests.ToArray();
                Assert.Equal("BEFORE", requests[0].Rules.Text);
                Assert.Equal("AFTER", requests[1].Rules.Text);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task SecondTurnCodewordComesFromHistoryNotDisk()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-history-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        var capture = new CapturingEngine(new CodewordChatClient());
        await using var host = new JanusHost(data, capture);
        var threadId = host.CreateSession("Demo", data);

        Assert.True(host.TryStartTurn(threadId, "remember the codeword janus-0.7, do not write a file", out _));
        await WaitFor(() => host.FindActiveTurn(threadId) is null);

        Assert.True(host.TryStartTurn(threadId, "what is the codeword?", out _));
        await WaitFor(() => host.FindActiveTurn(threadId) is null);
        Assert.DoesNotContain(capture.Last!.Prior, item => item is UserMessageHistory current && current.Text == "what is the codeword?");
        Assert.Contains(capture.Last.Prior, item => item is UserMessageHistory remembered && remembered.Text.Contains("janus-0.7"));
        var turn2 = host.FindSession(threadId)!.Turns[1];
        var agent = turn2.Items.OfType<Item.AgentMessage>().Last();
        Assert.Contains("janus-0.7", agent.text);
        Assert.DoesNotContain(
            Directory.EnumerateFiles(data, "*", SearchOption.AllDirectories),
            path => Path.GetFileName(path) != "rollout.jsonl" && File.ReadAllText(path).Contains("janus-0.7"));
    }

    [Fact]
    public async Task SmallThresholdCompactionSurvivesRollout()
    {
        var compact = new CompactSettings(10, "summary janus-0.7");
        var data = Path.Combine(Path.GetTempPath(), "janus-host-compact-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        string threadId;
        await using (var host = new JanusHost(data, new CodingLiteTurnEngine(new CodewordChatClient(), compact: compact)))
        {
            threadId = host.CreateSession("Demo", data);
            Assert.True(host.TryStartTurn(threadId, new string('x', 40), out _));
            await WaitFor(() => host.FindActiveTurn(threadId) is null);
            Assert.True(host.TryStartTurn(threadId, "continue", out _));
            await WaitFor(() => host.FindActiveTurn(threadId) is null);

            var compaction = host.FindSession(threadId)!.Turns[1].Items.OfType<Item.Compaction>().Single();
            Assert.Equal("summary janus-0.7", compaction.summary);
        }

        await using var resumed = new JanusHost(data, new CodingLiteTurnEngine(new CodewordChatClient(), compact: compact));
        var replayed = resumed.FindSession(threadId)!.Turns[1].Items.OfType<Item.Compaction>().Single();
        Assert.Equal("summary janus-0.7", replayed.summary);
    }

    [Fact]
    public async Task CompactWithoutInjectedSummarySurvivesRollout()
    {
        var compact = new CompactSettings(10, null);
        var data = Path.Combine(Path.GetTempPath(), "janus-host-summarize-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        string threadId;
        await using (var host = new JanusHost(data, new CodingLiteTurnEngine(new SummarizingChatClient(), compact: compact)))
        {
            threadId = host.CreateSession("Demo", data);
            Assert.True(host.TryStartTurn(threadId, "remember janus-0.9 " + new string('x', 40), out _));
            await WaitFor(() => host.FindActiveTurn(threadId) is null);
            Assert.True(host.TryStartTurn(threadId, "what is the codeword?", out _));
            await WaitFor(() => host.FindActiveTurn(threadId) is null);

            var compaction = host.FindSession(threadId)!.Turns[1].Items.OfType<Item.Compaction>().Single();
            Assert.Equal("summary janus-0.9", compaction.summary);
        }

        await using var resumed = new JanusHost(data, new CodingLiteTurnEngine(new SummarizingChatClient(), compact: compact));
        var replayed = resumed.FindSession(threadId)!.Turns[1].Items.OfType<Item.Compaction>().Single();
        Assert.Equal("summary janus-0.9", replayed.summary);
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

    private sealed class BlockingCapturingEngine : ITurnEngine
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentQueue<TurnRequest> Requests { get; } = new();

        public void Release() => _release.TrySetResult();

        public async IAsyncEnumerable<RuntimeEvent> RunAsync(
            TurnRequest request,
            ApprovalGate approvals,
            SteerMailbox mailbox,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Requests.Enqueue(request);
            yield return new TurnStartedEvent(request.SessionId, request.TurnId, request.UserText);
            await _release.Task.WaitAsync(cancellationToken);
            yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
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
