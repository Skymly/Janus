using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Janus.Runtime;

public sealed record ProviderModel(string Id, string? Name, ModelCapabilityOverrides? Capabilities = null);

public sealed record ProviderDefinition(
    string Id,
    string? Name,
    string? BaseUrl,
    string? ApiKey,
    IReadOnlyList<string> EnvNames,
    string? DefaultModel,
    IReadOnlyDictionary<string, ProviderModel> Models);

public sealed record ProviderCatalog(
    string? Model,
    string? ActiveProvider,
    IReadOnlyDictionary<string, ProviderDefinition> Providers)
{
    public const string DefaultFileName = "providers.json";

    public IEnumerable<string> ModelIds =>
        Providers.Values.SelectMany(provider => provider.Models.Values.Select(model => provider.Id + "/" + model.Id));

    public static ProviderCatalog Empty { get; } = new(
        null,
        null,
        new Dictionary<string, ProviderDefinition>(StringComparer.OrdinalIgnoreCase));

    public static string DefaultPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Janus",
            DefaultFileName);

    public static string ResolvePath(Func<string, string?>? env = null)
    {
        env ??= Environment.GetEnvironmentVariable;
        var configured = env("JANUS_PROVIDERS_PATH");
        return string.IsNullOrWhiteSpace(configured) ? DefaultPath : configured.Trim();
    }

    public static ProviderCatalog Load(string? path = null, Func<string, string?>? env = null)
    {
        path ??= ResolvePath(env);
        return File.Exists(path) ? Parse(File.ReadAllText(path)) : Empty;
    }

    public static ProviderCatalog Parse(string json)
    {
        var node = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        });
        if (node is not JsonObject root)
        {
            return Empty;
        }

        var model = Text(root["model"]);
        var active = Text(root["activeProvider"])
            ?? Text(root["active_provider"])
            ?? Text(root["model_provider"]);
        var providers = new Dictionary<string, ProviderDefinition>(StringComparer.OrdinalIgnoreCase);
        ReadProviders(root["providers"] ?? root["provider"], providers);
        return new ProviderCatalog(model, active, providers);
    }

    public static string? DiscoverModel(string baseUrl)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri))
        {
            return null;
        }

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            if (IsLmStudioOrigin(uri)
                && TryLoadedLmStudioModel(http, uri.GetLeftPart(UriPartial.Authority)) is { } loaded)
            {
                return loaded;
            }

            using var response = http.GetAsync(Combine(uri.ToString(), "models")).GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var payload = JsonNode.Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            if (payload?["data"] is not JsonArray data)
            {
                return null;
            }

            foreach (var item in data)
            {
                var id = Text(item?["id"]);
                if (IsUsableModel(id, Text(item?["type"]) ?? Text(item?["object"])))
                {
                    return id;
                }
            }
        }
        catch
        {
            return null;
        }

        return null;
    }

    public static bool IsLoopback(string? baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) && IsLoopback(uri);

    public static string? Expand(string? value, Func<string, string?> env)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var match = Regex.Match(value.Trim(), @"^\{env:([^}]+)\}$", RegexOptions.CultureInvariant);
        return match.Success ? NonEmpty(env(match.Groups[1].Value.Trim())) : value.Trim();
    }

    public static bool IsUsableModel(string? id, string? type = null)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Contains("embed", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return string.IsNullOrWhiteSpace(type)
            || type.Contains("llm", StringComparison.OrdinalIgnoreCase)
            || type.Contains("vlm", StringComparison.OrdinalIgnoreCase)
            || type.Equals("model", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsLmStudioOrigin(Uri uri) =>
        IsLoopback(uri) && uri.Port == 1234;

    internal static bool IsLoopback(Uri uri)
    {
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        return uri.IsLoopback || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase);
    }

    private static string? TryLoadedLmStudioModel(HttpClient http, string origin)
    {
        try
        {
            using var response = http.GetAsync(origin.TrimEnd('/') + "/api/v0/models").GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var payload = JsonNode.Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            if (payload?["data"] is not JsonArray data)
            {
                return null;
            }

            foreach (var item in data)
            {
                var id = Text(item?["id"]);
                if (string.Equals(Text(item?["state"]), "loaded", StringComparison.OrdinalIgnoreCase)
                    && IsUsableModel(id, Text(item?["type"])))
                {
                    return id;
                }
            }
        }
        catch
        {
            return null;
        }

        return null;
    }

    private static void ReadProviders(JsonNode? node, Dictionary<string, ProviderDefinition> providers)
    {
        if (node is JsonObject map)
        {
            foreach (var (id, value) in map)
            {
                if (value is JsonObject obj && ParseDefinition(id, obj) is { } def)
                {
                    providers[def.Id] = def;
                }
            }

            return;
        }

        if (node is not JsonArray array)
        {
            return;
        }

        foreach (var item in array)
        {
            if (item is JsonObject obj)
            {
                var id = Text(obj["id"]) ?? Text(obj["name"]);
                if (id is not null && ParseDefinition(id, obj) is { } def)
                {
                    providers[def.Id] = def;
                }
            }
        }
    }

    private static ProviderDefinition? ParseDefinition(string id, JsonObject obj)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var options = obj["options"] as JsonObject;
        var settings = obj["settings"] as JsonObject;
        var models = ReadModels(obj["models"]);
        return new ProviderDefinition(
            id,
            Text(obj["name"]),
            Text(obj["baseUrl"])
                ?? Text(obj["baseURL"])
                ?? Text(obj["base_url"])
                ?? Text(options?["baseURL"])
                ?? Text(options?["baseUrl"])
                ?? Text(settings?["baseURL"])
                ?? Text(settings?["baseUrl"]),
            Text(obj["apiKey"])
                ?? Text(obj["api_key"])
                ?? Text(options?["apiKey"])
                ?? Text(settings?["apiKey"]),
            ReadEnv(obj["env"] ?? obj["env_key"] ?? obj["envKey"]),
            Text(obj["model"]),
            models);
    }

    private static IReadOnlyList<string> ReadEnv(JsonNode? node)
    {
        if (node is JsonValue value && value.TryGetValue<string>(out var name) && !string.IsNullOrWhiteSpace(name))
        {
            return [name.Trim()];
        }

        if (node is JsonArray array)
        {
            return array.Select(Text).OfType<string>().ToArray();
        }

        return [];
    }

    private static IReadOnlyDictionary<string, ProviderModel> ReadModels(JsonNode? node)
    {
        var models = new Dictionary<string, ProviderModel>(StringComparer.OrdinalIgnoreCase);
        if (node is not JsonObject obj)
        {
            return models;
        }

        foreach (var (id, value) in obj)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            models[id] = value is JsonObject model
                ? new ProviderModel(id, Text(model["name"]), ReadModelCapabilities(model))
                : new ProviderModel(id, Text(value));
        }

        return models;
    }

    private static ModelCapabilityOverrides? ReadModelCapabilities(JsonObject model)
    {
        var thinkingLevels = ReadStringArray(model["thinkingLevels"] ?? model["reasoningLevels"] ?? model["reasoning_levels"]);
        var defaultThinkingLevel = Text(model["defaultThinkingLevel"] ?? model["defaultReasoningLevel"]);
        var maxOutputTokens = PositiveInt(model["maxOutputTokens"] ?? model["max_output_tokens"]);
        var defaultContextWindow = PositiveInt(model["defaultContextWindow"] ?? model["default_context_window"]);
        var contextWindows = ReadContextWindows(model["contextWindows"] ?? model["context_windows"], model["contextWindow"] ?? model["context_window"]);

        bool? fastSupported = null;
        FastWireKind? fastWire = null;
        string? fastModelId = null;
        string? fastHint = null;
        var fastNode = model["fast"];
        if (fastNode is JsonValue fastBool && fastBool.TryGetValue<bool>(out var enabled))
        {
            fastSupported = enabled;
            fastWire = enabled ? FastWireKind.ServiceTierPriority : FastWireKind.None;
        }
        else if (fastNode is JsonObject fastObj)
        {
            if (fastObj["supported"] is JsonValue sup && sup.TryGetValue<bool>(out var supVal))
            {
                fastSupported = supVal;
            }

            fastModelId = Text(fastObj["fastModel"] ?? fastObj["fast_model"]);
            fastHint = Text(fastObj["hint"]);
            var tier = Text(fastObj["serviceTier"] ?? fastObj["service_tier"]);
            if (!string.IsNullOrWhiteSpace(fastModelId))
            {
                fastSupported ??= true;
                fastWire = FastWireKind.ModelVariantSwap;
            }
            else if (!string.IsNullOrWhiteSpace(tier))
            {
                fastSupported ??= true;
                fastWire = FastWireKind.ServiceTierPriority;
            }
        }

        if (thinkingLevels is null
            && defaultThinkingLevel is null
            && maxOutputTokens is null
            && defaultContextWindow is null
            && contextWindows is null
            && fastSupported is null
            && fastWire is null
            && fastModelId is null
            && fastHint is null)
        {
            return null;
        }

        return new ModelCapabilityOverrides(
            ThinkingLevels: thinkingLevels,
            DefaultThinkingLevel: defaultThinkingLevel,
            DefaultContextWindowTokens: defaultContextWindow,
            MaxOutputTokens: maxOutputTokens,
            ContextWindows: contextWindows,
            FastSupported: fastSupported,
            FastWire: fastWire,
            FastModelId: fastModelId,
            FastHint: fastHint);
    }

    private static string[]? ReadStringArray(JsonNode? node)
    {
        if (node is not JsonArray array)
        {
            return null;
        }

        var items = array.Select(Text).OfType<string>().ToArray();
        return items.Length == 0 ? null : items;
    }

    private static ContextWindowOption[]? ReadContextWindows(JsonNode? arrayNode, JsonNode? singleNode)
    {
        if (arrayNode is JsonArray array)
        {
            var list = new List<ContextWindowOption>();
            foreach (var item in array)
            {
                if (PositiveInt(item) is int tokens)
                {
                    list.Add(new ContextWindowOption(tokens, ModelCapabilityRegistry.FormatTokens(tokens)));
                }
                else if (item is JsonObject obj && PositiveInt(obj["tokens"]) is int objTokens)
                {
                    var label = Text(obj["label"]) ?? ModelCapabilityRegistry.FormatTokens(objTokens);
                    var hint = Text(obj["hint"]);
                    list.Add(new ContextWindowOption(objTokens, label, hint));
                }
            }

            return list.Count == 0 ? null : list.ToArray();
        }

        if (PositiveInt(singleNode) is int singleTokens)
        {
            return [new ContextWindowOption(singleTokens, ModelCapabilityRegistry.FormatTokens(singleTokens))];
        }

        return null;
    }

    private static int? PositiveInt(JsonNode? node) =>
        node is JsonValue val && val.TryGetValue<int>(out var n) && n > 0 ? n : null;

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? NonEmpty(text) : null;

    private static string? NonEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Combine(string baseUrl, string path) =>
        baseUrl.TrimEnd('/') + "/" + path.TrimStart('/');
}

public sealed record ProviderResolution(
    Func<string, string?> Env,
    ProviderCatalog Catalog,
    Func<string, string?>? DiscoverModel = null,
    Func<string, string?>? SavedPilotKey = null)
{
    public static ProviderResolution FromProcess(ProviderCatalog? catalog = null) =>
        new(
            Environment.GetEnvironmentVariable,
            catalog ?? ProviderCatalog.Load(),
            ProviderCatalog.DiscoverModel,
            PilotKeyStore.Read);

    public static ProviderResolution Isolated(IReadOnlyDictionary<string, string?> env, ProviderCatalog? catalog = null)
    {
        var map = new Dictionary<string, string?>(env, StringComparer.OrdinalIgnoreCase);
        return new(name => map.TryGetValue(name, out var value) ? value : null, catalog ?? ProviderCatalog.Empty);
    }
}

