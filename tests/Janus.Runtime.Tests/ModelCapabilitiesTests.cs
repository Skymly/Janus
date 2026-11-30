using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;

namespace Janus.Runtime.Tests;

public class ModelCapabilitiesTests
{
    [Fact]
    public void PresetsCoverOpenAiGrokDeepSeekAndHy3Capabilities()
    {
        var gpt54Mini = ModelCapabilityRegistry.Resolve("openai", "gpt-5.4-mini");
        Assert.Equal(["none", "low", "medium", "high"], gpt54Mini.ThinkingLevels);
        Assert.Equal("none", gpt54Mini.DefaultThinkingLevel);
        Assert.Equal([400_000], gpt54Mini.ContextWindows.Select(w => w.Tokens).ToArray());
        Assert.True(gpt54Mini.FastSupported);

        var grok47 = ModelCapabilityRegistry.Resolve("xai", "grok-4.7");
        Assert.Equal(["low", "medium", "high", "xhigh"], grok47.ThinkingLevels);
        Assert.Equal("high", grok47.DefaultThinkingLevel);
        Assert.Equal([200_000, 500_000], grok47.ContextWindows.Select(w => w.Tokens).ToArray());
        Assert.Equal(200_000, grok47.DefaultContextWindowTokens);
        Assert.True(grok47.FastSupported);

        var deepseekFlash = ModelCapabilityRegistry.Resolve("deepseek", "deepseek-flash");
        var goFlash = ModelCapabilityRegistry.Resolve("opencode-go", "deepseek-v4.1-flash");
        Assert.True(deepseekFlash.RequiresReasoningReplay);
        Assert.Equal([1_000_000], deepseekFlash.ContextWindows.Select(w => w.Tokens).ToArray());
        Assert.Equal("1M", deepseekFlash.ContextWindows[0].Label);
        Assert.Equal(384_000, deepseekFlash.MaxOutputTokens);
        Assert.True(goFlash.RequiresReasoningReplay);
        Assert.Equal([1_000_000], goFlash.ContextWindows.Select(w => w.Tokens).ToArray());
        Assert.Equal("1M", goFlash.ContextWindows[0].Label);
        Assert.Equal(384_000, goFlash.MaxOutputTokens);
        Assert.Null(ModelCapabilityRegistry.ResolveEffective(new ModelOptions("high", 1_000_000, true), goFlash).ThinkingLevel);
        Assert.False(goFlash.FastSupported);

        var hy3 = ModelCapabilityRegistry.Resolve("opencode-go", "hy3");
        Assert.Equal(["none", "low", "high"], hy3.ThinkingLevels);
        Assert.Equal("none", hy3.DefaultThinkingLevel);
        Assert.Equal([256_000], hy3.ContextWindows.Select(w => w.Tokens).ToArray());
        Assert.Equal("256K", hy3.ContextWindows[0].Label);
        Assert.Equal(128_000, hy3.MaxOutputTokens);
        Assert.False(hy3.FastSupported);

        var unknown = ModelCapabilityRegistry.Resolve("custom", "unrecognized-model");
        Assert.Empty(unknown.ThinkingLevels);
        Assert.Empty(unknown.ContextWindows);
        Assert.Equal(0, unknown.DefaultContextWindowTokens);
        Assert.False(unknown.FastSupported);
    }

    [Fact]
    public void ProviderCatalogParsesCapabilityOverridesAndClampsAcrossModelSwitches()
    {
        const string json = """
            {
              "providers": {
                "xai": {
                  "baseUrl": "https://api.x.ai/v1",
                  "apiKey": "xai-test",
                  "models": {
                    "grok-4.7": {
                      "name": "Grok 4.7",
                      "thinkingLevels": ["low", "medium", "high", "xhigh"],
                      "defaultThinkingLevel": "high",
                      "contextWindows": [
                        { "tokens": 200000, "label": "200K", "hint": "标准" },
                        { "tokens": 500000, "label": "500K", "hint": "2x" }
                      ],
                      "defaultContextWindow": 200000,
                      "fast": { "fastModel": "grok-4.7-fast", "hint": "2x" }
                    }
                  }
                },
                "local": {
                  "baseUrl": "http://127.0.0.1:1234/v1",
                  "models": {
                    "qwen-fixed": {
                      "contextWindow": 32768,
                      "fast": false
                    }
                  }
                }
              }
            }
            """;

        var catalog = ProviderCatalog.Parse(json);
        var resolution = ProviderResolution.Isolated(new Dictionary<string, string?>(), catalog);
        var descriptors = ChatClientFactory.ListModelDescriptors(resolution);
        Assert.Equal(2, descriptors.Count);

        var grok = descriptors.Single(d => d.Id == "xai/grok-4.7").Capabilities;
        Assert.Equal(FastWireKind.ModelVariantSwap, grok.FastWire);
        Assert.Equal("grok-4.7-fast", grok.FastModelId);

        var grokEff = ModelCapabilityRegistry.ResolveEffective(new ModelOptions("xhigh", 500_000, true), grok);
        Assert.Equal("xhigh", grokEff.ThinkingLevel);
        Assert.Equal(500_000, grokEff.ContextWindowTokens);
        Assert.True(grokEff.FastMode);
        Assert.Equal("grok-4.7-fast", grokEff.FastModelId);

        // Clamp when switching to gpt-5.4-mini (no xhigh, fixed 400K)
        var gptMini = ModelCapabilityRegistry.Resolve("openai", "gpt-5.4-mini");
        var miniEff = ModelCapabilityRegistry.ResolveEffective(new ModelOptions("xhigh", 500_000, true), gptMini);
        Assert.Equal("high", miniEff.ThinkingLevel);
        Assert.Equal(400_000, miniEff.ContextWindowTokens);
        Assert.True(miniEff.FastMode);
        Assert.Null(miniEff.FastModelId);

        // Clamp "off" upward to "low" on Grok 4.7
        Assert.Equal("low", ModelCapabilityRegistry.ResolveEffective(new ModelOptions("off"), grok).ThinkingLevel);

        // Clamp when switching to hy3 (none/low/high, 256K, no fast)
        var hy3 = ModelCapabilityRegistry.Resolve("opencode-go", "hy3");
        var hy3Eff = ModelCapabilityRegistry.ResolveEffective(new ModelOptions("xhigh", 500_000, true), hy3);
        Assert.Equal("high", hy3Eff.ThinkingLevel);
        Assert.Equal(256_000, hy3Eff.ContextWindowTokens);
        Assert.False(hy3Eff.FastMode);

        // Clamp when switching to an unrecognized model (no thinking, no fabricated context, no fast)
        var unknown = ModelCapabilityRegistry.Resolve("custom", "unrecognized-model");
        var unknownEff = ModelCapabilityRegistry.ResolveEffective(new ModelOptions("xhigh", 500_000, true), unknown);
        Assert.Null(unknownEff.ThinkingLevel);
        Assert.Equal(0, unknownEff.ContextWindowTokens);
        Assert.False(unknownEff.FastMode);
    }

    [Fact]
    public async Task CodingLiteEngineAppliesEffectiveOptionsAndStreamsReasoningContent()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-caps-engine-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);

        var grokCaps = ModelCapabilityRegistry.Resolve("xai", "grok-4.7");
        var client = new ReasoningCaptureChatClient();
        await using (var engine = new CodingLiteTurnEngine(client))
        {
            var request = new TurnRequest(
                "t1", "turn-grok", workspace, "think hard", new CodingLiteMode(),
                ModelOptions: new ModelOptions("xhigh", 500_000, true),
                ModelCapabilities: grokCaps);
            var events = await DrainAsync(engine, request);

            Assert.Equal(ReasoningEffort.ExtraHigh, client.LastOptions?.Reasoning?.Effort);
            Assert.Equal("xhigh", client.LastOptions?.AdditionalProperties?["reasoning_effort"]);
            Assert.Equal("priority", client.LastOptions?.AdditionalProperties?["service_tier"]);
            Assert.Contains(events, ev => ev is ReasoningEvent r && r.Text == "step 1 step 2");
            Assert.Contains(events, ev => ev is AgentMessageEvent m && m.Text == "final answer");
        }

        // DeepSeek with RequiresReasoningReplay=true must omit reasoning_effort and service_tier
        var deepseekCaps = ModelCapabilityRegistry.Resolve("opencode-go", "deepseek-v4.1-flash");
        var dsClient = new ReasoningCaptureChatClient();
        await using (var engine = new CodingLiteTurnEngine(dsClient))
        {
            var request = new TurnRequest(
                "t1", "turn-ds", workspace, "hi", new CodingLiteMode(),
                ModelOptions: new ModelOptions("high", 500_000, true),
                ModelCapabilities: deepseekCaps);
            await DrainAsync(engine, request);

            Assert.Null(dsClient.LastOptions?.Reasoning);
            Assert.False(dsClient.LastOptions?.AdditionalProperties?.ContainsKey("reasoning_effort") ?? false);
            Assert.False(dsClient.LastOptions?.AdditionalProperties?.ContainsKey("service_tier") ?? false);
        }
    }

    [Fact]
    public async Task WirePolicyInjectsReasoningEffortAndServiceTierWhileDeepSeekPinsThinkingDisabled()
    {
        var handler = new RecordingHandler();
        using var http = PilotTransport.CreateClient(handler);
        var grokSettings = new ModelSettings("test-key", "grok-4.7", "https://api.x.ai/v1", "xai");
        var effective = new EffectiveModelOptions(
            "xhigh", 500_000, 32_768, true, null, ThinkingWireKind.ReasoningEffort, FastWireKind.ServiceTierPriority);
        var grokClient = ChatClientFactory.CreateChatClient(grokSettings, "t1", effective, http);

        // ModelRequestOptionsPolicy works independently of PilotTransport when BaseUrl is custom
        Assert.NotNull(grokClient);

        // Verify PilotTransport + ModelRequestOptionsPolicy via OpenCode Go / OpenAI pilot transport
        var openAiPilot = new ModelSettings("sk-test", "gpt-5.4-mini", "https://api.openai.com/v1", "openai") { IsPilot = true };
        var openAiClient = ChatClientFactory.CreateChatClient(openAiPilot, "t1", effective, http);
        await openAiClient.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], cancellationToken: CancellationToken.None);

        var openAiBody = JsonNode.Parse(handler.Bodies.Last())!.AsObject();
        Assert.Equal("xhigh", openAiBody["reasoning_effort"]?.GetValue<string>());
        Assert.Equal("priority", openAiBody["service_tier"]?.GetValue<string>());

        // DeepSeek pilot must still pin thinking disabled and not inject reasoning_effort
        var goSettings = new ModelSettings("go-test", "deepseek-v4.1-flash", "https://opencode.ai/inference/go/openai/v1", "opencode-go") { IsPilot = true };
        var goCaps = ModelCapabilityRegistry.Resolve("opencode-go", "deepseek-v4.1-flash");
        var goEff = ModelCapabilityRegistry.ResolveEffective(new ModelOptions("high", 128_000, true), goCaps);
        var goClient = ChatClientFactory.CreateChatClient(goSettings, "t1", goEff, http);
        await goClient.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], cancellationToken: CancellationToken.None);

        var goBody = JsonNode.Parse(handler.Bodies.Last())!.AsObject();
        Assert.Equal("disabled", goBody["thinking"]?["type"]?.GetValue<string>());
        Assert.Null(goBody["reasoning_effort"]);
        Assert.Null(goBody["service_tier"]);
    }

    private static async Task<List<RuntimeEvent>> DrainAsync(ITurnEngine engine, TurnRequest request)
    {
        var events = new List<RuntimeEvent>();
        await foreach (var ev in engine.RunAsync(request, new ApprovalGate(), new SteerMailbox(), CancellationToken.None))
        {
            events.Add(ev);
        }

        return events;
    }

    private sealed class ReasoningCaptureChatClient : IChatClient
    {
        private static readonly ChatClientMetadata ClientMetadata = new("reasoning-capture");

        public ChatOptions? LastOptions { get; private set; }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            LastOptions = options;
            return Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, "final answer")]));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            LastOptions = options;
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new TextReasoningContent("step 1 ")]);
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new TextReasoningContent("step 2")]);
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new TextContent("final answer")]);
            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(ChatClientMetadata) ? ClientMetadata : null;

        public void Dispose()
        {
        }
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Bodies.Add(body);
            const string payload = """
                {
                  "id": "chatcmpl-test",
                  "object": "chat.completion",
                  "created": 1700000000,
                  "model": "gpt-5.4-mini",
                  "choices": [
                    {
                      "index": 0,
                      "message": { "role": "assistant", "content": "ok" },
                      "finish_reason": "stop"
                    }
                  ]
                }
                """;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
        }
    }
}
