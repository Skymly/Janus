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
