using Microsoft.Extensions.AI;
using Janus.Runtime;

namespace Janus.Runtime.Tests;

/// <summary>
/// Live LM Studio checks. Local only: skipped unless http://127.0.0.1:1234 answers. Never run in CI.
/// </summary>
public sealed class LmStudioFactAttribute : FactAttribute
{
    public LmStudioFactAttribute()
    {
        if (!LmStudioLiveTests.IsReachable())
        {
            Skip = "Local LM Studio live test; not run in CI.";
        }
    }
}

public class LmStudioLiveTests
{
    public const string DefaultBaseUrl = "http://127.0.0.1:1234/v1";

    public static bool IsReachable()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(1) };
            using var response = http.GetAsync(DefaultBaseUrl.TrimEnd('/') + "/models").GetAwaiter().GetResult();
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    [LmStudioFact]
    public void DiscoversLoadedLocalModel()
    {
        var model = ProviderCatalog.DiscoverModel(DefaultBaseUrl);
        Assert.False(string.IsNullOrWhiteSpace(model));
        Assert.DoesNotContain("embed", model, StringComparison.OrdinalIgnoreCase);
    }

    [LmStudioFact]
    public void ResolvesOpenCodeStyleLmStudioProvider()
    {
        var catalog = ProviderCatalog.Parse($$"""
            {
              "activeProvider": "lmstudio",
              "providers": {
                "lmstudio": {
                  "npm": "@ai-sdk/openai-compatible",
                  "name": "LM Studio",
                  "options": { "baseURL": "{{DefaultBaseUrl}}" }
                }
              }
            }
            """);
        var settings = ChatClientFactory.Resolve(new ProviderResolution(
            _ => null,
            catalog,
            ProviderCatalog.DiscoverModel));
        Assert.Equal("lmstudio", settings!.ProviderId);
        Assert.Equal(ChatClientFactory.LocalApiKey, settings.ApiKey);
        Assert.Equal(DefaultBaseUrl, settings.BaseUrl);
        Assert.False(string.IsNullOrWhiteSpace(settings.Model));
    }

    [LmStudioFact]
    public async Task LocalModelAnswersThroughCustomProvider()
    {
        var settings = ResolveLive();
        var client = ChatClientFactory.CreateChatClient(settings);
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var response = await client.GetResponseAsync(
            [new ChatMessage(ChatRole.User, "Reply with exactly the word pong and nothing else.")],
            new ChatOptions { MaxOutputTokens = 256, Temperature = 0f },
            cts.Token);
        Assert.Contains("pong", response.Text, StringComparison.OrdinalIgnoreCase);
    }

    [LmStudioFact]
    public async Task LocalModelCanWriteReadmeAfterApproval()
    {
        var settings = ResolveLive();
        await using var engine = new CodingLiteTurnEngine(ChatClientFactory.CreateChatClient(settings), new CodingLiteMode());
        await LiveWriteProbe.RunAsync(engine, TimeSpan.FromMinutes(3), "janus-lmstudio");
    }

    private static ModelSettings ResolveLive()
    {
        var catalog = ProviderCatalog.Parse($$"""
            {
              "model": "lmstudio/placeholder",
              "providers": {
                "lmstudio": {
                  "name": "LM Studio",
                  "baseUrl": "{{DefaultBaseUrl}}"
                }
              }
            }
            """);
        var model = ProviderCatalog.DiscoverModel(DefaultBaseUrl);
        Assert.False(string.IsNullOrWhiteSpace(model));
        catalog = ProviderCatalog.Parse($$"""
            {
              "model": "lmstudio/{{model}}",
              "providers": {
                "lmstudio": {
                  "name": "LM Studio",
                  "baseUrl": "{{DefaultBaseUrl}}"
                }
              }
            }
            """);
        var settings = ChatClientFactory.Resolve(ProviderResolution.Isolated(new Dictionary<string, string?>(), catalog));
        Assert.NotNull(settings);
        return settings;
    }
}
