using System.ClientModel;
using Microsoft.Extensions.AI;
using OpenAI;

namespace Janus.Runtime;

public sealed record ModelSettings(string ApiKey, string Model, string? BaseUrl, string? ProviderId = null);

public static class ChatClientFactory
{
    public const string MiniMaxBaseUrl = "https://api.minimaxi.com/v1";
    public const string MiniMaxModel = "MiniMax-M3";
    public const string LocalApiKey = "local";

    public static ModelSettings? FromEnvironment() =>
        Resolve(ProviderResolution.FromProcess());

    public static ModelSettings? Resolve(ProviderResolution resolution)
    {
        var envProvider = NonEmpty(resolution.Env("JANUS_PROVIDER"));
        var envKey = First(resolution, "JANUS_API_KEY", "OPENAI_API_KEY");
        var envModel = NonEmpty(resolution.Env("JANUS_MODEL"));
        var envBase = NonEmpty(resolution.Env("JANUS_BASE_URL"));
        var minimax = First(resolution, "MiniMax", "MINIMAX");

        if (envProvider is not null)
        {
            var named = FromNamedProvider(resolution, envProvider, envKey, envModel, envBase);
            if (named is not null)
            {
                return named;
            }
        }

        if (TryCatalogChoice(resolution.Catalog, out var providerId, out var definition, out var catalogModel))
        {
            return Bind(resolution, definition, catalogModel, envKey, envModel, envBase, providerId);
        }

        if (envKey is not null)
        {
            var usesMiniMax = minimax is not null && envKey == minimax;
            return new ModelSettings(
                envKey,
                envModel ?? (usesMiniMax ? MiniMaxModel : "gpt-4.1-mini"),
                envBase ?? (usesMiniMax ? MiniMaxBaseUrl : null),
                usesMiniMax ? "minimax" : null);
        }

        if (envBase is not null && ProviderCatalog.IsLoopback(envBase))
        {
            var model = envModel ?? Discover(resolution, envBase);
            if (model is not null)
            {
                return new ModelSettings(LocalApiKey, model, envBase);
            }
        }

        if (minimax is not null)
        {
            return new ModelSettings(minimax, envModel ?? MiniMaxModel, envBase ?? MiniMaxBaseUrl, "minimax");
        }

        if (resolution.Catalog.Providers.Count == 1)
        {
            var only = resolution.Catalog.Providers.Single();
            return Bind(resolution, only.Value, only.Value.DefaultModel, envKey, envModel, envBase, only.Key);
        }

        return null;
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

    private static ModelSettings? FromNamedProvider(
        ProviderResolution resolution,
        string providerId,
        string? envKey,
        string? envModel,
        string? envBase)
    {
        if (!resolution.Catalog.Providers.TryGetValue(providerId, out var definition) || definition is null)
        {
            return null;
        }

        var (prefixedId, prefixedModel) = SplitModel(resolution.Catalog.Model);
        var catalogModel =
            string.Equals(prefixedId, providerId, StringComparison.OrdinalIgnoreCase)
                ? prefixedModel
                : null;
        return Bind(resolution, definition, catalogModel ?? definition.DefaultModel, envKey, envModel, envBase, providerId);
    }

    private static bool TryCatalogChoice(
        ProviderCatalog catalog,
        out string providerId,
        out ProviderDefinition definition,
        out string? catalogModel)
    {
        var (prefixedId, prefixedModel) = SplitModel(catalog.Model);
        if (prefixedId is not null
            && catalog.Providers.TryGetValue(prefixedId, out var prefixed)
            && prefixed is not null)
        {
            providerId = prefixedId;
            definition = prefixed;
            catalogModel = prefixedModel;
            return true;
        }

        if (catalog.ActiveProvider is not null
            && catalog.Providers.TryGetValue(catalog.ActiveProvider, out var selected)
            && selected is not null)
        {
            providerId = catalog.ActiveProvider;
            definition = selected;
            catalogModel = prefixedId is null ? catalog.Model : null;
            return true;
        }

        providerId = "";
        definition = new ProviderDefinition("", null, null, null, [], null, new Dictionary<string, ProviderModel>());
        catalogModel = null;
        return false;
    }

    private static ModelSettings? Bind(
        ProviderResolution resolution,
        ProviderDefinition definition,
        string? catalogModel,
        string? envKey,
        string? envModel,
        string? envBase,
        string providerId)
    {
        var baseUrl = envBase ?? definition.BaseUrl;
        var model = envModel
            ?? catalogModel
            ?? definition.DefaultModel
            ?? definition.Models.Keys.FirstOrDefault()
            ?? Discover(resolution, baseUrl);
        var key = envKey
            ?? ProviderCatalog.Expand(definition.ApiKey, resolution.Env)
            ?? First(resolution, definition.EnvNames.ToArray())
            ?? (ProviderCatalog.IsLoopback(baseUrl) ? LocalApiKey : null);
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(model))
        {
            return null;
        }

        return new ModelSettings(key, model, baseUrl, providerId);
    }

    private static string? Discover(ProviderResolution resolution, string? baseUrl) =>
        string.IsNullOrWhiteSpace(baseUrl) ? null : resolution.DiscoverModel?.Invoke(baseUrl);

    private static (string? ProviderId, string? ModelId) SplitModel(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            return (null, null);
        }

        var slash = model.IndexOf('/');
        return slash <= 0 ? (null, model) : (model[..slash], model[(slash + 1)..]);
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

    private static string? First(ProviderResolution resolution, params string[] names)
    {
        foreach (var name in names)
        {
            var value = NonEmpty(resolution.Env(name));
            if (value is not null)
            {
                return value;
            }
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

    private static string? NonEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
