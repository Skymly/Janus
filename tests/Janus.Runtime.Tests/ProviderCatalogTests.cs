using System.Text.Json;
using Janus.Runtime;

namespace Janus.Runtime.Tests;

public class ProviderCatalogTests
{
    [Fact]
    public void ParsesOpenCodeCompatibleProviderBlock()
    {
        var catalog = ProviderCatalog.Parse("""
            {
              "model": "lmstudio/google/gemma-4-26b-a4b",
              "provider": {
                "lmstudio": {
                  "npm": "@ai-sdk/openai-compatible",
                  "name": "LM Studio",
                  "options": {
                    "baseURL": "http://127.0.0.1:1234/v1",
                    "apiKey": "lm-studio"
                  },
                  "models": {
                    "google/gemma-4-26b-a4b": { "name": "Gemma local" }
                  }
                }
              }
            }
            """);

        var settings = ChatClientFactory.Resolve(ProviderResolution.Isolated(new Dictionary<string, string?>(), catalog));
        Assert.Equal("lmstudio", settings!.ProviderId);
        Assert.Equal("lm-studio", settings.ApiKey);
        Assert.Equal("google/gemma-4-26b-a4b", settings.Model);
        Assert.Equal("http://127.0.0.1:1234/v1", settings.BaseUrl);
        Assert.Equal("LM Studio", catalog.Providers["lmstudio"].Name);
        Assert.Equal("Gemma local", catalog.Providers["lmstudio"].Models["google/gemma-4-26b-a4b"].Name);
    }

    [Fact]
    public void ParsesOpenCodeV2ProvidersSettingsAndComments()
    {
        var catalog = ProviderCatalog.Parse("""
            {
              // OpenCode v2
              "providers": {
                "acme": {
                  "name": "Acme",
                  "env": ["ACME_API_KEY"],
                  "settings": { "baseURL": "https://llm.acme.example/v1" },
                  "models": { "qwen3-coder": { "name": "Qwen 3 Coder" } }
                }
              },
              "model": "acme/qwen3-coder",
            }
            """);
        var env = new Dictionary<string, string?> { ["ACME_API_KEY"] = "sk-acme" };
        var settings = ChatClientFactory.Resolve(ProviderResolution.Isolated(env, catalog));
        Assert.Equal("acme", settings!.ProviderId);
        Assert.Equal("sk-acme", settings.ApiKey);
        Assert.Equal("qwen3-coder", settings.Model);
        Assert.Equal("https://llm.acme.example/v1", settings.BaseUrl);
    }

    [Fact]
    public void ParsesCcSwitchStyleArrayAndEnvKey()
    {
        var catalog = ProviderCatalog.Parse("""
            {
              "activeProvider": "ccswitch",
              "providers": [
                {
                  "id": "ccswitch",
                  "name": "CC Switch",
                  "base_url": "https://api.ccswitch.example/v1",
                  "env_key": "CCSWITCH_API_KEY",
                  "model": "gpt-4.1-mini"
                }
              ]
            }
            """);
        var env = new Dictionary<string, string?> { ["CCSWITCH_API_KEY"] = "sk-cc" };
        var settings = ChatClientFactory.Resolve(ProviderResolution.Isolated(env, catalog));
        Assert.Equal("ccswitch", settings!.ProviderId);
        Assert.Equal("sk-cc", settings.ApiKey);
        Assert.Equal("gpt-4.1-mini", settings.Model);
        Assert.Equal("https://api.ccswitch.example/v1", settings.BaseUrl);
    }

    [Fact]
    public void NamedProviderOverridesMiniMax()
    {
        var catalog = LmStudioCatalog();
        var env = new Dictionary<string, string?>
        {
            ["JANUS_PROVIDER"] = "lmstudio",
            ["MiniMax"] = "should-not-win"
        };
        var settings = ChatClientFactory.Resolve(ProviderResolution.Isolated(env, catalog));
        Assert.Equal("lmstudio", settings!.ProviderId);
        Assert.Equal("qwen-local", settings.Model);
        Assert.Equal("http://127.0.0.1:1234/v1", settings.BaseUrl);
        Assert.Equal(ChatClientFactory.LocalApiKey, settings.ApiKey);
    }

    [Fact]
    public void ActiveCatalogProviderOverridesMiniMax()
    {
        var catalog = ProviderCatalog.Parse("""
            {
              "activeProvider": "lmstudio",
              "providers": {
                "lmstudio": {
                  "baseUrl": "http://127.0.0.1:1234/v1",
                  "model": "qwen-local"
                }
              }
            }
            """);
        var env = new Dictionary<string, string?> { ["MiniMax"] = "should-not-win" };
        var settings = ChatClientFactory.Resolve(ProviderResolution.Isolated(env, catalog));
        Assert.Equal("lmstudio", settings!.ProviderId);
        Assert.Equal("qwen-local", settings.Model);
    }

    [Fact]
    public void MiniMaxStillWinsWithoutCatalog()
    {
        var env = new Dictionary<string, string?> { ["MiniMax"] = "sk-minimax" };
        var settings = ChatClientFactory.Resolve(ProviderResolution.Isolated(env, ProviderCatalog.Empty));
        Assert.Equal("minimax", settings!.ProviderId);
        Assert.Equal("sk-minimax", settings.ApiKey);
        Assert.Equal(ChatClientFactory.MiniMaxModel, settings.Model);
        Assert.Equal(ChatClientFactory.MiniMaxBaseUrl, settings.BaseUrl);
    }

    [Fact]
    public void OpenAiKeyWithoutCatalogKeepsLegacyDefaults()
    {
        var env = new Dictionary<string, string?> { ["JANUS_API_KEY"] = "sk-openai" };
        var settings = ChatClientFactory.Resolve(ProviderResolution.Isolated(env, ProviderCatalog.Empty));
        Assert.Null(settings!.ProviderId);
        Assert.Equal("sk-openai", settings.ApiKey);
        Assert.Equal("gpt-4.1-mini", settings.Model);
        Assert.Null(settings.BaseUrl);
    }

    [Fact]
    public void EnvModelAndBaseOverrideCatalog()
    {
        var env = new Dictionary<string, string?>
        {
            ["JANUS_PROVIDER"] = "lmstudio",
            ["JANUS_MODEL"] = "other-model",
            ["JANUS_BASE_URL"] = "http://127.0.0.1:5678/v1",
            ["JANUS_API_KEY"] = "override-key"
        };
        var settings = ChatClientFactory.Resolve(ProviderResolution.Isolated(env, LmStudioCatalog()));
        Assert.Equal("other-model", settings!.Model);
        Assert.Equal("http://127.0.0.1:5678/v1", settings.BaseUrl);
        Assert.Equal(ChatClientFactory.LocalApiKey, settings.ApiKey);
    }

    [Fact]
    public void ExpandsEnvPlaceholderInApiKey()
    {
        var catalog = ProviderCatalog.Parse("""
            {
              "model": "acme/qwen",
              "providers": {
                "acme": {
                  "baseUrl": "https://llm.acme.example/v1",
                  "apiKey": "{env:ACME_API_KEY}",
                  "model": "qwen"
                }
              }
            }
            """);
        var env = new Dictionary<string, string?> { ["ACME_API_KEY"] = "from-env" };
        var settings = ChatClientFactory.Resolve(ProviderResolution.Isolated(env, catalog));
        Assert.Equal("from-env", settings!.ApiKey);
    }

    [Fact]
    public void LoopbackBaseUrlDoesNotNeedAKey()
    {
        var env = new Dictionary<string, string?>
        {
            ["JANUS_BASE_URL"] = "http://127.0.0.1:1234/v1",
            ["JANUS_MODEL"] = "qwen-local"
        };
        var settings = ChatClientFactory.Resolve(ProviderResolution.Isolated(env, ProviderCatalog.Empty));
        Assert.Equal(ChatClientFactory.LocalApiKey, settings!.ApiKey);
        Assert.Equal("qwen-local", settings.Model);
        Assert.Equal("http://127.0.0.1:1234/v1", settings.BaseUrl);
    }

    [Fact]
    public void DiscoversModelWhenCatalogOmitsIt()
    {
        var catalog = ProviderCatalog.Parse("""
            {
              "activeProvider": "lmstudio",
              "providers": {
                "lmstudio": { "baseUrl": "http://127.0.0.1:1234/v1" }
              }
            }
            """);
        var resolution = new ProviderResolution(
            _ => null,
            catalog,
            baseUrl => baseUrl == "http://127.0.0.1:1234/v1" ? "discovered-model" : null);
        var settings = ChatClientFactory.Resolve(resolution);
        Assert.Equal("discovered-model", settings!.Model);
        Assert.Equal(ChatClientFactory.LocalApiKey, settings.ApiKey);
    }

    [Fact]
    public void MissingCatalogFileIsEmpty()
    {
        var path = Path.Combine(Path.GetTempPath(), "janus-missing-providers-" + Guid.NewGuid().ToString("N") + ".json");
        Assert.False(File.Exists(path));
        Assert.Empty(ProviderCatalog.Load(path).Providers);
    }

    [Fact]
    public void ResolvePathPrefersJanusProvidersPath()
    {
        var path = ProviderCatalog.ResolvePath(name => name == "JANUS_PROVIDERS_PATH" ? @"D:\custom\providers.json" : null);
        Assert.Equal(@"D:\custom\providers.json", path);
    }

    [Fact]
    public void SingleCatalogProviderIsUsedWithoutActiveFlag()
    {
        var catalog = ProviderCatalog.Parse("""
            {
              "providers": {
                "lmstudio": {
                  "baseUrl": "http://127.0.0.1:1234/v1",
                  "model": "qwen-local"
                }
              }
            }
            """);
        var settings = ChatClientFactory.Resolve(ProviderResolution.Isolated(new Dictionary<string, string?>(), catalog));
        Assert.Equal("lmstudio", settings!.ProviderId);
        Assert.Equal("qwen-local", settings.Model);
    }

    [Fact]
    public void UnknownJanusProviderFallsThroughToMiniMax()
    {
        var catalog = LmStudioCatalog();
        var env = new Dictionary<string, string?>
        {
            ["JANUS_PROVIDER"] = "missing",
            ["MiniMax"] = "sk-minimax"
        };
        var settings = ChatClientFactory.Resolve(ProviderResolution.Isolated(env, catalog));
        Assert.Equal("minimax", settings!.ProviderId);
        Assert.Equal("sk-minimax", settings.ApiKey);
    }

    [Fact]
    public void NamedProviderDoesNotTakeAnotherProvidersModelPrefix()
    {
        var catalog = ProviderCatalog.Parse("""
            {
              "model": "acme/qwen",
              "providers": {
                "lmstudio": {
                  "baseUrl": "http://127.0.0.1:1234/v1",
                  "model": "qwen-local"
                },
                "acme": {
                  "baseUrl": "https://llm.acme.example/v1",
                  "model": "qwen"
                }
              }
            }
            """);
        var env = new Dictionary<string, string?> { ["JANUS_PROVIDER"] = "lmstudio" };
        var settings = ChatClientFactory.Resolve(ProviderResolution.Isolated(env, catalog));
        Assert.Equal("lmstudio", settings!.ProviderId);
        Assert.Equal("qwen-local", settings.Model);
    }

    [Fact]
    public void PrivateLanUrlIsNotLoopbackAndDoesNotGetDummyKey()
    {
        Assert.False(ProviderCatalog.IsLoopback("http://192.168.1.10:1234/v1"));
        Assert.False(ProviderCatalog.IsLoopback("http://10.0.0.8/v1"));
        Assert.False(ProviderCatalog.IsLoopback("http://gateway.local/v1"));
        Assert.True(ProviderCatalog.IsLoopback("http://127.0.0.1:1234/v1"));
        Assert.True(ProviderCatalog.IsLoopback("http://localhost:1234/v1"));
        var catalog = ProviderCatalog.Parse("""
            {
              "activeProvider": "lan",
              "providers": {
                "lan": {
                  "baseUrl": "http://192.168.1.10:1234/v1",
                  "model": "qwen"
                }
              }
            }
            """);
        var env = new Dictionary<string, string?> { ["MiniMax"] = "sk-minimax" };
        Assert.Null(ChatClientFactory.Resolve(ProviderResolution.Isolated(env, catalog)));
    }

    [Fact]
    public void RemoteProviderWithoutKeyDoesNotFallThroughToMiniMax()
    {
        var catalog = ProviderCatalog.Parse("""
            {
              "activeProvider": "acme",
              "providers": {
                "acme": {
                  "baseUrl": "https://llm.acme.example/v1",
                  "model": "qwen"
                }
              }
            }
            """);
        var env = new Dictionary<string, string?> { ["MiniMax"] = "sk-minimax" };
        Assert.Null(ChatClientFactory.Resolve(ProviderResolution.Isolated(env, catalog)));
    }

    [Fact]
    public void CatalogProviderDoesNotReceiveJanusApiKey()
    {
        var catalog = ProviderCatalog.Parse("""
            {
              "model": "acme/qwen",
              "providers": {
                "acme": {
                  "baseUrl": "https://llm.acme.example/v1",
                  "apiKey": "provider-key",
                  "model": "qwen"
                }
              }
            }
            """);
        var env = new Dictionary<string, string?>
        {
            ["JANUS_API_KEY"] = "sk-env",
            ["OPENAI_API_KEY"] = "sk-openai"
        };
        var settings = ChatClientFactory.Resolve(ProviderResolution.Isolated(env, catalog));
        Assert.Equal("provider-key", settings!.ApiKey);
        Assert.Equal("https://llm.acme.example/v1", settings.BaseUrl);
    }

    [Fact]
    public void RemoteCatalogWithoutItsOwnKeyDoesNotFallBackToJanusApiKey()
    {
        var catalog = ProviderCatalog.Parse("""
            {
              "model": "acme/qwen",
              "providers": {
                "acme": {
                  "baseUrl": "https://llm.acme.example/v1",
                  "model": "qwen"
                }
              }
            }
            """);
        var env = new Dictionary<string, string?> { ["JANUS_API_KEY"] = "sk-env" };
        Assert.Null(ChatClientFactory.Resolve(ProviderResolution.Isolated(env, catalog)));
    }

    [Fact]
    public void EnvPlaceholderMustBeTheWholeValue()
    {
        var catalog = ProviderCatalog.Parse("""
            {
              "providers": {
                "acme": {
                  "baseUrl": "https://llm.acme.example/v1",
                  "apiKey": "prefix-{env:ACME_API_KEY}",
                  "model": "qwen"
                }
              }
            }
            """);
        var env = new Dictionary<string, string?> { ["ACME_API_KEY"] = "from-env" };
        var settings = ChatClientFactory.Resolve(ProviderResolution.Isolated(env, catalog));
        Assert.Equal("prefix-{env:ACME_API_KEY}", settings!.ApiKey);
    }

    [Fact]
    public void LoopbackRejectsUserInfoAndDottedLookalikes()
    {
        Assert.False(ProviderCatalog.IsLoopback("http://evil.example@127.0.0.1/v1"));
        Assert.False(ProviderCatalog.IsLoopback("http://127.0.0.1.evil.example/v1"));
        Assert.False(ProviderCatalog.IsLoopback("http://localhost.evil.example/v1"));
        Assert.True(ProviderCatalog.IsLoopback("http://127.0.0.1:1234/v1"));
        Assert.True(ProviderCatalog.IsLoopback("http://localhost/v1"));
    }

    [Fact]
    public void SavingLegacyProviderPreservesUneditedPropertiesAndUsesModelMetadata()
    {
        using var file = new CatalogTestFile("""
            {
              "model": "Example/vendor/model",
              "extra": true,
              "provider": [
                {
                  "name": "Example",
                  "options": { "baseURL": "https://old.example/v1", "apiKey": "test-key", "extra": true },
                  "models": {
                    "vendor/model": {
                      "name": "Old model name",
                      "reasoning_levels": ["none", "high"],
                      "context_window": 64000,
                      "fast": { "service_tier": "priority", "extra": true },
                      "extra": true
                    }
                  }
                },
                { "id": "untouched", "models": { "original": "Untouched" } }
              ]
            }
            """);
        var original = ProviderCatalog.Load(file.Path).Providers["Example"];
        var model = original.Models["vendor/model"];
        var edited = original with
        {
            Name = "Edited provider",
            BaseUrl = "https://new.example/v1",
            Website = "https://new.example/",
            Notes = "For local testing",
            Models = new Dictionary<string, ProviderModel>
            {
                [model.Id] = model with
                {
                    Name = "Edited model",
                    Capabilities = model.Capabilities! with
                    {
                        ContextWindows = [new ContextWindowOption(128000, "128K")]
                    }
                }
            }
        };

        ProviderCatalog.SaveProvider(edited, original, file.Path);

        var reread = ProviderCatalog.Load(file.Path);
        var provider = reread.Providers["Example"];
        Assert.Equal("Edited provider", provider.Name);
        Assert.Equal(edited.BaseUrl, provider.BaseUrl);
        Assert.Equal(edited.Website, provider.Website);
        Assert.Equal(edited.Notes, provider.Notes);
        Assert.Equal("test-key", provider.ApiKey);
        var resolution = ProviderResolution.Isolated(new Dictionary<string, string?>(), reread);
        var descriptor = Assert.Single(ChatClientFactory.ListModelDescriptors(resolution), item => item.ProviderId == "Example");
        Assert.Equal("Edited model", descriptor.DisplayName);
        Assert.Equal(128000, descriptor.Capabilities.DefaultContextWindowTokens);
        Assert.Equal(["none", "high"], descriptor.Capabilities.ThinkingLevels);
        Assert.Equal(FastWireKind.ServiceTierPriority, descriptor.Capabilities.FastWire);
        Assert.Equal(128000, ChatClientFactory.ResolveCapabilities(resolution, null)?.DefaultContextWindowTokens);

        using var document = JsonDocument.Parse(File.ReadAllText(file.Path));
        var root = document.RootElement;
        Assert.True(root.GetProperty("extra").GetBoolean());
        var raw = root.GetProperty("provider")[0];
        Assert.Equal("Example", raw.GetProperty("id").GetString());
        var options = raw.GetProperty("options");
        Assert.True(options.GetProperty("extra").GetBoolean());
        Assert.False(options.TryGetProperty("baseURL", out _));
        var rawModel = raw.GetProperty("models").GetProperty(model.Id);
        Assert.True(rawModel.GetProperty("extra").GetBoolean());
        Assert.True(rawModel.GetProperty("fast").GetProperty("extra").GetBoolean());
        Assert.False(rawModel.TryGetProperty("context_window", out _));
        Assert.Equal("Untouched", root.GetProperty("provider")[1].GetProperty("models").GetProperty("original").GetString());
    }

    [Fact]
    public void SavingProviderRejectsDuplicateAndStaleDrafts()
    {
        using var file = new CatalogTestFile();
        var initial = new ProviderDefinition("example", "Example", "https://example.test/v1", null, [], null,
            new Dictionary<string, ProviderModel> { ["model"] = new ProviderModel("model", "Model") })
        {
            LocalCredentialId = Guid.NewGuid().ToString("N")
        };
        ProviderCatalog.SaveProvider(initial, null, file.Path);
        var original = ProviderCatalog.Load(file.Path).Providers["example"];
        var parallel = ProviderCatalog.Load(file.Path).Providers["example"];

        Assert.Equal(initial.LocalCredentialId, original.LocalCredentialId);
        Assert.Null(original.ApiKey);
        Assert.Throws<InvalidOperationException>(() => ProviderCatalog.SaveProvider(initial, null, file.Path));
        ProviderCatalog.SaveProvider(original with { Name = "Newer edit" }, original, file.Path);
        Assert.Throws<InvalidOperationException>(() => ProviderCatalog.SaveProvider(parallel with { Notes = "Stale" }, parallel, file.Path));
        Assert.Throws<InvalidOperationException>(() => ProviderCatalog.RemoveProvider(parallel, file.Path));
        Assert.Equal("Newer edit", ProviderCatalog.Load(file.Path).Providers["example"].Name);
    }

    [Fact]
    public void RemovingModelsAndProvidersClearsReferencesToRemovedEntries()
    {
        using var file = new CatalogTestFile("""
            {
              "model": "example/vendor/old",
              "active_provider": "EXAMPLE",
              "providers": {
                "example": {
                  "model": "vendor/old",
                  "models": { "vendor/old": "Old", "vendor/new": "New" }
                },
                "other": { "models": { "other": "Other" } }
              }
            }
            """);
        var original = ProviderCatalog.Load(file.Path).Providers["example"];
        var model = original.Models["vendor/new"];
        ProviderCatalog.SaveProvider(original with { Models = new Dictionary<string, ProviderModel> { [model.Id] = model } }, original, file.Path);

        var updated = ProviderCatalog.Load(file.Path);
        Assert.Equal("example/vendor/new", updated.Model);
        Assert.Equal("vendor/new", updated.Providers["example"].DefaultModel);

        ProviderCatalog.RemoveProvider(updated.Providers["example"], file.Path);

        var removed = ProviderCatalog.Load(file.Path);
        Assert.Null(removed.Model);
        Assert.Null(removed.ActiveProvider);
        Assert.Equal("other", Assert.Single(removed.Providers).Key);
    }

    [Fact]
    public void RefusesToOverwriteInvalidCatalog()
    {
        const string malformed = "{\"providers\":true}";
        using var file = new CatalogTestFile(malformed);
        var provider = new ProviderDefinition("example", null, "https://example.test/v1", null, [], null,
            new Dictionary<string, ProviderModel>());

        Assert.Throws<JsonException>(() => ProviderCatalog.SaveProvider(provider, null, file.Path));
        Assert.Equal(malformed, File.ReadAllText(file.Path));
    }

    [Fact]
    public void SavingUnchangedProviderLeavesExistingFileUntouched()
    {
        const string originalText = "{\n // Local note\n \"provider\": { \"example\": { \"name\": \"Example\" } },\n}";
        using var file = new CatalogTestFile(originalText);
        var original = ProviderCatalog.Load(file.Path).Providers["example"];

        ProviderCatalog.SaveProvider(original, original, file.Path);

        Assert.Equal(originalText, File.ReadAllText(file.Path));
    }

    [Fact]
    public void CustomUsageSettingsRoundTripAndCanBeRemoved()
    {
        using var file = new CatalogTestFile("""
            {
              "provider": [
                { "id": "example", "base_url": "https://example.test/v1", "models": { "model": "Original" } },
                { "id": "other", "usage": { "kind": "disabled" } }
              ]
            }
            """);
        var original = ProviderCatalog.Load(file.Path).Providers["example"];
        var usage = new ProviderUsageOptions(ProviderUsageKind.Custom,
            Url: "https://example.test/account/usage", EnvName: "EXAMPLE_USAGE_KEY",
            LocalCredentialId: Guid.NewGuid().ToString("N"),
            Fields: [new("余额", "/data/remaining", "USD"), new("请求数", "/stats/0/used")]);

        ProviderCatalog.SaveProvider(original with { Usage = usage }, original, file.Path);

        var saved = ProviderCatalog.Load(file.Path);
        var example = saved.Providers["example"];
        var loadedUsage = Assert.IsType<ProviderUsageOptions>(example.Usage);
        Assert.Equal(usage.Kind, loadedUsage.Kind);
        Assert.Equal(usage.Url, loadedUsage.Url);
        Assert.Equal(usage.EnvName, loadedUsage.EnvName);
        Assert.Equal(usage.LocalCredentialId, loadedUsage.LocalCredentialId);
        Assert.Equal<ProviderUsageField>(usage.Fields!, loadedUsage.Fields!);
        Assert.Equal(ProviderUsageKind.Disabled, saved.Providers["other"].Usage?.Kind);
        using (var document = JsonDocument.Parse(File.ReadAllText(file.Path)))
        {
            var raw = document.RootElement.GetProperty("provider")[0];
            Assert.Equal(original.BaseUrl, raw.GetProperty("base_url").GetString());
            Assert.Equal("custom", raw.GetProperty("usage").GetProperty("kind").GetString());
            Assert.False(raw.GetProperty("usage").TryGetProperty("apiKey", out _));
        }

        ProviderCatalog.SaveProvider(example with { Usage = null }, example, file.Path);

        var cleared = ProviderCatalog.Load(file.Path);
        Assert.Null(cleared.Providers["example"].Usage);
        Assert.Equal("Original", cleared.Providers["example"].Models["model"].Name);
        Assert.Equal(ProviderUsageKind.Disabled, cleared.Providers["other"].Usage?.Kind);
        using var rewritten = JsonDocument.Parse(File.ReadAllText(file.Path));
        Assert.False(rewritten.RootElement.GetProperty("provider")[0].TryGetProperty("usage", out _));
    }

    [Fact]
    public void DisabledUsageSettingSurvivesSavingAnAutomaticallyRecognizedProvider()
    {
        using var file = new CatalogTestFile();
        var definition = new ProviderDefinition("my-deepseek", null, "https://api.deepseek.com/v1", null, [], null,
            new Dictionary<string, ProviderModel>())
        {
            Usage = new ProviderUsageOptions(ProviderUsageKind.Disabled)
        };
        Assert.Equal(ProviderUsageKind.DeepSeekBalance, ProviderUsageQuery.Suggest(definition.BaseUrl)?.Kind);

        ProviderCatalog.SaveProvider(definition, null, file.Path);

        var saved = Assert.IsType<ProviderUsageOptions>(ProviderCatalog.Load(file.Path).Providers[definition.Id].Usage);
        Assert.Equal(ProviderUsageKind.Disabled, saved.Kind);
        Assert.False(ProviderUsageQuery.TryGetEndpoint(saved, out _));
    }

    [Fact]
    public void BuiltInThinkingDefaultsUpdateAndClearOneModelAtATimeWithoutChangingProviderEntries()
    {
        const string openAiModel = "openai/gpt-5.4-mini";
        const string goModel = "opencode-go/hy3";
        const string originalJson = """
            {
              "model": "custom/vendor/model",
              "active_provider": "custom",
              "extra": true,
              "provider": [
                { "id": "custom", "models": { "vendor/model": { "name": "Custom", "extra": true } }, "usage": { "kind": "disabled" } }
              ]
            }
            """;
        using var file = new CatalogTestFile(originalJson);
        var env = new Dictionary<string, string?>
        {
            ["JANUS_PROVIDER"] = "openai",
            ["OPENAI_API_KEY"] = "test-openai",
            ["OPENCODE_API_KEY"] = "test-opencode"
        };

        ProviderCatalog.SavePilotThinkingDefault(openAiModel, " HIGH ", file.Path);
        ProviderCatalog.SavePilotThinkingDefault(goModel, "low", file.Path);
        ProviderCatalog.SavePilotThinkingDefault(openAiModel, "medium", file.Path);

        var saved = ProviderCatalog.Load(file.Path);
        Assert.Equal("medium", saved.PilotThinkingDefaults[openAiModel]);
        Assert.Equal("low", saved.PilotThinkingDefaults[goModel]);
        var resolution = ProviderResolution.Isolated(env, saved);
        Assert.Equal("medium", ChatClientFactory.ResolveCapabilities(resolution, null)?.DefaultThinkingLevel);
        Assert.Equal("low", ChatClientFactory.ResolveCapabilities(resolution, goModel)?.DefaultThinkingLevel);
        Assert.Contains(ChatClientFactory.ListModelDescriptors(resolution),
            item => item.Id == openAiModel && item.Capabilities.DefaultThinkingLevel == "medium");

        ProviderCatalog.SavePilotThinkingDefault(openAiModel, null, file.Path);

        var partial = ProviderCatalog.Load(file.Path);
        Assert.Equal(goModel, Assert.Single(partial.PilotThinkingDefaults).Key);
        Assert.Equal("none", ChatClientFactory.ResolveCapabilities(ProviderResolution.Isolated(env, partial), null)?.DefaultThinkingLevel);

        ProviderCatalog.SavePilotThinkingDefault(goModel, null, file.Path);

        using var before = JsonDocument.Parse(originalJson);
        using var after = JsonDocument.Parse(File.ReadAllText(file.Path));
        Assert.True(JsonElement.DeepEquals(before.RootElement, after.RootElement));
    }

    [Theory]
    [InlineData("openai/unknown", "low")]
    [InlineData("openai/gpt-5.4-mini", "xhigh")]
    [InlineData("opencode-go/deepseek-v4.1-flash", "medium")]
    public void UnsupportedBuiltInThinkingDefaultDoesNotChangeFile(string modelId, string level)
    {
        const string originalJson = "{\"providers\":{\"custom\":{\"models\":{\"model\":\"Example\"}}}}";
        using var file = new CatalogTestFile(originalJson);

        Assert.Throws<ArgumentException>(() => ProviderCatalog.SavePilotThinkingDefault(modelId, level, file.Path));
        Assert.Equal(originalJson, File.ReadAllText(file.Path));
    }

    [Fact]
    public void PilotModelsCatalogRoundTripsAndExposesCustomPilotModelsAndCapabilities()
    {
        const string originalJson = """
            {
              "extra": true,
              "providers": {
                "acme": { "models": { "m1": "M1" } }
              }
            }
            """;
        using var file = new CatalogTestFile(originalJson);
        var models = new Dictionary<string, ProviderModel>(StringComparer.OrdinalIgnoreCase)
        {
            ["glm-5.3"] = new("glm-5.3", "GLM 5.3", new ModelCapabilityOverrides(
                ThinkingLevels: ["low", "high", "max"],
                DefaultThinkingLevel: "high",
                DefaultContextWindowTokens: 1_000_000,
                ContextWindows: [new ContextWindowOption(1_000_000, "1M")])),
            ["kimi-k3.1-pro"] = new("kimi-k3.1-pro", "Kimi K3.1 Pro", new ModelCapabilityOverrides(
                ThinkingLevels: ["low", "high", "max"],
                DefaultContextWindowTokens: 1_048_576,
                ContextWindows: [new ContextWindowOption(1_048_576, "1M")]))
        };

        ProviderCatalog.SavePilotCatalog("opencode-go", "glm-5.3", models, file.Path);

        var loaded = ProviderCatalog.Load(file.Path);
        Assert.True(loaded.PilotCatalogs.TryGetValue("opencode-go", out var savedGo));
        Assert.Equal("glm-5.3", savedGo!.DefaultModel);
        Assert.Equal(["glm-5.3", "kimi-k3.1-pro"], savedGo.Models.Keys.OrderBy(x => x).ToArray());

        var resolution = ProviderResolution.Isolated(
            new Dictionary<string, string?> { ["OPENCODE_API_KEY"] = "go-key", ["JANUS_PROVIDER"] = "opencode-go" },
            loaded);

        Assert.Equal(["acme/m1", "opencode-go/glm-5.3", "opencode-go/kimi-k3.1-pro"],
            ChatClientFactory.ListModelIds(resolution));

        var descriptors = ChatClientFactory.ListModelDescriptors(resolution);
        var glm = descriptors.Single(d => d.Id == "opencode-go/glm-5.3");
        Assert.Equal("GLM 5.3", glm.DisplayName);
        Assert.True(glm.IsDefault);
        Assert.Equal(["low", "high", "max"], glm.Capabilities.ThinkingLevels);
        Assert.Equal("high", glm.Capabilities.DefaultThinkingLevel);
        Assert.Equal(1_000_000, glm.Capabilities.DefaultContextWindowTokens);

        Assert.True(ChatClientFactory.TryResolveCatalogModel(resolution, "opencode-go/kimi-k3.1-pro", out var kimiSettings, out var err), err);
        Assert.Equal("kimi-k3.1-pro", kimiSettings!.Model);
        Assert.True(kimiSettings.IsPilot);

        ProviderCatalog.SavePilotCatalog("opencode-go", null, null, file.Path);
        using var before = JsonDocument.Parse(originalJson);
        using var after = JsonDocument.Parse(File.ReadAllText(file.Path));
        Assert.True(JsonElement.DeepEquals(before.RootElement, after.RootElement));
    }

    [Fact]
    public void SavingAndClearingPilotUsagePreservesPilotModelsAndOriginalFormatting()
    {
        const string originalJson = """
            {
              "extra": 42,
              "providers": {
                "acme": { "models": { "m1": "M1" } }
              }
            }
            """;
        using var file = new CatalogTestFile(originalJson);

        var customUsage = new ProviderUsageOptions(
            ProviderUsageKind.Custom,
            "https://usage.example.com/v1/quota",
            EnvName: "USAGE_KEY",
            Fields: [new ProviderUsageField("剩余额度", "/data/remaining", "USD")]);

        // Save usage first
        ProviderCatalog.SavePilotUsage("openai", customUsage, file.Path);
        var loaded = ProviderCatalog.Load(file.Path);
        Assert.True(loaded.PilotCatalogs.TryGetValue("openai", out var catalog));
        Assert.Equal(customUsage.Kind, catalog!.Usage?.Kind);
        Assert.Equal(customUsage.Url, catalog.Usage?.Url);
        Assert.Equal(customUsage.EnvName, catalog.Usage?.EnvName);
        Assert.Equal(customUsage.Fields, catalog.Usage?.Fields);

        // Saving pilot models preserves usage
        var models = new Dictionary<string, ProviderModel>(StringComparer.OrdinalIgnoreCase)
        {
            ["gpt-5.4-mini"] = new("gpt-5.4-mini", "GPT-5.4 Mini")
        };
        ProviderCatalog.SavePilotCatalog("openai", "gpt-5.4-mini", models, file.Path);
        loaded = ProviderCatalog.Load(file.Path);
        Assert.True(loaded.PilotCatalogs.TryGetValue("openai", out catalog));
        Assert.Equal(customUsage.Url, catalog!.Usage?.Url);
        Assert.Equal(customUsage.Fields, catalog.Usage?.Fields);
        Assert.Single(catalog.Models);

        // Clearing pilot models preserves usage
        ProviderCatalog.SavePilotCatalog("openai", null, null, file.Path);
        loaded = ProviderCatalog.Load(file.Path);
        Assert.True(loaded.PilotCatalogs.TryGetValue("openai", out catalog));
        Assert.Equal(customUsage.Url, catalog!.Usage?.Url);
        Assert.Equal(customUsage.Fields, catalog.Usage?.Fields);
        Assert.Empty(catalog.Models);

        // Clearing pilot usage removes empty pilotModels cleanly
        ProviderCatalog.SavePilotUsage("openai", null, file.Path);
        using var before = JsonDocument.Parse(originalJson);
        using var after = JsonDocument.Parse(File.ReadAllText(file.Path));
        Assert.True(JsonElement.DeepEquals(before.RootElement, after.RootElement));
    }

    [Fact]
    public void ParsesExpandsAndSavesOpenCodeHeadersTimeoutAndModelLimits()
    {
        const string json = """
            {
              "provider": {
                "gateway": {
                  "name": "Gateway",
                  "options": {
                    "baseURL": "https://gateway.example.test/v1",
                    "apiKey": "{env:GW_KEY}",
                    "timeout": 120000,
                    "headers": {
                      "HTTP-Referer": "https://janus.local",
                      "X-Auth-Token": "{env:GW_HEADER_TOKEN}",
                      "X-Missing": "{env:UNSET_TOKEN}",
                      "Host": "evil.example"
                    }
                  },
                  "models": {
                    "claude-sonnet-4-6": {
                      "name": "Claude Sonnet 4.6",
                      "limit": { "context": 200000, "output": 64000 }
                    }
                  }
                }
              },
              "model": "gateway/claude-sonnet-4-6"
            }
            """;

        var catalog = ProviderCatalog.Parse(json);
        var provider = catalog.Providers["gateway"];
        Assert.Equal(120_000, provider.TimeoutMs);
        Assert.NotNull(provider.Headers);
        Assert.Equal("https://janus.local", provider.Headers!["HTTP-Referer"]);
        Assert.Equal("{env:GW_HEADER_TOKEN}", provider.Headers["X-Auth-Token"]);
        Assert.False(provider.Headers.ContainsKey("Host"));

        var modelCaps = provider.Models["claude-sonnet-4-6"].Capabilities;
        Assert.NotNull(modelCaps);
        Assert.Equal(200_000, modelCaps!.DefaultContextWindowTokens);
        Assert.Equal(64_000, modelCaps.MaxOutputTokens);

        var env = new Dictionary<string, string?>
        {
            ["GW_KEY"] = "sk-gw",
            ["GW_HEADER_TOKEN"] = "hdr-secret"
        };
        var settings = ChatClientFactory.Resolve(ProviderResolution.Isolated(env, catalog));
        Assert.NotNull(settings);
        Assert.Equal(120_000, settings!.TimeoutMs);
        Assert.NotNull(settings.Headers);
        Assert.Equal("https://janus.local", settings.Headers!["HTTP-Referer"]);
        Assert.Equal("hdr-secret", settings.Headers["X-Auth-Token"]);
        Assert.False(settings.Headers.ContainsKey("X-Missing"));
        Assert.DoesNotContain("hdr-secret", settings.ToString());

        using var file = new CatalogTestFile(json);
        var loaded = ProviderCatalog.Load(file.Path).Providers["gateway"];
        var updated = loaded with
        {
            TimeoutMs = 90_000,
            Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["X-Title"] = "Janus"
            }
        };
        ProviderCatalog.SaveProvider(updated, loaded, file.Path);

        var reloaded = ProviderCatalog.Load(file.Path).Providers["gateway"];
        Assert.Equal(90_000, reloaded.TimeoutMs);
        Assert.Single(reloaded.Headers!);
        Assert.Equal("Janus", reloaded.Headers!["X-Title"]);
    }

    private sealed class CatalogTestFile : IDisposable
    {
        public CatalogTestFile(string? contents = null)
        {
            if (contents is not null)
            {
                File.WriteAllText(Path, contents);
            }
        }

        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");

        public void Dispose() => File.Delete(Path);
    }

    private static ProviderCatalog LmStudioCatalog() =>
        ProviderCatalog.Parse("""
            {
              "providers": {
                "lmstudio": {
                  "name": "LM Studio",
                  "baseUrl": "http://127.0.0.1:1234/v1",
                  "model": "qwen-local"
                }
              }
            }
            """);
}
