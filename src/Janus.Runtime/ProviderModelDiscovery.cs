using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Janus.Runtime;

public sealed record ProviderModelDiscoveryResult(bool Ok, string Message, IReadOnlyList<ProviderModel> Models)
{
    public string? ExcludedModelNotice { get; init; }
}

public static class ProviderModelDiscovery
{
    private enum ModelListService { OpenAiCompatible, OpenRouter, OpenCodeGo, DeepSeek, GoogleGemini, Anthropic, KiloGateway, AiMlApi }

    private const int MaxResponseBytes = 8 * 1024 * 1024;
    private const string InvalidModelList = "提供商返回的内容不符合 OpenAI 兼容模型列表格式，可手动添加模型。";
    private const string GoModelsPath = "/inference/go/v1/models";
    private const string ZenGoModelsPath = "/zen/go/v1/models";
    private const string InferenceModelsPath = "/inference/v1/models";
    private const string ZenModelsPath = "/zen/v1/models";
    private const string RouterModelsPath = "/api/v1/models";
    private const string RouterUserModelsPath = RouterModelsPath + "/user";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    });

    private static readonly string[] KnownCompatSuffixes =
    [
        "/api/claudecode",
        "/api/anthropic",
        "/apps/anthropic",
        "/api/coding",
        "/claudecode",
        "/anthropic",
        "/step_plan",
        "/coding",
        "/claude"
    ];

    private static readonly HashSet<string> NonChatEndpointTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image-generation",
        "openai-video",
        "embeddings",
        "jina-rerank"
    };

    private static readonly HashSet<string> NonChatTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "embedding",
        "embeddings",
        "rerank",
        "image",
        "video",
        "audio",
        "tts",
        "stt",
        "speech",
        "transcription",
        "moderation",
        "decision"
    };

    public static bool TryGetEndpoint(string? baseUrl, [NotNullWhen(true)] out Uri? endpoint)
    {
        endpoint = null;
        if (!TryParseBaseUri(baseUrl, out var uri))
        {
            return false;
        }

        return Uri.TryCreate(uri.AbsoluteUri.TrimEnd('/') + "/models", UriKind.Absolute, out endpoint);
    }

    public static Task<ProviderModelDiscoveryResult> ListAsync(string? baseUrl, string? apiKey, CancellationToken cancellationToken) =>
        ListAsync(baseUrl, apiKey, headers: null, Client, cancellationToken);

    internal static async Task<PilotCheckResult> CheckConnectionAsync(string? baseUrl, string? apiKey,
        IReadOnlyDictionary<string, string>? headers, string? model, CancellationToken cancellationToken, HttpClient? http = null)
    {
        if (TryParseBaseUri(baseUrl, out var uri) && KiloGateway.IsEndpoint(uri))
            return await KiloGateway.ValidateAsync(http ?? Client, apiKey, model, headers, cancellationToken).ConfigureAwait(false);

        var result = await ListAsync(baseUrl, apiKey, headers, http ?? Client, cancellationToken).ConfigureAwait(false);
        return new(result.Ok, result.Message);
    }

    internal static void ApplyHeaders(HttpRequestMessage request, IReadOnlyDictionary<string, string>? headers)
    {
        if (headers is null) return;
        foreach (var (name, value) in headers)
        {
            if (ProviderCatalog.IsValidHeaderName(name) && ProviderCatalog.IsValidHeaderValue(value))
            {
                request.Headers.Remove(name);
                request.Headers.TryAddWithoutValidation(name, value);
            }
        }
    }

    public static Task<ProviderModelDiscoveryResult> ListAsync(
        string? baseUrl,
        string? apiKey,
        IReadOnlyDictionary<string, string>? headers,
        CancellationToken cancellationToken) =>
        ListAsync(baseUrl, apiKey, headers, Client, cancellationToken);

    internal static Task<ProviderModelDiscoveryResult> ListAsync(
        string? baseUrl,
        string? apiKey,
        HttpClient http,
        CancellationToken cancellationToken) =>
        ListAsync(baseUrl, apiKey, headers: null, http, cancellationToken);

    internal static async Task<ProviderModelDiscoveryResult> ListAsync(
        string? baseUrl,
        string? apiKey,
        IReadOnlyDictionary<string, string>? headers,
        HttpClient http,
        CancellationToken cancellationToken)
    {
        if (!TryParseBaseUri(baseUrl, out var baseUri))
        {
            return Failure("请输入 HTTPS API 基础地址，或使用本机回环 HTTP 地址。地址不能包含账号、查询参数或片段。");
        }

        var key = apiKey?.Trim();
        if (!string.IsNullOrEmpty(key) && key.Any(ch => ch < 0x21 || ch > 0x7e))
        {
            return Failure("API 密钥格式无效。");
        }

        var candidates = BuildCandidateEndpoints(baseUri, !string.IsNullOrEmpty(key));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);
        try
        {
            for (var index = 0; index < candidates.Count; index++)
            {
                var endpoint = candidates[index];
                var cursors = new HashSet<string>(StringComparer.Ordinal);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var models = new List<ProviderModel>();
                var returnedCount = 0;
                var excludedMiniMaxFlash = false;
                while (true)
                {
                    timeout.Token.ThrowIfCancellationRequested();
                    using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
                    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                    request.Headers.UserAgent.ParseAdd(JanusProduct.UserAgent);
                    if (!string.IsNullOrEmpty(key))
                    {
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                    }

                    if (IsService(endpoint, "api.anthropic.com"))
                    {
                        request.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
                    }

                    ApplyHeaders(request, headers);

                    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        if ((response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
                            && index + 1 < candidates.Count && cursors.Count == 0)
                        {
                            break;
                        }

                        return Failure(ResponseError(response.StatusCode));
                    }

                    await response.Content.LoadIntoBufferAsync(MaxResponseBytes, timeout.Token).ConfigureAwait(false);
                    await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                    using var json = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token).ConfigureAwait(false);
                    if (json.RootElement.ValueKind != JsonValueKind.Object)
                    {
                        return Failure(InvalidModelList);
                    }

                    JsonElement listElement;
                    bool isModelsCatalog;
                    if (json.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                    {
                        listElement = data;
                        isModelsCatalog = false;
                    }
                    else if (json.RootElement.TryGetProperty("models", out var modelsProp) && modelsProp.ValueKind == JsonValueKind.Array)
                    {
                        listElement = modelsProp;
                        isModelsCatalog = true;
                    }
                    else
                    {
                        return Failure(InvalidModelList);
                    }

                    returnedCount += listElement.GetArrayLength();
                    var (page, excluded) = ParseModels(
                        listElement,
                        endpoint,
                        baseUrl,
                        ModelCapabilityRegistry.IsDirectMiniMaxEndpoint(baseUrl),
                        isModelsCatalog);
                    excludedMiniMaxFlash |= excluded;
                    models.AddRange(page.Where(model => seen.Add(model.Id)));
                    if (json.RootElement.TryGetProperty("has_more", out var more) && more.ValueKind == JsonValueKind.True)
                    {
                        var cursor = Text(json.RootElement, "last_id");
                        if (string.IsNullOrWhiteSpace(cursor) || !cursors.Add(cursor) || cursors.Count >= 100)
                            return Failure("模型列表分页异常，未能获取完整列表。");
                        var keyName = IsService(endpoint, "api.anthropic.com") ? "after_id" : "after";
                        endpoint = new UriBuilder(candidates[index]) { Query = keyName + "=" + Uri.EscapeDataString(cursor) }.Uri;
                        continue;
                    }

                    var message = models.Count == 0
                        ? "模型列表接口可访问，未返回适用于对话的模型。"
                        : $"模型列表接口可访问，找到 {models.Count} 个候选模型。";
                    if (GetListService(endpoint) == ModelListService.OpenCodeGo)
                        message = $"目录返回 {returnedCount} 条记录，筛选后有 {models.Count} 个对话模型。";
                    var excludedNotice = excludedMiniMaxFlash ? "MiniMax-M3.1-Flash 需要多轮思考回传支持，暂不提供自动导入。" : null;
                    return new ProviderModelDiscoveryResult(true, message + excludedNotice, models) { ExcludedModelNotice = excludedNotice };
                }
            }

            return Failure(InvalidModelList);
        }
        catch (OperationCanceledException)
        {
            return Failure(cancellationToken.IsCancellationRequested ? "请求已取消。" : "请求模型列表超时，请稍后重试。");
        }
        catch (JsonException)
        {
            return Failure(InvalidModelList);
        }
        catch (HttpRequestException)
        {
            return Failure("无法获取模型列表，请检查 API 地址与网络连接。");
        }
        catch (IOException)
        {
            return Failure("读取模型列表失败，请稍后重试。");
        }
    }

    internal static IReadOnlyList<Uri> BuildCandidateEndpoints(Uri baseUri, bool hasKey)
    {
        if (IsService(baseUri, "opencode.ai"))
        {
            var path = baseUri.AbsolutePath.TrimEnd('/');
            var openCodePath = path switch
            {
                "/inference/go/openai/v1" or "/inference/go/v1" or "/inference/go" => GoModelsPath,
                "/zen/go/v1" or "/zen/go" => ZenGoModelsPath,
                "/inference/openai/v1" or "/inference/v1" or "/inference" => InferenceModelsPath,
                "/zen/v1" or "/zen" => ZenModelsPath,
                _ => null
            };
            if (openCodePath is not null)
            {
                return [new Uri(baseUri, openCodePath)];
            }
        }

        if ((IsService(baseUri, "openrouter.ai") || IsService(baseUri, "eu.openrouter.ai"))
            && string.Equals(baseUri.AbsolutePath.TrimEnd('/'), "/api/v1", StringComparison.Ordinal))
        {
            return [new Uri(baseUri, hasKey ? RouterUserModelsPath : RouterModelsPath)];
        }

        var trimmed = baseUri.AbsoluteUri.TrimEnd('/');
        var candidates = new List<Uri>();
        AddCandidate(candidates, trimmed + "/models");
        if (!trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
        {
            AddCandidate(candidates, trimmed + "/v1/models");
        }

        if (StripCompatSuffix(trimmed) is { } stripped)
        {
            var root = stripped.TrimEnd('/');
            if (Uri.TryCreate(root, UriKind.Absolute, out var rootUri)
                && rootUri.Scheme == baseUri.Scheme
                && string.Equals(rootUri.Host, baseUri.Host, StringComparison.OrdinalIgnoreCase)
                && rootUri.Port == baseUri.Port)
            {
                AddCandidate(candidates, root + "/v1/models");
                AddCandidate(candidates, root + "/models");
                if (trimmed.EndsWith("/apps/anthropic", StringComparison.OrdinalIgnoreCase))
                {
                    AddCandidate(candidates, root + "/compatible-mode/v1/models");
                }
            }
        }

        return candidates;
    }

    private static void AddCandidate(List<Uri> candidates, string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && !candidates.Any(existing => string.Equals(existing.AbsoluteUri, uri.AbsoluteUri, StringComparison.Ordinal)))
        {
            candidates.Add(uri);
        }
    }

    private static string? StripCompatSuffix(string trimmed)
    {
        foreach (var suffix in KnownCompatSuffixes)
        {
            if (trimmed.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return trimmed[..^suffix.Length];
            }
        }

        return null;
    }

    internal static bool TryParseBaseUri(string? baseUrl, [NotNullWhen(true)] out Uri? uri)
    {
        if (!Uri.TryCreate(baseUrl?.Trim(), UriKind.Absolute, out uri)
            || (uri.Scheme != Uri.UriSchemeHttps && (uri.Scheme != Uri.UriSchemeHttp || !ProviderCatalog.IsLoopback(uri)))
            || string.IsNullOrWhiteSpace(uri.Host)
            || uri.UserInfo.Length != 0
            || uri.Query.Length != 0
            || uri.Fragment.Length != 0)
        {
            uri = null;
            return false;
        }

        return true;
    }

    private static (IReadOnlyList<ProviderModel> Models, bool ExcludedMiniMaxFlash) ParseModels(
        JsonElement listElement,
        Uri endpoint,
        string? baseUrl,
        bool directMiniMax,
        bool isModelsCatalog)
    {
        var service = GetListService(endpoint);
        var models = new List<ProviderModel>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var excludedMiniMaxFlash = false;
        foreach (var item in listElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var id = isModelsCatalog
                ? Text(item, "slug") ?? Text(item, "id") ?? StripModelsPrefix(Text(item, "name"))
                : Text(item, "id");
            if (service == ModelListService.GoogleGemini && id is not null && StripModelsPrefix(id) is { } strippedGeminiId)
            {
                id = strippedGeminiId;
            }

            if (id is null || !IsChatCandidate(item, id, service) || !ids.Add(id))
            {
                continue;
            }

            if (directMiniMax && id.Equals("MiniMax-M3.1-Flash", StringComparison.OrdinalIgnoreCase))
            {
                excludedMiniMaxFlash = true;
                continue;
            }

            // AI/ML API lists one row per protocol, with metadata inside the matching row.
            var info = service == ModelListService.AiMlApi ? Property(item, "info") : default;
            var name = Text(item, "name") ?? Text(item, "display_name") ?? Text(info, "name");
            var capabilities = ParseCapabilities(item, info, id, service, baseUrl);
            models.Add(new ProviderModel(id, name, capabilities));
        }

        return (models, excludedMiniMaxFlash);
    }

    private static string? StripModelsPrefix(string? name)
    {
        if (name is null)
        {
            return null;
        }

        const string prefix = "models/";
        return name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && name.Length > prefix.Length
            ? name[prefix.Length..].Trim()
            : null;
    }

    private static ModelCapabilityOverrides? ParseCapabilities(JsonElement item, JsonElement info, string id, ModelListService service, string? baseUrl)
    {
        var limit = Property(item, "limit");
        var topProvider = Property(item, "top_provider");
        var window = Property(item, "context_window");
        var context = PositiveInt(item, "context_length")
            ?? PositiveInt(item, "context_window")
            ?? PositiveInt(item, "max_context_length")
            ?? PositiveInt(item, "inputTokenLimit")
            ?? PositiveInt(limit, "context")
            ?? PositiveInt(window, "context_length")
            ?? PositiveInt(topProvider, "context_length")
            ?? PositiveInt(info, "contextLength");
        var maxOutput = PositiveInt(item, "max_output_tokens")
            ?? PositiveInt(item, "max_completion_tokens")
            ?? PositiveInt(item, "outputTokenLimit")
            ?? PositiveInt(limit, "output")
            ?? PositiveInt(item, "max_output_length")
            ?? PositiveInt(item, "max_output")
            ?? PositiveInt(window, "max_output_tokens")
            ?? PositiveInt(topProvider, "max_completion_tokens")
            ?? PositiveInt(info, "outputMax");

        var (levels, defaultLevel) = ReadThinking(item, id, service, baseUrl);
        if (context is null && maxOutput is null && levels is null)
        {
            return null;
        }

        return new ModelCapabilityOverrides(
            ThinkingLevels: levels,
            DefaultThinkingLevel: defaultLevel,
            DefaultContextWindowTokens: context,
            MaxOutputTokens: maxOutput,
            ContextWindows: context is int tokens ? [new ContextWindowOption(tokens, ModelCapabilityRegistry.FormatTokens(tokens))] : null);
    }

    private static (string[]? Levels, string? DefaultLevel) ReadThinking(JsonElement item, string id, ModelListService service, string? baseUrl)
    {
        var known = ModelCapabilityRegistry.Resolve(null, id, null, baseUrl);
        if (known.RequiresReasoningReplay)
        {
            return (null, null);
        }

        if (service == ModelListService.OpenRouter && HasString(Property(item, "supported_parameters"), "reasoning_effort"))
        {
            var reasoning = Property(item, "reasoning");
            var defaultLevel = Property(reasoning, "default_enabled").ValueKind == JsonValueKind.False
                ? "none"
                : Text(reasoning, "default_effort");
            return ReadLevels(Property(reasoning, "supported_efforts"), defaultLevel);
        }

        if (service == ModelListService.KiloGateway && HasString(Property(item, "supported_parameters"), "reasoning_effort"))
        {
            var variants = Property(Property(item, "opencode"), "variants");
            if (variants.ValueKind == JsonValueKind.Object)
            {
                return ReadLevels(variants.EnumerateObject().Select(v => Text(Property(v.Value, "reasoning"), "effort")), null);
            }
        }

        if (service == ModelListService.DeepSeek)
        {
            var effort = Property(item, "effort");
            return ReadLevels(Property(effort, "supported_levels"), Text(effort, "default_level"));
        }

        if (service == ModelListService.OpenCodeGo)
        {
            var reasoning = Property(Property(item, "capabilities"), "reasoning");
            return ReadLevels(Property(reasoning, "effort"), Text(reasoning, "default_effort"));
        }

        var compatReasoning = Property(Property(item, "capabilities"), "reasoning");
        var compatEfforts = Property(compatReasoning, "effort");
        if (compatEfforts.ValueKind == JsonValueKind.Array)
        {
            return ReadLevels(compatEfforts, Text(compatReasoning, "default_effort"));
        }

        var directEfforts = Property(item, "reasoning_effort");
        if (directEfforts.ValueKind == JsonValueKind.Array)
        {
            return ReadLevels(directEfforts, Text(item, "default_reasoning_effort"));
        }

        return (null, null);
    }

    private static (string[]? Levels, string? DefaultLevel) ReadLevels(JsonElement value, string? defaultLevel) =>
        value.ValueKind == JsonValueKind.Array
            ? ReadLevels(value.EnumerateArray().Select(Text), defaultLevel)
            : (null, null);

    private static (string[]? Levels, string? DefaultLevel) ReadLevels(IEnumerable<string?> values, string? defaultLevel)
    {
        var levels = values.OfType<string>()
            .Where(ModelCapabilityRegistry.IsCanonicalThinkingLevel)
            .Select(level => level.ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return levels.Length == 0
            ? (null, null)
            : (levels, levels.FirstOrDefault(level => string.Equals(level, defaultLevel, StringComparison.OrdinalIgnoreCase)));
    }

    private static bool IsChatCandidate(JsonElement item, string id, ModelListService service)
    {
        if (service == ModelListService.AiMlApi && Text(item, "type") is { } route && route != "openai/chat-completions")
        {
            return false;
        }

        var endpointTypes = Property(item, "supported_endpoint_types");
        if (endpointTypes.ValueKind == JsonValueKind.Array && endpointTypes.GetArrayLength() > 0)
        {
            var primaryType = Text(endpointTypes[0]);
            if (primaryType is not null && NonChatEndpointTypes.Contains(primaryType))
            {
                return false;
            }
        }

        var endpoints = Property(item, service == ModelListService.OpenRouter ? "endpoints" : "supported_endpoints");
        if (endpoints.ValueKind == JsonValueKind.Array && endpoints.GetArrayLength() > 0)
        {
            return endpoints.EnumerateArray().Any(endpoint =>
                Text(endpoint) is { } path
                && (path.Equals("chat.completions", StringComparison.OrdinalIgnoreCase)
                    || ("/" + path.Trim('/')).EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)));
        }

        foreach (var output in new[]
        {
            Property(Property(item, "architecture"), "output_modalities"),
            Property(Property(item, "modalities"), "output"),
            Property(item, "output_modalities")
        })
        {
            if (output.ValueKind == JsonValueKind.Array && output.GetArrayLength() > 0
                && !output.EnumerateArray().Any(modality =>
                    string.Equals(Text(modality) ?? Text(modality, "type"), "text", StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }

        if (IsNonChatModelId(id))
        {
            return false;
        }

        var type = Text(item, "type") ?? Text(item, "object");
        return type is null || !NonChatTypes.Contains(type);
    }

    private static bool IsNonChatModelId(string id) =>
        string.IsNullOrWhiteSpace(id)
        || id.Contains("embed", StringComparison.OrdinalIgnoreCase)
        || id.Contains("rerank", StringComparison.OrdinalIgnoreCase)
        || id.StartsWith("bge-", StringComparison.OrdinalIgnoreCase)
        || id.StartsWith("text-moderation", StringComparison.OrdinalIgnoreCase)
        || id.StartsWith("omni-moderation", StringComparison.OrdinalIgnoreCase)
        || id.StartsWith("whisper-", StringComparison.OrdinalIgnoreCase)
        || id.StartsWith("tts-", StringComparison.OrdinalIgnoreCase)
        || id.StartsWith("dall-e-", StringComparison.OrdinalIgnoreCase)
        || id.StartsWith("imagen-", StringComparison.OrdinalIgnoreCase)
        || id.StartsWith("veo-", StringComparison.OrdinalIgnoreCase)
        || id.Equals("aqa", StringComparison.OrdinalIgnoreCase);

    private static JsonElement Property(JsonElement item, string property) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(property, out var value) ? value : default;

    private static string? Text(JsonElement item, string property) => Text(Property(item, property));

    private static string? Text(JsonElement value) =>
        value.ValueKind == JsonValueKind.String
        && value.GetString() is { } text
        && !string.IsNullOrWhiteSpace(text)
            ? text.Trim()
            : null;

    private static int? PositiveInt(JsonElement item, string property)
    {
        var value = Property(item, property);
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number > 0 ? number : null;
    }

    private static bool HasString(JsonElement value, string expected) =>
        value.ValueKind == JsonValueKind.Array
        && value.EnumerateArray().Any(item => string.Equals(Text(item), expected, StringComparison.OrdinalIgnoreCase));

    private static ModelListService GetListService(Uri endpoint)
    {
        if (IsOpenRouter(endpoint))
        {
            return ModelListService.OpenRouter;
        }

        if (IsService(endpoint, "ai-gateway.kilo.ai") && endpoint.AbsolutePath == "/api/v1/models")
        {
            return ModelListService.KiloGateway;
        }

        if (IsService(endpoint, "api.aimlapi.com") && endpoint.AbsolutePath == "/v1/models")
        {
            return ModelListService.AiMlApi;
        }

        if (IsService(endpoint, "opencode.ai")
            && endpoint.AbsolutePath is GoModelsPath or ZenGoModelsPath or InferenceModelsPath or ZenModelsPath)
        {
            return ModelListService.OpenCodeGo;
        }

        if (IsService(endpoint, "generativelanguage.googleapis.com"))
        {
            return ModelListService.GoogleGemini;
        }

        if (IsService(endpoint, "api.anthropic.com"))
        {
            return ModelListService.Anthropic;
        }

        return IsService(endpoint, "api.deepseek.com") && endpoint.AbsolutePath is "/models" or "/v1/models"
            ? ModelListService.DeepSeek
            : ModelListService.OpenAiCompatible;
    }

    private static bool IsOpenRouter(Uri endpoint) =>
        (IsService(endpoint, "openrouter.ai") || IsService(endpoint, "eu.openrouter.ai"))
        && endpoint.AbsolutePath is RouterModelsPath or RouterUserModelsPath;

    private static bool IsService(Uri endpoint, string host) =>
        endpoint.Scheme == Uri.UriSchemeHttps && endpoint.IsDefaultPort
        && endpoint.Host.Equals(host, StringComparison.OrdinalIgnoreCase);

    private static string ResponseError(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized => "模型列表接口要求有效的 API 密钥（401）。",
        HttpStatusCode.Forbidden => "当前凭证无权访问模型列表接口（403）。",
        HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed => $"该地址不提供模型列表接口（HTTP {(int)status}），可手动添加模型。",
        HttpStatusCode.TooManyRequests => "请求过于频繁（429），请稍后重试。",
        _ => $"模型列表接口返回 HTTP {(int)status}。"
    };

    private static ProviderModelDiscoveryResult Failure(string message) => new(false, message, []);
}
