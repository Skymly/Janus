using System.ClientModel;
using System.ClientModel.Primitives;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.AI;
using OpenAI;

namespace Janus.Runtime;

public sealed record ModelSettings(string ApiKey, string Model, string? BaseUrl, string? ProviderId = null)
{
    internal bool IsPilot { get; init; }
    internal bool IsCatalog { get; init; }
    public IReadOnlyDictionary<string, string>? Headers { get; init; }
    public int? TimeoutMs { get; init; }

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
        TryResolveDefault(resolution, out var settings, out _);
        return settings;
    }

    private static ModelSettings? ResolveAutomatic(ProviderResolution resolution)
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

    public static IChatClient CreateChatClient(ModelSettings settings, string? sessionId = null) =>
        CreateChatClient(settings, sessionId, effectiveOptions: null, pilotHttp: null);

    private static string WireModel(ModelSettings settings, EffectiveModelOptions? options) =>
        options is { FastMode: true, FastModelId: { Length: > 0 } fast } ? fast : settings.Model;

    // Only this capability bit crosses the Worker boundary. Keep endpoint and headers in the Gateway.
    internal static bool UsesResponses(ModelSettings? settings, ModelOptions? options, ModelCapabilities? capabilities) =>
        settings is { IsPilot: false } && Uri.TryCreate(settings.BaseUrl,UriKind.Absolute,out var endpoint) &&
        KiloResponsesClient.Supports(endpoint, WireModel(settings,
            capabilities == null ? null : ModelCapabilityRegistry.ResolveEffective(options,capabilities)));

    internal static IChatClient CreateChatClient(ModelSettings settings, string? sessionId, HttpClient? pilotHttp) =>
        CreateChatClient(settings, sessionId, effectiveOptions: null, pilotHttp: pilotHttp);

    internal static IChatClient CreateChatClient(
        ModelSettings settings,
        string? sessionId,
        EffectiveModelOptions? effectiveOptions,
        HttpClient? pilotHttp = null)
    {
        var options = new OpenAIClientOptions();
        if (!string.IsNullOrWhiteSpace(settings.BaseUrl))
        {
            options.Endpoint = new Uri(settings.BaseUrl);
        }

        if (settings.TimeoutMs is int timeoutMs && timeoutMs > 0)
        {
            options.NetworkTimeout = TimeSpan.FromMilliseconds(timeoutMs);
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
                var stableSession = sessionId ?? "standalone-" + Guid.NewGuid().ToString("N");
                options.AddPolicy(
                    new OpenCodeGoHeadersPolicy(OpenCodeSession.ForSession(stableSession)),
                    PipelinePosition.BeforeTransport);
            }
        }
        else
        {
            if (pilotHttp is not null)
            {
                options.Transport = new HttpClientPipelineTransport(pilotHttp);
            }

            if (Uri.TryCreate(settings.BaseUrl, UriKind.Absolute, out var customUri)
                && customUri.Scheme == Uri.UriSchemeHttps
                && customUri.Host.Equals("opencode.ai", StringComparison.OrdinalIgnoreCase))
            {
                var stableSession = sessionId ?? "standalone-" + Guid.NewGuid().ToString("N");
                options.AddPolicy(
                    new OpenCodeGoHeadersPolicy(OpenCodeSession.ForSession(stableSession)),
                    PipelinePosition.BeforeTransport);
            }
            else
            {
                options.AddPolicy(new DefaultUserAgentPolicy(JanusProduct.UserAgent), PipelinePosition.BeforeTransport);
            }

            if (settings.Headers is { } headers)
            {
                // Project and tenant headers can select a different recipient.
                // Snapshot even an empty dictionary: the caller may populate it later.
                var frozen = ImmutableDictionary.Create<string, string>(StringComparer.OrdinalIgnoreCase).SetItems(headers);
                settings = settings with { Headers = frozen };
                if (!frozen.IsEmpty)
                    options.AddPolicy(new CustomHeadersPolicy(frozen), PipelinePosition.BeforeTransport);
            }
        }

        var wireModel = WireModel(settings, effectiveOptions);
        var wireThinking = effectiveOptions is { ThinkingWire: ThinkingWireKind.ReasoningEffort, ThinkingLevel: { Length: > 0 } level }
            ? level
            : null;
        var miniMaxThinking = effectiveOptions is { ThinkingWire: ThinkingWireKind.MiniMaxThinking }
            && ModelCapabilityRegistry.IsDirectMiniMaxM3(wireModel, settings.BaseUrl)
                ? effectiveOptions.ThinkingLevel switch
                {
                    "none" or "off" => "disabled",
                    "high" => "adaptive",
                    _ => null
                }
                : null;
        var thinkingType = miniMaxThinking;
        if (effectiveOptions is { ThinkingWire: ThinkingWireKind.DeepSeekThinking, ThinkingLevel: { } effort }
            && ModelCapabilityRegistry.IsReplayRoute(settings.ProviderId, wireModel, options.Endpoint?.AbsoluteUri))
        {
            wireThinking = effort is "low" or "high" or "max" ? effort : null;
            thinkingType = wireThinking is null ? "disabled" : "enabled";
            // DeepSeek can pause between reasoning chunks longer than the SDK's 100 s read timeout.
            if (wireThinking is not null)
                options.NetworkTimeout ??= TimeSpan.FromMinutes(5);
        }
        var wireTier = effectiveOptions is { FastMode: true, FastWire: FastWireKind.ServiceTierPriority }
            ? "priority"
            : null;
        if (KiloResponsesClient.Supports(options.Endpoint, wireModel))
        {
            options.AddPolicy(new AttemptCounter.TransportPolicy(), PipelinePosition.BeforeTransport);
            var sdk = new OpenAIClient(new ApiKeyCredential(settings.ApiKey), options);
            return new KiloResponsesClient(sdk, settings, wireModel, wireThinking, wireTier);
        }

        var policy = new ModelRequestOptionsPolicy(wireThinking, wireTier, thinkingType);
        options.AddPolicy(policy, PipelinePosition.BeforeTransport);
        options.AddPolicy(new AttemptCounter.TransportPolicy(), PipelinePosition.BeforeTransport);
        var client = new OpenAIClient(new ApiKeyCredential(settings.ApiKey), options)
            .GetChatClient(wireModel)
            .AsIChatClient();
        return new ChatCompletionsClient(client, policy.Replay, settings, wireModel);
    }

    public static bool TryResolveCatalogModel(
        ProviderResolution resolution, string modelId, [NotNullWhen(true)] out ModelSettings? settings, out string? error)
    {
        var (providerId, model) = SplitModel(modelId);
        settings = null;
        if (providerId is not null
            && ProviderPilots.TryGet(providerId, out var pilot)
            && pilot is not null
            && string.Equals(providerId, pilot.Id, StringComparison.Ordinal)
            && !ProviderPilots.IsShadowed(resolution, pilot))
        {
            if (model is null || !ProviderPilots.IsConfiguredModel(resolution, pilot, model, out var configuredModel) || configuredModel is null)
            {
                error = $"Model '{modelId}' is unavailable in the Host catalog.";
                return false;
            }

            if (ProviderPilots.TryResolve(resolution, pilot.Id, out settings, out var credentialError))
            {
                settings = settings with { Model = configuredModel.Id };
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
        if (resolution.Catalog.ModelRoutes.Main is { } main)
        {
            return TryResolveCatalogModel(resolution, main, out settings, out error);
        }

        settings = ResolveAutomatic(resolution);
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

    public static Func<IChatClient>? AuxiliaryClientFactory(ProviderResolution resolution, string? modelId, string sessionId)
    {
        if (modelId is null)
        {
            return null;
        }

        return () =>
        {
            if (!TryResolveCatalogModel(resolution, modelId, out var model, out var error))
            {
                throw new InvalidOperationException(error);
            }
            var capabilities = ResolveCapabilities(resolution, modelId);
            var effective = capabilities is null ? null : ModelCapabilityRegistry.ResolveEffective(null, capabilities);
            return CreateChatClient(model, sessionId, effective);
        };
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
                var caps = ResolveCapabilities(resolution, provider.Id, model.Id, provider.BaseUrl);
                seen[qualified] = new ModelDescriptor(qualified, display, provider.Id, caps);
            }
        }

        foreach (var pilot in ProviderPilots.All)
        {
            if (ProviderPilots.IsShadowed(resolution, pilot) || ProviderPilots.ResolveKey(resolution, pilot) is null)
            {
                continue;
            }

            foreach (var model in ProviderPilots.ConfiguredModels(resolution, pilot))
            {
                var qualified = pilot.Id + "/" + model.Id;
                if (seen.ContainsKey(qualified))
                {
                    continue;
                }

                var display = string.IsNullOrWhiteSpace(model.Name) ? qualified : model.Name;
                var caps = ResolvePilotCapabilities(resolution, pilot, model);
                seen[qualified] = new ModelDescriptor(qualified, display, pilot.Id, caps);
            }
        }

        var fallback = Resolve(resolution with { DiscoverModel = null });
        if (fallback is { ProviderId: { } defaultProvider } && (fallback.IsCatalog || fallback.IsPilot))
        {
            if (fallback.IsCatalog && resolution.Catalog.Providers.TryGetValue(defaultProvider, out var provider))
            {
                defaultProvider = provider.Id;
            }

            var qualified = defaultProvider + "/" + fallback.Model;
            if (seen.TryGetValue(qualified, out var descriptor) && descriptor.Id == qualified)
            {
                seen[qualified] = descriptor with { IsDefault = true };
            }
        }

        return seen.Values.OrderBy(d => d.Id, StringComparer.Ordinal).ToArray();
    }

    public static ModelCapabilities? ResolveCapabilities(ProviderResolution resolution, string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId))
        {
            return Resolve(resolution) is { } fallback ? TurnCapabilities(resolution, fallback) : null;
        }

        var (providerId, model) = SplitModel(modelId);
        if (providerId is null
            && Resolve(resolution with { DiscoverModel = null }) is { IsPilot: true } pilot
            && string.Equals(pilot.Model, modelId, StringComparison.Ordinal))
        {
            return ResolvePilotCapabilities(resolution, pilot.ProviderId, pilot.Model);
        }

        return ResolveCapabilities(resolution, providerId, model ?? modelId);
    }

    // Use the destination already bound for this Turn, including an environment
    // override. Image opt-in applies only to the configured model and endpoint.
    internal static ModelCapabilities TurnCapabilities(ProviderResolution resolution, ModelSettings route, string? variant = null)
    {
        var model = variant ?? route.Model;
        if (route.IsPilot) return ResolvePilotCapabilities(resolution, route.ProviderId, model);
        return route.IsCatalog
            ? ResolveCapabilities(resolution, route.ProviderId, model, route.BaseUrl)
            : ModelCapabilityRegistry.Resolve(route.ProviderId, model, null, route.BaseUrl);
    }

    internal static bool SameImageEndpoint(string? configured, string? actual)
    {
        // The SDK appends the API path with one separator. /v1 and /v1/
        // have the same destination, while /v1// has a different path.
        static string Prefix(Uri uri) => uri.AbsoluteUri.EndsWith('/') ? uri.AbsoluteUri : uri.AbsoluteUri + "/";
        return ProviderModelDiscovery.TryParseBaseUri(configured, out var expected) &&
            (configured == actual || ProviderModelDiscovery.TryParseBaseUri(actual, out var current) &&
                Prefix(expected) == Prefix(current));
    }

    private static ModelCapabilities ResolveCapabilities(
        ProviderResolution resolution, string? providerId, string model, string? resolvedBaseUrl = null)
    {
        if (providerId is not null && resolution.Catalog.Providers.TryGetValue(providerId, out var provider))
        {
            provider.Models.TryGetValue(model, out var registered);
            var caps = ModelCapabilityRegistry.Resolve(provider.Id, registered?.Id ?? model, registered?.Capabilities, resolvedBaseUrl ?? provider.BaseUrl);
            // Missing endpoints fall back to the SDK's default service. A custom
            // provider's image opt-in cannot authorize that implicit destination.
            return caps.ImageInput && (registered?.Id != model ||
                !SameImageEndpoint(provider.BaseUrl, resolvedBaseUrl ?? provider.BaseUrl))
                ? caps with { ImageInput = false } : caps;
        }

        return providerId is not null
            && ProviderPilots.TryGet(providerId, out var pilot)
            && pilot is not null
            && ProviderPilots.IsConfiguredModel(resolution, pilot, model, out var configuredModel)
            ? ResolvePilotCapabilities(resolution, pilot, configuredModel!)
            : ModelCapabilityRegistry.Resolve(providerId, model);
    }

    private static ModelCapabilities ResolvePilotCapabilities(ProviderResolution resolution, string? providerId, string model)
    {
        if (providerId is not null
            && ProviderPilots.TryGet(providerId, out var pilot)
            && pilot is not null
            && ProviderPilots.IsConfiguredModel(resolution, pilot, model, out var configuredModel)
            && configuredModel is not null)
        {
            return ResolvePilotCapabilities(resolution, pilot, configuredModel);
        }

        return ResolvePilotCapabilities(resolution, providerId, new ProviderModel(model, null), baseUrl: null);
    }

    private static ModelCapabilities ResolvePilotCapabilities(ProviderResolution resolution, ProviderPilot pilot, ProviderModel registered) =>
        ResolvePilotCapabilities(resolution, pilot.Id, registered, pilot.BaseUrl);

    private static ModelCapabilities ResolvePilotCapabilities(
        ProviderResolution resolution, string? providerId, ProviderModel registered, string? baseUrl)
    {
        var overrides = registered.Capabilities;
        if (overrides?.DefaultThinkingLevel is null
            && resolution.Catalog.PilotThinkingDefaults.TryGetValue(providerId + "/" + registered.Id, out var defaultLevel))
        {
            overrides = overrides is null
                ? new ModelCapabilityOverrides(DefaultThinkingLevel: defaultLevel)
                : overrides with { DefaultThinkingLevel = defaultLevel };
        }

        return ModelCapabilityRegistry.Resolve(providerId, registered.Id, overrides, baseUrl);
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
            if (!TryResolveDefault(resolution, out var settings, out var error))
            {
                return new ConfigErrorTurnEngine(error!);
            }
            if (settings is not null)
            {
                if (settings.IsPilot)
                {
                    return new ModelTurnEngine(compact, settings);
                }

                return new CodingLiteTurnEngine(CreateChatClient(settings), new CodingLiteMode(), CreateMcpClients(), compact) { BoundRoute = TurnInstructions.DescribeRoute(settings) };
            }
        }

        return forceFake ? new ScriptedTurnEngine(compact) : new ConfigErrorTurnEngine(ModelTurnEngine.MissingModel);
    }

    public static IMcpClient? CreateMcpClient() =>
        CreateMcpClients().FirstOrDefault();

    internal static ImmutableArray<(string Name, string CommandKey, string ArgsKey)> McpEnvironmentSlots { get; } =
        [("env", "JANUS_MCP_COMMAND", "JANUS_MCP_ARGS"), ("env2", "JANUS_MCP_COMMAND_2", "JANUS_MCP_ARGS_2")];

    public static IReadOnlyList<IMcpClient> CreateMcpClients()
    {
        var clients = new List<IMcpClient>();
        foreach (var slot in McpEnvironmentSlots)
            AddClient(clients, FirstNonEmpty(slot.CommandKey), FirstNonEmpty(slot.ArgsKey), slot.Name);
        return clients;
    }

    public static IMcpClient? TryCreateClient(string? command, string? arguments, string serverName)
        => TryCreateClient(command, arguments, serverName, null, null);

    internal static IMcpClient? TryCreateClient(string? command, string? arguments, string serverName,
        IReadOnlyDictionary<string, string>? environment, string? workingDirectory)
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
            return McpStdioClient.Start(command, arguments, name, environment, workingDirectory);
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
        var key = ResolveProviderCredential(resolution, definition, baseUrl)
            ?? (ProviderCatalog.IsLoopback(baseUrl) ? LocalApiKey : null);
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(model))
        {
            return null;
        }

        var headers = ProviderCatalog.ExpandHeaders(definition.Headers, resolution.Env);
        return new ModelSettings(key, model, baseUrl, providerId)
        {
            IsCatalog = true,
            Headers = headers,
            TimeoutMs = definition.TimeoutMs
        };
    }

    public static string? ResolveProviderCredential(ProviderResolution resolution, ProviderDefinition definition, string? baseUrl) =>
        (definition.LocalCredentialId is { } id ? resolution.SavedProviderKey?.Invoke(id, baseUrl) : null)
        ?? ProviderCatalog.Expand(definition.ApiKey, resolution.Env)
        ?? First(resolution, definition.EnvNames.ToArray());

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
        yield return new TurnStartedEvent(request.SessionId, request.TurnId, request.UserText);
        yield return new TurnFailedEvent(request.SessionId, request.TurnId, message);
        await Task.CompletedTask.ConfigureAwait(false);
    }
}
