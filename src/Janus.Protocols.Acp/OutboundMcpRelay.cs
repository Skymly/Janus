using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Janus.Runtime;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;

namespace Janus.Protocols.Acp;

/// <summary>One External Turn's tool surface over the ACP agent's negotiated MCP transport.</summary>
internal sealed class OutboundMcpRelay : IAsyncDisposable
{
    private readonly string _secret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    private readonly string _transport;
    private readonly CancellationTokenSource _lifetime;
    private readonly WebApplication _app;
    private volatile bool _promptActive;

    private OutboundMcpRelay(string transport, TurnRequest request, ApprovalGate approvals, Func<RuntimeEvent, Task> emit,
        CancellationToken cancellationToken)
    {
        _transport = transport;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var stop = _lifetime.Token;
        var tools = new Lazy<Task<List<(McpBinding Binding, Tool ProtocolTool)>>>(() => BindToolsAsync(request.Extra, stop));
        var authorization = Encoding.UTF8.GetBytes("Bearer " + _secret);

        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrelCore().ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, 0);
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 1024 * 1024;
        });
        builder.Services.AddRouting();
        builder.Services.AddMcpServer(options => options.ServerInfo = new Implementation { Name = "janus", Version = JanusProduct.Version })
            .WithHttpTransport(options =>
            {
                options.SessionMode = HttpServerSessionMode.StatefulForInitializeClients;
#pragma warning disable MCP9004 // ACP agents may advertise only the legacy SSE transport.
                options.EnableLegacySse = transport == "sse";
#pragma warning restore MCP9004
            })
            .WithListToolsHandler(async (_, token) => new ListToolsResult
            {
                Tools = (await tools.Value.WaitAsync(token).ConfigureAwait(false))
                    .Where(item => item.Binding.Client.IsAvailable).Select(item => item.ProtocolTool).ToList()
            })
            .WithCallToolHandler(async (context, token) =>
            {
                if (!_promptActive) return Error("Janus MCP tools can be called only during the active prompt.");

                using var call = CancellationTokenSource.CreateLinkedTokenSource(token, stop);
                var available = await tools.Value.WaitAsync(call.Token).ConfigureAwait(false);
                var binding = available.Select(item => item.Binding)
                    .FirstOrDefault(item => item.FunctionName == context.Params?.Name && item.Client.IsAvailable);
                if (binding is null) return Error("This MCP tool is unavailable in the current Turn.");

                var workspace = new WorkspaceTools(request, approvals, emit, call.Token);
                var arguments = JsonSerializer.SerializeToElement(context.Params!.Arguments ?? new Dictionary<string, JsonElement>());
                var result = await workspace.CallMcpToolAsync(binding, arguments, Redact).ConfigureAwait(false);
                return result.Payload.Deserialize<CallToolResult>(McpJsonUtilities.ProtocolOptions)!;
            });

        _app = builder.Build();
        _app.Use(async (context, next) =>
        {
            var expectedHost = $"127.0.0.1:{context.Connection.LocalPort}";
            if (context.Request.Host.Value != expectedHost ||
                context.Request.Headers.TryGetValue("Origin", out var origin) && origin.ToString() != "http://" + expectedHost)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            var header = Encoding.UTF8.GetBytes(context.Request.Headers.Authorization.ToString());
            if (stop.IsCancellationRequested || !CryptographicOperations.FixedTimeEquals(header, authorization))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }
            await next(context).ConfigureAwait(false);
        });
        _app.MapMcp("/mcp");
    }

    internal static async Task<OutboundMcpRelay?> StartAsync(JsonObject initialized, TurnRequest request, ApprovalGate approvals,
        Func<RuntimeEvent, Task> emit, CancellationToken cancellationToken)
    {
        if (!request.Extra.Any(client => client.IsAvailable) || request.WorkMode?.AllowMcpTools == false ||
            initialized["agentCapabilities"] is not JsonObject capabilities || capabilities["mcpCapabilities"] is not JsonObject mcp)
            return null;

        var transport = Enabled(mcp["http"]) ? "http" : Enabled(mcp["sse"]) ? "sse" : null;
        if (transport is null) return null;

        var relay = new OutboundMcpRelay(transport, request, approvals, emit, cancellationToken);
        try
        {
            await relay._app.StartAsync(cancellationToken).ConfigureAwait(false);
            return relay;
        }
        catch
        {
            await relay.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        static bool Enabled(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out var enabled) && enabled;
    }

    internal JsonArray ServerList() => new(new JsonObject
    {
        ["name"] = "janus",
        ["type"] = _transport,
        ["url"] = _app.Urls.Single() + (_transport == "sse" ? "/mcp/sse" : "/mcp"),
        ["headers"] = new JsonArray(new JsonObject { ["name"] = "Authorization", ["value"] = "Bearer " + _secret })
    });

    internal void BeginPrompt() => _promptActive = true;
    internal string Redact(string text) => text.Replace(_secret, "[redacted]", StringComparison.Ordinal);

    private static async Task<List<(McpBinding Binding, Tool ProtocolTool)>> BindToolsAsync(IReadOnlyList<IMcpClient> clients, CancellationToken token)
    {
        var tools = new List<(McpBinding, Tool)>();
        foreach (var binding in await McpCatalog.BindAsync(clients, token).ConfigureAwait(false))
        {
            var schema = binding.Tool.InputSchema;
            if (schema.ValueKind != JsonValueKind.Object) continue;
            if (schema.TryGetProperty("type", out var type))
            {
                if (type.ValueKind != JsonValueKind.String || !type.ValueEquals("object")) continue;
            }
            else
            {
                // Janus accepts legacy stdio schemas without a root type. Add it at the wire boundary.
                var normalized = JsonNode.Parse(schema.GetRawText())!.AsObject();
                normalized["type"] = "object";
                schema = JsonSerializer.SerializeToElement(normalized);
            }
            tools.Add((binding, new Tool { Name = binding.FunctionName, Description = binding.Tool.Description, InputSchema = schema }));
        }
        return tools;
    }

    public async ValueTask DisposeAsync()
    {
        _promptActive = false;
        try
        {
            await _lifetime.CancelAsync().ConfigureAwait(false);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await _app.StopAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        finally
        {
            await _app.DisposeAsync().ConfigureAwait(false);
            _lifetime.Dispose();
        }
    }

    private static CallToolResult Error(string message) => new()
    {
        IsError = true,
        Content = [new TextContentBlock { Text = message }]
    };
}
