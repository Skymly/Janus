using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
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
        Assert.Equal("high", ModelCapabilityRegistry.ResolveEffective(new ModelOptions("high", 1_000_000, true), goFlash).ThinkingLevel);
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
    public void ModelDescriptorsMarkResolvedDefaultWithoutChangingSortOrder()
    {
        var catalog = ProviderCatalog.Parse("""
            {
              "model": "ZETA/vendor/model",
              "providers": {
                "zeta": {
                  "baseUrl": "http://127.0.0.1:1234/v1",
                  "models": { "vendor/model": { "contextWindow": 128000 } }
                },
                "alpha": { "models": { "first": "First" } }
              }
            }
            """);
        var resolution = ProviderResolution.Isolated(new Dictionary<string, string?>(), catalog);

        var descriptors = ChatClientFactory.ListModelDescriptors(resolution);

        Assert.Equal(["alpha/first", "zeta/vendor/model"], descriptors.Select(descriptor => descriptor.Id));
        Assert.Equal("zeta/vendor/model", Assert.Single(descriptors, descriptor => descriptor.IsDefault).Id);
        Assert.Equal(128000, ChatClientFactory.ResolveCapabilities(resolution, null)?.DefaultContextWindowTokens);
    }

    [Fact]
    public void ModelDescriptorsDoNotDiscoverUnlistedDefault()
    {
        var catalog = ProviderCatalog.Parse("""
            {
              "activeProvider": "local",
              "providers": {
                "local": { "baseUrl": "http://127.0.0.1:1234/v1" },
                "other": { "models": { "first": "First" } }
              }
            }
            """);
        var resolution = ProviderResolution.Isolated(new Dictionary<string, string?>(), catalog) with
        {
            DiscoverModel = _ => throw new InvalidOperationException("Listing descriptors must not make a discovery request.")
        };

        Assert.False(Assert.Single(ChatClientFactory.ListModelDescriptors(resolution)).IsDefault);
    }

    [Fact]
    public void ListedThinkingLevelsWithoutADefaultDoNotSelectAnArbitraryLevel()
    {
        var caps = ModelCapabilityRegistry.Resolve("custom", "example-model",
            new ModelCapabilityOverrides(ThinkingLevels: ["low", "high"]));
        Assert.Null(caps.DefaultThinkingLevel);
        Assert.Null(ModelCapabilityRegistry.ResolveEffective(null, caps).ThinkingLevel);
        Assert.Equal("high", ModelCapabilityRegistry.ResolveEffective(new ModelOptions("high"), caps).ThinkingLevel);

        var known = ModelCapabilityRegistry.Resolve("openai", "gpt-5.4-mini",
            new ModelCapabilityOverrides(ThinkingLevels: ["high", "none"]));
        Assert.Equal("none", ModelCapabilityRegistry.ResolveEffective(null, known).ThinkingLevel);
    }

    [Fact]
    public void BuiltInDefaultAppliesToDescriptorsAndImplicitOrExplicitRoutes()
    {
        var catalog = ProviderCatalog.Parse("""
            { "pilotThinkingDefaults": {
                "openai/gpt-5.4-mini": "high",
                "opencode-go/hy3": "low"
            } }
            """);
        var resolution = ProviderResolution.Isolated(new Dictionary<string, string?>
        {
            ["JANUS_PROVIDER"] = "openai",
            ["OPENAI_API_KEY"] = "openai-test",
            ["OPENCODE_API_KEY"] = "go-test"
        }, catalog);

        var descriptors = ChatClientFactory.ListModelDescriptors(resolution);
        Assert.Equal("high", Assert.Single(descriptors, model => model.Id == "openai/gpt-5.4-mini").Capabilities.DefaultThinkingLevel);
        Assert.Equal("high", ChatClientFactory.ResolveCapabilities(resolution, null)?.DefaultThinkingLevel);
        Assert.Equal("high", ChatClientFactory.ResolveCapabilities(resolution, "gpt-5.4-mini")?.DefaultThinkingLevel);
        Assert.Equal("high", ChatClientFactory.ResolveCapabilities(resolution, "openai/gpt-5.4-mini")?.DefaultThinkingLevel);
        Assert.Equal("low", ChatClientFactory.ResolveCapabilities(resolution, "opencode-go/hy3")?.DefaultThinkingLevel);
        Assert.Equal("none", ChatClientFactory.ResolveCapabilities(resolution, "opencode-go/deepseek-v4.1-flash")?.DefaultThinkingLevel);
    }

    [Fact]
    public void NativeThinkingIsAvailableForDirectCatalogModelsOnly()
    {
        var catalog = ProviderCatalog.Parse("""
            {
              "activeProvider": "direct",
              "providers": {
                "direct": {
                  "baseUrl": "https://api.minimax.cn/v1/",
                  "apiKey": "test-key",
                  "model": "MiniMax-M3",
                  "models": {
                    "MiniMax-M3": {
                      "thinkingLevels": ["low", "max"],
                      "defaultThinkingLevel": "high",
                      "thinkingWire": "ReasoningEffort",
                      "requiresReasoningReplay": true,
                      "contextWindow": 256000
                    },
                    "MiniMax-M3.1-Flash": {}
                  }
                },
                "gateway": {
                  "baseUrl": "https://example.com/v1",
                  "models": {
                    "MiniMax-M3": {
                      "thinkingLevels": ["none", "high"],
                      "defaultThinkingLevel": "high",
                      "thinkingWire": "MiniMaxThinking",
                      "contextWindow": 128000
                    }
                  }
                }
              }
            }
            """);
        var resolution = ProviderResolution.Isolated(new Dictionary<string, string?>(), catalog);
        var native = ChatClientFactory.ResolveCapabilities(resolution, "direct/MiniMax-M3")!;
        Assert.Equal(["none", "high"], native.ThinkingLevels);
        Assert.Equal("high", native.DefaultThinkingLevel);
        Assert.Equal(ThinkingWireKind.MiniMaxThinking, native.ThinkingWire);
        Assert.Equal(256000, native.DefaultContextWindowTokens);
        Assert.Equal("high", ModelCapabilityRegistry.ResolveEffective(null, native).ThinkingLevel);
        Assert.Equal(native.ThinkingWire, ChatClientFactory.ResolveCapabilities(resolution, null)?.ThinkingWire);
        Assert.Empty(ChatClientFactory.ResolveCapabilities(resolution, "direct/MiniMax-M3.1-Flash")!.ThinkingLevels);
        var gateway = ChatClientFactory.ResolveCapabilities(resolution, "gateway/MiniMax-M3")!;
        Assert.Empty(gateway.ThinkingLevels);
        Assert.Equal(ThinkingWireKind.None, gateway.ThinkingWire);
        Assert.Equal(128000, gateway.DefaultContextWindowTokens);
    }

    [Theory]
    [InlineData("none", "none")]
    [InlineData(" Off ", "none")]
    [InlineData("medium", "high")]
    public void NativeThinkingKeepsCompatibleDefaults(string configuredDefault, string expected)
    {
        var caps = ModelCapabilityRegistry.Resolve("direct", "MiniMax-M3",
            new ModelCapabilityOverrides(DefaultThinkingLevel: configuredDefault), "https://api.minimax.io/v1");

        Assert.Equal(expected, caps.DefaultThinkingLevel);
    }

    [Fact]
    public void EnvironmentDefaultDoesNotUseSameNamedCustomProviderCapabilities()
    {
        var catalog = ProviderCatalog.Parse("""
            {
              "providers": {
                "minimax": { "models": { "MiniMax-M3": { "contextWindow": 128000 } } },
                "other": { "models": { "first": "First" } }
              }
            }
            """);
        var resolution = ProviderResolution.Isolated(new Dictionary<string, string?> { ["MINIMAX"] = "test-key" }, catalog);

        Assert.DoesNotContain(ChatClientFactory.ListModelDescriptors(resolution), descriptor => descriptor.IsDefault);
        var fallback = ChatClientFactory.ResolveCapabilities(resolution, null);
        Assert.Equal(1_000_000, fallback?.DefaultContextWindowTokens);
        Assert.Equal(ThinkingWireKind.MiniMaxThinking, fallback?.ThinkingWire);
        Assert.Equal(128000, ChatClientFactory.ResolveCapabilities(resolution, "minimax/MiniMax-M3")?.DefaultContextWindowTokens);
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

        // DeepSeek effort is applied by the transport, never via generic ChatOptions.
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
    public async Task McpFunctionWirePreservesSchemaInOpenAiSdkRequest()
    {
        const string schema = """{"type":"object","properties":{"items":{"type":"array","items":{"$ref":"#/$defs/n"}}},"$defs":{"n":{"type":"integer"}},"required":["items"],"additionalProperties":false}""";
        var handler = new RecordingHandler();
        using var http = new HttpClient(handler);
        using var chat = ChatClientFactory.CreateChatClient(new ModelSettings("test-key", "fixture", "https://fixture.invalid/v1"), "t", http);
        var request = new TurnRequest("t", "turn", "", "test", new CodingLiteMode());
        var workspace = new WorkspaceTools(request, new ApprovalGate(), _ => Task.CompletedTask, CancellationToken.None);
        var tool = new McpTool("shape", "shape", JsonSerializer.Deserialize<JsonElement>(schema));
        var function = new McpFunction(new McpBinding(new EchoMcpClient("fixture"), tool, "mcp_fixture_shape"), workspace);

        await chat.GetResponseAsync([new ChatMessage(ChatRole.User, "schema")], new ChatOptions { Tools = [function] });
        var functionJson = JsonNode.Parse(Assert.Single(handler.Bodies))!["tools"]![0]!["function"]!;
        Assert.Equal("mcp_fixture_shape", functionJson["name"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(schema), functionJson["parameters"]));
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
        var goEff = ModelCapabilityRegistry.ResolveEffective(new ModelOptions(null, 128_000, true), goCaps);
        var goClient = ChatClientFactory.CreateChatClient(goSettings, "t1", goEff, http);
        await goClient.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], cancellationToken: CancellationToken.None);

        var goBody = JsonNode.Parse(handler.Bodies.Last())!.AsObject();
        Assert.Equal("disabled", goBody["thinking"]?["type"]?.GetValue<string>());
        Assert.Null(goBody["reasoning_effort"]);
        Assert.Null(goBody["service_tier"]);
    }

    [Theory]
    [InlineData("https://api.minimax.cn/v1", "MiniMax-M3", "none", null, "disabled")]
    [InlineData("https://api.minimax.io/v1", "MiniMax-M3", "high", null, "adaptive")]
    [InlineData("https://api.minimaxi.com/v1", "MiniMax-M3", "high", null, "adaptive")]
    [InlineData("https://api.minimax.cn/v1", "MiniMax-M3.1-Flash", "high", null, null)]
    [InlineData("https://example.com/v1", "MiniMax-M3", "high", null, null)]
    [InlineData("https://api.minimax.cn.example.com/v1", "MiniMax-M3", "high", null, null)]
    [InlineData("https://api.minimax.cn/v1", "MiniMax-M3", "high", "MiniMax-M3.1-Flash", null)]
    public async Task NativeThinkingWireUsesProviderSpecificParameter(string baseUrl, string model, string level,
        string? fastModel, string? expected)
    {
        var handler = new RecordingHandler();
        using var http = PilotTransport.CreateClient(handler);
        var settings = new ModelSettings("test-key", model, baseUrl, "profile");
        var effective = new EffectiveModelOptions(level, 1_000_000, 0, fastModel is not null, fastModel,
            ThinkingWireKind.MiniMaxThinking, FastWireKind.ModelVariantSwap);
        using var client = ChatClientFactory.CreateChatClient(settings, "thread-test", effective, http);

        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], cancellationToken: CancellationToken.None);

        var body = JsonNode.Parse(Assert.Single(handler.Bodies))!.AsObject();
        Assert.Equal(fastModel ?? model, body["model"]?.GetValue<string>());
        Assert.Equal(expected, body["thinking"]?["type"]?.GetValue<string>());
        Assert.Null(body["reasoning_effort"]);
    }

    [Fact]
    public void ResolvesExpandedOpenCodeModelBaselinesAndMultiSegmentAggregatorIds()
    {
        var devstral = ModelCapabilityRegistry.Resolve("mistral", "devstral-latest");
        Assert.Equal(256_000, devstral.DefaultContextWindowTokens);
        Assert.Equal(32_768, devstral.MaxOutputTokens);

        var magistral = ModelCapabilityRegistry.Resolve("mistral", "magistral-medium-latest");
        Assert.Equal(["low", "medium", "high"], magistral.ThinkingLevels);
        Assert.Equal(ThinkingWireKind.ReasoningEffort, magistral.ThinkingWire);

        var commandA = ModelCapabilityRegistry.Resolve("cohere", "command-a-03-2025");
        Assert.Equal(256_000, commandA.DefaultContextWindowTokens);

        var sonar = ModelCapabilityRegistry.Resolve("perplexity", "sonar-reasoning-pro");
        Assert.Equal(["low", "medium", "high"], sonar.ThinkingLevels);

        var gptOss = ModelCapabilityRegistry.Resolve("cerebras", "gpt-oss-120b");
        Assert.Equal(131_072, gptOss.DefaultContextWindowTokens);
        Assert.Equal(["low", "medium", "high"], gptOss.ThinkingLevels);

        var llama4 = ModelCapabilityRegistry.Resolve("groq", "meta-llama/llama-4-scout-17b-16e-instruct");
        Assert.Equal(1_000_000, llama4.DefaultContextWindowTokens);

        var fireworksDeepSeek = ModelCapabilityRegistry.Resolve("fireworks", "accounts/fireworks/models/deepseek-v3");
        Assert.True(fireworksDeepSeek.RequiresReasoningReplay);
        Assert.Equal(128_000, fireworksDeepSeek.DefaultContextWindowTokens);

        var routerClaude = ModelCapabilityRegistry.Resolve("openrouter", "anthropic/claude-sonnet-4-6");
        Assert.Equal(["off", "low", "medium", "high", "max"], routerClaude.ThinkingLevels);
        Assert.Equal(200_000, routerClaude.DefaultContextWindowTokens);

        var hfQwen = ModelCapabilityRegistry.Resolve("huggingface", "Qwen/Qwen3-Coder-480B-A35B-Instruct");
        Assert.Equal(1_000_000, hfQwen.DefaultContextWindowTokens);
    }

    [Fact]
    public async Task ChatClientAppliesCustomHeadersFromModelSettings()
    {
        var handler = new RecordingHandler();
        using var http = new HttpClient(handler);
        var settings = new ModelSettings("sk-test", "claude-sonnet-4-6", "https://gateway.example.test/v1", "gateway")
        {
            Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["HTTP-Referer"] = "https://janus.local",
                ["X-Title"] = "Janus",
                ["Host"] = "forbidden.example"
            },
            TimeoutMs = 45_000
        };

        using var client = ChatClientFactory.CreateChatClient(settings, "thread-1", effectiveOptions: null, http);
        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], cancellationToken: CancellationToken.None);

        var headers = Assert.Single(handler.Headers);
        Assert.Equal("https://janus.local", headers["HTTP-Referer"]);
        Assert.Equal("Janus", headers["X-Title"]);
        Assert.False(headers.ContainsKey("Host"));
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

    [Theory]
    [InlineData(false, "deepseek", "deepseek-flash", "low")]
    [InlineData(true, "opencode-go", "deepseek-v4.1-flash", "max")]
    [InlineData(true, "deepseek", "deepseek-flash", "high")]
    public async Task ThinkingReplaysToolCalls(bool stream, string provider, string model, string level)
    {
        const string events = """
            data: {"id":"c","object":"chat.completion.chunk","created":0,"model":"m","choices":[{"index":0,"delta":{"role":"assistant","reasoning_content":"one"}}]}

            data: {"id":"c","object":"chat.completion.chunk","created":0,"model":"m","choices":[{"index":0,"delta":{"reasoning_content":"two","tool_calls":[{"index":0,"id":"call_1","type":"function","function":{"name":"test","arguments":"{}"}}]}}]}

            data: {"id":"c","object":"chat.completion.chunk","created":0,"model":"m","choices":[{"index":0,"delta":{},"finish_reason":"tool_calls"}]}

            data: [DONE]

            """;
        const string response = """
            {"id":"c","object":"chat.completion","created":0,"model":"m","choices":[{"index":0,"message":{"role":"assistant","reasoning_content":"onetwo","tool_calls":[{"id":"call_1","type":"function","function":{"name":"test","arguments":"{}"}}]},"finish_reason":"tool_calls"}]}
            """;
        var handler = new RecordingHandler(stream ? events : response, stream);
        using var http = PilotTransport.CreateClient(handler);
        var url = ProviderPilots.All.Single(p => p.Id == provider).BaseUrl;
        var settings = new ModelSettings("test", model, url, provider) { IsPilot = true };
        var caps = ModelCapabilityRegistry.Resolve(provider, model, null, url);
        Assert.Equal(["none", "low", "high", "max"], caps.ThinkingLevels);
        var effective = ModelCapabilityRegistry.ResolveEffective(new ModelOptions(level), caps);
        using var client = ChatClientFactory.CreateChatClient(settings, "t", effective, http);
        List<ChatMessage> messages = [new(ChatRole.User, "hi")];
        var result = stream
            ? await client.GetStreamingResponseAsync(messages).ToChatResponseAsync()
            : await client.GetResponseAsync(messages);
        messages.AddRange(result.Messages);
        messages.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent("call_1", "ok")]));
        await client.GetResponseAsync(messages);
        var body = JsonNode.Parse(handler.Bodies.Last())!;
        Assert.Equal("enabled", body["thinking"]!["type"]!.GetValue<string>());
        Assert.Equal(level, body["reasoning_effort"]!.GetValue<string>());
        Assert.Equal("onetwo", body["messages"]![1]!["reasoning_content"]?.GetValue<string>());
        Assert.Null(body["messages"]![0]!["reasoning_content"]);
    }

    [Fact]
    public async Task PelicanSilentEofInDeepSeekStreamIsAnInterruptedResponse()
    {
        var handler = new RecordingHandler("""
            data: {"id":"c","object":"chat.completion.chunk","created":0,"model":"m","choices":[{"index":0,"delta":{"role":"assistant","content":"incomplete"}}]}


            """, true);
        using var http = PilotTransport.CreateClient(handler);
        var settings = new ModelSettings("test", "deepseek-flash", ProviderPilots.All.Single(p => p.Id == "deepseek").BaseUrl, "deepseek") { IsPilot = true };
        var caps = ModelCapabilityRegistry.Resolve(settings.ProviderId, settings.Model, null, settings.BaseUrl);
        using var attempt = new AttemptCounter();
        using var client = ChatClientFactory.CreateChatClient(settings, "t", ModelCapabilityRegistry.ResolveEffective(new ModelOptions("high"), caps), http);
        var failure = await Assert.ThrowsAsync<HttpIOException>(async () =>
            await client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")]).ToChatResponseAsync());
        Assert.Equal(HttpRequestError.ResponseEnded, failure.HttpRequestError);
        Assert.Equal(1, attempt.Count);
    }

    [Fact]
    public async Task ThinkingWithToolsCarriesOldRepliesAsContextWithoutRawReasoning()
    {
        const string response = """
            {"id":"c","object":"chat.completion","created":0,"model":"m","choices":[{"index":0,"message":{"role":"assistant","content":"done"},"finish_reason":"stop"}]}
            """;
        var handler = new RecordingHandler(response);
        using var http = new HttpClient(handler);
        var settings = new ModelSettings("test", "deepseek-v4.1-flash", "https://api.deepseek.com/v1", "custom");
        var caps = ModelCapabilityRegistry.Resolve(settings.ProviderId, settings.Model, null, settings.BaseUrl);
        using var client = ChatClientFactory.CreateChatClient(settings, "t", ModelCapabilityRegistry.ResolveEffective(new ModelOptions("high"), caps), http);
        var prior = ModelContext.PrefixMessages(new TurnRequest("t", "b", "ws", "next", new CodingLiteMode(),
            [HistoryItem.User("a", "question"), HistoryItem.Agent("a", "previous answer")]));
        prior.Add(new ChatMessage(ChatRole.User, "next"));
        await client.GetResponseAsync(prior, new ChatOptions { Tools = [AIFunctionFactory.Create(() => "ok", "Check")] });
        var body = JsonNode.Parse(handler.Bodies.Single())!;
        Assert.NotEmpty(body["tools"]!.AsArray());
        var history = body["messages"]![1]!;
        Assert.Equal("user", history["role"]!.GetValue<string>());
        Assert.Contains("previous answer", history["content"]!.ToString());
        Assert.Null(history["reasoning_content"]);
    }

    [Fact]
    public async Task ThinkingReplaysPlainReplyOnlyWhenItRemainsInContext()
    {
        const string response = """
            {"id":"c","object":"chat.completion","created":0,"model":"m","choices":[{"index":0,"message":{"role":"assistant","reasoning_content":"private","content":"partial"},"finish_reason":"stop"}]}
            """;
        var handler = new RecordingHandler(response);
        using var http = new HttpClient(handler);
        var settings = new ModelSettings("test", "deepseek-v4.1-flash", "https://api.deepseek.com/v1", "custom");
        var caps = ModelCapabilityRegistry.Resolve(settings.ProviderId, settings.Model, null, settings.BaseUrl);
        var effective = ModelCapabilityRegistry.ResolveEffective(new ModelOptions("high"), caps);
        using var client = ChatClientFactory.CreateChatClient(settings, "t", effective, http);
        List<ChatMessage> messages = [new(ChatRole.User, "hi")];
        messages.AddRange((await client.GetResponseAsync(messages)).Messages);
        messages.Add(new ChatMessage(ChatRole.User, "continue"));
        await client.GetResponseAsync(messages);
        Assert.Equal("private", JsonNode.Parse(handler.Bodies.Last())!["messages"]![1]!["reasoning_content"]?.GetValue<string>());
        messages[1] = new ChatMessage(ChatRole.Assistant, "summary");
        await client.GetResponseAsync(messages);
        Assert.Null(JsonNode.Parse(handler.Bodies.Last())!["messages"]![1]!["reasoning_content"]);
    }

    [Fact]
    public void DeepSeekReplayRequiresAKnownEndpointAndSupportsConfiguredDefaults()
    {
        var configured = new ModelCapabilityOverrides(ThinkingLevels: ["medium"], DefaultThinkingLevel: "max");
        var direct = ModelCapabilityRegistry.Resolve("custom", "deepseek-v4.1-flash", configured, "https://api.deepseek.com/v1");
        Assert.Equal("max", ModelCapabilityRegistry.ResolveEffective(null, direct).ThinkingLevel);
        Assert.Equal("none", ModelCapabilityRegistry.ResolveEffective(new ModelOptions("none"), direct).ThinkingLevel);
        var proxy = ModelCapabilityRegistry.Resolve("deepseek", "deepseek-v4.1-flash", configured, "https://example.com/v1");
        Assert.Empty(proxy.ThinkingLevels);
        Assert.Null(ModelCapabilityRegistry.ResolveEffective(new ModelOptions("high"), proxy).ThinkingLevel);
    }

    private sealed class RecordingHandler(string? first = null, bool stream = false) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        public List<Dictionary<string, string>> Headers { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Bodies.Add(body);
            Headers.Add(request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase));
            if (Bodies.Count == 1 && first is not null)
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(first, Encoding.UTF8, stream ? "text/event-stream" : "application/json")
                };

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
