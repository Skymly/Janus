using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Janus.Runtime;

public enum ProviderUsageKind
{
    Disabled,
    DeepSeekBalance,
    OpenCodeGoUsage,
    OpenRouterCredits,
    Custom
}

public sealed record ProviderUsageField(string Label, string Path, string? Unit = null);

public sealed record ProviderUsageOptions(
    ProviderUsageKind Kind,
    string? Url = null,
    string? EnvName = null,
    string? LocalCredentialId = null,
    IReadOnlyList<ProviderUsageField>? Fields = null);

public sealed record ProviderUsageRow(string Label, string Value, string? Detail = null, DateTimeOffset? ResetsAt = null);

public sealed record ProviderUsageResult(bool Ok, string Message, IReadOnlyList<ProviderUsageRow> Rows);

public static class ProviderUsageQuery
{
    private const string DeepSeekHost = "api.deepseek.com";
    private const string OpenCodeHost = "opencode.ai";
    private const string OpenRouterHost = "openrouter.ai";
    private const string GoRoute = "/inference/go";
    private const string ZenGoRoute = "/zen/go";
    private const string InvalidPayload = "用量接口返回的内容与查询配置不匹配。";
    private const int MaxResponseBytes = 1024 * 1024;
    private const int MaxTextLength = 160;
    private static readonly Uri DeepSeekEndpoint = new("https://" + DeepSeekHost + "/user/balance");
    private static readonly Uri OpenCodeEndpoint = new("https://" + OpenCodeHost + GoRoute + "/v1/usage");
    private static readonly Uri OpenRouterEndpoint = new("https://" + OpenRouterHost + "/api/v1/credits");
    private static readonly HttpClient Client = CreateClient(useProxy: true);
    private static readonly HttpClient LoopbackClient = CreateClient(useProxy: false);

    private static HttpClient CreateClient(bool useProxy) => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = useProxy,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    });

    public static ProviderUsageOptions? Suggest(string? inferenceBaseUrl)
    {
        if (!TrySafeUri(inferenceBaseUrl, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort)
        {
            return null;
        }

        return uri.IdnHost switch
        {
            DeepSeekHost => new(ProviderUsageKind.DeepSeekBalance),
            OpenCodeHost when uri.AbsolutePath == GoRoute || uri.AbsolutePath.StartsWith(GoRoute + "/", StringComparison.Ordinal)
                || uri.AbsolutePath == ZenGoRoute || uri.AbsolutePath.StartsWith(ZenGoRoute + "/", StringComparison.Ordinal)
                => new(ProviderUsageKind.OpenCodeGoUsage),
            OpenRouterHost => new(ProviderUsageKind.OpenRouterCredits, EnvName: "OPENROUTER_MANAGEMENT_KEY"),
            _ => null
        };
    }

    public static bool TryGetEndpoint(ProviderUsageOptions options, [NotNullWhen(true)] out Uri? endpoint)
    {
        endpoint = options.Kind switch
        {
            ProviderUsageKind.DeepSeekBalance => DeepSeekEndpoint,
            ProviderUsageKind.OpenCodeGoUsage => OpenCodeEndpoint,
            ProviderUsageKind.OpenRouterCredits => OpenRouterEndpoint,
            _ => null
        };
        return endpoint is not null || (options.Kind == ProviderUsageKind.Custom && TrySafeUri(options.Url, out endpoint));
    }

    /// <summary>Checks an RFC 6901 JSON Pointer. An empty pointer identifies the root value.</summary>
    public static bool IsValidPath(string? path)
    {
        if (path is null || (path.Length > 0 && path[0] != '/'))
        {
            return false;
        }

        for (var i = 0; i < path.Length; i++)
        {
            if (path[i] == '~' && (++i == path.Length || path[i] is not ('0' or '1')))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool HasValidCustomFields(IReadOnlyList<ProviderUsageField>? fields) =>
        fields is { Count: > 0 }
        && fields.All(field => field is not null && !string.IsNullOrWhiteSpace(field.Label) && IsValidPath(field.Path));

    public static Task<ProviderUsageResult> QueryAsync(
        ProviderUsageOptions options,
        string? dedicatedUsageKey,
        string? inferenceBaseUrl,
        string? inferenceKey,
        CancellationToken cancellationToken) =>
        QueryAsync(options, dedicatedUsageKey, inferenceBaseUrl, inferenceKey, null, Environment.GetEnvironmentVariable, cancellationToken);

    internal static async Task<ProviderUsageResult> QueryAsync(
        ProviderUsageOptions options,
        string? dedicatedUsageKey,
        string? inferenceBaseUrl,
        string? inferenceKey,
        HttpClient? http,
        Func<string, string?> env,
        CancellationToken cancellationToken)
    {
        if (options.Kind == ProviderUsageKind.Disabled)
        {
            return Failure("此提供商已停用用量查询。");
        }

        if (!TryGetEndpoint(options, out var endpoint))
        {
            return Failure("请输入 HTTPS 用量地址，或使用本机回环 HTTP 地址。地址不能包含账号、查询参数或片段。");
        }

        var fields = options.Fields;
        if (options.Kind == ProviderUsageKind.Custom && !HasValidCustomFields(fields))
        {
            return Failure("请填写字段名称和有效的 JSON 路径，例如 /data/balance。");
        }

        var key = NonEmpty(dedicatedUsageKey);
        var envName = NonEmpty(options.EnvName);
        if (key is null && envName is not null)
        {
            if ((!char.IsAsciiLetter(envName[0]) && envName[0] != '_')
                || envName.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch != '_'))
            {
                return Failure("用量密钥的环境变量名称无效。");
            }

            key = NonEmpty(env(envName));
        }

        // The template, provider origin and route must all match before an inference key is reused.
        if (key is null && (options.Kind is ProviderUsageKind.DeepSeekBalance or ProviderUsageKind.OpenCodeGoUsage)
            && Suggest(inferenceBaseUrl)?.Kind == options.Kind)
        {
            key = NonEmpty(inferenceKey);
        }

        if (key is null)
        {
            if (options.Kind == ProviderUsageKind.OpenRouterCredits)
            {
                return Failure("请配置 OpenRouter 管理密钥后查询账户额度。");
            }

            if (options.Kind != ProviderUsageKind.Custom || envName is not null || options.LocalCredentialId is not null)
            {
                return Failure("未找到用量查询凭证。请检查密钥或环境变量。");
            }
        }
        else if (!PilotKeyStore.IsValidKey(key))
        {
            return Failure("用量查询密钥格式无效。");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (key is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        http ??= ProviderCatalog.IsLoopback(endpoint) ? LoopbackClient : Client;
        try
        {
            timeout.Token.ThrowIfCancellationRequested();
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return Failure(HttpError(response.StatusCode));
            }

            await response.Content.LoadIntoBufferAsync(MaxResponseBytes, timeout.Token).ConfigureAwait(false);
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token).ConfigureAwait(false);
            return options.Kind switch
            {
                ProviderUsageKind.DeepSeekBalance => ParseDeepSeek(json.RootElement),
                ProviderUsageKind.OpenCodeGoUsage => ParseOpenCode(json.RootElement),
                ProviderUsageKind.OpenRouterCredits => ParseOpenRouter(json.RootElement),
                ProviderUsageKind.Custom => ParseCustom(json.RootElement, fields!, key),
                _ => Failure(InvalidPayload)
            };
        }
        catch (OperationCanceledException)
        {
            return Failure(cancellationToken.IsCancellationRequested ? "用量查询已取消。" : "用量查询超时，请稍后重试。");
        }
        catch (JsonException)
        {
            return Failure(InvalidPayload);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return Failure("无法读取用量，请检查接口地址与网络连接。");
        }
    }

    private static bool TrySafeUri(string? value, [NotNullWhen(true)] out Uri? uri)
    {
        if (Uri.TryCreate(value?.Trim(), UriKind.Absolute, out uri)
            && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && ProviderCatalog.IsLoopback(uri)))
            && uri.Host.Length > 0 && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0)
        {
            return true;
        }

        uri = null;
        return false;
    }

    private static ProviderUsageResult ParseDeepSeek(JsonElement root)
    {
        var availability = Property(root, "is_available").ValueKind;
        var balances = Property(root, "balance_infos");
        if (availability is not (JsonValueKind.True or JsonValueKind.False) || balances.ValueKind != JsonValueKind.Array)
        {
            return Failure(InvalidPayload);
        }

        var rows = new List<ProviderUsageRow>();
        foreach (var balance in balances.EnumerateArray())
        {
            var currency = Text(Property(balance, "currency"));
            if (currency is not ("CNY" or "USD")
                || !TryAmount(Property(balance, "total_balance"), out var total))
            {
                continue;
            }

            rows.Add(new("可用余额", Money(total, currency)));
            if (TryAmount(Property(balance, "granted_balance"), out var granted))
            {
                rows.Add(new("赠送余额", Money(granted, currency)));
            }

            if (TryAmount(Property(balance, "topped_up_balance"), out var paid))
            {
                rows.Add(new("充值余额", Money(paid, currency)));
            }
        }

        if (rows.Count == 0 && balances.GetArrayLength() > 0)
        {
            return Failure(InvalidPayload);
        }

        var message = availability == JsonValueKind.True ? "DeepSeek 账户可调用 API。" : "DeepSeek 账户余额不足。";
        return new ProviderUsageResult(true, message, rows);
    }

    private static ProviderUsageResult ParseOpenCode(JsonElement root)
    {
        var rows = new List<ProviderUsageRow>();
        var usage = Property(root, "usage");
        foreach (var (field, label) in new[] { ("rolling", "5 小时"), ("weekly", "本周"), ("monthly", "本月") })
        {
            var meter = Property(usage, field);
            var state = Text(Property(meter, "status")) switch
            {
                "ok" => "有可用额度",
                "rate-limited" => "已达到限额",
                _ => null
            };
            if (state is null)
            {
                continue;
            }

            var percent = Property(meter, "percent");
            var percentText = percent.ValueKind == JsonValueKind.Number && percent.TryGetInt32(out var n) && n is >= 0 and <= 100
                ? n.ToString(CultureInfo.InvariantCulture) + "% 已用"
                : null;
            var reset = Property(meter, "resetsAt");
            var resetsAt = reset.ValueKind == JsonValueKind.String && reset.TryGetDateTimeOffset(out var date) ? date : (DateTimeOffset?)null;
            rows.Add(new(label, percentText ?? state, percentText is null ? null : state, resetsAt));
        }

        return rows.Count > 0 ? Success(rows) : Failure(InvalidPayload);
    }

    private static ProviderUsageResult ParseOpenRouter(JsonElement root)
    {
        var data = Property(root, "data");
        if (!TryAmount(Property(data, "total_credits"), out var total) || total < 0
            || !TryAmount(Property(data, "total_usage"), out var used) || used < 0)
        {
            return Failure(InvalidPayload);
        }

        return Success([
            new("剩余额度", Money(total - used, "USD")),
            new("累计购买", Money(total, "USD")),
            new("累计使用", Money(used, "USD"))
        ]);
    }

    private static ProviderUsageResult ParseCustom(JsonElement root, IReadOnlyList<ProviderUsageField> fields, string? key)
    {
        var rows = new List<ProviderUsageRow>();
        foreach (var field in fields)
        {
            var value = Select(root, field.Path);
            var display = value.ValueKind switch
            {
                JsonValueKind.Number => value.GetRawText(),
                JsonValueKind.String => Text(value),
                JsonValueKind.True => "是",
                JsonValueKind.False => "否",
                _ => null
            };
            if (display is null || display.Length > MaxTextLength || display.Any(char.IsControl)
                || (key is not null && display.Contains(key, StringComparison.Ordinal)))
            {
                continue;
            }

            var unit = NonEmpty(field.Unit);
            rows.Add(new(field.Label, unit is null ? display : display + " " + unit));
        }

        if (rows.Count == 0)
        {
            return Failure(InvalidPayload);
        }

        return rows.Count == fields.Count
            ? Success(rows)
            : new ProviderUsageResult(true, $"已读取 {rows.Count}/{fields.Count} 个用量字段。", rows);
    }

    private static JsonElement Select(JsonElement value, string path)
    {
        if (path.Length == 0)
        {
            return value;
        }

        foreach (var segment in path[1..].Split('/'))
        {
            var name = segment.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            if (value.ValueKind == JsonValueKind.Object)
            {
                value = Property(value, name);
            }
            else if (value.ValueKind == JsonValueKind.Array && (name.Length == 1 || !name.StartsWith('0')) && name.All(char.IsAsciiDigit)
                && int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < value.GetArrayLength())
            {
                value = value[index];
            }
            else
            {
                return default;
            }
        }

        return value;
    }

    private static JsonElement Property(JsonElement node, string name) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var value) ? value : default;

    private static bool TryAmount(JsonElement value, out decimal amount)
    {
        if (value.ValueKind == JsonValueKind.Number)
        {
            return value.TryGetDecimal(out amount);
        }

        return decimal.TryParse(Text(value), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount);
    }

    private static string Money(decimal number, string currency) => number.ToString(CultureInfo.InvariantCulture) + " " + currency;

    private static string? Text(JsonElement value) => value.ValueKind == JsonValueKind.String ? NonEmpty(value.GetString()) : null;

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static ProviderUsageResult Success(IReadOnlyList<ProviderUsageRow> rows) => new(true, "已更新用量。", rows);

    private static ProviderUsageResult Failure(string message) => new(false, message, []);

    private static string HttpError(HttpStatusCode code) => code switch
    {
        HttpStatusCode.Unauthorized => "用量接口要求有效的密钥（401）。",
        HttpStatusCode.Forbidden => "当前密钥无权查询用量（403）。",
        HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed => $"该地址不支持用量查询（HTTP {(int)code}）。",
        HttpStatusCode.TooManyRequests => "用量查询过于频繁（429），请稍后重试。",
        _ => $"用量接口返回 HTTP {(int)code}。"
    };
}
