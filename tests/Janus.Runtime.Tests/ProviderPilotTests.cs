using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Janus.Runtime;
using Microsoft.Extensions.AI;

namespace Janus.Runtime.Tests;

public class ProviderPilotTests
{
    [Fact]
    public void CanonicalPilotsMatchTheThreeCuratedFirstPartyEndpoints()
    {
        Assert.Equal(3, ProviderPilots.All.Count);
        Assert.Equal(
            ["openai", "deepseek", "opencode-go"],
            ProviderPilots.All.Select(p => p.Id).ToArray());
        Assert.Equal(
            ["OpenAI", "DeepSeek", "OpenCode Go"],
            ProviderPilots.All.Select(p => p.Name).ToArray());
        Assert.Equal(
            ["https://api.openai.com/v1", "https://api.deepseek.com", "https://opencode.ai/inference/go/openai/v1"],
            ProviderPilots.All.Select(p => p.BaseUrl).ToArray());
        Assert.Equal(
            ["gpt-5.4-mini", "deepseek-flash", "deepseek-v4.1-flash"],
            ProviderPilots.All.Select(p => p.Model).ToArray());
        Assert.Equal(
            ["OPENAI_API_KEY", "DEEPSEEK_API_KEY", "OPENCODE_API_KEY"],
            ProviderPilots.All.Select(p => p.EnvName).ToArray());
        Assert.Equal(
            [
                "https://api.openai.com/v1/models/gpt-5.4-mini",
                "https://api.deepseek.com/user/balance",
                "https://opencode.ai/inference/go/v1/usage"
            ],
            ProviderPilots.All.Select(p => p.ProbeUrl).ToArray());
    }

    [Fact]
    public void PilotCredentialsUseSavedKeyThenExactEnvironmentOnly()
    {
        var resolution = Resolution(
            new Dictionary<string, string?>
            {
                ["OPENAI_API_KEY"] = "env-openai",
                ["JANUS_API_KEY"] = "wrong-generic",
                ["JANUS_MODEL"] = "wrong-model",
                ["JANUS_BASE_URL"] = "https://wrong.example/v1"
            },
            saved: new Dictionary<string, string?> { ["openai"] = "saved-openai" });

        Assert.True(ProviderPilots.TryResolve(resolution, "OPENAI", out var settings, out var error), error);
        Assert.Equal("saved-openai", settings.ApiKey);
        Assert.Equal("gpt-5.4-mini", settings.Model);
        Assert.Equal("https://api.openai.com/v1", settings.BaseUrl);
        Assert.Equal("openai", settings.ProviderId);
        Assert.True(settings.IsPilot);
        Assert.DoesNotContain("saved-openai", settings.ToString());
        Assert.Equal("openai/gpt-5.4-mini", settings.ToString());

        var withoutSaved = Resolution(
            new Dictionary<string, string?> { ["DEEPSEEK_API_KEY"] = "env-deepseek" });
        Assert.True(ProviderPilots.TryResolve(withoutSaved, "deepseek", out var deepseek, out _), null);
        Assert.Equal("env-deepseek", deepseek.ApiKey);
    }

    [Fact]
    public void ExplicitPilotWithoutItsOwnKeyCannotFallThroughToGenericCredentials()
    {
        var resolution = Resolution(new Dictionary<string, string?>
        {
            ["JANUS_PROVIDER"] = "deepseek",
            ["JANUS_API_KEY"] = "generic",
            ["OPENAI_API_KEY"] = "wrong-provider",
            ["JANUS_MODEL"] = "wrong-model",
            ["JANUS_BASE_URL"] = "https://wrong.example/v1"
        });

        Assert.Null(ChatClientFactory.Resolve(resolution));
        Assert.False(ChatClientFactory.TryResolveDefault(resolution, out _, out var error));
        Assert.Contains("deepseek", error);
        Assert.Contains("DEEPSEEK_API_KEY", error);
        Assert.DoesNotContain("generic", error);
    }

    [Fact]
    public void ExplicitShadowedPilotReturnsCustomBindEvenNullWithoutFallingThrough()
    {
        var catalog = ProviderCatalog.Parse("""
            {"providers":{"openai":{
                "baseUrl":"https://custom.example/v1",
                "env":["CUSTOM_MISSING_KEY"],
                "models":{"local-x":{}}
            }}}
            """);
        var resolution = Resolution(
            new Dictionary<string, string?>
            {
                ["JANUS_PROVIDER"] = "openai",
                ["OPENAI_API_KEY"] = "unrelated-key",
                ["JANUS_BASE_URL"] = "https://unrelated.example/v1"
            },
            catalog,
            new Dictionary<string, string?> { ["openai"] = "pilot-key-must-not-move" });

        var settings = ChatClientFactory.Resolve(resolution);
        Assert.Null(settings);
        Assert.False(ChatClientFactory.TryResolveDefault(resolution, out _, out var error));
        Assert.Contains("openai", error);
        Assert.DoesNotContain("unrelated-key", error);
        Assert.DoesNotContain("pilot-key-must-not-move", error);
    }

    [Fact]
    public void ExplicitPilotResolvesCanonicalModelIgnoringGenericModelAndBase()
    {
        var resolution = Resolution(new Dictionary<string, string?>
        {
            ["JANUS_PROVIDER"] = "opencode-go",
            ["OPENCODE_API_KEY"] = "go-key",
            ["JANUS_MODEL"] = "wrong-model",
            ["JANUS_BASE_URL"] = "https://wrong.example/v1"
        });

        var settings = ChatClientFactory.Resolve(resolution);
        Assert.NotNull(settings);
        Assert.Equal("opencode-go", settings.ProviderId);
        Assert.Equal("deepseek-v4.1-flash", settings.Model);
        Assert.Equal("https://opencode.ai/inference/go/openai/v1", settings.BaseUrl);
        Assert.True(settings.IsPilot);
    }

    [Fact]
    public void CustomProviderShadowsWholePilotIncludingCatalogAndAuthentication()
    {
        var catalog = ProviderCatalog.Parse("""
            {"providers":{"openai":{
                "baseUrl":"https://custom.example/v1",
                "apiKey":"custom-key",
                "models":{"local-x":{}}
            }}}
            """);
        var resolution = Resolution(
            new Dictionary<string, string?>
            {
                ["JANUS_PROVIDER"] = "openai",
                ["JANUS_BASE_URL"] = "https://override.example/v1"
            },
            catalog,
            new Dictionary<string, string?> { ["openai"] = "pilot-key-must-not-move" });

        var settings = ChatClientFactory.Resolve(resolution);
        Assert.NotNull(settings);
        Assert.Equal("custom-key", settings.ApiKey);
        Assert.False(settings.IsPilot);
        Assert.DoesNotContain("pilot-key-must-not-move", settings.ApiKey);
        Assert.DoesNotContain("openai/gpt-5.4-mini", ChatClientFactory.ListModelIds(resolution));
        Assert.Contains("openai/local-x", ChatClientFactory.ListModelIds(resolution));
    }

    [Fact]
    public void ModelListUnionIsSortedAndOnlyIncludesCredentialedUnshadowedPilots()
    {
        var catalog = ProviderCatalog.Parse("""
            {"providers":{"zeta":{"apiKey":"z","models":{"zmodel":{}}}}}
            """);
        var resolution = Resolution(
            new Dictionary<string, string?> { ["DEEPSEEK_API_KEY"] = "deepseek-key" },
            catalog,
            new Dictionary<string, string?> { ["openai"] = "openai-key", ["opencode-go"] = "go-key" });

        Assert.Equal(
            ["deepseek/deepseek-flash", "openai/gpt-5.4-mini", "opencode-go/deepseek-v4.1-flash", "opencode-go/hy3", "zeta/zmodel"],
            ChatClientFactory.ListModelIds(resolution));
    }

    [Fact]
    public void CatalogResolutionHandlesExactPilotAndRejectsWrongPilotModelOrCase()
    {
        var resolution = Resolution(
            new Dictionary<string, string?>(),
            saved: new Dictionary<string, string?> { ["openai"] = "openai-key" });

        Assert.True(ChatClientFactory.TryResolveCatalogModel(resolution, "openai/gpt-5.4-mini", out var settings, out var error), error);
        Assert.Equal("openai-key", settings.ApiKey);
        Assert.True(settings.IsPilot);
        Assert.False(ChatClientFactory.TryResolveCatalogModel(resolution, "openai/not-the-pilot", out _, out var wrongError));
        Assert.Contains("unavailable", wrongError);
        Assert.False(ChatClientFactory.TryResolveCatalogModel(resolution, "OpenAI/gpt-5.4-mini", out _, out var caseError));
        Assert.Contains("unavailable", caseError);

        var goResolution = Resolution(
            new Dictionary<string, string?>(),
            saved: new Dictionary<string, string?> { ["opencode-go"] = "go-key" });
        Assert.True(ChatClientFactory.TryResolveCatalogModel(goResolution, "opencode-go/deepseek-v4.1-flash", out var goDefault, out var goDefaultError), goDefaultError);
        Assert.Equal("deepseek-v4.1-flash", goDefault.Model);
        Assert.True(goDefault.IsPilot);
        Assert.True(ChatClientFactory.TryResolveCatalogModel(goResolution, "opencode-go/hy3", out var goLegacy, out var goLegacyError), goLegacyError);
        Assert.Equal("hy3", goLegacy.Model);
        Assert.True(goLegacy.IsPilot);
        Assert.Equal("go-key", goLegacy.ApiKey);
        Assert.False(ChatClientFactory.TryResolveCatalogModel(goResolution, "opencode-go/other-model", out _, out var goWrongError));
        Assert.Contains("unavailable", goWrongError);

        var missing = Resolution(new Dictionary<string, string?>());
        Assert.False(ChatClientFactory.TryResolveCatalogModel(missing, "openai/gpt-5.4-mini", out _, out var missingError));
        Assert.Contains("OPENAI_API_KEY", missingError);
        Assert.Contains("openai/gpt-5.4-mini", missingError);
    }

    [Fact]
    public void KeyValidationRejectsWhitespaceControlAndNonAscii()
    {
        Assert.False(PilotKeyStore.IsValidKey(null));
        Assert.False(PilotKeyStore.IsValidKey(""));
        Assert.False(PilotKeyStore.IsValidKey("  padded  "));
        Assert.False(PilotKeyStore.IsValidKey("has space"));
        Assert.False(PilotKeyStore.IsValidKey("has\ttab"));
        Assert.False(PilotKeyStore.IsValidKey("has\nnewline"));
        Assert.False(PilotKeyStore.IsValidKey("sk-密钥"));
        Assert.False(PilotKeyStore.IsValidKey(new string('a', 2000)));
        Assert.True(PilotKeyStore.IsValidKey("sk-printable-ASCII_12345"));
    }

    [Fact]
    public void ProtectedPilotKeysRoundTripWithoutPlaintextRotateForgetAndStaySlotIsolated()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.False(PilotKeyStore.CanSaveLocally);
            Assert.Null(PilotKeyStore.Read("openai"));
            Assert.False(PilotKeyStore.TrySave("openai", "sk-test", out var error));
            Assert.Contains("环境变量", error);
            return;
        }

        var root = Path.Combine(Path.GetTempPath(), "janus-pilot-keys-" + Guid.NewGuid().ToString("N"));
        try
        {
            const string first = "sk-first-pilot-test";
            const string second = "sk-second-pilot-test";
            Assert.True(PilotKeyStore.TrySave(root, "openai", first, out var saveError), saveError);
            Assert.Equal(first, PilotKeyStore.Read(root, "openai"));
            var openaiPath = Path.Combine(root, "openai.bin");
            var cipher = File.ReadAllBytes(openaiPath);
            Assert.DoesNotContain(Encoding.UTF8.GetBytes(first), cipher);

            Assert.True(PilotKeyStore.TrySave(root, "openai", second, out _), null);
            Assert.Equal(second, PilotKeyStore.Read(root, "openai"));

            File.Copy(openaiPath, Path.Combine(root, "deepseek.bin"), overwrite: true);
            Assert.Null(PilotKeyStore.Read(root, "deepseek"));
            Assert.Equal(second, PilotKeyStore.Read(root, "openai"));

            File.WriteAllText(Path.Combine(root, "opencode-go.bin"), "corrupt");
            Assert.Null(PilotKeyStore.Read(root, "opencode-go"));
            Assert.Equal(second, PilotKeyStore.Read(root, "openai"));

            Assert.False(PilotKeyStore.TrySave(root, "openai", "has whitespace", out var invalidError));
            Assert.Contains("密钥格式", invalidError);
            Assert.True(PilotKeyStore.TryForget(root, "openai", out var forgetError), forgetError);
            Assert.Null(PilotKeyStore.Read(root, "openai"));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ProbesUseFixedRegisteredRoutesBearerAndValidateResponseShapes()
    {
        var handler = new ProbeHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            return Task.FromResult(path switch
            {
                "/v1/models/gpt-5.4-mini" => Json("{\"id\":\"gpt-5.4-mini\"}"),
                "/user/balance" => Json("{\"is_available\":true}"),
                "/inference/go/v1/usage" => Json("{\"usage\":{\"rolling\":{\"status\":\"ok\"},\"weekly\":{\"status\":\"ok\"},\"monthly\":{\"status\":\"ok\"}}}"),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            });
        });
        using var http = new HttpClient(handler);
        var resolution = Resolution(new Dictionary<string, string?>
        {
            ["OPENAI_API_KEY"] = "openai-probe",
            ["DEEPSEEK_API_KEY"] = "deepseek-probe",
            ["OPENCODE_API_KEY"] = "go-probe"
        });

        foreach (var pilot in ProviderPilots.All)
        {
            var result = await ProviderPilots.CheckAsync(http, pilot.Id, null, resolution, CancellationToken.None);
            Assert.True(result.Ok, pilot.Id + ": " + result.Message);
        }

        Assert.Equal(3, handler.Requests.Count);
        Assert.All(handler.Requests, request => Assert.Equal(HttpMethod.Get, request.Method));
        Assert.All(handler.Requests, request => Assert.Equal($"Janus/{JanusProduct.Version}", request.Headers.UserAgent.ToString()));
        Assert.Equal("openai-probe", handler.Requests[0].Headers.Authorization!.Parameter);
        Assert.Equal("deepseek-probe", handler.Requests[1].Headers.Authorization!.Parameter);
        Assert.Equal("go-probe", handler.Requests[2].Headers.Authorization!.Parameter);
        Assert.Equal("/inference/go/v1/usage", handler.Requests[2].RequestUri!.AbsolutePath);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(429)]
    public async Task ProbeStatusErrorsAreSafeAndDoNotExposeProviderBodies(int status)
    {
        const string sentinel = "sentinel-secret-body-openai-probe";
        var handler = new ProbeHandler((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent(sentinel),
            ReasonPhrase = sentinel
        }));
        using var http = new HttpClient(handler);
        var resolution = Resolution(new Dictionary<string, string?>());

        var result = await ProviderPilots.CheckAsync(http, "openai", "entered-probe-key", resolution, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains(status.ToString(), result.Message);
        Assert.DoesNotContain(sentinel, result.Message);
        Assert.DoesNotContain("entered-probe-key", result.Message);
    }

    [Fact]
    public async Task ProbeRejectsMalformedMissingModelInsufficientBalanceAndLimitedGoUsage()
    {
        var cases = new[]
        {
            ("openai", "{\"id\":\"wrong-model\"}"),
            ("openai", "{\"id\":42}"),
            ("openai", "{\"noId\":true}"),
            ("deepseek", "{\"is_available\":false}"),
            ("opencode-go", "{\"usage\":{\"rolling\":{\"status\":\"ok\"},\"weekly\":{\"status\":\"rate-limited\"},\"monthly\":{\"status\":\"ok\"}}}"),
            ("opencode-go", "{\"usage\":{}}"),
            ("opencode-go", "{\"usage\":{\"rolling\":{\"status\":\"ok\"},\"weekly\":{\"status\":\"mystery\"},\"monthly\":{\"status\":\"ok\"}}}"),
            ("opencode-go", "{\"meters\":{\"requests\":{\"remaining\":5}}}"),
            ("opencode-go", "not json")
        };
        foreach (var (id, body) in cases)
        {
            var handler = new ProbeHandler((_, _) => Task.FromResult(Json(body)));
            using var http = new HttpClient(handler);
            var result = await ProviderPilots.CheckAsync(http, id, "probe-key", Resolution(new()), CancellationToken.None);
            Assert.False(result.Ok, id + " unexpectedly accepted " + body);
            Assert.DoesNotContain("probe-key", result.Message);
        }
    }

    [Fact]
    public async Task ProbeAcceptsGoUsageWithExtraDocumentedFields()
    {
        var handler = new ProbeHandler((_, _) => Task.FromResult(Json(
            "{\"usage\":{\"rolling\":{\"status\":\"ok\",\"percent\":12,\"resetsAt\":\"2026-01-01\"},\"weekly\":{\"status\":\"ok\",\"percent\":3},\"monthly\":{\"status\":\"ok\"}}}")));
        using var http = new HttpClient(handler);
        var result = await ProviderPilots.CheckAsync(http, "opencode-go", "probe-key", Resolution(new()), CancellationToken.None);
        Assert.True(result.Ok, result.Message);
    }

    [Fact]
    public async Task ProbeCancellationObservesTheToken()
    {
        var handler = new ProbeHandler(async (_, cancellationToken) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            return Json("{}");
        });
        using var http = new HttpClient(handler);
        using var cts = new CancellationTokenSource(100);
        var started = DateTime.UtcNow;
        var result = await ProviderPilots.CheckAsync(http, "openai", "probe-key", Resolution(new()), cts.Token);
        Assert.False(result.Ok);
        Assert.Contains("取消", result.Message);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10), "cancellation did not observe the token");
        Assert.DoesNotContain("probe-key", result.Message);
    }

    [Fact]
    public async Task ActualSdkRequestsUsePilotBearerPathsAndModels()
    {
        foreach (var pilot in ProviderPilots.All)
        {
            var handler = new RecordingChatHandler();
            using var http = PilotTransport.CreateClient(handler);
            var resolution = Resolution(new Dictionary<string, string?>(), saved: new Dictionary<string, string?> { [pilot.Id] = pilot.Id + "-secret" });
            Assert.True(ProviderPilots.TryResolve(resolution, pilot.Id, out var settings, out var error), error);
            using var client = ChatClientFactory.CreateChatClient(settings, "thread-one", http);
            await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hello")], cancellationToken: CancellationToken.None);

            var request = Assert.Single(handler.Requests);
            var expectedPath = pilot.Id switch
            {
                "openai" => "/v1/chat/completions",
                "deepseek" => "/chat/completions",
                _ => "/inference/go/openai/v1/chat/completions"
            };
            Assert.Equal(expectedPath, request.Uri.AbsolutePath);
            Assert.Equal(pilot.Id + "-secret", request.Authorization!.Parameter);
            var body = JsonNode.Parse(request.Body!)!.AsObject();
            Assert.Equal(pilot.Model, body["model"]!.GetValue<string>());
            if (request.ContentLength is not null)
            {
                Assert.Equal(Encoding.UTF8.GetByteCount(request.Body!), request.ContentLength.Value);
            }
        }
    }

    [Fact]
    public async Task DeepSeekThinkingIsInsertedInNormalAndStreamingToolRequests()
    {
        var handler = new RecordingChatHandler();
        using var http = PilotTransport.CreateClient(handler);
        var resolution = Resolution(new Dictionary<string, string?>(), saved: new Dictionary<string, string?> { ["deepseek"] = "deepseek-secret" });
        Assert.True(ProviderPilots.TryResolve(resolution, "deepseek", out var settings, out _), null);
        using var client = ChatClientFactory.CreateChatClient(settings, "thread-tools", http);
        var tool = AIFunctionFactory.Create(() => "ok", "fixture_tool");
        var options = new ChatOptions { Tools = [tool] };

        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hello")], options, CancellationToken.None);
        await foreach (var _ in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hello")], options, CancellationToken.None))
        {
        }

        Assert.Equal(2, handler.Requests.Count);
        foreach (var request in handler.Requests)
        {
            var body = JsonNode.Parse(request.Body!)!.AsObject();
            Assert.Equal("disabled", body["thinking"]!["type"]!.GetValue<string>());
            Assert.NotNull(body["tools"]);
            if (request.ContentLength is not null)
            {
                Assert.Equal(Encoding.UTF8.GetByteCount(request.Body!), request.ContentLength.Value);
            }
        }

        Assert.True(JsonNode.Parse(handler.Requests[1].Body!)!.AsObject()["stream"]!.GetValue<bool>());
    }

    [Fact]
    public async Task GoHeadersAreStablePerSessionDistinctAcrossSessionsAndAbsentElsewhere()
    {
        var handler = new RecordingChatHandler();
        using var http = PilotTransport.CreateClient(handler);
        var resolution = Resolution(new Dictionary<string, string?>(), saved: new Dictionary<string, string?>
        {
            ["opencode-go"] = "go-secret",
            ["openai"] = "openai-secret"
        });
        Assert.True(ProviderPilots.TryResolve(resolution, "opencode-go", out var go, out _), null);
        using var first = ChatClientFactory.CreateChatClient(go, "thread-a", http);
        using var repeat = ChatClientFactory.CreateChatClient(go, "thread-a", http);
        using var second = ChatClientFactory.CreateChatClient(go, "thread-b", http);
        await first.GetResponseAsync([new ChatMessage(ChatRole.User, "one")], cancellationToken: CancellationToken.None);
        await repeat.GetResponseAsync([new ChatMessage(ChatRole.User, "two")], cancellationToken: CancellationToken.None);
        await second.GetResponseAsync([new ChatMessage(ChatRole.User, "three")], cancellationToken: CancellationToken.None);

        Assert.True(ProviderPilots.TryResolve(resolution, "openai", out var openai, out _), null);
        using var openAiClient = ChatClientFactory.CreateChatClient(openai, "thread-a", http);
        await openAiClient.GetResponseAsync([new ChatMessage(ChatRole.User, "four")], cancellationToken: CancellationToken.None);

        var goRequests = handler.Requests.Take(3).ToArray();
        var session1 = goRequests[0].Headers.GetValues("x-opencode-session").Single();
        Assert.Equal(session1, goRequests[1].Headers.GetValues("x-opencode-session").Single());
        Assert.NotEqual(session1, goRequests[2].Headers.GetValues("x-opencode-session").Single());
        Assert.All(goRequests, request => Assert.Equal($"Janus/{JanusProduct.Version}", request.Headers.GetValues("User-Agent").Single()));
        Assert.False(handler.Requests[3].Headers.Contains("x-opencode-session"));
    }

    [Fact]
    public async Task StreamingToolCallsRoundTripThroughRealSdkPipelineForEveryPilot()
    {
        foreach (var pilot in ProviderPilots.All)
        {
            var handler = new StreamingToolHandler();
            using var http = PilotTransport.CreateClient(handler);
            var resolution = Resolution(
                new Dictionary<string, string?>(),
                saved: new Dictionary<string, string?> { [pilot.Id] = pilot.Id + "-secret" });
            Assert.True(ProviderPilots.TryResolve(resolution, pilot.Id, out var settings, out var error), error);

            using var inner = ChatClientFactory.CreateChatClient(settings, "thread-stream", http);
            using var client = new ChatClientBuilder(inner).UseFunctionInvocation().Build();
            var tool = AIFunctionFactory.Create((string value) => "echo:" + value, "echo_tool");
            var options = new ChatOptions { Tools = [tool] };

            var text = new StringBuilder();
            await foreach (var update in client.GetStreamingResponseAsync(
                [new ChatMessage(ChatRole.User, "please echo")], options, CancellationToken.None))
            {
                text.Append(update.Text);
            }

            Assert.Equal("final answer", text.ToString());
            Assert.Equal(2, handler.Requests.Count);

            var second = JsonNode.Parse(handler.Requests[1].Body!)!.AsObject();
            var messages = second["messages"]!.AsArray();
            var assistant = messages!.First(node => node!["role"]!.GetValue<string>() == "assistant")!;
            Assert.Equal("call_1", assistant["tool_calls"]![0]!["id"]!.GetValue<string>());
            var toolMessage = messages.First(node => node!["role"]!.GetValue<string>() == "tool")!;
            Assert.Equal("call_1", toolMessage["tool_call_id"]!.GetValue<string>());
            Assert.Contains("echo:ok", toolMessage["content"]!.GetValue<string>());

            foreach (var request in handler.Requests)
            {
                if (pilot.Id is "deepseek" or "opencode-go")
                {
                    var body = JsonNode.Parse(request.Body!)!.AsObject();
                    Assert.Equal("disabled", body["thinking"]!["type"]!.GetValue<string>());
                }

                if (pilot.Id == "opencode-go")
                {
                    Assert.True(request.Headers.Contains("x-opencode-session"));
                }

                if (request.ContentLength is not null)
                {
                    Assert.Equal(Encoding.UTF8.GetByteCount(request.Body!), request.ContentLength.Value);
                }
            }

            if (pilot.Id == "opencode-go")
            {
                Assert.Equal(
                    handler.Requests[0].Headers.GetValues("x-opencode-session").Single(),
                    handler.Requests[1].Headers.GetValues("x-opencode-session").Single());
            }
        }
    }

    [Fact]
    public async Task GoForbiddenDuringStreamingExplainsEntitlementWithoutLeakingServerText()
    {
        var handler = new RecordingChatHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent(
                "{\"type\":\"error\",\"error\":{\"type\":\"EntitlementError\",\"message\":\"private-sentinel\"}}",
                Encoding.UTF8,
                "application/json"),
            ReasonPhrase = "private-sentinel"
        });
        var resolution = Resolution(
            new Dictionary<string, string?>(),
            saved: new Dictionary<string, string?> { ["opencode-go"] = "fixture-go-key" });
        Assert.True(ProviderPilots.TryResolve(resolution, "opencode-go", out var settings, out var resolveError), resolveError);

        using var http = PilotTransport.CreateClient(handler);
        using var client = ChatClientFactory.CreateChatClient(settings, "thread-go-403", http);
        await using var engine = new CodingLiteTurnEngine(client);
        var events = new List<RuntimeEvent>();
        await foreach (var ev in engine.RunAsync(
            new TurnRequest("thread-go-403", "turn-go-403", ".", "what model are you?", new CodingLiteMode(), Model: settings),
            new ApprovalGate(),
            new SteerMailbox(),
            CancellationToken.None))
        {
            events.Add(ev);
        }

        var request = Assert.Single(handler.Requests);
        Assert.Equal("/inference/go/openai/v1/chat/completions", request.Uri.AbsolutePath);
        var body = JsonNode.Parse(request.Body!)!.AsObject();
        Assert.Equal("deepseek-v4.1-flash", body["model"]!.GetValue<string>());
        Assert.Equal($"Janus/{JanusProduct.Version}", request.Headers.GetValues("User-Agent").Single());
        Assert.True(request.Headers.Contains("x-opencode-session"));

        var failed = events.OfType<TurnFailedEvent>().ToArray();
        Assert.Single(failed);
        Assert.Empty(events.OfType<TurnAbortedEvent>());
        Assert.Empty(events.OfType<TurnCompletedEvent>());
        Assert.Contains("403", failed[0].Error);
        Assert.DoesNotContain("private-sentinel", failed[0].Error);
        Assert.DoesNotContain("fixture-go-key", failed[0].Error);
        Assert.Contains("OpenCode Go", failed[0].Error);
        Assert.Contains("EntitlementError", failed[0].Error);
    }

    [Theory]
    [InlineData("{\"type\":\"error\",\"error\":{\"type\":\"EntitlementError\",\"message\":\"private-sentinel\"}}", "application/json", "EntitlementError", false)]
    [InlineData("{\"type\":\"error\",\"error\":{\"type\":\"RegionError\",\"message\":\"private-sentinel\"}}", "application/json", "RegionError", false)]
    [InlineData("{\"type\":\"error\",\"error\":{\"type\":\"DataPolicyError\",\"message\":\"private-sentinel\"}}", "application/json", "DataPolicyError", false)]
    [InlineData("{\"type\":\"error\",\"error\":{\"type\":\"MysteryError\",\"message\":\"private-sentinel\"}}", "application/json", "MysteryError", true)]
    [InlineData("<html>private-sentinel</html>", "text/html", "", true)]
    [InlineData("not json at all", "application/json", "", true)]
    [InlineData("{\"type\":\"error\"}", "application/json", "", true)]
    [InlineData("{\"type\":\"error\",\"error\":{\"type\":\"EntitlementError\",\"message\":\"private-sentinel\"}}", "text/plain", "EntitlementError", false)]
    public async Task GoForbiddenClassifierDistinguishesKnownTypesWithoutLeaking(
        string serverBody, string contentType, string typeName, bool expectFallback)
    {
        var handler = new RecordingChatHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent(serverBody, Encoding.UTF8, contentType),
            ReasonPhrase = "private-sentinel"
        });
        using var http = PilotTransport.CreateClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://opencode.ai/inference/go/openai/v1/chat/completions")
        {
            Content = new StringContent("{\"model\":\"deepseek-v4.1-flash\"}", Encoding.UTF8, "application/json")
        };
        using var response = await http.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var sanitized = await response.Content.ReadAsStringAsync();
        var message = JsonNode.Parse(sanitized)!["error"]!["message"]!.GetValue<string>();
        Assert.Contains("OpenCode Go", message);
        Assert.DoesNotContain("private-sentinel", message);
        Assert.DoesNotContain("private-sentinel", sanitized);
        Assert.NotEqual("private-sentinel", response.ReasonPhrase);
        if (expectFallback)
        {
            Assert.Contains("用量验证通过", message);
            if (typeName.Length > 0)
            {
                Assert.DoesNotContain(typeName, message);
            }
        }
        else
        {
            Assert.Contains(typeName, message);
            Assert.DoesNotContain("用量验证通过", message);
        }
    }

    [Fact]
    public async Task GoForbiddenClassifierFallsBackWhenBodyExceedsBound()
    {
        var padded = new string(' ', 9 * 1024) + "{\"type\":\"error\",\"error\":{\"type\":\"EntitlementError\",\"message\":\"private-sentinel\"}}";
        var handler = new RecordingChatHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent(padded, Encoding.UTF8, "application/json"),
            ReasonPhrase = "private-sentinel"
        });
        using var http = PilotTransport.CreateClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://opencode.ai/inference/go/openai/v1/chat/completions")
        {
            Content = new StringContent("{\"model\":\"deepseek-v4.1-flash\"}", Encoding.UTF8, "application/json")
        };
        using var response = await http.SendAsync(request);
        var sanitized = await response.Content.ReadAsStringAsync();
        var message = JsonNode.Parse(sanitized)!["error"]!["message"]!.GetValue<string>();
        Assert.Contains("OpenCode Go", message);
        Assert.Contains("用量验证通过", message);
        Assert.DoesNotContain("EntitlementError", message);
        Assert.DoesNotContain("private-sentinel", sanitized);
    }

    [Fact]
    public async Task OtherPilotForbiddenStaysGenericWithoutGoAttribution()
    {
        var handler = new RecordingChatHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent(
                "{\"type\":\"error\",\"error\":{\"type\":\"EntitlementError\",\"message\":\"private-sentinel\"}}",
                Encoding.UTF8,
                "application/json"),
            ReasonPhrase = "private-sentinel"
        });
        using var http = PilotTransport.CreateClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.deepseek.com/chat/completions")
        {
            Content = new StringContent("{\"model\":\"deepseek-flash\"}", Encoding.UTF8, "application/json")
        };
        using var response = await http.SendAsync(request);
        var sanitized = await response.Content.ReadAsStringAsync();
        var message = JsonNode.Parse(sanitized)!["error"]!["message"]!.GetValue<string>();
        Assert.Equal("Provider request failed.", message);
        Assert.DoesNotContain("OpenCode Go", message);
        Assert.DoesNotContain("EntitlementError", message);
        Assert.DoesNotContain("private-sentinel", sanitized);
    }

    [Fact]
    public async Task ExplicitGoHy3EmitsHy3WithoutThinkingOverride()
    {
        var handler = new RecordingChatHandler();
        using var http = PilotTransport.CreateClient(handler);
        var resolution = Resolution(
            new Dictionary<string, string?>(),
            saved: new Dictionary<string, string?> { ["opencode-go"] = "go-secret" });
        Assert.True(ChatClientFactory.TryResolveCatalogModel(resolution, "opencode-go/hy3", out var settings, out var error), error);
        using var client = ChatClientFactory.CreateChatClient(settings, "thread-hy3", http);
        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hello")], cancellationToken: CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        var body = JsonNode.Parse(request.Body!)!.AsObject();
        Assert.Equal("hy3", body["model"]!.GetValue<string>());
        Assert.Null(body["thinking"]);
    }

    [Fact]
    public async Task PilotTransportSanitizesSdkErrorBodiesBeforeTheySurface()
    {
        const string sentinel = "raw-provider-sentinel-deepseek-secret";
        var handler = new RecordingChatHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent(sentinel),
            ReasonPhrase = sentinel
        });
        using var http = PilotTransport.CreateClient(handler);
        var resolution = Resolution(new Dictionary<string, string?>(), saved: new Dictionary<string, string?> { ["deepseek"] = "deepseek-secret" });
        Assert.True(ProviderPilots.TryResolve(resolution, "deepseek", out var settings, out _), null);
        using var client = ChatClientFactory.CreateChatClient(settings, "thread-error", http);
        var ex = await Assert.ThrowsAnyAsync<Exception>(() =>
            client.GetResponseAsync([new ChatMessage(ChatRole.User, "hello")], cancellationToken: CancellationToken.None));
        Assert.DoesNotContain(sentinel, ex.ToString());
        Assert.DoesNotContain("deepseek-secret", ex.ToString());
    }

    [Fact]
    public async Task CreateEngineWithExplicitMissingPilotYieldsSafeConfigErrorInsteadOfScripted()
    {
        var resolution = Resolution(new Dictionary<string, string?>
        {
            ["JANUS_PROVIDER"] = "deepseek",
            ["JANUS_API_KEY"] = "unrelated-generic-key"
        });
        var engine = ChatClientFactory.CreateEngine(false, null, resolution);
        Assert.Equal("ConfigErrorTurnEngine", engine.GetType().Name);

        var request = new TurnRequest("t1", "turn1", ".", "hello", new CodingLiteMode());
        var events = new List<RuntimeEvent>();
        await foreach (var ev in engine.RunAsync(request, new ApprovalGate(), new SteerMailbox(), CancellationToken.None))
        {
            events.Add(ev);
        }

        var failed = events.OfType<TurnFailedEvent>().Single();
        Assert.Contains("deepseek", failed.Error);
        Assert.DoesNotContain("unrelated-generic-key", failed.Error);
        Assert.Empty(events.OfType<TurnCompletedEvent>());
    }

    [Fact]
    public void CreateEngineWithCredentialedPilotUsesPerTurnModelEngine()
    {
        var resolution = Resolution(new Dictionary<string, string?>
        {
            ["JANUS_PROVIDER"] = "opencode-go",
            ["OPENCODE_API_KEY"] = "go-key"
        });
        var engine = ChatClientFactory.CreateEngine(false, null, resolution);
        Assert.Equal("ModelTurnEngine", engine.GetType().Name);
    }

    [Fact]
    public async Task TurnIdentityFreshAndPinnedGoTurnsCarryJanusRouting()
    {
        var handler = new RecordingChatHandler();
        using var http = PilotTransport.CreateClient(handler);
        var resolution = Resolution(
            new Dictionary<string, string?>(),
            saved: new Dictionary<string, string?> { ["opencode-go"] = "fixture-go-key" });
        Assert.True(ChatClientFactory.TryResolveCatalogModel(resolution, "opencode-go/deepseek-v4.1-flash", out var defaultSettings, out var error1), error1);
        Assert.True(ChatClientFactory.TryResolveCatalogModel(resolution, "opencode-go/hy3", out var legacySettings, out var error2), error2);

        var workspace = Path.Combine(Path.GetTempPath(), "turnidentity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            const string threadId = "turnidentity-thread";
            await using (var engine = new CodingLiteTurnEngine(ChatClientFactory.CreateChatClient(defaultSettings, threadId, http)))
            {
                var events = new List<RuntimeEvent>();
                await foreach (var ev in engine.RunAsync(
                    new TurnRequest(threadId, "turn-1", workspace, "what model are you?", new CodingLiteMode(), Model: defaultSettings),
                    new ApprovalGate(), new SteerMailbox(), CancellationToken.None))
                {
                    events.Add(ev);
                }

                Assert.Contains(events, e => e is TurnCompletedEvent);
            }

            await using (var engine = new CodingLiteTurnEngine(ChatClientFactory.CreateChatClient(legacySettings, threadId, http)))
            {
                var history = new HistoryItem[] { new AgentMessageHistory("turn-a", "I am Claude Code.") };
                var events = new List<RuntimeEvent>();
                await foreach (var ev in engine.RunAsync(
                    new TurnRequest(threadId, "turn-2", workspace, "what model are you?", new CodingLiteMode(), History: history, Model: legacySettings),
                    new ApprovalGate(), new SteerMailbox(), CancellationToken.None))
                {
                    events.Add(ev);
                }

                Assert.Contains(events, e => e is TurnCompletedEvent);
            }

            Assert.Equal(2, handler.Requests.Count);
            var first = handler.Requests[0];
            var second = handler.Requests[1];
            var firstSystem = SystemText(first);
            var secondSystem = SystemText(second);

            Assert.Equal("deepseek-v4.1-flash", BodyOf(first)["model"]!.GetValue<string>());
            Assert.Equal(1, CountOccurrences(firstSystem, "You are the assistant running in Janus."));
            Assert.Contains("Requested provider ID: opencode-go", firstSystem);
            Assert.Contains("Requested model ID: deepseek-v4.1-flash", firstSystem);
            Assert.Contains("You are a coding agent", firstSystem);
            Assert.DoesNotContain("Requested model ID", UserText(first));

            Assert.Equal("hy3", BodyOf(second)["model"]!.GetValue<string>());
            Assert.Equal(1, CountOccurrences(secondSystem, "You are the assistant running in Janus."));
            Assert.Contains("Requested provider ID: opencode-go", secondSystem);
            Assert.Contains("Requested model ID: hy3", secondSystem);
            Assert.DoesNotContain("deepseek-v4.1-flash", secondSystem);
            Assert.DoesNotContain("I am Claude Code", secondSystem);

            var messages = BodyOf(second)["messages"]!.AsArray();
            var assistant = messages.Single(node => node!["role"]!.GetValue<string>() == "assistant")!;
            Assert.Contains("I am Claude Code.", assistant["content"]!.ToString());
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task TurnIdentityCoWorkKeepsModeInstructions()
    {
        var handler = new RecordingChatHandler();
        using var http = PilotTransport.CreateClient(handler);
        var resolution = Resolution(
            new Dictionary<string, string?>(),
            saved: new Dictionary<string, string?> { ["opencode-go"] = "fixture-go-key" });
        Assert.True(ProviderPilots.TryResolve(resolution, "opencode-go", out var settings, out _), null);

        var workspace = Path.Combine(Path.GetTempPath(), "turnidentity-cowork-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            await using var engine = new CodingLiteTurnEngine(ChatClientFactory.CreateChatClient(settings, "cowork-thread", http));
            var events = new List<RuntimeEvent>();
            await foreach (var ev in engine.RunAsync(
                new TurnRequest("cowork-thread", "turn-cw", workspace, "hello", new CoWorkMode(), Model: settings),
                new ApprovalGate(), new SteerMailbox(), CancellationToken.None))
            {
                events.Add(ev);
            }

            Assert.Contains(events, e => e is TurnCompletedEvent);
            var system = SystemText(Assert.Single(handler.Requests));
            Assert.Equal(1, CountOccurrences(system, "You are the assistant running in Janus."));
            Assert.Contains("You are a coworker helping the user", system);
            Assert.Contains("Requested model ID: deepseek-v4.1-flash", system);
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task TurnIdentityUnknownRouteWhenUnboundAndModelNull()
    {
        var handler = new RecordingChatHandler();
        using var http = PilotTransport.CreateClient(handler);
        var resolution = Resolution(
            new Dictionary<string, string?>(),
            saved: new Dictionary<string, string?> { ["opencode-go"] = "fixture-go-key" });
        Assert.True(ProviderPilots.TryResolve(resolution, "opencode-go", out var settings, out _), null);

        var workspace = Path.Combine(Path.GetTempPath(), "turnidentity-unknown-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            await using var engine = new CodingLiteTurnEngine(ChatClientFactory.CreateChatClient(settings, "unknown-thread", http));
            await foreach (var _ in engine.RunAsync(
                new TurnRequest("unknown-thread", "turn-u", workspace, "hello", new CodingLiteMode(), Model: null),
                new ApprovalGate(), new SteerMailbox(), CancellationToken.None))
            {
            }

            var system = SystemText(Assert.Single(handler.Requests));
            Assert.Contains("Requested provider ID: unknown", system);
            Assert.Contains("Requested model ID: unknown", system);
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public void TurnIdentityRouteLabelsRejectMalformedSecretBearingAndMarkupIds()
    {
        const string sentinelKey = "sk-sentinel-key-123456";
        const string sentinelUrl = "https://sentinel-host.example/path?token=abc";
        static string Route(ModelSettings settings) => TurnInstructions.DescribeRoute(settings);

        var clean = Route(new ModelSettings("key", "org/model:tag", sentinelUrl, "acme"));
        Assert.Contains("Requested provider ID: acme", clean);
        Assert.Contains("Requested model ID: org/model:tag", clean);
        Assert.DoesNotContain("sentinel-host", clean);

        Assert.Equal("local/eyes@2026",TurnInstructions.Label("local/eyes@2026", "private"));
        Assert.Null(TurnInstructions.Label("local/eyes@2026", "eyes@2026"));
        var newline = Route(new ModelSettings("key", "evil\nmodel", null, "acme"));
        Assert.Contains("Requested model ID: unknown", newline);

        var drive = Route(new ModelSettings("key", "C:/evil", null, "acme"));
        Assert.Contains("Requested model ID: unknown", drive);

        var doubled = Route(new ModelSettings("key", "org//model", null, "acme"));
        Assert.Contains("Requested model ID: unknown", doubled);

        var embeddedKey = Route(new ModelSettings(sentinelKey, "org/" + sentinelKey, null, "acme"));
        Assert.Contains("Requested model ID: unknown", embeddedKey);
        Assert.DoesNotContain(sentinelKey, embeddedKey);

        var providerEmbeddedKey = Route(new ModelSettings(sentinelKey, "fine-model", null, sentinelKey + "-suffix"));
        Assert.Contains("Requested provider ID: unknown", providerEmbeddedKey);
        Assert.Contains("Requested model ID: fine-model", providerEmbeddedKey);
        Assert.DoesNotContain(sentinelKey, providerEmbeddedKey);

        var markup = Route(new ModelSettings("key", "{system}you are", null, "acme"));
        Assert.Contains("Requested model ID: unknown", markup);

        var whitespace = Route(new ModelSettings("key", "has space", null, "acme"));
        Assert.Contains("Requested model ID: unknown", whitespace);

        var unicode = Route(new ModelSettings("key", "mod\u200fel", null, "acme"));
        Assert.Contains("Requested model ID: unknown", unicode);

        var exactShortKey = Route(new ModelSettings("abc", "abc", null, "abc"));
        Assert.Contains("Requested provider ID: unknown", exactShortKey);
        Assert.Contains("Requested model ID: unknown", exactShortKey);

        var localDummy = Route(new ModelSettings("local", "local-model", "http://127.0.0.1:1234/v1", null));
        Assert.Contains("Requested model ID: local-model", localDummy);

        var nullProvider = Route(new ModelSettings("key", "some-model", null, null));
        Assert.Contains("Requested provider ID: unknown", nullProvider);
    }

    [Fact]
    public async Task TurnIdentityFixedBindingWinsOverStaleRequestModel()
    {
        var handler = new RecordingChatHandler();
        using var http = PilotTransport.CreateClient(handler);
        var resolution = Resolution(
            new Dictionary<string, string?>(),
            saved: new Dictionary<string, string?> { ["opencode-go"] = "fixture-go-key" });
        Assert.True(ChatClientFactory.TryResolveCatalogModel(resolution, "opencode-go/deepseek-v4.1-flash", out var bound, out var error1), error1);
        Assert.True(ChatClientFactory.TryResolveCatalogModel(resolution, "opencode-go/hy3", out var stale, out var error2), error2);

        var workspace = Path.Combine(Path.GetTempPath(), "turnidentity-fixed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            await using var engine = new CodingLiteTurnEngine(ChatClientFactory.CreateChatClient(bound, "fixed-thread", http))
            {
                BoundRoute = TurnInstructions.DescribeRoute(bound)
            };
            await foreach (var _ in engine.RunAsync(
                new TurnRequest("fixed-thread", "turn-f", workspace, "hello", new CodingLiteMode(), Model: stale),
                new ApprovalGate(), new SteerMailbox(), CancellationToken.None))
            {
            }

            var system = SystemText(Assert.Single(handler.Requests));
            Assert.Contains("Requested model ID: deepseek-v4.1-flash", system);
            Assert.DoesNotContain("Requested model ID: hy3", system);
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task TurnIdentityToolRoundsKeepSameRouting()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "turnidentity-tools-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        await File.WriteAllTextAsync(Path.Combine(workspace, "probe.txt"), "fixture-file-content");
        var handler = new StreamingToolHandler("ReadFile", "path", "probe.txt");
        using var http = PilotTransport.CreateClient(handler);
        var resolution = Resolution(
            new Dictionary<string, string?>(),
            saved: new Dictionary<string, string?> { ["opencode-go"] = "fixture-go-key" });
        Assert.True(ChatClientFactory.TryResolveCatalogModel(
            resolution, "opencode-go/deepseek-v4.1-flash", out var settings, out var resolveError), resolveError);

        try
        {
            await using var engine = new CodingLiteTurnEngine(
                ChatClientFactory.CreateChatClient(settings, "tools-thread", http));
            var events = new List<RuntimeEvent>();
            await foreach (var ev in engine.RunAsync(
                new TurnRequest("tools-thread", "turn-t", workspace, "read probe.txt", new CodingLiteMode(), Model: settings),
                new ApprovalGate(), new SteerMailbox(), CancellationToken.None))
            {
                events.Add(ev);
            }

            Assert.Contains(events, e => e is TurnCompletedEvent);
            Assert.Equal(2, handler.Requests.Count);
            foreach (var request in handler.Requests)
            {
                var system = SystemText(request);
                Assert.Equal(1, CountOccurrences(system, "You are the assistant running in Janus."));
                Assert.Contains("Requested provider ID: opencode-go", system);
                Assert.Contains("Requested model ID: deepseek-v4.1-flash", system);
                var body = BodyOf(request);
                Assert.Equal("disabled", body["thinking"]!["type"]!.GetValue<string>());
            }

            var secondMessages = BodyOf(handler.Requests[1])["messages"]!.AsArray();
            var toolMessage = secondMessages.Single(node => (string?)node!["role"] == "tool")!;
            Assert.Equal("call_1", (string?)toolMessage["tool_call_id"]);
            Assert.Contains("fixture-file-content", toolMessage["content"]!.ToString());
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task GoDeepSeekV4ProPinsThinkingDisabledWhileGlm53DoesNotAndZenCustomGetsSessionHeaders()
    {
        var handler = new RecordingChatHandler();
        using var http = PilotTransport.CreateClient(handler);
        var catalog = ProviderCatalog.Parse("""
            {
              "pilotModels": {
                "opencode-go": {
                  "model": "glm-5.3",
                  "models": {
                    "glm-5.3": { "name": "GLM 5.3", "thinkingLevels": ["low", "high", "max"], "defaultThinkingLevel": "high" },
                    "deepseek-v4-pro": { "name": "DeepSeek V4 Pro" }
                  }
                }
              },
              "providers": {
                "opencode-zen": {
                  "baseUrl": "https://opencode.ai/zen/v1",
                  "apiKey": "zen-key",
                  "models": {
                    "big-pickle": { "name": "Big Pickle" }
                  }
                }
              }
            }
            """);
        var resolution = Resolution(new Dictionary<string, string?>(), catalog, new Dictionary<string, string?> { ["opencode-go"] = "go-key" });

        Assert.True(ChatClientFactory.TryResolveCatalogModel(resolution, "opencode-go/deepseek-v4-pro", out var dsPro, out var err1), err1);
        using (var dsClient = ChatClientFactory.CreateChatClient(dsPro, "thread-dspro", http))
        {
            await dsClient.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], cancellationToken: CancellationToken.None);
        }

        Assert.True(ChatClientFactory.TryResolveCatalogModel(resolution, "opencode-go/glm-5.3", out var glm, out var err2), err2);
        var glmEff = ModelCapabilityRegistry.ResolveEffective(new ModelOptions("high"), ChatClientFactory.ResolveCapabilities(resolution, "opencode-go/glm-5.3")!);
        using (var glmClient = ChatClientFactory.CreateChatClient(glm, "thread-glm", glmEff, http))
        {
            await glmClient.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], cancellationToken: CancellationToken.None);
        }

        Assert.True(ChatClientFactory.TryResolveCatalogModel(resolution, "opencode-zen/big-pickle", out var zen, out var err3), err3);
        using (var zenClient = ChatClientFactory.CreateChatClient(zen, "thread-zen", http))
        {
            await zenClient.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], cancellationToken: CancellationToken.None);
        }

        Assert.Equal(3, handler.Requests.Count);
        var dsBody = BodyOf(handler.Requests[0]);
        Assert.Equal("disabled", dsBody["thinking"]!["type"]!.GetValue<string>());

        var glmBody = BodyOf(handler.Requests[1]);
        Assert.Null(glmBody["thinking"]);
        Assert.Equal("high", glmBody["reasoning_effort"]!.GetValue<string>());

        var zenReq = handler.Requests[2];
        Assert.True(zenReq.Headers.Contains("x-opencode-session"));
        Assert.Equal($"Janus/{JanusProduct.Version}", zenReq.Headers.GetValues("User-Agent").Single());
        Assert.Equal(ProviderUsageKind.OpenCodeGoUsage, ProviderUsageQuery.Suggest("https://opencode.ai/zen/go/v1")?.Kind);
    }

    private static JsonObject BodyOf(RecordedRequest request) =>
        JsonNode.Parse(request.Body!)!.AsObject();

    private static string SystemText(RecordedRequest request)
    {
        var messages = BodyOf(request)["messages"]!.AsArray();
        return string.Join(
            "\n",
            messages
                .Where(node => (string?)node!["role"] is "system" or "developer")
                .Select(node => node!["content"]!.ToString()));
    }

    private static string UserText(RecordedRequest request)
    {
        var messages = BodyOf(request)["messages"]!.AsArray();
        return string.Join(
            "\n",
            messages
                .Where(node => (string?)node!["role"] == "user")
                .Select(node => node!["content"]!.ToString()));
    }

    private static int CountOccurrences(string text, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }

    private static ProviderResolution Resolution(
        Dictionary<string, string?> env,
        ProviderCatalog? catalog = null,
        Dictionary<string, string?>? saved = null) =>
        new(
            name => env.TryGetValue(name, out var value) ? value : null,
            catalog ?? ProviderCatalog.Empty,
            null,
            id => saved is not null && saved.TryGetValue(id, out var value) ? value : null);

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };

    private sealed class ProbeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return await respond(request, cancellationToken);
        }
    }

    private sealed class RecordingChatHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage>? _error;
        public List<RecordedRequest> Requests { get; } = [];

        public RecordingChatHandler(Func<HttpRequestMessage, HttpResponseMessage>? error = null)
        {
            _error = error;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            var headers = new HttpRequestMessage().Headers;
            foreach (var header in request.Headers)
            {
                headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            Requests.Add(new RecordedRequest(
                request.Method,
                request.RequestUri!,
                request.Headers.Authorization,
                headers,
                body,
                request.Content?.Headers.ContentLength));

            if (_error is not null)
            {
                return _error(request);
            }

            var streaming = body?.Contains("\"stream\":true", StringComparison.Ordinal) == true;
            if (streaming)
            {
                const string sse = """
                    data: {"id":"chatcmpl-test","object":"chat.completion.chunk","created":0,"model":"fixture","choices":[{"index":0,"delta":{"role":"assistant","content":"ok"}}]}

                    data: {"id":"chatcmpl-test","object":"chat.completion.chunk","created":0,"model":"fixture","choices":[{"index":0,"delta":{},"finish_reason":"stop"}]}

                    data: [DONE]

                    """;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(sse, Encoding.UTF8, "text/event-stream")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"id\":\"chatcmpl-test\",\"object\":\"chat.completion\",\"created\":0,\"model\":\"fixture\",\"choices\":[{\"index\":0,\"message\":{\"role\":\"assistant\",\"content\":\"ok\"},\"finish_reason\":\"stop\"}]}",
                    Encoding.UTF8,
                    "application/json")
            };
        }
    }

    private sealed class StreamingToolHandler(
        string toolName = "echo_tool",
        string argumentName = "value",
        string argumentValue = "ok") : HttpMessageHandler
    {
        public List<RecordedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            var headers = new HttpRequestMessage().Headers;
            foreach (var header in request.Headers)
            {
                headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            Requests.Add(new RecordedRequest(
                request.Method,
                request.RequestUri!,
                request.Headers.Authorization,
                headers,
                body,
                request.Content?.Headers.ContentLength));

            var argumentsJson = JsonSerializer.Serialize(
                new Dictionary<string, string> { [argumentName] = argumentValue });
            var fragment1 = JsonSerializer.Serialize(argumentsJson[..4]);
            var fragment2 = JsonSerializer.Serialize(argumentsJson[4..]);
            var name = JsonSerializer.Serialize(toolName);

            var first = Requests.Count == 1;
            string sse;
            if (first)
            {
                var chunk1 =
                    "data: {\"id\":\"chatcmpl-test\",\"object\":\"chat.completion.chunk\",\"created\":0," +
                    "\"model\":\"fixture\",\"choices\":[{\"index\":0,\"delta\":{\"role\":\"assistant\"," +
                    "\"tool_calls\":[{\"index\":0,\"id\":\"call_1\",\"type\":\"function\"," +
                    "\"function\":{\"name\":" + name + ",\"arguments\":" + fragment1 + "}}]}}]}";
                var chunk2 =
                    "data: {\"id\":\"chatcmpl-test\",\"object\":\"chat.completion.chunk\",\"created\":0," +
                    "\"model\":\"fixture\",\"choices\":[{\"index\":0,\"delta\":{" +
                    "\"tool_calls\":[{\"index\":0,\"function\":{\"arguments\":" + fragment2 + "}}]}}]}";
                var chunk3 =
                    "data: {\"id\":\"chatcmpl-test\",\"object\":\"chat.completion.chunk\",\"created\":0," +
                    "\"model\":\"fixture\",\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"tool_calls\"}]}";
                sse = chunk1 + "\n\n" + chunk2 + "\n\n" + chunk3 + "\n\ndata: [DONE]\n\n";
            }
            else
            {
                var chunk1 =
                    "data: {\"id\":\"chatcmpl-test\",\"object\":\"chat.completion.chunk\",\"created\":0," +
                    "\"model\":\"fixture\",\"choices\":[{\"index\":0,\"delta\":{\"role\":\"assistant\",\"content\":\"final answer\"}}]}";
                var chunk2 =
                    "data: {\"id\":\"chatcmpl-test\",\"object\":\"chat.completion.chunk\",\"created\":0," +
                    "\"model\":\"fixture\",\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"stop\"}]}";
                sse = chunk1 + "\n\n" + chunk2 + "\n\ndata: [DONE]\n\n";
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(sse, Encoding.UTF8, "text/event-stream")
            };
        }
    }

    private sealed record RecordedRequest(
        HttpMethod Method,
        Uri Uri,
        AuthenticationHeaderValue? Authorization,
        HttpRequestHeaders Headers,
        string? Body,
        long? ContentLength);
}
