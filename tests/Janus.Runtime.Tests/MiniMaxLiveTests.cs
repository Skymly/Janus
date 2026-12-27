using Janus.Runtime;

namespace Janus.Runtime.Tests;

/// <summary>
/// Live MiniMax checks. Local only: skipped unless the MiniMax env var is set. Never run in CI.
/// </summary>
public sealed class MiniMaxFactAttribute : FactAttribute
{
    public MiniMaxFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MiniMax"))
            && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MINIMAX")))
        {
            Skip = "Local MiniMax live test; not run in CI.";
        }
    }
}

public class MiniMaxLiveTests
{
    internal static ModelSettings ResolveLiveModel(Func<string, string?> env)
    {
        var resolution = ProviderResolution.Isolated(new Dictionary<string, string?>
        {
            ["MiniMax"] = string.IsNullOrWhiteSpace(env("MiniMax")) ? env("MINIMAX") : env("MiniMax")
        });
        var settings = ChatClientFactory.Resolve(resolution);
        Assert.NotNull(settings);
        Assert.Equal(ChatClientFactory.MiniMaxModel, settings.Model);
        Assert.Equal(ChatClientFactory.MiniMaxBaseUrl, settings.BaseUrl);
        return settings;
    }

    [MiniMaxFact]
    public void FactoryReadsMiniMaxEnvironment()
    {
        var settings = ResolveLiveModel(Environment.GetEnvironmentVariable);
        Assert.NotNull(settings);
        Assert.False(string.IsNullOrWhiteSpace(settings.ApiKey));
        Assert.Equal(ChatClientFactory.MiniMaxModel, settings.Model);
        Assert.Equal(ChatClientFactory.MiniMaxBaseUrl, settings.BaseUrl);
    }

    [MiniMaxFact]
    public async Task MiniMaxCanWriteReadmeAfterApproval()
    {
        var settings = ResolveLiveModel(Environment.GetEnvironmentVariable);
        Assert.NotNull(settings);

        await using var engine = new CodingLiteTurnEngine(ChatClientFactory.CreateChatClient(settings), new CodingLiteMode());
        await LiveWriteProbe.RunAsync(engine, TimeSpan.FromMinutes(2), "janus-0.1");
    }
}
