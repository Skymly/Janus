using System.ClientModel;
using System.ClientModel.Primitives;
using Microsoft.Extensions.AI;
using OpenAI;

namespace Janus.Runtime;

public sealed record ModelSettings(string ApiKey, string Model, string? BaseUrl, string? ProviderId = null)
{
    internal bool IsPilot { get; init; }

    public override string ToString() =>
        (ProviderId ?? "custom") + "/" + Model;
}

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
            if (ProviderPilots.TryGet(envProvider, out var pilot)
                && pilot is not null
                && !ProviderPilots.IsShadowed(resolution, pilot))
            {
                ProviderPilots.TryResolve(resolution, pilot.Id, out var pilotSettings, out _);
                return pilotSettings;
            }

            if (resolution.Catalog.Providers.ContainsKey(envProvider))
            {
                return FromNamedProvider(resolution, envProvider, envKey, envModel, envBase);
            }
        }

        if (TryCatalogChoice(resolution.Catalog, out var providerId, out var definition, out var catalogModel))
        {
            return Bind(resolution, definition, catalogModel, envModel, envBase, providerId);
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
            return Bind(resolution, only.Value, only.Value.DefaultModel, envModel, envBase, only.Key);
        }

        return null;
    }

    public static IChatClient CreateChatClient(ModelSettings settings, string? threadId = null) =>
        CreateChatClient(settings, threadId, effectiveOptions: null, pilotHttp: null);

    internal static IChatClient CreateChatClient(ModelSettings settings, string? threadId, HttpClient? pilotHttp) =>
        CreateChatClient(settings, threadId, effectiveOptions: null, pilotHttp: pilotHttp);

    internal static IChatClient CreateChatClient(
        ModelSettings settings,
        string? threadId,
        EffectiveModelOptions? effectiveOptions,
        HttpClient? pilotHttp = null)
    {
        var options = new OpenAIClientOptions();
        if (!string.IsNullOrWhiteSpace(settings.BaseUrl))
        {
            options.Endpoint = new Uri(settings.BaseUrl);
        }

        if (settings.IsPilot
            && settings.ProviderId is not null
            && ProviderPilots.TryGet(settings.ProviderId, out var pilot)
            && pilot is not null)
        {
            options.Endpoint = new Uri(pilot.BaseUrl);
            options.Transport = new HttpClientPipelineTransport(pilotHttp ?? PilotTransport.Shared);
            if (pilot.Id == "opencode-go")
            {
                var stableThread = threadId ?? "standalone-" + Guid.NewGuid().ToString("N");
                options.AddPolicy(
                    new OpenCodeGoHeadersPolicy(OpenCodeSession.ForThread(stableThread)),
                    PipelinePosition.BeforeTransport);
            }
        }

        var wireThinking = effectiveOptions is { ThinkingWire: ThinkingWireKind.ReasoningEffort, ThinkingLevel: { Length: > 0 } level }
            ? level
            : null;
        var wireTier = effectiveOptions is { FastMode: true, FastWire: FastWireKind.ServiceTierPriority }
            ? "priority"
            : null;
        if (wireThinking is not null || wireTier is not null)
        {
            options.AddPolicy(
                new ModelRequestOptionsPolicy(wireThinking, wireTier),
                PipelinePosition.BeforeTransport);
        }

        var wireModel = effectiveOptions is { FastMode: true, FastModelId: { Length: > 0 } fastModel }
            ? fastModel
            : settings.Model;

        return new OpenAIClient(new ApiKeyCredential(settings.ApiKey), options)
            .GetChatClient(wireModel)
            .AsIChatClient();
    }

    public static bool TryResolveCatalogModel(
        ProviderResolution resolution, string modelId, out ModelSettings? settings, out string? error)
    {
        var (providerId, model) = SplitModel(modelId);
        settings = null;
        if (providerId is not null
            && ProviderPilots.TryGet(providerId, out var pilot)
            && pilot is not null
            && string.Equals(providerId, pilot.Id, StringComparison.Ordinal)
            && !ProviderPilots.IsShadowed(resolution, pilot))
        {
            if (model is null || !ProviderPilots.IsSupportedModel(pilot, model))
            {
                error = $"Model '{modelId}' is unavailable in the Host catalog.";
                return false;
            }

            if (ProviderPilots.TryResolve(resolution, pilot.Id, out settings, out var credentialError))
            {
                settings = settings! with { Model = model };
                error = null;
                return true;
            }

            error = $"Model '{modelId}' has no configured credentials. {credentialError}";
            return false;
        }

        if (providerId is null || model is null
            || !resolution.Catalog.Providers.TryGetValue(providerId, out var provider)
            || provider.Id != providerId
            || !provider.Models.TryGetValue(model, out var registered)
            || registered.Id != model)
        {
            error = $"Model '{modelId}' is unavailable in the Host catalog.";
            return false;
        }

        settings = Bind(resolution, provider, registered.Id, envModel: null, envBase: null, providerId);
        error = settings is null ? $"Model '{modelId}' has no configured credentials." : null;
        return settings is not null;
    }

    public static bool TryResolveDefault(ProviderResolution resolution, out ModelSettings? settings, out string? error)
    {
        settings = Resolve(resolution);
        error = null;
        if (settings is not null)
        {
            return true;
        }

        var explicitId = NonEmpty(resolution.Env("JANUS_PROVIDER"));
        if (explicitId is not null)
        {
            if (ProviderPilots.TryGet(explicitId, out var pilot)
                && pilot is not null
                && !ProviderPilots.IsShadowed(resolution, pilot))
            {
                error = $"Explicit provider '{pilot.Id}' has no configured credential. Save a local key or set {pilot.EnvName}.";
                return false;
            }

            if (resolution.Catalog.Providers.ContainsKey(explicitId))
            {
                error = $"Explicit provider '{explicitId}' has no configured credentials.";
                return false;
            }
        }

        return true;
    }

    public static IReadOnlyList<string> ListModelIds(ProviderResolution resolution) =>
        resolution.Catalog.ModelIds
            .Concat(ProviderPilots.AvailableModelIds(resolution))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal)
            .ToArray();

    public static IReadOnlyList<ModelDescriptor> ListModelDescriptors(ProviderResolution resolution)
    {
        var seen = new Dictionary<string, ModelDescriptor>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in resolution.Catalog.Providers.Values)
        {
            foreach (var model in provider.Models.Values)
            {
                var qualified = provider.Id + "/" + model.Id;
                var display = string.IsNullOrWhiteSpace(model.Name) ? qualified : model.Name;
                var caps = ModelCapabilityRegistry.Resolve(provider.Id, model.Id, model.Capabilities);
                seen[qualified] = new ModelDescriptor(qualified, display, provider.Id, caps);
            }
        }

        foreach (var qualified in ProviderPilots.AvailableModelIds(resolution))
        {
            if (seen.ContainsKey(qualified))
            {
                continue;
            }

            var (providerId, bareId) = SplitModel(qualified);
            var caps = ModelCapabilityRegistry.Resolve(providerId, bareId ?? qualified);
            seen[qualified] = new ModelDescriptor(qualified, qualified, providerId ?? "", caps);
        }

        return seen.Values.OrderBy(d => d.Id, StringComparer.Ordinal).ToArray();
    }

    public static ModelCapabilities? ResolveCapabilities(ProviderResolution resolution, string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId))
        {
            var fallback = Resolve(resolution);
            return fallback is null ? null : ModelCapabilityRegistry.Resolve(fallback.ProviderId, fallback.Model);
        }

        var (providerId, model) = SplitModel(modelId);
        if (providerId is not null
            && resolution.Catalog.Providers.TryGetValue(providerId, out var provider)
            && model is not null
            && provider.Models.TryGetValue(model, out var registered))
        {
            return ModelCapabilityRegistry.Resolve(provider.Id, registered.Id, registered.Capabilities);
        }

        return ModelCapabilityRegistry.Resolve(providerId, model ?? modelId);
    }

    public static ITurnEngine CreateModelTurnEngine(CompactSettings? compact = null) =>
        new ModelTurnEngine(compact);

    public static ITurnEngine CreateEngine(bool forceFake = false, CompactSettings? compact = null) =>
        forceFake
            ? new ScriptedTurnEngine(compact)
            : CreateEngine(false, compact, ProviderResolution.FromProcess());

    internal static ITurnEngine CreateEngine(bool forceFake, CompactSettings? compact, ProviderResolution resolution)
    {
        if (!forceFake)
        {
            var settings = Resolve(resolution);
            if (settings is not null)
            {
                if (settings.IsPilot)
                {
                    return new ModelTurnEngine(compact, settings);
                }

                return new CodingLiteTurnEngine(CreateChatClient(settings), new CodingLiteMode(), CreateMcpClients(), compact) { BoundRoute = TurnInstructions.DescribeRoute(settings) };
            }

            var explicitId = NonEmpty(resolution.Env("JANUS_PROVIDER"));
            if (explicitId is not null
                && (ProviderPilots.TryGet(explicitId, out var explicitPilot) && explicitPilot is not null
                    || resolution.Catalog.Providers.ContainsKey(explicitId)))
            {
                return new ConfigErrorTurnEngine(
                    $"Explicit provider '{explicitId}' has no configured credentials. Fix the configuration or unset JANUS_PROVIDER.");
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
        return Bind(resolution, definition, catalogModel ?? definition.DefaultModel, envModel, envBase, providerId);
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
        var key = ProviderCatalog.Expand(definition.ApiKey, resolution.Env)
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

internal sealed class ConfigErrorTurnEngine(string message) : ITurnEngine
{
    public async IAsyncEnumerable<RuntimeEvent> RunAsync(
        TurnRequest request,
        ApprovalGate approvals,
        SteerMailbox mailbox,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        yield return new TurnStartedEvent(request.ThreadId, request.TurnId, request.UserText);
        yield return new TurnFailedEvent(request.ThreadId, request.TurnId, message);
        await Task.CompletedTask.ConfigureAwait(false);
    }
}
