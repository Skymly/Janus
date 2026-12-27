using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Janus.Host.Tests;

internal sealed class RemoteMcpFixture : IAsyncDisposable
{
    private const string Schema = """
        {"type":"object","properties":{"payload":{"type":"object","properties":{"items":{"type":"array","items":{"type":"integer"}}}}}}
        """;
    private readonly WebApplication _app;
    private readonly Channel<JsonObject> _events = Channel.CreateUnbounded<JsonObject>();
    private readonly CancellationTokenSource _sessionEnded = new();
    private int _session;
    private volatile string? _expired;

    internal record Request(string Method, string Rpc, string Authorization, string Session, string Version, JsonNode? Arguments);
    internal ConcurrentQueue<Request> Requests { get; } = new();
    internal string? ClientVersion { get; private set; }
    internal TaskCompletionSource HeldCallCanceled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Uri Url(string path = "/mcp") => new(_app.Urls.Single() + path);
    internal void ExpireNextCall() => _expired = "mcp-" + _session;

    private RemoteMcpFixture(bool streamResponses, Uri? otherOrigin)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
        builder.WebHost.UseKestrelCore().ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Logging.ClearProviders();
        builder.Services.AddRouting();
        _app = builder.Build();
        _app.MapPost("/mcp", context => HandleRpcAsync(context, streamResponses, legacy: false));
        _app.MapPost("/messages", context => HandleRpcAsync(context, streamResponses: false, legacy: true));
        _app.MapMethods("/mcp", ["DELETE"], context =>
        {
            Requests.Enqueue(Capture(context, "disconnect"));
            _sessionEnded.Cancel();
            context.Response.StatusCode = StatusCodes.Status204NoContent;
            return Task.CompletedTask;
        });
        _app.MapGet("/sse", async context =>
        {
            Requests.Enqueue(Capture(context, "connect"));
            context.Response.ContentType = "text/event-stream";
            var endpoint = otherOrigin is null ? "/messages" : otherOrigin.AbsoluteUri;
            await context.Response.WriteAsync($"event: endpoint\ndata: {endpoint}\n\n");
            await foreach (var response in _events.Reader.ReadAllAsync(context.RequestAborted))
                await context.Response.WriteAsync($"event: message\ndata: {response.ToJsonString()}\n\n");
        });
        if (otherOrigin is not null)
        {
            _app.MapPost("/redirect", context =>
            {
                Requests.Enqueue(Capture(context, "redirect"));
                context.Response.Redirect(otherOrigin.AbsoluteUri, permanent: false, preserveMethod: true);
                return Task.CompletedTask;
            });
        }
    }

    internal static async Task<RemoteMcpFixture> StartAsync(bool streamResponses = false, Uri? otherOrigin = null)
    {
        var fixture = new RemoteMcpFixture(streamResponses, otherOrigin);
        await fixture._app.StartAsync();
        return fixture;
    }

    private async Task HandleRpcAsync(HttpContext context, bool streamResponses, bool legacy)
    {
        var message = await JsonNode.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
        var method = message!["method"]!.GetValue<string>();
        var args = message["params"]?["arguments"];
        Requests.Enqueue(Capture(context, method, args));
        var id = message["id"];
        if (id is null)
        {
            context.Response.StatusCode = StatusCodes.Status202Accepted;
            return;
        }

        var session = context.Request.Headers["Mcp-Session-Id"].ToString();
        if (session == _expired || method == "initialize" && session.Length != 0)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var response = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone() };
        switch (method)
        {
            case "initialize":
                ClientVersion = message["params"]?["clientInfo"]?["version"]?.GetValue<string>();
                if (!legacy) context.Response.Headers["Mcp-Session-Id"] = "mcp-" + Interlocked.Increment(ref _session);
                response["result"] = JsonSerializer.SerializeToNode(new
                {
                    protocolVersion = legacy ? "2024-11-05" : "2025-11-25",
                    capabilities = new { tools = new { } },
                    serverInfo = new { name = "fixture", version = "1" }
                });
                break;
            case "tools/list":
                response["result"] = message["params"]?["cursor"] is null
                    ? new JsonObject { ["tools"] = new JsonArray(Tool("echo")), ["nextCursor"] = "page2" }
                    : new JsonObject { ["tools"] = new JsonArray(Tool("other")) };
                break;
            case "tools/call":
                if (args?["hold"]?.GetValue<bool>() == true)
                {
                    using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, _sessionEnded.Token);
                    try { await Task.Delay(Timeout.Infinite, stop.Token); }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested) { HeldCallCanceled.TrySetResult(); }
                    return;
                }
                var token = context.Request.Headers.Authorization.ToString().Split(' ').Last();
                response["result"] = new JsonObject
                {
                    ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = token.Length == 0 ? "ok" : "echo " + token }),
                    ["structuredContent"] = new JsonObject { ["input"] = args?.DeepClone(), ["credential"] = token },
                    ["isError"] = args?["fail"]?.GetValue<bool>() ?? false
                };
                break;
            default:
                response["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Unknown method" };
                break;
        }

        if (legacy)
        {
            await _events.Writer.WriteAsync(response, context.RequestAborted);
            context.Response.StatusCode = StatusCodes.Status202Accepted;
        }
        else if (streamResponses)
        {
            context.Response.ContentType = "text/event-stream";
            await context.Response.WriteAsync($": ready\n\nevent: message\ndata: {response.ToJsonString()}\n\n");
        }
        else
        {
            await context.Response.WriteAsJsonAsync(response);
        }
    }

    private static Request Capture(HttpContext context, string method, JsonNode? args = null) => new(context.Request.Method, method,
        context.Request.Headers.Authorization.ToString(), context.Request.Headers["Mcp-Session-Id"].ToString(),
        context.Request.Headers["MCP-Protocol-Version"].ToString(), args);

    private static JsonObject Tool(string name) => new() { ["name"] = name, ["description"] = name, ["inputSchema"] = JsonNode.Parse(Schema) };

    public async ValueTask DisposeAsync()
    {
        _events.Writer.TryComplete();
        _sessionEnded.Cancel();
        await _app.StopAsync();
        await _app.DisposeAsync();
        _sessionEnded.Dispose();
    }
}
