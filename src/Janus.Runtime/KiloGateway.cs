using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Janus.Runtime;

// The Worker can reconstruct these two messages from a closed category and a status.
internal sealed class KiloRejectionException(int status) : HttpRequestException(status switch
{
    401 => KiloGateway.InvalidTokenDetail,
    403 => KiloGateway.RestrictedDetail,
    _ => throw new ArgumentOutOfRangeException(nameof(status))
}, null, (HttpStatusCode)status);

internal static class KiloGateway
{
    internal const string InvalidTokenSummary = "Kilo 令牌无效，请在提供商设置中更新 API Key。";
    internal const string InvalidTokenDetail = "模型请求失败（HTTP 401，invalid_token）。" + InvalidTokenSummary;
    internal const string RestrictedSummary = "Kilo 账户受限，请联系 Kilo 支持。";
    internal const string RestrictedDetail = "模型请求失败（HTTP 403，account_restricted）。" + RestrictedSummary;

    internal static bool IsEndpoint(Uri? endpoint) =>
        endpoint is { Scheme: "https", IsDefaultPort: true, IdnHost: "ai-gateway.kilo.ai",
            AbsolutePath: "/api/v1" or "/api/v1/", UserInfo: "", Query: "", Fragment: "" };

    // Match structured codes only. Free-form diagnostics can echo credentials or user data.
    internal static KiloRejectionException? Rejection(int status, ReadOnlyMemory<byte> body)
    {
        if (status is not (401 or 403) || body.Length is 0 or > 8192) return null;
        try
        {
            using var json = JsonDocument.Parse(body);
            var (field, expected) = status == 401 ? ("error", "invalid_token") : ("error_type", "account_restricted");
            return json.RootElement.ValueKind == JsonValueKind.Object &&
                json.RootElement.TryGetProperty(field, out var code) &&
                code.ValueKind == JsonValueKind.String && code.ValueEquals(expected)
                ? new KiloRejectionException(status) : null;
        }
        catch (JsonException) { return null; }
    }

    // GET /models is public. Validate a model without submitting a paid inference request.
    internal static async Task<PilotCheckResult> ValidateAsync(HttpClient http, string? key, string? model,
        IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(key) || !PilotKeyStore.IsValidKey(key))
            return PilotCheckResult.Failure("请先填写有效的 Kilo API Key。");
        if (string.IsNullOrWhiteSpace(model))
            return PilotCheckResult.Failure("请先选择要验证的默认模型。");
        if (headers?.Keys.Contains("X-KiloCode-OrganizationId", StringComparer.OrdinalIgnoreCase) == true)
            return PilotCheckResult.Failure("Kilo 的个人模型验证接口不支持组织请求头，未验证此连接。");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://ai-gateway.kilo.ai/api/v1/models/validate")
            {
                Content = JsonContent.Create(new { modelId = model })
            };
            request.Headers.Authorization = new("Bearer", key.Trim());
            request.Headers.UserAgent.ParseAdd(JanusProduct.UserAgent);
            ProviderModelDiscovery.ApplyHeaders(request, headers);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            await response.Content.LoadIntoBufferAsync(64 * 1024, timeout.Token).ConfigureAwait(false);
            var bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                return PilotCheckResult.Failure(Rejection(status, bytes)?.Message ?? $"Kilo 模型验证失败（HTTP {status}）。");
            }
            using var json = JsonDocument.Parse(bytes);
            if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("valid", out var valid))
            {
                if (valid.ValueKind == JsonValueKind.True)
                    return PilotCheckResult.Success("Kilo 默认模型通过目录验证，未发起推理。");
                if (valid.ValueKind == JsonValueKind.False)
                    return PilotCheckResult.Failure("Kilo 当前目录中没有可用的默认模型，请检查模型 ID 和账户权限。");
            }
            return PilotCheckResult.Failure("Kilo 模型验证响应无效。");
        }
        catch (OperationCanceledException)
        {
            return PilotCheckResult.Failure(cancellationToken.IsCancellationRequested ? "请求已取消。" : "Kilo 模型验证超时。");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException)
        {
            return PilotCheckResult.Failure("无法获取有效的 Kilo 模型验证结果。");
        }
    }
}
