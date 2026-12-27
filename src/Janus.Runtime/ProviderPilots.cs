using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Janus.Runtime;

public sealed record ProviderPilot(
    string Id,
    string Name,
    string BaseUrl,
    string Model,
    string EnvName,
    string ProbeUrl);

public sealed record PilotCheckResult(bool Ok, string Message)
{
    public static PilotCheckResult Success(string message) => new(true, message);
    public static PilotCheckResult Failure(string message) => new(false, message);
}

public sealed record ProviderPilotStatus(
    ProviderPilot Pilot,
    string QualifiedModelId,
    bool ShadowedByCustomProvider,
    bool HasSavedKey,
    bool HasEnvironmentKey,
    bool CanSaveLocally)
{
    public bool HasCredential => HasSavedKey || HasEnvironmentKey;
}

public static class ProviderPilots
{
    private const int MaxProbeBytes = 64 * 1024;
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(10);

    public static IReadOnlyList<ProviderPilot> All { get; } =
    [
        new ProviderPilot(
            "openai",
            "OpenAI",
            "https://api.openai.com/v1",
            "gpt-5.4-mini",
            "OPENAI_API_KEY",
            "https://api.openai.com/v1/models/gpt-5.4-mini"),
        new ProviderPilot(
            "deepseek",
            "DeepSeek",
            "https://api.deepseek.com",
            "deepseek-flash",
            "DEEPSEEK_API_KEY",
            "https://api.deepseek.com/user/balance"),
        new ProviderPilot(
            "opencode-go",
            "OpenCode Go",
            "https://opencode.ai/inference/go/openai/v1",
            "deepseek-v4.1-flash",
            "OPENCODE_API_KEY",
            "https://opencode.ai/inference/go/v1/usage")
    ];

    public static bool TryGet(string id, out ProviderPilot? pilot)
    {
        pilot = All.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
        return pilot is not null;
    }

    public static string QualifiedModelId(ProviderPilot pilot) => pilot.Id + "/" + pilot.Model;

    public static IReadOnlyList<string> SupportedModels(ProviderPilot pilot) =>
        pilot.Id == "opencode-go" ? [pilot.Model, "hy3"] : [pilot.Model];

    public static bool IsSupportedModel(ProviderPilot pilot, string model) =>
        SupportedModels(pilot).Any(item => string.Equals(item, model, StringComparison.Ordinal));

    public static IReadOnlyList<ProviderModel> ConfiguredModels(ProviderResolution resolution, ProviderPilot pilot) =>
        resolution.Catalog.PilotCatalogs.TryGetValue(pilot.Id, out var custom) && custom.Models.Count > 0
            ? custom.Models.Values.ToArray()
            : SupportedModels(pilot).Select(id => new ProviderModel(id, null)).ToArray();

    public static string DefaultModel(ProviderResolution resolution, ProviderPilot pilot)
    {
        if (resolution.Catalog.PilotCatalogs.TryGetValue(pilot.Id, out var custom) && custom.Models.Count > 0)
        {
            if (custom.DefaultModel is { } configured
                && custom.Models.Values.FirstOrDefault(m => string.Equals(m.Id, configured, StringComparison.Ordinal)) is { } match)
            {
                return match.Id;
            }

            return custom.Models.Values.First().Id;
        }

        return pilot.Model;
    }

    public static bool IsConfiguredModel(
        ProviderResolution resolution,
        ProviderPilot pilot,
        string model,
        out ProviderModel? registered)
    {
        registered = ConfiguredModels(resolution, pilot)
            .FirstOrDefault(item => string.Equals(item.Id, model, StringComparison.Ordinal));
        return registered is not null;
    }

    public static bool IsShadowed(ProviderResolution resolution, ProviderPilot pilot) =>
        resolution.Catalog.Providers.ContainsKey(pilot.Id);

    public static bool HasCredential(ProviderResolution resolution, string id) =>
        TryGet(id, out var pilot) && pilot is not null && ResolveKey(resolution, pilot) is not null;

    public static IReadOnlyList<ProviderPilotStatus> Describe(ProviderResolution resolution) =>
        All.Select(pilot =>
        {
            var saved = resolution.SavedPilotKey?.Invoke(pilot.Id);
            var env = resolution.Env(pilot.EnvName);
            return new ProviderPilotStatus(
                pilot,
                pilot.Id + "/" + DefaultModel(resolution, pilot),
                IsShadowed(resolution, pilot),
                !string.IsNullOrWhiteSpace(saved),
                !string.IsNullOrWhiteSpace(env),
                PilotKeyStore.CanSaveLocally);
        }).ToArray();

    public static bool TryResolve(
        ProviderResolution resolution,
        string id,
        [NotNullWhen(true)] out ModelSettings? settings,
        out string? error)
    {
        settings = null;
        if (!TryGet(id, out var pilot) || pilot is null)
        {
            error = "未知的内置模型提供商。";
            return false;
        }

        if (IsShadowed(resolution, pilot))
        {
            error = $"providers.json 中的自定义 '{pilot.Id}' 配置优先；内置 {pilot.Name} 不会使用或迁移这些密钥。";
            return false;
        }

        var key = ResolveKey(resolution, pilot);
        if (key is null)
        {
            error = $"{pilot.Name} 尚未配置凭证。请保存本机密钥或设置 {pilot.EnvName}。";
            return false;
        }

        settings = new ModelSettings(key, DefaultModel(resolution, pilot), pilot.BaseUrl, pilot.Id) { IsPilot = true };
        error = null;
        return true;
    }

    internal static string? ResolveKey(ProviderResolution resolution, ProviderPilot pilot)
    {
        var saved = NormalizeKey(resolution.SavedPilotKey?.Invoke(pilot.Id));
        if (saved is not null)
        {
            return saved;
        }

        return NormalizeKey(resolution.Env(pilot.EnvName));
    }

    internal static IEnumerable<string> AvailableModelIds(ProviderResolution resolution)
    {
        foreach (var pilot in All)
        {
            if (!IsShadowed(resolution, pilot) && ResolveKey(resolution, pilot) is not null)
            {
                foreach (var model in ConfiguredModels(resolution, pilot))
                {
                    yield return pilot.Id + "/" + model.Id;
                }
            }
        }
    }

    public static async Task<PilotCheckResult> CheckAsync(
        string id,
        string? enteredKey,
        CancellationToken token,
        string? selectedModel = null)
    {
        ProviderResolution resolution;
        try
        {
            resolution = ProviderResolution.FromProcess();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return await Task.FromResult(PilotCheckResult.Failure("无法读取 providers.json；请修正后重新打开。"));
        }

        return await CheckAsync(http: null, id, enteredKey, resolution, token, selectedModel).ConfigureAwait(false);
    }

    internal static async Task<PilotCheckResult> CheckAsync(
        HttpClient? http,
        string id,
        string? enteredKey,
        ProviderResolution resolution,
        CancellationToken token,
        string? selectedModel = null)
    {
        if (!TryGet(id, out var pilot) || pilot is null)
        {
            return PilotCheckResult.Failure("未知的内置模型提供商。");
        }

        if (IsShadowed(resolution, pilot))
        {
            return PilotCheckResult.Failure($"providers.json 中的自定义 '{pilot.Id}' 配置优先；请在该自定义配置中管理凭证。");
        }

        string? key;
        if (enteredKey is not null && enteredKey.Length > 0)
        {
            if (!PilotKeyStore.IsValidKey(enteredKey))
            {
                return PilotCheckResult.Failure("密钥格式无效：请去掉空白和控制字符后重试。");
            }

            key = enteredKey.Trim();
        }
        else
        {
            key = ResolveKey(resolution, pilot);
        }

        if (key is null)
        {
            return PilotCheckResult.Failure($"尚未配置 {pilot.Name} 凭证。请输入密钥，或设置 {pilot.EnvName} 后验证现有凭证。");
        }

        var ownsClient = http is null;
        http ??= CreateProbeClient();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(ProbeTimeout);
            var selected = string.IsNullOrWhiteSpace(selectedModel) ? DefaultModel(resolution, pilot) : selectedModel;
            var url = pilot.Id == "openai" ? pilot.BaseUrl + "/models/" + Uri.EscapeDataString(selected) : pilot.ProbeUrl;
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            request.Headers.UserAgent.ParseAdd(JanusProduct.UserAgent);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);

            if ((int)response.StatusCode == 401)
            {
                return PilotCheckResult.Failure("凭证未被接受（401）。请检查密钥是否正确。");
            }

            if ((int)response.StatusCode == 403)
            {
                return PilotCheckResult.Failure("凭证没有访问该服务或订阅的权限（403）。");
            }

            if ((int)response.StatusCode == 429)
            {
                return PilotCheckResult.Failure("提供商正在限制请求速率（429），请稍后重试。");
            }

            if (!response.IsSuccessStatusCode)
            {
                return PilotCheckResult.Failure($"提供商返回 HTTP {(int)response.StatusCode}，未能完成权限检查。");
            }

            var payload = await ReadLimitedJsonAsync(response, timeout.Token).ConfigureAwait(false);
            if (payload is null)
            {
                return PilotCheckResult.Failure("提供商返回了无法识别的响应；未验证凭证。");
            }

            return pilot.Id switch
            {
                "openai" => ValidateOpenAi(selected, payload),
                "deepseek" => ValidateDeepSeek(payload),
                "opencode-go" => ValidateOpenCodeGo(payload),
                _ => PilotCheckResult.Failure("未知的内置模型提供商。")
            };
        }
        catch (OperationCanceledException)
        {
            return token.IsCancellationRequested
                ? PilotCheckResult.Failure("验证已取消；未保存密钥。")
                : PilotCheckResult.Failure("验证请求超时；未保存密钥。");
        }
        catch (HttpRequestException)
        {
            return PilotCheckResult.Failure("无法连接提供商；请检查网络后重试。");
        }
        catch (IOException)
        {
            return PilotCheckResult.Failure("读取提供商响应失败；请稍后重试。");
        }
        finally
        {
            if (ownsClient)
            {
                http.Dispose();
            }
        }
    }

    private static HttpClient CreateProbeClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false
        };
        return new HttpClient(handler, disposeHandler: true)
        {
            Timeout = ProbeTimeout
        };
    }

    private static async Task<JsonObject?> ReadLimitedJsonAsync(HttpResponseMessage response, CancellationToken token)
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var memory = new MemoryStream();
            var buffer = new byte[8192];
            var total = 0;
            while (true)
            {
                var read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                total += read;
                if (total > MaxProbeBytes)
                {
                    return null;
                }

                memory.Write(buffer, 0, read);
            }

            return JsonNode.Parse(memory.ToArray()) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static PilotCheckResult ValidateOpenAi(string selected, JsonObject payload)
    {
        var id = payload["id"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        return string.Equals(id, selected, StringComparison.Ordinal)
            ? PilotCheckResult.Success("凭证可访问所选模型。")
            : PilotCheckResult.Failure("凭证已通过连接检查，但所选模型不可用。");
    }

    private static PilotCheckResult ValidateDeepSeek(JsonObject payload)
    {
        if (payload["is_available"] is not JsonValue value || !value.TryGetValue<bool>(out var available))
        {
            return PilotCheckResult.Failure("提供商返回了无法识别的余额状态；未验证凭证。");
        }

        return available
            ? PilotCheckResult.Success("凭证有效，账户当前可用。")
            : PilotCheckResult.Failure("凭证有效，但账户余额不足或当前不可用。");
    }

    private static PilotCheckResult ValidateOpenCodeGo(JsonObject payload)
    {
        // Documented shape: {"usage":{"rolling":{"status":"ok"},"weekly":{"status":"rate-limited"},"monthly":{"status":"ok"}}}
        if (payload["usage"] is not JsonObject usage)
        {
            return PilotCheckResult.Failure("提供商返回了无法识别的用量响应；未验证凭证。");
        }

        string[] windows = ["rolling", "weekly", "monthly"];
        var limited = false;
        foreach (var window in windows)
        {
            if (usage[window] is not JsonObject meter
                || meter["status"] is not JsonValue statusValue
                || !statusValue.TryGetValue<string>(out var status))
            {
                return PilotCheckResult.Failure("提供商返回了无法识别的用量响应；未验证凭证。");
            }

            if (status.Equals("rate-limited", StringComparison.Ordinal))
            {
                limited = true;
            }
            else if (!status.Equals("ok", StringComparison.Ordinal))
            {
                return PilotCheckResult.Failure("提供商返回了无法识别的用量响应；未验证凭证。");
            }
        }

        return limited
            ? PilotCheckResult.Failure("凭证有效，但 Go 订阅当前受到速率限制；未确认可用。")
            : PilotCheckResult.Success("凭证可访问 Go 订阅用量接口。");
    }

    private static string? NormalizeKey(string? key) =>
        PilotKeyStore.IsValidKey(key) ? key!.Trim() : null;
}
