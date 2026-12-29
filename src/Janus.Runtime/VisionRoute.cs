using Microsoft.Extensions.AI;

namespace Janus.Runtime;

internal enum VisionSelection { FollowCurrent, Specified, Disabled }

internal sealed record VisionRoute(string Target, Func<IChatClient> Create, int TimeoutMs = 15000,
    int ByteLimit = ImagePrompt.ByteLimit, int MaxOutputTokens = 16)
{
    // Resolve once per turn. Only a separate, consented image request uses this client.
    internal static VisionRoute? Resolve(ProviderResolution? resolution, ModelSettings? current,
        EffectiveModelOptions? options, ITurnEngine engine, string sessionId)
    {
        if (resolution == null) return null;
        var routes = resolution.Catalog.ModelRoutes;
        if (routes.VisionMode == VisionSelection.Disabled) return null;
        if (routes.Vision is { } pinned)
        {
            // An invalid override is not permission to use a different destination.
            if (!pinned.Contains('/') ||
                !ChatClientFactory.TryResolveCatalogModel(resolution, pinned, out current, out _) ||
                ChatClientFactory.TurnCapabilities(resolution, current) is not { ImageInput: true } caps)
                return null;
            options = ModelCapabilityRegistry.ResolveEffective(null, caps);
        }
        else
        {
            if (current == null || options == null) return null;
            var wire = options.FastModelId ?? current.Model;
            if (!engine.SupportsImageInput(current, wire) ||
                !(ChatClientFactory.TurnCapabilities(resolution, current, wire).ImageInput ||
                  IsCatalogAstra(resolution, current, wire))) return null;
        }

        var model = options.FastModelId ?? current.Model;
        var target = TurnInstructions.Label(current.ProviderId + "/" + model, current.ApiKey);
        if (target == null) return null;
        // Responses accounts for reasoning within the output limit even for a one-word verdict.
        var responses = !current.IsPilot && Uri.TryCreate(current.BaseUrl, UriKind.Absolute, out var endpoint)
            && KiloResponsesClient.Supports(endpoint, model);
        return new(target, () => ChatClientFactory.CreateChatClient(current, sessionId, options),
            MaxOutputTokens: responses ? 1024 : 16);
    }

    // Existing Kilo catalogs can lack modality metadata. Keep this exception local
    // to independent checks, never to ACP image prompts or ordinary ViewImage.
    private static bool IsCatalogAstra(ProviderResolution resolution, ModelSettings route, string model) =>
        route is { IsCatalog: true, ProviderId: { } provider } && model == "openai/gpt-6.3-astra" &&
        Uri.TryCreate(route.BaseUrl, UriKind.Absolute, out var endpoint) && KiloResponsesClient.Supports(endpoint, model) &&
        resolution.Catalog.Providers.TryGetValue(provider, out var entry) && entry.Id == provider &&
        ChatClientFactory.SameImageEndpoint(entry.BaseUrl, route.BaseUrl) &&
        entry.Models.TryGetValue(model, out var registered) && registered.Id == model &&
        registered.Capabilities?.ImageInput == null;
}
