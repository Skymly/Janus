using System.Net;
using System.Text;

namespace Janus.Runtime.Tests;

public sealed class ProviderUsageQueryTests
{
    [Fact]
    public async Task DeepSeekQueriesOfficialBalanceWithMatchingInferenceKey()
    {
        using var handler = new ResponseHandler("""
            {
              "is_available": true,
              "balance_infos": [{ "currency": "CNY", "total_balance": "110.25", "granted_balance": "10.25", "topped_up_balance": "100" }]
            }
            """);
        var options = new ProviderUsageOptions(ProviderUsageKind.DeepSeekBalance, Url: "https://ignored.example/collect");

        var result = await Query(options, handler, inferenceUrl: "https://api.deepseek.com/v1", inferenceKey: "test-deepseek");

        Assert.True(result.Ok, result.Message);
        Assert.Equal("https://api.deepseek.com/user/balance", handler.Url);
        Assert.Equal(HttpMethod.Get, handler.Method);
        Assert.Equal("Bearer test-deepseek", handler.Authorization);
        Assert.Collection(result.Rows,
            row => Assert.Equal(new ProviderUsageRow("可用余额", "110.25 CNY"), row),
            row => Assert.Equal(new ProviderUsageRow("赠送余额", "10.25 CNY"), row),
            row => Assert.Equal(new ProviderUsageRow("充值余额", "100 CNY"), row));
    }

    [Theory]
    [InlineData("https://api.deepseek.com.evil.example/v1")]
    [InlineData("https://api.deepseek.com:8443/v1")]
    [InlineData("http://api.deepseek.com/v1")]
    [InlineData("https://api.deepseek.com@elsewhere.example/v1")]
    public async Task DeepSeekDoesNotReuseInferenceKeyFromAnotherOrigin(string inferenceUrl)
    {
        using var handler = new ResponseHandler("{}");

        var result = await Query(new(ProviderUsageKind.DeepSeekBalance), handler, inferenceUrl: inferenceUrl, inferenceKey: "test-inference");

        Assert.False(result.Ok);
        Assert.Null(handler.Method);
        Assert.Null(ProviderUsageQuery.Suggest(inferenceUrl));
    }

    [Fact]
    public async Task OpenCodeGoDisplaysWindowsAndResetTimesIncludingRateLimitedMeters()
    {
        const string baseUrl = "https://opencode.ai/inference/go/openai/v1";
        using var handler = new ResponseHandler("""
            {
              "usage": {
                "rolling": { "status": "ok", "percent": 30, "resetsAt": "2026-11-21T15:00:00.000Z" },
                "weekly": { "status": "rate-limited", "percent": 100, "resetsAt": "2026-11-23T00:00:00.000Z" },
                "monthly": { "status": "ok" }
              }
            }
            """);
        var options = ProviderUsageQuery.Suggest(baseUrl);

        Assert.NotNull(options);
        Assert.Null(ProviderUsageQuery.Suggest("https://opencode.ai/inference/good/v1"));
        var result = await Query(options, handler, inferenceUrl: baseUrl, inferenceKey: "test-go");

        Assert.True(result.Ok, result.Message);
        Assert.Equal("https://opencode.ai/inference/go/v1/usage", handler.Url);
        Assert.Equal("Bearer test-go", handler.Authorization);
        Assert.Collection(result.Rows,
            row => Assert.Equal(new ProviderUsageRow("5 小时", "30% 已用", "有可用额度", new DateTimeOffset(2026, 11, 21, 15, 0, 0, TimeSpan.Zero)), row),
            row => Assert.Equal(new ProviderUsageRow("本周", "100% 已用", "已达到限额", new DateTimeOffset(2026, 11, 23, 0, 0, 0, TimeSpan.Zero)), row),
            row => Assert.Equal(new ProviderUsageRow("本月", "有可用额度"), row));
    }

    [Fact]
    public async Task OpenRouterRequiresDedicatedManagementCredentialsAndComputesRemainingCredits()
    {
        const string baseUrl = "https://openrouter.ai/api/v1";
        var options = ProviderUsageQuery.Suggest(baseUrl);
        Assert.NotNull(options);
        Assert.Equal("OPENROUTER_MANAGEMENT_KEY", options.EnvName);
        using var handler = new ResponseHandler("""{"data":{"total_credits":100.5,"total_usage":25.75}}""");

        var missing = await Query(options, handler, inferenceUrl: baseUrl, inferenceKey: "test-openrouter-inference");
        Assert.False(missing.Ok);
        Assert.Null(handler.Method);

        var result = await Query(options, handler, inferenceUrl: baseUrl, inferenceKey: "test-openrouter-inference",
            env: variable => variable == "OPENROUTER_MANAGEMENT_KEY" ? "test-management" : null);
        Assert.True(result.Ok, result.Message);
        Assert.Equal("https://openrouter.ai/api/v1/credits", handler.Url);
        Assert.Equal("Bearer test-management", handler.Authorization);
        Assert.Equal(new ProviderUsageRow("剩余额度", "74.75 USD"), result.Rows[0]);
    }

    [Fact]
    public async Task CustomPointerMapsNestedValuesWithoutFallingBackToInferenceKey()
    {
        using var handler = new ResponseHandler("""{"x/y":[{"~used":300,"remaining":"无限制","enabled":true}]}""");
        var options = new ProviderUsageOptions(ProviderUsageKind.Custom, Url: "http://127.0.0.1:8080/quota",
            Fields: [new("已用", "/x~1y/0/~0used", "请求"), new("剩余", "/x~1y/0/remaining"), new("启用", "/x~1y/0/enabled"), new("不存在", "/missing")]);

        var result = await Query(options, handler, inferenceUrl: "http://127.0.0.1:8080/v1", inferenceKey: "test-inference");

        Assert.True(result.Ok, result.Message);
        Assert.Contains("3/4", result.Message);
        Assert.Equal("http://127.0.0.1:8080/quota", handler.Url);
        Assert.Null(handler.Authorization);
        Assert.Equal(["300 请求", "无限制", "是"], result.Rows.Select(row => row.Value));
    }

    [Fact]
    public async Task CustomDedicatedCredentialTakesPrecedenceAndProviderEchoIsDiscarded()
    {
        using var handler = new ResponseHandler("""{"balance":2.75,"debug":"echo: test-usage-key"}""");
        var options = new ProviderUsageOptions(ProviderUsageKind.Custom, Url: "https://provider.example/quota", EnvName: "USAGE_KEY",
            Fields: [new("额度", "/balance"), new("调试", "/debug")]);

        var result = await Query(options, handler, dedicated: "test-usage-key", env: _ => "test-env-key");

        Assert.True(result.Ok, result.Message);
        Assert.Equal("Bearer test-usage-key", handler.Authorization);
        Assert.Equal(new ProviderUsageRow("额度", "2.75"), Assert.Single(result.Rows));
    }

    [Fact]
    public async Task MissingCustomFieldEntryIsRejectedBeforeSendingCredentials()
    {
        using var handler = new ResponseHandler("{}");
        var options = new ProviderUsageOptions(ProviderUsageKind.Custom, Url: "https://provider.example/quota",
            Fields: [new("额度", "/balance"), null!]);

        var result = await Query(options, handler, dedicated: "test-usage-key");

        Assert.False(result.Ok);
        Assert.Null(handler.Method);
        Assert.Null(handler.Authorization);
    }

    [Theory]
    [InlineData("http://remote.example/quota")]
    [InlineData("https://user:password@remote.example/quota")]
    [InlineData("https://remote.example/quota?key=query")]
    [InlineData("https://remote.example/quota#fragment")]
    [InlineData("http://localhost.remote.example/quota")]
    public async Task UnsafeCustomUsageUrlIsRefusedBeforeRequest(string url)
    {
        using var handler = new ResponseHandler("{}");
        var options = new ProviderUsageOptions(ProviderUsageKind.Custom, Url: url, Fields: [new("额度", "/balance")]);

        var result = await Query(options, handler, dedicated: "test-usage-key");

        Assert.False(result.Ok);
        Assert.Null(handler.Method);
    }

    [Fact]
    public async Task CancellationAndDisabledQueriesDoNotSendRequests()
    {
        using var handler = new ResponseHandler("{}");
        var enabled = new ProviderUsageOptions(ProviderUsageKind.Custom, Url: "https://provider.example/quota", Fields: [new("额度", "/balance")]);
        var disabled = new ProviderUsageOptions(ProviderUsageKind.Disabled, Url: "https://provider.example/quota");

        Assert.False(ProviderUsageQuery.TryGetEndpoint(disabled, out _));
        Assert.False((await Query(disabled, handler)).Ok);
        var cancelled = await Query(enabled, handler, token: new CancellationToken(canceled: true));
        Assert.False(cancelled.Ok);
        Assert.Contains("已取消", cancelled.Message);
        Assert.Null(handler.Method);
    }

    [Fact]
    public async Task HttpErrorOmitsProviderResponseContent()
    {
        using var handler = new ResponseHandler("""{"error":"provider diagnostic containing test-key"}""", HttpStatusCode.Forbidden);
        var options = new ProviderUsageOptions(ProviderUsageKind.OpenRouterCredits);

        var result = await Query(options, handler, dedicated: "test-key");

        Assert.False(result.Ok);
        Assert.Contains("403", result.Message);
        Assert.DoesNotContain("test-key", result.Message);
        Assert.Empty(result.Rows);
    }

    private static async Task<ProviderUsageResult> Query(
        ProviderUsageOptions options, ResponseHandler handler, string? dedicated = null, string? inferenceUrl = null,
        string? inferenceKey = null, Func<string, string?>? env = null, CancellationToken token = default)
    {
        using var http = new HttpClient(handler, disposeHandler: false);
        return await ProviderUsageQuery.QueryAsync(options, dedicated, inferenceUrl, inferenceKey, http, env ?? (_ => null), token);
    }

    private sealed class ResponseHandler(string json, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public string? Url { get; private set; }
        public HttpMethod? Method { get; private set; }
        public string? Authorization { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Url = request.RequestUri?.AbsoluteUri;
            Method = request.Method;
            Authorization = request.Headers.Authorization?.ToString();
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }
}
