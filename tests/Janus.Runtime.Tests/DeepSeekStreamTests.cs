using System.Net;
using System.Text;
using Microsoft.Extensions.AI;

namespace Janus.Runtime.Tests;

public class DeepSeekStreamTests
{
    private const string Partial = """
        data: {"id":"c","object":"chat.completion.chunk","created":0,"model":"m","choices":[{"index":0,"delta":{"role":"assistant","reasoning_content":"partial"}}]}


        """;
    private const string Complete = """
        data: {"id":"c","object":"chat.completion.chunk","created":0,"model":"m","choices":[{"index":0,"delta":{"role":"assistant","content":"ok"},"finish_reason":"stop"}]}

        data: [DONE]


        """;

    private static IChatClient CreateClient(HttpClient http, string provider = "opencode-go", string level = "max", int? timeoutMs = null)
    {
        var pilot = ProviderPilots.All.Single(p => p.Id == provider);
        var settings = new ModelSettings("test", pilot.Model, pilot.BaseUrl, pilot.Id) { IsPilot = true, TimeoutMs = timeoutMs };
        var caps = ModelCapabilityRegistry.Resolve(pilot.Id, pilot.Model, null, pilot.BaseUrl);
        var effective = ModelCapabilityRegistry.ResolveEffective(new ModelOptions(level), caps);
        return ChatClientFactory.CreateChatClient(settings, "t", effective, http);
    }

    [Theory]
    [InlineData("opencode-go", "max", null, 300_000)]
    [InlineData("deepseek", "high", null, 300_000)]
    [InlineData("deepseek", "high", 12_345, 12_345)]
    [InlineData("opencode-go", "none", null, 100_000)]
    public async Task ThinkingRespectsExplicitTimeoutAndOnlyExtendsTheEnabledDefault(string provider, string level, int? timeoutMs, int expected)
    {
        var stream = new ReplyStream(Complete);
        using var http = PilotTransport.CreateClient(new ReplyHandler(stream));
        using var client = CreateClient(http, provider, level, timeoutMs);
        var reply = await client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")]).ToChatResponseAsync();
        Assert.Equal("ok", reply.Text);
        Assert.Equal(expected, stream.ReadTimeout);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThinkingStreamRetriesReadTimeoutButHonorsTurnCancellation(bool cancel)
    {
        var dir = Directory.CreateTempSubdirectory("janus-stream-");
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var stream = new ReplyStream(Partial, async token =>
            {
                if (cancel) cts.Cancel();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            });
            var handler = new ReplyHandler(stream);
            using var http = PilotTransport.CreateClient(handler);
            await using var engine = new CodingLiteTurnEngine(CreateClient(http, timeoutMs: 200));
            var request = new TurnRequest("t", "u", dir.FullName, "hi", new CodingLiteMode());
            var events = new List<RuntimeEvent>();
            await foreach (var ev in engine.RunAsync(request, new ApprovalGate(), new SteerMailbox(), cts.Token))
                events.Add(ev);

            var attempts = events.OfType<ModelAttemptEvent>().ToArray();
            if (cancel)
            {
                Assert.IsType<TurnAbortedEvent>(events.Last());
                Assert.DoesNotContain(attempts, a => a.Name == "Retry");
                Assert.Equal(1, handler.Count);
                return;
            }

            Assert.IsType<TurnCompletedEvent>(events.Last());
            Assert.Equal(2, handler.Count);
            Assert.Contains(attempts, a => a.Name == "Recovered");
            Assert.Equal("ok", events.OfType<AgentMessageEvent>().Last().Text);
            Assert.Equal("模型响应超时", Assert.Single(attempts, a => a.Name == "Retry").Category);
        }
        finally { dir.Delete(true); }
    }

    private sealed class ReplyHandler(Stream first) : HttpMessageHandler
    {
        public int Count { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(++Count == 1 ? first : new ReplyStream(Complete))
                {
                    Headers = { ContentType = new("text/event-stream") }
                }
            });
    }

    private sealed class ReplyStream(string body, Func<CancellationToken, Task>? stall = null)
        : MemoryStream(Encoding.UTF8.GetBytes(body))
    {
        public override bool CanTimeout => true;
        public override int ReadTimeout { get; set; }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
            ReadAsync(buffer.AsMemory(offset, count), token).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (Position == Length && stall != null) await stall(token);
            return Read(buffer.Span);
        }
    }
}
