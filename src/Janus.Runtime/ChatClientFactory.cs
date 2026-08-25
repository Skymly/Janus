using System.ClientModel;
using Microsoft.Extensions.AI;
using OpenAI;

namespace Janus.Runtime;

public sealed record ModelSettings(string ApiKey, string Model, string? BaseUrl);

public static class ChatClientFactory
{
    public const string MiniMaxBaseUrl = "https://api.minimaxi.com/v1";
    public const string MiniMaxModel = "MiniMax-M3";

    public static ModelSettings? FromEnvironment()
    {
        var minimax = FirstNonEmpty("MiniMax", "MINIMAX");
        var key = FirstNonEmpty("JANUS_API_KEY", "OPENAI_API_KEY") ?? minimax;
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        var usesMiniMax = minimax is not null && key == minimax;
        var model = FirstNonEmpty("JANUS_MODEL") ?? (usesMiniMax ? MiniMaxModel : "gpt-4.1-mini");
        var baseUrl = FirstNonEmpty("JANUS_BASE_URL") ?? (usesMiniMax ? MiniMaxBaseUrl : null);
        return new ModelSettings(key, model, baseUrl);
    }

    public static IChatClient CreateChatClient(ModelSettings settings)
    {
        var options = new OpenAIClientOptions();
        if (!string.IsNullOrWhiteSpace(settings.BaseUrl))
        {
            options.Endpoint = new Uri(settings.BaseUrl);
        }

        return new OpenAIClient(new ApiKeyCredential(settings.ApiKey), options)
            .GetChatClient(settings.Model)
            .AsIChatClient();
    }

    public static ITurnEngine CreateEngine(bool forceFake = false)
    {
        if (!forceFake)
        {
            var settings = FromEnvironment();
            if (settings is not null)
            {
                return new CompositeTurnEngine(new CodingLiteTurnEngine(CreateChatClient(settings), new CodingLiteMode(), CreateMcpClient()), new ScriptedExternalTurnEngine());
            }
        }

        return new CompositeTurnEngine(new ScriptedTurnEngine(), new ScriptedExternalTurnEngine());
    }

    public static IMcpClient? CreateMcpClient()
    {
        var command = FirstNonEmpty("JANUS_MCP_COMMAND");
        if (string.IsNullOrWhiteSpace(command))
        {
            return null;
        }

        if (string.Equals(command, "echo", StringComparison.OrdinalIgnoreCase))
        {
            return new EchoMcpClient();
        }

        return null;
    }

    private static string? FirstNonEmpty(params string[] names)
    {
        foreach (var name in names)
        {
            var value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return null;
    }
}
