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

    public static ITurnEngine CreateEngine(bool forceFake = false, CompactSettings? compact = null)
    {
        if (!forceFake)
        {
            var settings = FromEnvironment();
            if (settings is not null)
            {
                return new CodingLiteTurnEngine(CreateChatClient(settings), new CodingLiteMode(), CreateMcpClients(), compact);
            }
        }

        return new ScriptedTurnEngine(compact);
    }

    public static IMcpClient? CreateMcpClient() =>
        CreateMcpClients().FirstOrDefault();

    public static IReadOnlyList<IMcpClient> CreateMcpClients()
    {
        var clients = new List<IMcpClient>();
        AddClient(clients, FirstNonEmpty("JANUS_MCP_COMMAND"), FirstNonEmpty("JANUS_MCP_ARGS"), "env");
        AddClient(clients, FirstNonEmpty("JANUS_MCP_COMMAND_2"), FirstNonEmpty("JANUS_MCP_ARGS_2"), "env2");
        return clients;
    }

    public static IMcpClient? TryCreateClient(string? command, string? arguments, string serverName)
    {
        var name = string.IsNullOrWhiteSpace(serverName) ? "acp" : serverName;
        if (string.IsNullOrWhiteSpace(command))
        {
            return null;
        }

        if (IsEcho(command))
        {
            return new EchoMcpClient(name);
        }

        try
        {
            return McpStdioClient.Start(command, arguments, name);
        }
        catch
        {
            return null;
        }
    }

    private static void AddClient(List<IMcpClient> clients, string? command, string? arguments, string serverName)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return;
        }

        if (IsEcho(command))
        {
            clients.Add(new EchoMcpClient(serverName));
            return;
        }

        clients.Add(McpStdioClient.Start(command, arguments, serverName));
    }

    private static bool IsEcho(string? command) =>
        string.Equals(command, "echo", StringComparison.OrdinalIgnoreCase);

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
