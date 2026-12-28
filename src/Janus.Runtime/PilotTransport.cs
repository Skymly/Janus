using System.ClientModel.Primitives;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Janus.Runtime;

internal static class PilotTransport
{
    internal static HttpClient Shared { get; } = CreateSharedClient();

    internal static HttpClient CreateClient(HttpMessageHandler inner) =>
        new(new PilotTransformHandler(inner), disposeHandler: true);

    private static HttpClient CreateSharedClient()
    {
        var inner = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
            KeepAlivePingDelay = TimeSpan.FromSeconds(30),
            KeepAlivePingTimeout = TimeSpan.FromSeconds(15),
            KeepAlivePingPolicy = HttpKeepAlivePingPolicy.Always
        };
        return new HttpClient(new PilotTransformHandler(inner), disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    private static readonly Uri GoChatEndpoint = new(
        ProviderPilots.All.Single(pilot => pilot.Id == "opencode-go").BaseUrl.TrimEnd('/') + "/chat/completions");

    private const int MaxGoErrorBytes = 8 * 1024;

    private static bool IsGoChatEndpoint(HttpRequestMessage request) =>
        request.Method == HttpMethod.Post
        && request.RequestUri is not null
        && string.Equals(
            request.RequestUri.AbsoluteUri,
            GoChatEndpoint.AbsoluteUri,
            StringComparison.OrdinalIgnoreCase);

    private static bool IsPilotHost(Uri? uri) =>
        uri is not null && ProviderPilots.All.Any(pilot =>
            string.Equals(new Uri(pilot.BaseUrl).Host, uri.Host, StringComparison.OrdinalIgnoreCase)
            || string.Equals(new Uri(pilot.ProbeUrl).Host, uri.Host, StringComparison.OrdinalIgnoreCase));

    private const string GoForbidden = "OpenCode Go 拒绝了模型推理请求。用量验证通过并不代表有权调用该模型。请在 OpenCode Console 核对当前密钥所属工作区、Go 订阅和模型访问策略。";
    private static readonly Dictionary<string, string> GoErrors = new()
    {
        ["EntitlementError"] = "OpenCode Go (EntitlementError)：请核对该密钥所属工作区的 Go 订阅和账户授权。",
        ["RegionError"] = "OpenCode Go (RegionError)：推理被区域策略拒绝，请联系工作区管理员核对允许的区域。",
        ["DataPolicyError"] = "OpenCode Go (DataPolicyError)：推理被工作区数据策略拒绝，请联系管理员核对该模型的隐私设置。"
    };

    // Keep only diagnostics we generated. SDK exceptions can contain the
    // complete provider response, including echoed user content or media.
    internal static string SafeHttpFailure(int status, string message)
    {
        var detail = status == 403
            ? GoErrors.Values.Append(GoForbidden).FirstOrDefault(value => message.Contains(value, StringComparison.Ordinal))
            : null;
        return $"模型请求失败（HTTP {status}）。" + detail;
    }

    private static async Task<string> DescribeGoForbiddenAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        const string fallback = GoForbidden;
        try
        {
            if (response.Content.Headers.ContentLength > MaxGoErrorBytes)
            {
                return fallback;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(1));
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            var buffer = new byte[MaxGoErrorBytes + 1];
            var total = 0;
            while (total <= MaxGoErrorBytes)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), timeout.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                total += read;
            }

            if (total > MaxGoErrorBytes || total == 0)
            {
                return fallback;
            }

            using var document = JsonDocument.Parse(buffer.AsMemory(0, total));
            if (!document.RootElement.TryGetProperty("error", out var error)
                || error.ValueKind != JsonValueKind.Object
                || !error.TryGetProperty("type", out var typeElement)
                || typeElement.ValueKind != JsonValueKind.String)
            {
                return fallback;
            }

            return GoErrors.GetValueOrDefault(typeElement.GetString()!, fallback);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return fallback;
        }
        catch (JsonException)
        {
            return fallback;
        }
        catch (IOException)
        {
            return fallback;
        }
        catch (HttpRequestException)
        {
            return fallback;
        }
        catch (InvalidOperationException)
        {
            return fallback;
        }
    }

    private sealed class PilotTransformHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri is not null
                && string.Equals(request.RequestUri.Host, "api.deepseek.com", StringComparison.OrdinalIgnoreCase)
                && request.Method == HttpMethod.Post
                && string.Equals(request.RequestUri.AbsolutePath, "/chat/completions", StringComparison.OrdinalIgnoreCase))
            {
                await InsertDeepSeekThinkingAsync(request, onlyForGoFlashModel: false, cancellationToken).ConfigureAwait(false);
            }
            else if (IsGoChatEndpoint(request))
            {
                await InsertDeepSeekThinkingAsync(request, onlyForGoFlashModel: true, cancellationToken).ConfigureAwait(false);
            }

            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode && IsPilotHost(request.RequestUri))
            {
                var safeMessage = "Provider request failed.";
                if (response.StatusCode == HttpStatusCode.Forbidden && IsGoChatEndpoint(request))
                {
                    safeMessage = await DescribeGoForbiddenAsync(response, cancellationToken).ConfigureAwait(false);
                }

                response.Content.Dispose();
                response.Content = new StringContent(
                    JsonSerializer.Serialize(new { error = new { message = safeMessage } }),
                    Encoding.UTF8,
                    "application/json");
                response.ReasonPhrase = "Provider error";
            }

            return response;
        }

        private static async Task InsertDeepSeekThinkingAsync(HttpRequestMessage request, bool onlyForGoFlashModel, CancellationToken cancellationToken)
        {
            if (request.Content is null)
            {
                return;
            }

            var body = await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var root = JsonNode.Parse(body) as JsonObject ?? new JsonObject();
            if (onlyForGoFlashModel
                && !(root["model"]?.GetValue<string>() is { } model
                    && model.StartsWith("deepseek-", StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            root["thinking"] ??= new JsonObject
            {
                ["type"] = "disabled"
            };

            var replacement = new StringContent(root.ToJsonString(), Encoding.UTF8, "application/json");
            request.Content.Dispose();
            request.Content = replacement;
        }
    }
}

internal sealed class OpenCodeGoHeadersPolicy(string sessionId) : PipelinePolicy
{
    public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        Apply(message);
        ProcessNext(message, pipeline, currentIndex);
    }

    public override async ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        Apply(message);
        await ProcessNextAsync(message, pipeline, currentIndex).ConfigureAwait(false);
    }

    private void Apply(PipelineMessage message)
    {
        message.Request.Headers.Set("x-opencode-session", sessionId);
        message.Request.Headers.Set("User-Agent", JanusProduct.UserAgent);
    }
}

internal sealed class DefaultUserAgentPolicy(string userAgent) : PipelinePolicy
{
    public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        Apply(message);
        ProcessNext(message, pipeline, currentIndex);
    }

    public override async ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        Apply(message);
        await ProcessNextAsync(message, pipeline, currentIndex).ConfigureAwait(false);
    }

    private void Apply(PipelineMessage message)
    {
        if (!message.Request.Headers.TryGetValue("User-Agent", out _))
        {
            message.Request.Headers.Set("User-Agent", userAgent);
        }
    }
}

internal sealed class CustomHeadersPolicy(IReadOnlyDictionary<string, string> headers) : PipelinePolicy
{
    public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        Apply(message);
        ProcessNext(message, pipeline, currentIndex);
    }

    public override async ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        Apply(message);
        await ProcessNextAsync(message, pipeline, currentIndex).ConfigureAwait(false);
    }

    private void Apply(PipelineMessage message)
    {
        foreach (var (name, value) in headers)
        {
            if (ProviderCatalog.IsValidHeaderName(name) && ProviderCatalog.IsValidHeaderValue(value))
            {
                message.Request.Headers.Set(name, value);
            }
        }
    }
}

internal static class OpenCodeSession
{
    public static string ForSession(string sessionId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("Janus.OpenCodeSession/v1/" + sessionId));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}

internal sealed class ModelRequestOptionsPolicy(string? reasoningEffort, string? serviceTier, string? thinkingType) : PipelinePolicy
{
    internal DeepSeekReplay? Replay { get; } = thinkingType == "enabled" ? new() : null;
    private readonly bool _rewrite = reasoningEffort != null || serviceTier != null || thinkingType != null;

    public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        if (_rewrite) Apply(message);
        ProcessNext(message, pipeline, currentIndex);
        OpenAIEventStream.Observe(message);
    }

    public override async ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        if (_rewrite) await ApplyAsync(message).ConfigureAwait(false);
        await ProcessNextAsync(message, pipeline, currentIndex).ConfigureAwait(false);
        OpenAIEventStream.Observe(message);
    }

    private void Apply(PipelineMessage message)
    {
        if (message.Request.Content is null || !IsChatCompletions(message.Request.Uri))
        {
            return;
        }

        using var ms = new MemoryStream();
        message.Request.Content.WriteTo(ms, CancellationToken.None);
        var updated = RewriteBody(ms.ToArray());
        if (updated is not null)
        {
            message.Request.Content = System.ClientModel.BinaryContent.Create(BinaryData.FromString(updated));
        }
    }

    private async ValueTask ApplyAsync(PipelineMessage message)
    {
        if (message.Request.Content is null || !IsChatCompletions(message.Request.Uri))
        {
            return;
        }

        using var ms = new MemoryStream();
        await message.Request.Content.WriteToAsync(ms, message.CancellationToken).ConfigureAwait(false);
        var updated = RewriteBody(ms.ToArray());
        if (updated is not null)
        {
            message.Request.Content = System.ClientModel.BinaryContent.Create(BinaryData.FromString(updated));
        }
    }

    private string? RewriteBody(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return null;
        }

        var root = JsonNode.Parse(bytes) as JsonObject;
        if (root is null)
        {
            return null;
        }

        Replay?.Restore(root);
        var changed = false;
        if (!string.IsNullOrWhiteSpace(reasoningEffort))
        {
            root["reasoning_effort"] = reasoningEffort;
            changed = true;
        }

        if (!string.IsNullOrWhiteSpace(serviceTier))
        {
            root["service_tier"] = serviceTier;
            changed = true;
        }

        if (thinkingType is not null)
        {
            root["thinking"] = new JsonObject { ["type"] = thinkingType };
            changed = true;
        }

        return changed ? root.ToJsonString() : null;
    }

    private static bool IsChatCompletions(Uri? uri) =>
        uri is not null && uri.AbsolutePath.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase);
}
