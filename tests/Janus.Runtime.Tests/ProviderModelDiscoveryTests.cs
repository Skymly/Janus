using System.Net;
using Janus.Runtime;

namespace Janus.Runtime.Tests;

public class ProviderModelDiscoveryTests
{
    [Theory]
    [InlineData("api.openai.com", "after")]
    [InlineData("api.anthropic.com", "after_id")]
    public async Task FollowsAndEscapesProviderCursors(string host, string parameter)
    {
        var urls = new List<Uri>();
        using var http = new HttpClient(new ProbeHandler((r, _) =>
        {
            urls.Add(r.RequestUri!);
            return Task.FromResult(Json(urls.Count == 1
                ? """{"data":[{"id":"one"}],"has_more":true,"last_id":"one/1"}"""
                : """{"data":[{"id":"one"},{"id":"two"}],"has_more":false}"""));
        }));
        var result = await ProviderModelDiscovery.ListAsync($"https://{host}/v1", "fixture", http, CancellationToken.None);
        Assert.True(result.Ok, result.Message);
        Assert.Equal(["one","two"], result.Models.Select(m => m.Id).ToArray());
        Assert.Equal("?" + parameter + "=one%2F1", urls[1].Query);
    }

    [Fact]
    public async Task ProbeUsesConfiguredOpenAiModelInsteadOfFactoryDefault()
    {
        var catalog = ProviderCatalog.Empty with
        {
            PilotCatalogs = new Dictionary<string, PilotModelCatalog> {
                ["openai"] = new("test-model", new Dictionary<string, ProviderModel> { ["test-model"] = new("test-model", null) }) }
        };
        var resolution = ProviderResolution.Isolated(new Dictionary<string, string?>(), catalog);
        using var http = new HttpClient(new ProbeHandler((r, _) =>
        {
            Assert.Equal("/v1/models/test-model", r.RequestUri!.AbsolutePath);
            return Task.FromResult(Json("""{"id":"test-model"}"""));
        }));
        Assert.True((await ProviderPilots.CheckAsync(http, "openai", "test", resolution, CancellationToken.None)).Ok);
    }

    [Theory]
    [InlineData("https://api.example.test/provider/v1/", "https://api.example.test/provider/v1/models")]
    [InlineData("http://127.0.0.1:1234/v1", "http://127.0.0.1:1234/v1/models")]
    [InlineData("http://[::1]:11434/v1", "http://[::1]:11434/v1/models")]
    public void AppendsModelsToApiBase(string baseUrl, string expected)
    {
        Assert.True(ProviderModelDiscovery.TryGetEndpoint(baseUrl, out var endpoint));
        Assert.Equal(expected, endpoint!.AbsoluteUri);
    }

    [Theory]
    [InlineData("http://gateway.example.test/v1")]
    [InlineData("http://localhost.example.test/v1")]
    [InlineData("https://user:pass@api.example.test/v1")]
    [InlineData("https://api.example.test/v1?key=secret")]
    [InlineData("https://api.example.test/v1#fragment")]
    [InlineData("file:///test/v1")]
    public void RejectsUnsupportedApiBases(string baseUrl)
    {
        Assert.False(ProviderModelDiscovery.TryGetEndpoint(baseUrl, out var endpoint));
        Assert.Null(endpoint);
    }

    [Fact]
    public async Task ListsChatCandidatesAndKeepsProviderMetadata()
    {
        using var http = new HttpClient(new ProbeHandler((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://api.example.test/provider/v1/models", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer probe-token", request.Headers.Authorization!.ToString());
            Assert.Null(request.Content);
            return Task.FromResult(Json("""
                { "data": [
                  { "id": "lab/family", "name": "Family", "context_length": 131072, "supported_endpoints": ["/chat/completions", "/responses"] },
                  { "id": "lab/FAMILY", "name": "Duplicate" },
                  { "id": "messages-only", "supported_endpoints": ["/messages"] },
                  { "id": "search-vector", "type": "embedding" },
                  { "id": "text-embedding-3-large", "object": "model" },
                  { "id": "plain-chat", "object": "model" },
                  { "id": "local-id", "type": "llm", "display_name": "Local" },
                  { "id": 10 }, null
                ] }
                """));
        }));

        var result = await ProviderModelDiscovery.ListAsync("https://api.example.test/provider/v1/", "probe-token", http, CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Equal(["lab/family", "plain-chat", "local-id"], result.Models.Select(model => model.Id));
        var family = result.Models[0];
        Assert.Equal("Family", family.Name);
        Assert.Equal(131_072, family.Capabilities!.DefaultContextWindowTokens);
        Assert.Equal(131_072, Assert.Single(family.Capabilities.ContextWindows!).Tokens);
        Assert.Equal("Local", result.Models[2].Name);
    }

    [Fact]
    public async Task KiloConnectionTestChecksAuthorizationWithoutInferenceOrPublicCatalogFallback()
    {
        const string url = "https://ai-gateway.kilo.ai/api/v1";
        var calls = 0;
        using var http = new HttpClient(new ProbeHandler(async (request, ct) =>
        {
            calls++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(url + "/models/validate", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer fixture", request.Headers.Authorization!.ToString());
            using var json = System.Text.Json.JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Assert.Equal("openai/gpt-6.3-astra", Assert.Single(json.RootElement.EnumerateObject()).Value.GetString());
            Assert.True(json.RootElement.TryGetProperty("modelId", out _));
            return calls switch
            {
                1 => new HttpResponseMessage(HttpStatusCode.Unauthorized)
                    { Content = new StringContent("""{"error":"invalid_token","message":"private-detail"}""") },
                2 => Json("""{"valid":false,"reason":"unavailable"}"""),
                3 => Json("""{"valid":true}"""),
                _ => Json("""{"data":[]}""")
            };
        }));
        Task<PilotCheckResult> Check(string? key = "fixture") => ProviderModelDiscovery.CheckConnectionAsync(
            url, key, null, "openai/gpt-6.3-astra", default, http);
        Assert.False((await Check(null)).Ok);
        Assert.Equal(0, calls);
        var failed = await Check();
        Assert.False(failed.Ok);
        Assert.Contains("invalid_token", failed.Message);
        Assert.DoesNotContain("private-detail", failed.Message);
        Assert.False((await Check()).Ok);
        Assert.True((await Check()).Ok);
        Assert.False((await Check()).Ok);
        Assert.Equal(4, calls);
    }

    [Fact]
    public async Task KiloGatewayKeepsNamespacedIdsAndOnlyImportsAdvertisedReasoningEfforts()
    {
        using var http = new HttpClient(new ProbeHandler((request, _) =>
        {
            Assert.Equal("https://ai-gateway.kilo.ai/api/v1/models", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer fixture", request.Headers.Authorization!.ToString());
            return Task.FromResult(Json("""
                { "data": [
                  { "id": "openai/gpt-5.4-mini", "context_length": 400000,
                    "top_provider": { "max_completion_tokens": 128000 },
                    "supported_parameters": ["tools", "reasoning_effort"],
                    "opencode": { "variants": {
                      "none": { "reasoning": { "enabled": false, "effort": "none" } },
                      "xhigh": { "reasoning": { "effort": "xhigh" } },
                      "fast": { "reasoning": { "effort": "invalid" } }
                    } } },
                  { "id": "kilo-auto/efficient", "supported_parameters": ["reasoning"],
                    "top_provider": { "context_length": 1000000, "max_completion_tokens": 65536 },
                    "opencode": { "variants": { "high": { "reasoning": { "effort": "high" } } } } },
                  { "id": "lab/image", "architecture": { "output_modalities": ["image"] } }
                ] }
                """));
        }));

        var result = await ProviderModelDiscovery.ListAsync("https://ai-gateway.kilo.ai/api/v1", "fixture", http, CancellationToken.None);

        Assert.True(result.Ok, result.Message);
        Assert.Equal(["openai/gpt-5.4-mini", "kilo-auto/efficient"], result.Models.Select(m => m.Id));
        var mini = result.Models[0].Capabilities!;
        Assert.Equal(["none", "xhigh"], mini.ThinkingLevels!);
        Assert.Equal(128_000, mini.MaxOutputTokens);
        var auto = result.Models[1].Capabilities!;
        Assert.Equal(1_000_000, auto.DefaultContextWindowTokens);
        Assert.Null(auto.ThinkingLevels);
    }

    [Fact]
    public async Task AiMlApiSelectsTheChatRowBeforeDeduplicatingModels()
    {
        using var http = new HttpClient(new ProbeHandler((_, _) => Task.FromResult(Json("""
            { "data": [
              { "id": "lab/example", "type": "anthropic/messages" },
              { "id": "lab/example", "type": "openai/chat-completions",
                "info": { "name": "Example", "contextLength": 400000, "outputMax": 128000 } },
              { "id": "lab/video", "type": "internal/video-generations/submit" },
              { "id": "lab/responses", "type": "openai/responses/submit" }
            ] }
            """))));

        var result = await ProviderModelDiscovery.ListAsync("https://api.aimlapi.com/v1", null, http, CancellationToken.None);

        var model = Assert.Single(result.Models);
        Assert.Equal("lab/example", model.Id);
        Assert.Equal("Example", model.Name);
        Assert.Equal(400_000, model.Capabilities!.DefaultContextWindowTokens);
        Assert.Equal(128_000, model.Capabilities.MaxOutputTokens);
    }

    [Fact]
    public async Task RecognizesDottedChatEndpointsAndTypedOutputModalities()
    {
        using var http = new HttpClient(new ProbeHandler((_, _) => Task.FromResult(Json("""
            { "data": [
              { "id": "mercury-3", "supported_endpoints": ["chat.completions"], "max_output_length": 65536 },
              { "id": "mercury-decide", "supported_endpoints": ["decisions"] },
              { "id": "glm-5.3-flash", "output_modalities": [{"type":"text","streaming":true}] },
              { "id": "music", "output_modalities": [{"type":"audio"}] },
              { "id": "poe-bot", "context_window": { "context_length": 400000, "max_output_tokens": 128000 } },
              { "id": "gateway", "max_output": 32000, "top_provider": { "max_completion_tokens": 64000 } }
            ] }
            """))));

        var result = await ProviderModelDiscovery.ListAsync("https://api.example.test/v1", null, http, CancellationToken.None);

        Assert.Equal(["mercury-3", "glm-5.3-flash", "poe-bot", "gateway"], result.Models.Select(m => m.Id));
        Assert.Equal(65_536, result.Models[0].Capabilities!.MaxOutputTokens);
        Assert.Equal(400_000, result.Models[2].Capabilities!.DefaultContextWindowTokens);
        Assert.Equal(128_000, result.Models[2].Capabilities!.MaxOutputTokens);
        Assert.Equal(32_000, result.Models[3].Capabilities!.MaxOutputTokens);
    }

    [Theory]
    [InlineData("https://openrouter.ai/api/v1", null, "https://openrouter.ai/api/v1/models")]
    [InlineData("https://openrouter.ai/api/v1", "router-test-key", "https://openrouter.ai/api/v1/models/user")]
    [InlineData("https://eu.openrouter.ai/api/v1", "router-test-key", "https://eu.openrouter.ai/api/v1/models/user")]
    [InlineData("https://openrouter.ai.example.test/api/v1", "router-test-key", "https://openrouter.ai.example.test/api/v1/models")]
    [InlineData("https://openrouter.ai:8443/api/v1", "router-test-key", "https://openrouter.ai:8443/api/v1/models")]
    public async Task UsesOpenRouterAccountCatalogOnlyOnKnownOriginsWhenAuthenticated(string baseUrl, string? key, string expected)
    {
        using var http = new HttpClient(new ProbeHandler((request, _) =>
        {
            Assert.Equal(expected, request.RequestUri!.AbsoluteUri);
            Assert.Equal(key, request.Headers.Authorization?.Parameter);
            return Task.FromResult(Json("""{"data": []}"""));
        }));

        var result = await ProviderModelDiscovery.ListAsync(baseUrl, key, http, CancellationToken.None);

        Assert.True(result.Ok);
    }

    [Fact]
    public async Task OpenRouterUsesOnlyAdvertisedChatRoutesAndCompatibleEfforts()
    {
        using var http = new HttpClient(new ProbeHandler((_, _) => Task.FromResult(Json("""
            { "data": [
                {
                  "id": "lab/action",
                  "endpoints": ["/api/v1/chat/completions", "/api/v1/responses"],
                  "supported_parameters": ["reasoning_effort"],
                  "reasoning": { "supported_efforts": ["max", " HIGH ", "high", "low", "invalid"], "default_effort": "high" }
                },
                {
                  "id": "lab/opt-in",
                  "supported_parameters": ["reasoning_effort"],
                  "reasoning": { "supported_efforts": ["high", "none"], "default_enabled": false, "default_effort": "high" }
                },
                {
                  "id": "lab/no-default",
                  "supported_parameters": ["reasoning_effort"],
                  "reasoning": { "supported_efforts": ["high", "low"], "default_effort": "medium" }
                },
                {
                  "id": "lab/undocumented",
                  "supported_parameters": ["reasoning"],
                  "reasoning": { "supported_efforts": ["high"], "default_effort": "high" }
                },
                { "id": "lab/batch-only", "endpoints": ["/api/v1/batches"] },
                { "id": "lab/vision-only", "architecture": { "output_modalities": ["image"] } }
            ] }
            """))));

        var result = await ProviderModelDiscovery.ListAsync("https://openrouter.ai/api/v1", null, http, CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Equal(["lab/action", "lab/opt-in", "lab/no-default", "lab/undocumented"], result.Models.Select(model => model.Id));
        var action = result.Models[0].Capabilities!;
        Assert.Equal(["max", "high", "low"], action.ThinkingLevels!);
        Assert.Equal("high", action.DefaultThinkingLevel);
        Assert.Equal("none", result.Models[1].Capabilities!.DefaultThinkingLevel);
        Assert.Null(result.Models[2].Capabilities!.DefaultThinkingLevel);
        Assert.Null(result.Models[3].Capabilities);
    }

    [Fact]
    public async Task OpenCodeGoUsesCatalogRouteAndReadsKnownChatCapabilities()
    {
        using var http = new HttpClient(new ProbeHandler((request, _) =>
        {
            Assert.Equal("https://opencode.ai/inference/go/v1/models", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer go-test-key", request.Headers.Authorization!.ToString());
            return Task.FromResult(Json("""
                { "data": [
                  {
                    "id": "hy3", "name": "Hy3", "type": "chat",
                    "limit": {"context": 256000, "output": 128000},
                    "capabilities": { "reasoning": { "supported": true, "effort": ["none", "low", "high"] } }
                  },
                  { "id": "translated-chat", "type": "chat", "api": { "responses": {} } },
                  { "id": "vector-only", "type": "embedding" }
                ] }
                """));
        }));

        var result = await ProviderModelDiscovery.ListAsync("https://opencode.ai/inference/go/openai/v1", "go-test-key", http, CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Equal(["hy3", "translated-chat"], result.Models.Select(model => model.Id));
        Assert.Contains("返回 3 条记录", result.Message);
        Assert.Contains("2 个对话模型", result.Message);
        var hy3 = result.Models[0].Capabilities!;
        Assert.Equal(256_000, hy3.DefaultContextWindowTokens);
        Assert.Equal(128_000, hy3.MaxOutputTokens);
        Assert.Equal(["none", "low", "high"], hy3.ThinkingLevels!);
        Assert.Null(hy3.DefaultThinkingLevel);
    }

    [Fact]
    public async Task DeepSeekKeepsTokenLimitsForModelsThatRequireReasoningReplay()
    {
        using var http = new HttpClient(new ProbeHandler((_, _) => Task.FromResult(Json("""
            { "data": [
                {
                  "id": "deepseek-flash", "context_window": 1048576, "max_output_tokens": 393216,
                  "effort": { "supported_levels": ["low", "high", "max"], "default_level": "high" }
                }
            ] }
            """))));

        var result = await ProviderModelDiscovery.ListAsync("https://api.deepseek.com", "deepseek-test-key", http, CancellationToken.None);

        Assert.True(result.Ok);
        var capabilities = Assert.Single(result.Models).Capabilities!;
        Assert.Equal(1_048_576, capabilities.DefaultContextWindowTokens);
        Assert.Equal(393_216, capabilities.MaxOutputTokens);
        Assert.Null(capabilities.ThinkingLevels);
        Assert.Null(capabilities.DefaultThinkingLevel);
    }

    [Theory]
    [InlineData("https://api.minimax.cn/v1", true)]
    [InlineData("https://api.minimax.io/v1/", true)]
    [InlineData("https://api.minimaxi.com/v1", true)]
    [InlineData("https://api.minimax.io:8443/v1", false)]
    [InlineData("https://gateway.example.test/v1", false)]
    public async Task SkipsMiniMaxFlashOnlyOnDirectProviderEndpoints(string baseUrl, bool excluded)
    {
        using var http = new HttpClient(new ProbeHandler((_, _) => Task.FromResult(Json("""
            { "data": [
                { "id": "MiniMax-M3.1-Flash", "object": "model" },
                { "id": "MiniMax-M3", "object": "model" }
            ] }
            """))));

        var result = await ProviderModelDiscovery.ListAsync(baseUrl, null, http, CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Equal(excluded ? ["MiniMax-M3"] : new[] { "MiniMax-M3.1-Flash", "MiniMax-M3" }, result.Models.Select(model => model.Id));
        if (excluded)
        {
            Assert.Contains("MiniMax-M3.1-Flash", result.ExcludedModelNotice);
            Assert.Contains(result.ExcludedModelNotice!, result.Message);
        }
        else
        {
            Assert.Null(result.ExcludedModelNotice);
        }
    }

    [Fact]
    public async Task EmptyModelListStillConfirmsEndpointIsReachableWithoutLoopbackCredential()
    {
        using var http = new HttpClient(new ProbeHandler((request, _) =>
        {
            Assert.Null(request.Headers.Authorization);
            return Task.FromResult(Json("""{"data": []}"""));
        }));

        var result = await ProviderModelDiscovery.ListAsync("http://localhost:11434/v1", null, http, CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Empty(result.Models);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "401")]
    [InlineData(HttpStatusCode.NotFound, "404")]
    [InlineData(HttpStatusCode.TemporaryRedirect, "307")]
    public async Task ReturnsStatusWithoutEchoingRemoteContent(HttpStatusCode status, string code)
    {
        using var http = new HttpClient(new ProbeHandler((_, _) => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent("untrusted-provider-payload")
        })));

        var result = await ProviderModelDiscovery.ListAsync("https://api.example.test/v1", "probe-token", http, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains(code, result.Message);
        Assert.DoesNotContain("untrusted-provider-payload", result.Message);
        Assert.DoesNotContain("probe-token", result.Message);
    }

    [Theory]
    [InlineData("<html>Proxy home page</html>")]
    [InlineData("""{"data": {}}""")]
    [InlineData("""{"error": "key rejected"}""")]
    public async Task RejectsResponsesWithoutAReadableModelList(string body)
    {
        using var http = new HttpClient(new ProbeHandler((_, _) => Task.FromResult(Json(body))));

        var result = await ProviderModelDiscovery.ListAsync("https://api.example.test/v1", null, http, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Empty(result.Models);
    }

    [Fact]
    public async Task HonorsCancellationOfInFlightRequest()
    {
        using var cancellation = new CancellationTokenSource();
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new ProbeHandler(async (_, token) =>
        {
            pending.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Json("""{"data": []}""");
        }));

        var probe = ProviderModelDiscovery.ListAsync("https://api.example.test/v1", null, http, cancellation.Token);
        await pending.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cancellation.CancelAsync();
        var result = await probe;

        Assert.False(result.Ok);
        Assert.Equal("请求已取消。", result.Message);
    }

    [Theory]
    [InlineData("https://opencode.ai/inference/go/openai/v1", "https://opencode.ai/inference/go/v1/models")]
    [InlineData("https://opencode.ai/zen/go/v1", "https://opencode.ai/zen/go/v1/models")]
    [InlineData("https://opencode.ai/zen/v1", "https://opencode.ai/zen/v1/models")]
    public async Task OpenCodeRoutesReturnAllChatModelsAndExcludeDecisionOrEmbeddingModels(string baseUrl, string expectedEndpoint)
    {
        using var http = new HttpClient(new ProbeHandler((request, _) =>
        {
            Assert.Equal(expectedEndpoint, request.RequestUri!.AbsoluteUri);
            Assert.Equal($"Janus/{JanusProduct.Version}", request.Headers.UserAgent.ToString());
            return Task.FromResult(Json("""
                { "data": [
                  { "id": "glm-5.3", "name": "GLM-5.3", "type": "chat", "limit": { "context": 1000000, "output": 131072 }, "capabilities": { "reasoning": { "effort": ["low", "high", "max"] } } },
                  { "id": "kimi-k3.1-pro", "name": "Kimi K3.1 Pro", "type": "chat", "limit": { "context": 1048576, "output": 1048576 }, "capabilities": { "reasoning": { "effort": ["low", "high", "max"] } } },
                  { "id": "deepseek-v4.1-flash", "name": "DeepSeek V4.1 Flash", "type": "chat", "limit": { "context": 1000000, "output": 384000 }, "capabilities": { "reasoning": { "effort": ["low", "high", "max"] } } },
                  { "id": "grok-4.7", "name": "Grok 4.7", "type": "chat", "limit": { "context": 500000, "output": 500000 }, "capabilities": { "reasoning": { "effort": ["low", "medium", "high", "xhigh"] } } },
                  { "id": "minimax-m3.1-flash", "name": "MiniMax M3.1 Flash", "type": "chat", "limit": { "context": 1000000, "output": 512000 }, "capabilities": { "reasoning": { "effort": ["low", "medium", "high", "xhigh", "max"] } } },
                  { "id": "qwen4-max", "name": "Qwen4 Max", "type": "chat", "limit": { "context": 1000000, "output": 262144 }, "capabilities": { "reasoning": { "effort": ["low", "high", "xhigh"] } } },
                  { "id": "mimo-v2.6-pro", "name": "MiMo-V2.6-Pro", "type": "chat", "limit": { "context": 1048576, "output": 131072 } },
                  { "id": "jev-1.14", "type": "decision" },
                  { "id": "text-embedding-3-small", "type": "embedding" }
                ] }
                """));
        }));

        var result = await ProviderModelDiscovery.ListAsync(baseUrl, "go-key", http, CancellationToken.None);

        Assert.True(result.Ok, result.Message);
        Assert.Equal(
            ["glm-5.3", "kimi-k3.1-pro", "deepseek-v4.1-flash", "grok-4.7", "minimax-m3.1-flash", "qwen4-max", "mimo-v2.6-pro"],
            result.Models.Select(m => m.Id));

        var glm = result.Models.Single(m => m.Id == "glm-5.3");
        Assert.Equal(1_000_000, glm.Capabilities!.DefaultContextWindowTokens);
        Assert.Equal(131_072, glm.Capabilities.MaxOutputTokens);
        Assert.Equal(["low", "high", "max"], glm.Capabilities.ThinkingLevels!);

        var qwen = result.Models.Single(m => m.Id == "qwen4-max");
        Assert.Equal(["low", "high", "xhigh"], qwen.Capabilities!.ThinkingLevels!);

        var mimo = result.Models.Single(m => m.Id == "mimo-v2.6-pro");
        Assert.Equal(1_048_576, mimo.Capabilities!.DefaultContextWindowTokens);
        Assert.Null(mimo.Capabilities.ThinkingLevels);
    }

    [Fact]
    public async Task FallsBackThroughCandidateUrlsAndSupportsModelsCatalogAndEndpointTypes()
    {
        var attempted = new List<string>();
        using var http = new HttpClient(new ProbeHandler((request, _) =>
        {
            var uri = request.RequestUri!.AbsoluteUri;
            attempted.Add(uri);
            Assert.Equal($"Janus/{JanusProduct.Version}", request.Headers.UserAgent.ToString());
            if (uri == "https://dashscope.aliyuncs.com/apps/anthropic/compatible-mode/v1/models"
                || uri == "https://dashscope.aliyuncs.com/compatible-mode/v1/models"
                || uri == "https://api.siliconflow.cn/v1/models")
            {
                return Task.FromResult(Json("""
                    { "data": [
                      { "id": "qwen4-max", "type": "text", "supported_endpoint_types": ["openai"] },
                      { "id": "glm-5.3", "type": "language", "supported_endpoint_types": ["openai"] },
                      { "id": "wanx-image", "supported_endpoint_types": ["image-generation", "openai"] },
                      { "id": "bge-reranker-v2", "type": "rerank" }
                    ] }
                    """));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }));

        var silicon = await ProviderModelDiscovery.ListAsync("https://api.siliconflow.cn", "sf-key", http, CancellationToken.None);
        Assert.True(silicon.Ok, silicon.Message);
        Assert.Equal(["https://api.siliconflow.cn/models", "https://api.siliconflow.cn/v1/models"], attempted);
        Assert.Equal(["qwen4-max", "glm-5.3"], silicon.Models.Select(m => m.Id));

        attempted.Clear();
        var bailian = await ProviderModelDiscovery.ListAsync("https://dashscope.aliyuncs.com/apps/anthropic", "ds-key", http, CancellationToken.None);
        Assert.True(bailian.Ok, bailian.Message);
        Assert.Equal("https://dashscope.aliyuncs.com/compatible-mode/v1/models", attempted.Last());

        using var zhipuHttp = new HttpClient(new ProbeHandler((request, _) =>
        {
            Assert.Equal("https://open.bigmodel.cn/api/coding/paas/v4/models", request.RequestUri!.AbsoluteUri);
            return Task.FromResult(Json("""
                { "models": [
                  { "slug": "glm-5.3", "name": "GLM-5.3" },
                  { "name": "models/glm-5.3-flash" }
                ] }
                """));
        }));

        var zhipu = await ProviderModelDiscovery.ListAsync("https://open.bigmodel.cn/api/coding/paas/v4", "zp-key", zhipuHttp, CancellationToken.None);
        Assert.True(zhipu.Ok, zhipu.Message);
        Assert.Equal(["glm-5.3", "glm-5.3-flash"], zhipu.Models.Select(m => m.Id));
    }

    [Fact]
    public async Task SendsCustomHeadersAndNormalizesGeminiAndAnthropicModelDiscovery()
    {
        using var geminiHttp = new HttpClient(new ProbeHandler((request, _) =>
        {
            Assert.Equal("https://generativelanguage.googleapis.com/v1beta/openai/models", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer gm-key", request.Headers.Authorization!.ToString());
            Assert.Equal("Janus", request.Headers.GetValues("X-Title").Single());
            return Task.FromResult(Json("""
                { "object": "list", "data": [
                  { "id": "models/gemini-2.5-pro", "object": "model" },
                  { "id": "models/gemini-2.5-flash", "object": "model" },
                  { "id": "models/imagen-3.0-generate-002", "object": "model" },
                  { "id": "models/veo-2.0-generate-001", "object": "model" },
                  { "id": "models/aqa", "object": "model" },
                  { "id": "models/text-embedding-004", "object": "model" }
                ] }
                """));
        }));

        var customHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["X-Title"] = "Janus",
            ["Host"] = "forbidden.example"
        };
        var gemini = await ProviderModelDiscovery.ListAsync(
            "https://generativelanguage.googleapis.com/v1beta/openai",
            "gm-key",
            customHeaders,
            geminiHttp,
            CancellationToken.None);
        Assert.True(gemini.Ok, gemini.Message);
        Assert.Equal(["gemini-2.5-pro", "gemini-2.5-flash"], gemini.Models.Select(m => m.Id));

        using var anthropicHttp = new HttpClient(new ProbeHandler((request, _) =>
        {
            Assert.Equal("https://api.anthropic.com/v1/models", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer ant-key", request.Headers.Authorization!.ToString());
            Assert.Equal("2023-06-01", request.Headers.GetValues("anthropic-version").Single());
            Assert.Equal("ws-123", request.Headers.GetValues("anthropic-workspace-id").Single());
            return Task.FromResult(Json("""
                { "data": [
                  { "id": "claude-sonnet-4-6", "display_name": "Claude Sonnet 4.6" },
                  { "id": "claude-opus-4-6", "display_name": "Claude Opus 4.6" }
                ] }
                """));
        }));

        var anthropic = await ProviderModelDiscovery.ListAsync(
            "https://api.anthropic.com/v1",
            "ant-key",
            new Dictionary<string, string> { ["anthropic-workspace-id"] = "ws-123" },
            anthropicHttp,
            CancellationToken.None);
        Assert.True(anthropic.Ok, anthropic.Message);
        Assert.Equal(["claude-sonnet-4-6", "claude-opus-4-6"], anthropic.Models.Select(m => m.Id));
        Assert.Equal("Claude Sonnet 4.6", anthropic.Models[0].Name);
    }

    private static HttpResponseMessage Json(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text) };

    private sealed class ProbeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handle(request, cancellationToken);
    }
}
