using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Janus.Runtime;

public sealed record ProviderModel(string Id, string? Name, ModelCapabilityOverrides? Capabilities = null);

public sealed record ModelRoutes(string? Main = null, string? Compaction = null, string? Approval = null, string? Vision = null)
{
    // A model route must be provider-qualified, so this value cannot name a model.
    public const string VisionOff = "off";
    internal VisionSelection VisionMode => Vision switch
    {
        null => VisionSelection.FollowCurrent,
        VisionOff => VisionSelection.Disabled,
        _ => VisionSelection.Specified
    };
}

public sealed record PilotModelCatalog(string? DefaultModel, IReadOnlyDictionary<string, ProviderModel> Models)
{
    public ProviderUsageOptions? Usage { get; init; }
}

public sealed record ProviderDefinition(
    string Id,
    string? Name,
    string? BaseUrl,
    string? ApiKey,
    IReadOnlyList<string> EnvNames,
    string? DefaultModel,
    IReadOnlyDictionary<string, ProviderModel> Models)
{
    public string? Website { get; init; }
    public string? Notes { get; init; }
    public string? LocalCredentialId { get; init; }
    public ProviderUsageOptions? Usage { get; init; }
    public IReadOnlyDictionary<string, string>? Headers { get; init; }
    public int? TimeoutMs { get; init; }
}

public sealed record ProviderCatalog(
    string? Model,
    string? ActiveProvider,
    IReadOnlyDictionary<string, ProviderDefinition> Providers)
{
    public const string DefaultFileName = "providers.json";
    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };
    private static readonly JsonSerializerOptions UsageJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter<ProviderUsageKind>(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    private static readonly string[] ActiveProviderKeys = ["activeProvider", "active_provider", "model_provider"];

    public IReadOnlyDictionary<string, string> PilotThinkingDefaults { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, PilotModelCatalog> PilotCatalogs { get; init; } =
        new Dictionary<string, PilotModelCatalog>(StringComparer.OrdinalIgnoreCase);

    public ModelRoutes ModelRoutes { get; init; } = new();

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
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return Parse(reader.ReadToEnd());
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return Empty;
        }
    }

    public static ProviderCatalog Parse(string json)
    {
        var node = JsonNode.Parse(json, documentOptions: DocumentOptions);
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
        var routes = root["modelRoutes"] as JsonObject;
        return new ProviderCatalog(model, active, providers)
        {
            ModelRoutes = new(Text(routes?["main"]), Text(routes?["compaction"]), Text(routes?["approval"]), Text(routes?["vision"])),
            PilotThinkingDefaults = ReadPilotThinkingDefaults(root["pilotThinkingDefaults"]),
            PilotCatalogs = ReadPilotCatalogs(root["pilotModels"])
        };
    }

    public static void SetModelRoute(string role, string? modelId, string path)
    {
        if (role is not ("main" or "compaction" or "approval" or "vision"))
        {
            throw new ArgumentException("Unknown model role.", nameof(role));
        }

        EditCatalog(path, root =>
        {
            if (root["modelRoutes"] is not (null or JsonObject))
            {
                throw new JsonException("Model routes must be a JSON object.");
            }
            var routes = root["modelRoutes"] as JsonObject ?? new JsonObject();
            if (Text(routes[role]) == modelId)
            {
                return false;
            }
            Replace(routes, role, JsonValue.Create(modelId));
            if (routes.Count == 0)
            {
                root.Remove("modelRoutes");
            }
            else if (routes.Parent is null)
            {
                root["modelRoutes"] = routes;
            }
            return true;
        });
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

    /// <summary>Creates a provider, or replaces the known fields of a previously loaded provider.</summary>
    public static void SaveProvider(ProviderDefinition provider, ProviderDefinition? original, string? path = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider.Id);
        if (original is null && provider.Id.Contains('/'))
        {
            throw new ArgumentException("A provider ID cannot contain a slash.", nameof(provider));
        }

        if (original is not null && !string.Equals(provider.Id, original.Id, StringComparison.Ordinal))
        {
            throw new ArgumentException("The provider ID cannot be changed.", nameof(provider));
        }

        var modelIds = ValidateModels(provider.Models);

        EditCatalog(path, root =>
        {
            var providers = root["providers"] ?? root["provider"];
            var entries = FindProviderEntries(providers, provider.Id);
            var current = EnsureUnchanged(entries, original);
            if (SameContent(provider, original))
            {
                return false;
            }

            if (current is null)
            {
                current = new JsonObject();
                switch (providers)
                {
                    case JsonArray array:
                        current["id"] = provider.Id;
                        array.Add(current);
                        break;
                    case JsonObject map:
                        map[provider.Id] = current;
                        break;
                    default:
                        root["providers"] = new JsonObject { [provider.Id] = current };
                        break;
                }
            }
            else if (providers is JsonArray && Text(current["id"]) is null && provider.Name != original?.Name)
            {
                current["id"] = provider.Id;
            }

            if (original is { DefaultModel: { } oldDefault }
                && provider.DefaultModel == oldDefault && original.Models.ContainsKey(oldDefault))
            {
                provider = provider with { DefaultModel = modelIds.GetValueOrDefault(oldDefault) ?? provider.Models.Keys.FirstOrDefault() };
            }

            var selectedModel = SelectedModel(root, provider.Id);
            if (selectedModel is not null && original?.Models.ContainsKey(selectedModel) == true)
            {
                var replacement = modelIds.GetValueOrDefault(selectedModel) ?? provider.DefaultModel ?? provider.Models.Keys.FirstOrDefault();
                if (replacement != selectedModel)
                {
                    Replace(root, "model", replacement is null ? null : JsonValue.Create(provider.Id + "/" + replacement));
                }
            }

            WriteProvider(current, provider, original);
            return true;
        });
    }

    /// <summary>Removes the provider if its known fields have not changed since it was loaded.</summary>
    public static void RemoveProvider(ProviderDefinition original, string? path = null)
    {
        EditCatalog(path, root =>
        {
            var providers = root["providers"] ?? root["provider"];
            var entries = FindProviderEntries(providers, original.Id);
            EnsureUnchanged(entries, original);

            if (providers is JsonObject map)
            {
                foreach (var (id, _) in entries)
                {
                    map.Remove(id);
                }
            }
            else if (providers is JsonArray array)
            {
                foreach (var (_, entry) in entries)
                {
                    array.Remove(entry);
                }
            }

            if (SelectedModel(root, original.Id) is not null)
            {
                root.Remove("model");
            }

            foreach (var key in ActiveProviderKeys)
            {
                if (SameId(Text(root[key]), original.Id))
                {
                    root.Remove(key);
                }
            }

            return true;
        });
    }

    public static void SavePilotThinkingDefault(string modelId, string? level, string? path = null)
    {
        var pilot = ProviderPilots.All.FirstOrDefault(item =>
            ProviderPilots.SupportedModels(item).Any(model => item.Id + "/" + model == modelId));
        if (pilot is null)
        {
            throw new ArgumentException("Unknown built-in model.", nameof(modelId));
        }

        level = NonEmpty(level)?.ToLowerInvariant();
        var capabilities = ModelCapabilityRegistry.Resolve(pilot.Id, modelId[(pilot.Id.Length + 1)..]);
        if (level is not null && ((capabilities.RequiresReasoningReplay && !capabilities.SupportsThinkingReplay) || !capabilities.ThinkingLevels.Contains(level)))
        {
            throw new ArgumentException("The built-in model does not support this thinking level.", nameof(level));
        }

        EditCatalog(path, root =>
        {
            if (root["pilotThinkingDefaults"] is not (JsonObject or null))
            {
                throw new JsonException("Built-in model defaults must be a JSON object.");
            }
            var defaults = root["pilotThinkingDefaults"] as JsonObject ?? new JsonObject();
            if (Text(defaults[modelId]) == level)
            {
                return false;
            }

            Replace(defaults, modelId, JsonValue.Create(level));
            if (defaults.Count == 0)
            {
                root.Remove("pilotThinkingDefaults");
            }
            else if (defaults.Parent is null)
            {
                root["pilotThinkingDefaults"] = defaults;
            }
            return true;
        });
    }

    private static IReadOnlyDictionary<string, string> ReadPilotThinkingDefaults(JsonNode? node)
    {
        var defaults = new Dictionary<string, string>(StringComparer.Ordinal);
        if (node is JsonObject values)
        {
            foreach (var (id, value) in values)
            {
                if (Text(value) is { } level && ModelCapabilityRegistry.IsCanonicalThinkingLevel(level))
                {
                    defaults[id] = level;
                }
            }
        }
        return defaults;
    }

    public static void SavePilotCatalog(
        string pilotId,
        string? defaultModel,
        IReadOnlyDictionary<string, ProviderModel>? models,
        string? path = null) =>
        SavePilotCatalogCore(pilotId,defaultModel,models,path,null);

    public static void SavePilotWithKey(string pilotId, string defaultModel, IReadOnlyDictionary<string, ProviderModel> models,
        string path, string key) => SavePilotWithKey(pilotId,defaultModel,models,path,key,PilotKeyStore.RootDirectory);

    internal static void SavePilotWithKey(string pilotId, string defaultModel, IReadOnlyDictionary<string, ProviderModel> models,
        string path, string key, string keyRoot)
    {
        if (!PilotKeyStore.IsValidKey(key)) throw new ArgumentException("Invalid provider key.");
        SavePilotCatalogCore(pilotId,defaultModel,models,path,() =>
        {
            if (!PilotKeyStore.TrySave(keyRoot,pilotId,key,out var error)) throw new IOException(error);
        });
    }

    private static void SavePilotCatalogCore(string pilotId, string? defaultModel,
        IReadOnlyDictionary<string, ProviderModel>? models, string? path, Action? saveKey)
    {
        if (!ProviderPilots.TryGet(pilotId, out var pilot) || pilot is null)
        {
            throw new ArgumentException("Unknown built-in provider.", nameof(pilotId));
        }

        Dictionary<string, string>? modelIds = null;
        string? normalizedDefault = null;
        if (models is { Count: > 0 })
        {
            modelIds = ValidateModels(models);
            normalizedDefault = NonEmpty(defaultModel) is { } trimmed && modelIds.TryGetValue(trimmed, out var exact)
                ? exact
                : null;
        }

        EditCatalog(path, root =>
        {
            if (root["pilotModels"] is not (JsonObject or null))
            {
                throw new JsonException("Built-in model catalogs must be a JSON object.");
            }

            var catalogs = root["pilotModels"] as JsonObject ?? new JsonObject();
            var existingKeys = catalogs
                .Where(pair => SameId(pair.Key, pilot.Id))
                .Select(pair => pair.Key)
                .ToArray();
            var existingEntry = existingKeys.Length > 0 ? catalogs[existingKeys[^1]] as JsonObject : null;
            var existingUsage = ReadUsage(existingEntry?["usage"]);

            if (models is null || models.Count == 0)
            {
                if (existingKeys.Length == 0)
                {
                    return false;
                }

                if (existingEntry is null || existingUsage is null)
                {
                    foreach (var key in existingKeys)
                    {
                        catalogs.Remove(key);
                    }

                    if (catalogs.Count == 0)
                    {
                        root.Remove("pilotModels");
                    }

                    return true;
                }

                var hasModelOrModels = existingEntry.ContainsKey("model") || existingEntry.ContainsKey("models");
                if (!hasModelOrModels && existingKeys.Length == 1 && existingKeys[0] == pilot.Id)
                {
                    return false;
                }

                var trimmedEntry = existingEntry.DeepClone() as JsonObject ?? new JsonObject();
                trimmedEntry.Remove("model");
                trimmedEntry.Remove("models");
                foreach (var key in existingKeys)
                {
                    if (key != pilot.Id)
                    {
                        catalogs.Remove(key);
                    }
                }

                catalogs[pilot.Id] = trimmedEntry;
                return true;
            }

            var existingCatalog = existingEntry is null
                ? null
                : new PilotModelCatalog(Text(existingEntry["model"]), ReadModels(existingEntry["models"])) { Usage = existingUsage };
            var nextCatalog = new PilotModelCatalog(normalizedDefault, models) { Usage = existingUsage };
            if (existingKeys.Length == 1 && existingKeys[0] == pilot.Id && SameContent(existingCatalog, nextCatalog))
            {
                return false;
            }

            foreach (var key in existingKeys)
            {
                if (key != pilot.Id)
                {
                    catalogs.Remove(key);
                }
            }

            var entry = existingEntry?.DeepClone() as JsonObject ?? new JsonObject();
            Update(entry, "model", normalizedDefault, existingCatalog?.DefaultModel);
            entry["models"] = WriteModelsMap(models, existingCatalog?.Models, existingEntry?["models"] as JsonObject);
            catalogs[pilot.Id] = entry;
            if (catalogs.Parent is null)
            {
                root["pilotModels"] = catalogs;
            }

            return true;
        }, saveKey);
    }

    public static void SavePilotUsage(
        string pilotId,
        ProviderUsageOptions? usage,
        string? path = null)
    {
        if (!ProviderPilots.TryGet(pilotId, out var pilot) || pilot is null)
        {
            throw new ArgumentException("Unknown built-in provider.", nameof(pilotId));
        }

        EditCatalog(path, root =>
        {
            if (root["pilotModels"] is not (JsonObject or null))
            {
                throw new JsonException("Built-in model catalogs must be a JSON object.");
            }

            var catalogs = root["pilotModels"] as JsonObject ?? new JsonObject();
            var existingKeys = catalogs
                .Where(pair => SameId(pair.Key, pilot.Id))
                .Select(pair => pair.Key)
                .ToArray();
            var existingEntry = existingKeys.Length > 0 ? catalogs[existingKeys[^1]] as JsonObject : null;
            var existingUsage = ReadUsage(existingEntry?["usage"]);
            var nextNode = JsonSerializer.SerializeToNode(usage, UsageJsonOptions);
            var existingNode = JsonSerializer.SerializeToNode(existingUsage, UsageJsonOptions);

            if (JsonNode.DeepEquals(nextNode, existingNode)
                && ((usage is null && existingKeys.Length == 0)
                    || (existingKeys.Length == 1 && existingKeys[0] == pilot.Id)))
            {
                return false;
            }

            foreach (var key in existingKeys)
            {
                if (key != pilot.Id)
                {
                    catalogs.Remove(key);
                }
            }

            var entry = existingEntry?.DeepClone() as JsonObject ?? new JsonObject();
            Update(entry, "usage", nextNode, existingNode);
            if (entry.Count == 0)
            {
                catalogs.Remove(pilot.Id);
                if (catalogs.Count == 0)
                {
                    root.Remove("pilotModels");
                }
            }
            else
            {
                catalogs[pilot.Id] = entry;
                if (catalogs.Parent is null)
                {
                    root["pilotModels"] = catalogs;
                }
            }

            return true;
        });
    }

    private static Dictionary<string, string> ValidateModels(IReadOnlyDictionary<string, ProviderModel> models)
    {
        var modelIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, model) in models)
        {
            if (string.IsNullOrWhiteSpace(id) || id != model.Id || !modelIds.TryAdd(id, id))
            {
                throw new ArgumentException("The provider contains an invalid or duplicate model ID.", nameof(models));
            }
        }

        return modelIds;
    }

    private static IReadOnlyDictionary<string, PilotModelCatalog> ReadPilotCatalogs(JsonNode? node)
    {
        var catalogs = new Dictionary<string, PilotModelCatalog>(StringComparer.OrdinalIgnoreCase);
        if (node is not JsonObject values)
        {
            return catalogs;
        }

        foreach (var (id, value) in values)
        {
            if (ProviderPilots.TryGet(id, out var pilot) && pilot is not null && value is JsonObject obj)
            {
                catalogs[pilot.Id] = new PilotModelCatalog(Text(obj["model"]), ReadModels(obj["models"]))
                {
                    Usage = ReadUsage(obj["usage"])
                };
            }
        }

        return catalogs;
    }

    private static List<(string Id, JsonObject Entry)> FindProviderEntries(JsonNode? providers, string providerId)
    {
        var entries = new List<(string, JsonObject)>();
        if (providers is JsonObject map)
        {
            foreach (var (id, value) in map)
            {
                if (SameId(id, providerId))
                {
                    if (value is not JsonObject entry)
                    {
                        throw new JsonException("The provider entry must be a JSON object.");
                    }

                    entries.Add((id, entry));
                }
            }
        }
        else if (providers is JsonArray array)
        {
            foreach (var entry in array.OfType<JsonObject>())
            {
                var id = Text(entry["id"]) ?? Text(entry["name"]);
                if (id is not null && SameId(id, providerId))
                {
                    entries.Add((id, entry));
                }
            }
        }
        else if (providers is not null)
        {
            throw new JsonException("The provider list must be a JSON object or array.");
        }

        return entries;
    }

    private static JsonObject? EnsureUnchanged(List<(string Id, JsonObject Entry)> entries, ProviderDefinition? original)
    {
        var (id, entry) = entries.LastOrDefault();
        var current = entry is null ? null : ParseDefinition(id, entry);
        if (!SameContent(current, original))
        {
            throw new InvalidOperationException("The provider settings changed. Reload the provider and try again.");
        }

        return entry;
    }

    private static void EditCatalog(string? path, Func<JsonObject, bool> edit, Action? afterWrite = null)
    {
        var fullPath = Path.GetFullPath(path ?? ResolvePath());
        var lockPath = OperatingSystem.IsWindows() ? fullPath.ToUpperInvariant() : fullPath;
        var lockHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(lockPath)));
        using var catalogLock = new Mutex(false, "Janus.ProviderCatalog." + lockHash);
        try
        {
            if (!catalogLock.WaitOne(TimeSpan.FromSeconds(5)))
            {
                throw new IOException("The provider settings are in use.");
            }
        }
        catch (AbandonedMutexException)
        {
            // The previous owner stopped before releasing the lock. Read the current file again.
        }

        try
        {
            var exists = File.Exists(fullPath);
            var root = exists
                ? JsonNode.Parse(File.ReadAllText(fullPath), documentOptions: DocumentOptions) as JsonObject
                    ?? throw new JsonException("The provider settings must be a JSON object.")
                : new JsonObject();
            if (!edit(root))
            {
                afterWrite?.Invoke();
                return;
            }

            var directory = Path.GetDirectoryName(fullPath)!;
            Directory.CreateDirectory(directory);
            var tempPath = Path.Combine(directory, "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(tempPath, root.ToJsonString(WriteOptions) + Environment.NewLine);
                var backup = exists && afterWrite != null ? tempPath + ".previous" : null;
                if (exists) File.Replace(tempPath, fullPath, backup);
                else File.Move(tempPath, fullPath);
                // Retain the original bytes until the protected key has been atomically replaced.
                try { afterWrite?.Invoke(); }
                catch
                {
                    try
                    {
                        if (backup != null) File.Move(backup, fullPath, overwrite: true);
                        else File.Delete(fullPath);
                    }
                    catch (Exception rollback) when (rollback is IOException or UnauthorizedAccessException)
                    {
                        throw new PilotCatalogRollbackException(rollback);
                    }
                    throw;
                }
                if (backup != null)
                {
                    try { File.Delete(backup); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
            finally
            {
                try { File.Delete(tempPath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        finally
        {
            catalogLock.ReleaseMutex();
        }
    }

    private static bool SameId(string? first, string? second) =>
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    private static bool SameContent<T>(T first, T second) =>
        JsonSerializer.Serialize(first) == JsonSerializer.Serialize(second);

    private static string? SelectedModel(JsonObject root, string providerId)
    {
        var selected = Text(root["model"]);
        var slash = selected?.IndexOf('/') ?? -1;
        return slash > 0 && SameId(selected![..slash], providerId) ? selected[(slash + 1)..] : null;
    }

    private static void WriteProvider(JsonObject obj, ProviderDefinition provider, ProviderDefinition? original)
    {
        Update(obj, "name", provider.Name, original?.Name);
        Update(obj, "website", provider.Website, original?.Website, "websiteUrl");
        Update(obj, "notes", provider.Notes, original?.Notes);
        Update(obj, "localCredentialId", provider.LocalCredentialId, original?.LocalCredentialId);
        Update(obj, "usage",
            JsonSerializer.SerializeToNode(provider.Usage, UsageJsonOptions),
            JsonSerializer.SerializeToNode(original?.Usage, UsageJsonOptions));
        Update(obj, "model", provider.DefaultModel, original?.DefaultModel);

        if (Update(obj, "baseUrl", provider.BaseUrl, original?.BaseUrl, "baseURL", "base_url"))
        {
            RemoveNestedAliases(obj, "baseURL", "baseUrl");
        }

        if (Update(obj, "apiKey", provider.ApiKey, original?.ApiKey, "api_key"))
        {
            RemoveNestedAliases(obj, "apiKey");
        }

        if (!provider.EnvNames.SequenceEqual(original?.EnvNames ?? []))
        {
            Replace(obj, "env", provider.EnvNames.Count == 0 ? null : JsonSerializer.SerializeToNode(provider.EnvNames), "env_key", "envKey");
        }

        var normalizedHeaders = NormalizeHeaders(provider.Headers);
        var originalHeaders = NormalizeHeaders(original?.Headers);
        if (Update(obj, "headers", HeadersNode(normalizedHeaders), HeadersNode(originalHeaders)))
        {
            RemoveNestedAliases(obj, "headers");
        }

        if (Update(obj, "timeout", JsonValue.Create(provider.TimeoutMs), JsonValue.Create(original?.TimeoutMs), "timeoutMs", "timeout_ms"))
        {
            RemoveNestedAliases(obj, "timeout");
        }

        if (SameContent(provider.Models, original?.Models))
        {
            return;
        }

        obj["models"] = WriteModelsMap(provider.Models, original?.Models, obj["models"] as JsonObject);
    }

    private static JsonObject WriteModelsMap(
        IReadOnlyDictionary<string, ProviderModel> nextModels,
        IReadOnlyDictionary<string, ProviderModel>? priorModels,
        JsonObject? existingJson)
    {
        var models = new JsonObject();
        foreach (var (id, model) in nextModels)
        {
            ProviderModel? existing = null;
            priorModels?.TryGetValue(id, out existing);
            var rawModel = existing is null ? null : existingJson?[existing.Id];
            if (existing is not null && SameContent(model, existing))
            {
                models[id] = rawModel?.DeepClone();
                continue;
            }

            var modelEntry = rawModel?.DeepClone() as JsonObject ?? new JsonObject();
            Update(modelEntry, "name", model.Name, rawModel is JsonObject ? existing?.Name : null);
            WriteCapabilities(modelEntry, model.Capabilities, existing?.Capabilities);
            models[id] = modelEntry;
        }

        return models;
    }

    private static void WriteCapabilities(JsonObject entry, ModelCapabilityOverrides? capabilities, ModelCapabilityOverrides? original)
    {
        var prior = original ?? new ModelCapabilityOverrides();
        var next = capabilities ?? new ModelCapabilityOverrides();
        Update(entry, "imageInput", JsonValue.Create(next.ImageInput), JsonValue.Create(prior.ImageInput));
        Update(entry, "thinkingLevels", JsonSerializer.SerializeToNode(next.ThinkingLevels), JsonSerializer.SerializeToNode(prior.ThinkingLevels),
            "reasoningLevels", "reasoning_levels");
        Update(entry, "defaultThinkingLevel", next.DefaultThinkingLevel, prior.DefaultThinkingLevel, "defaultReasoningLevel");
        Update(entry, "thinkingWire", next.ThinkingWire?.ToString(), prior.ThinkingWire?.ToString());
        Update(entry, "requiresReasoningReplay", JsonValue.Create(next.RequiresReasoningReplay), JsonValue.Create(prior.RequiresReasoningReplay));
        Update(entry, "maxOutputTokens", JsonValue.Create(next.MaxOutputTokens), JsonValue.Create(prior.MaxOutputTokens), "max_output_tokens");
        Update(entry, "defaultContextWindow", JsonValue.Create(next.DefaultContextWindowTokens), JsonValue.Create(prior.DefaultContextWindowTokens),
            "default_context_window");
        Update(entry, "contextWindows", ContextWindowNodes(next.ContextWindows), ContextWindowNodes(prior.ContextWindows),
            "context_windows", "contextWindow", "context_window");

        if (next.FastSupported == prior.FastSupported && next.FastWire == prior.FastWire
            && next.FastModelId == prior.FastModelId && next.FastHint == prior.FastHint)
        {
            return;
        }

        var fast = entry["fast"] as JsonObject ?? new JsonObject();
        Replace(fast, "supported", JsonValue.Create(next.FastSupported));
        Replace(fast, "wire", next.FastWire?.ToString(), "serviceTier", "service_tier");
        Replace(fast, "fastModel", next.FastModelId, "fast_model");
        Replace(fast, "hint", next.FastHint);
        if (fast.Count == 0)
        {
            entry.Remove("fast");
        }
        else if (fast.Parent is null)
        {
            entry["fast"] = fast;
        }
    }

    private static JsonNode? ContextWindowNodes(ContextWindowOption[]? windows) =>
        windows is null ? null : JsonSerializer.SerializeToNode(windows.Select(option => new
        {
            tokens = option.Tokens,
            label = option.Label,
            hint = option.Hint
        }));

    private static void RemoveNestedAliases(JsonObject obj, params string[] keys)
    {
        foreach (var container in new[] { "options", "settings" })
        {
            if (obj[container] is JsonObject nested)
            {
                foreach (var key in keys)
                {
                    nested.Remove(key);
                }
            }
        }
    }

    private static bool Update(JsonObject obj, string key, JsonNode? value, JsonNode? original, params string[] aliases)
    {
        if (JsonNode.DeepEquals(value, original))
        {
            return false;
        }

        Replace(obj, key, value, aliases);
        return true;
    }

    private static void Replace(JsonObject obj, string key, JsonNode? value, params string[] aliases)
    {
        foreach (var alias in aliases)
        {
            obj.Remove(alias);
        }

        if (value is null)
        {
            obj.Remove(key);
        }
        else
        {
            obj[key] = value;
        }
    }

    private static readonly HashSet<string> ForbiddenHeaderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host",
        "Content-Length",
        "Transfer-Encoding",
        "Connection",
        "Keep-Alive",
        "Upgrade",
        "TE",
        "Trailer",
        "Proxy-Authorization",
        "Proxy-Connection"
    };

    public static bool IsValidHeaderName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        var trimmed = name.Trim();
        if (trimmed.Length != name.Length || trimmed.Length > 128 || ForbiddenHeaderNames.Contains(trimmed))
        {
            return false;
        }

        foreach (var ch in trimmed)
        {
            var isTokenChar =
                (ch >= '0' && ch <= '9')
                || (ch >= 'A' && ch <= 'Z')
                || (ch >= 'a' && ch <= 'z')
                || ch is '!' or '#' or '$' or '%' or '&' or '\'' or '*' or '+' or '-' or '.' or '^' or '_' or '`' or '|' or '~';
            if (!isTokenChar)
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsValidHeaderValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        if (trimmed.Length == 0 || trimmed.Length > 4096)
        {
            return false;
        }

        foreach (var ch in trimmed)
        {
            if (ch < 0x20 || ch == 0x7F)
            {
                return false;
            }
        }

        return true;
    }

    public static IReadOnlyDictionary<string, string>? ExpandHeaders(
        IReadOnlyDictionary<string, string>? headers,
        Func<string, string?> env)
    {
        if (headers is null || headers.Count == 0)
        {
            return null;
        }

        var resolved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rawName, rawValue) in headers)
        {
            var name = rawName?.Trim();
            if (!IsValidHeaderName(name))
            {
                continue;
            }

            var expanded = Expand(rawValue, env);
            if (!IsValidHeaderValue(expanded))
            {
                continue;
            }

            resolved[name!] = expanded!;
        }

        return resolved.Count == 0 ? null : resolved;
    }

    private static IReadOnlyDictionary<string, string>? NormalizeHeaders(IReadOnlyDictionary<string, string>? headers)
    {
        if (headers is null || headers.Count == 0)
        {
            return null;
        }

        var normalized = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rawName, rawValue) in headers)
        {
            var name = rawName?.Trim();
            var value = rawValue?.Trim();
            if (IsValidHeaderName(name) && IsValidHeaderValue(value))
            {
                normalized[name!] = value!;
            }
        }

        return normalized.Count == 0 ? null : normalized;
    }

    private static JsonObject? HeadersNode(IReadOnlyDictionary<string, string>? headers)
    {
        if (headers is null || headers.Count == 0)
        {
            return null;
        }

        var obj = new JsonObject();
        foreach (var (key, value) in headers)
        {
            obj[key] = value;
        }

        return obj;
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
            models)
        {
            Website = Text(obj["website"]) ?? Text(obj["websiteUrl"]),
            Notes = Text(obj["notes"]),
            LocalCredentialId = Text(obj["localCredentialId"]),
            Usage = ReadUsage(obj["usage"]),
            Headers = ReadHeaders(obj["headers"] ?? options?["headers"] ?? settings?["headers"]),
            TimeoutMs = PositiveInt(obj["timeout"] ?? obj["timeoutMs"] ?? obj["timeout_ms"] ?? options?["timeout"] ?? settings?["timeout"])
        };
    }

    private static IReadOnlyDictionary<string, string>? ReadHeaders(JsonNode? node)
    {
        if (node is not JsonObject obj)
        {
            return null;
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rawName, rawValue) in obj)
        {
            var name = rawName.Trim();
            var value = Text(rawValue);
            if (IsValidHeaderName(name) && IsValidHeaderValue(value))
            {
                headers[name] = value!;
            }
        }

        return headers.Count == 0 ? null : headers;
    }

    private static ProviderUsageOptions? ReadUsage(JsonNode? node)
    {
        if (node is not JsonObject obj)
        {
            return null;
        }

        try
        {
            var options = obj.Deserialize<ProviderUsageOptions>(UsageJsonOptions);
            if (options is null || !Enum.IsDefined(options.Kind)
                || options.Fields?.Any(field =>
                    field is null || string.IsNullOrWhiteSpace(field.Label) || !ProviderUsageQuery.IsValidPath(field.Path)) == true)
            {
                return null;
            }
            return options;
        }
        catch (JsonException)
        {
            return null;
        }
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
        var limit = model["limit"] as JsonObject;
        var thinkingLevels = ReadStringArray(model["thinkingLevels"] ?? model["reasoningLevels"] ?? model["reasoning_levels"]);
        var defaultThinkingLevel = Text(model["defaultThinkingLevel"] ?? model["defaultReasoningLevel"]);
        var thinkingWire = ReadEnum<ThinkingWireKind>(model["thinkingWire"]);
        var requiresReasoningReplay = ReadBool(model["requiresReasoningReplay"]);
        var imageInput = ReadBool(model["imageInput"]);
        var maxOutputTokens = PositiveInt(model["maxOutputTokens"] ?? model["max_output_tokens"] ?? limit?["output"]);
        var defaultContextWindow = PositiveInt(model["defaultContextWindow"] ?? model["default_context_window"] ?? limit?["context"]);
        var contextWindows = ReadContextWindows(
            model["contextWindows"] ?? model["context_windows"],
            model["contextWindow"] ?? model["context_window"] ?? limit?["context"]);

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

            fastWire = ReadEnum<FastWireKind>(fastObj["wire"]) ?? fastWire;
        }

        if (thinkingLevels is null && imageInput is null
            && defaultThinkingLevel is null
            && thinkingWire is null
            && requiresReasoningReplay is null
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
            ImageInput: imageInput,
            ThinkingLevels: thinkingLevels,
            DefaultThinkingLevel: defaultThinkingLevel,
            ThinkingWire: thinkingWire,
            RequiresReasoningReplay: requiresReasoningReplay,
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

    private static bool? ReadBool(JsonNode? node) =>
        node is JsonValue val && val.TryGetValue<bool>(out var flag) ? flag : null;

    private static T? ReadEnum<T>(JsonNode? node) where T : struct, Enum =>
        Enum.TryParse<T>(Text(node), ignoreCase: true, out var value) && Enum.IsDefined(value) ? value : null;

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
    public Func<string, string?, string?>? SavedProviderKey { get; init; }
    public string? CatalogPath { get; init; }

    public static ProviderResolution FromProcess(ProviderCatalog? catalog = null)
    {
        var path = catalog is null ? ProviderCatalog.ResolvePath() : null;
        return new ProviderResolution(
            Environment.GetEnvironmentVariable,
            catalog ?? ProviderCatalog.Load(path),
            ProviderCatalog.DiscoverModel,
            PilotKeyStore.Read)
        {
            SavedProviderKey = ProviderCredentialStore.Read,
            CatalogPath = path
        };
    }

    public static ProviderResolution Isolated(IReadOnlyDictionary<string, string?> env, ProviderCatalog? catalog = null)
    {
        var map = new Dictionary<string, string?>(env, StringComparer.OrdinalIgnoreCase);
        return new(name => map.TryGetValue(name, out var value) ? value : null, catalog ?? ProviderCatalog.Empty);
    }
}


public sealed class PilotCatalogRollbackException(Exception cause)
    : IOException("Key unchanged. The model catalog may have changed.", cause);
