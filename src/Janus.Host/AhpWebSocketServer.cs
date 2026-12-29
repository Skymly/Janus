using System.Buffers;
using System.Net.Sockets;
using Janus.Ahp;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Janus.Runtime;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using AhpAction = Janus.Ahp.Action;

namespace Janus.Host;

internal sealed class AhpWebSocketServer : IAsyncDisposable
{
    private readonly JanusHost _host;
    private readonly WebApplication _app;
    private readonly ILogger<AhpWebSocketServer> _logger;
    private readonly string _token;
    private readonly Guid _instanceId;
    private readonly GatewayReceipts _receipts = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Connection> _connections = [];
    private readonly object _sync = new();
    private HostState _snapshot;
    private long _seq;
    private volatile bool _ready;
    private bool _disposed;

    public AhpWebSocketServer(JanusHost host, Socket listener, string token, Guid instanceId)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new ArgumentException("AHP token is required.", nameof(token));
        }

        _host = host;
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        // Hand Kestrel the reserved loopback socket. Rebinding after replay would
        // open a window for another program to take the authenticated endpoint.
        builder.WebHost.UseKestrelCore().UseSockets(options => options.CreateBoundListenSocket = _ => listener)
            .ConfigureKestrel(options =>
            {
                options.AddServerHeader = false;
                options.Listen((System.Net.IPEndPoint)listener.LocalEndPoint!);
            });
        builder.Services.AddRouting();
        _app = builder.Build();
        _logger = _app.Services.GetRequiredService<ILogger<AhpWebSocketServer>>();
        _app.UseWebSockets();
        _app.Run(ServeAsync);
        _token = token;
        _instanceId = instanceId;
        _snapshot = host.Snapshot;
        host.ActionAppliedStamped += OnActionApplied;
    }

    public async Task StartAsync()
    {
        await _app.StartAsync(_cts.Token).ConfigureAwait(false);
        _ready = true;
        _logger.LogInformation("Gateway ready");
    }

    private void OnActionApplied(object? sender, (AhpAction Action, long TimestampUtc) entry)
    {
        ActionNotice notice;
        Connection[] connections;
        lock (_sync)
        {
            _snapshot = _host.Snapshot;
            _seq++;
            notice = new ActionNotice { Seq = _seq, Action = Codec.toDtoAt(entry.TimestampUtc, entry.Action) };
        }

        lock (_connections)
        {
            connections = _connections.Where(connection => connection.Authenticated && connection.Subscribed).ToArray();
        }

        string? payload = null;
        foreach (var connection in connections)
        {
            if (connection.Paged)
                connection.QueueProjection(notice, _snapshot);
            else
                connection.TryQueueAction(payload ??= AhpJson.Notification("action", notice), notice.Seq);
        }
    }

    private static async Task SendNoticeAsync(Connection connection, string payload)
    {
        try
        {
            await connection.SendAsync(payload, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private async Task ServeAsync(HttpContext context)
    {
        var request = context.Request;
        if (request.Headers.Origin.Count > 1 || !IsAllowedOrigin(request.Headers.Origin.ToString()))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        if (request.Path == "/ready" && HttpMethods.IsGet(request.Method))
        {
            var auth = request.Headers.Authorization.ToString();
            if (!auth.StartsWith("Bearer ", StringComparison.Ordinal) || !AhpToken.Matches(_token, auth[7..]))
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            else if (!_ready) context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            else await context.Response.WriteAsync("ready", context.RequestAborted).ConfigureAwait(false);
            return;
        }
        if (request.Path != "/" || !context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, context.RequestAborted);
        await using var connection = new Connection(await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false));
        lock (_connections)
        {
            if (_disposed) return;
            _connections.Add(connection);
        }
        try { await ReadLoopAsync(connection, lifetime.Token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or WebSocketException or ObjectDisposedException) { }
        finally { lock (_connections) _connections.Remove(connection); }
    }

    private async Task ReadLoopAsync(Connection connection, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested
               && connection.WebSocket.State == WebSocketState.Open)
        {
            var text = await connection.ReceiveAsync(cancellationToken).ConfigureAwait(false);
            if (text is null)
            {
                return;
            }

            JsonNode? message;
            try
            {
                message = JsonNode.Parse(text);
            }
            catch (System.Text.Json.JsonException)
            {
                await connection.SendAsync(AhpJson.Failure(null,-32700,"Parse error"), cancellationToken).ConfigureAwait(false);
                continue;
            }

            var request = message as JsonObject;
            var id = AhpJson.ReadId(request);
            if (request?["jsonrpc"]?.ToString() != "2.0" || request["method"] is not JsonValue name ||
                !name.TryGetValue<string>(out var method) || string.IsNullOrWhiteSpace(method) ||
                (id == null && request.ContainsKey("id")))
            {
                await connection.SendAsync(AhpJson.Failure(id,-32600,"Invalid Request"), cancellationToken).ConfigureAwait(false);
                continue;
            }
            if (id == null) continue;

            object result;
            using var dispatch = JanusTelemetry.Start("Gateway.Dispatch");
            try
            {
                result = Handle(connection, method, message?["params"]);
            }
            catch (Exception)
            {
                result = OkResult.Fail(method == AhpMethods.TurnPrompt ? "Unable to submit prompt." : "Gateway dispatch failed.", "AHP_DISPATCH_FAILED");
            }

            if (result is OkResult { Ok: false } or ThreadIdResult { Ok: false })
            {
                var evidence = GatewayErrors.Describe(result is OkResult failure ? failure.Code : "request_rejected");
                _logger.LogWarning("Gateway request rejected: {Code}", evidence.Code);
                JanusTelemetry.Rejections.Add(1);
                if (result is not OkResult { Code: "method_not_found" })
                {
                    var response = System.Text.Json.JsonSerializer.SerializeToNode(evidence, AhpJson.Options)!.AsObject();
                    response["ok"] = false;
                    response["error"] = result is OkResult rejection ? rejection.Error : ((ThreadIdResult)result).Error;
                    result = response;
                }
            }
            var reply = result is OkResult { Code: "method_not_found" }
                ? AhpJson.Failure(id,-32601,"Method not found")
                : AhpJson.Response(id, result);
            await connection.SendAsync(reply, cancellationToken).ConfigureAwait(false);
        }
    }

    private object Handle(Connection connection, string method, JsonNode? @params)
    {
        if (method == AhpMethods.Initialize)
        {
            if (!AhpToken.Matches(_token, ReadToken(@params)))
            {
                connection.Authenticated = false;
                connection.Subscribed = false;
                return OkResult.Fail("AHP token rejected.", "AHP_TOKEN_REJECTED");
            }

            connection.Authenticated = true;
            return new InitializeResult
            {
                SessionId = _host.Snapshot.Id,
                InstanceId = _instanceId,
                ImagePrompts = _host.SupportsImagePrompts,
                Scripted = _host.IsScripted,
                DefaultCoworkWorkspace = _host.DefaultCoworkWorkspace,
                HostBuild = _host.HostBuild
            };
        }

        if (!connection.Authenticated)
        {
            return OkResult.Fail("initialize first.");
        }

        if (method == AhpMethods.Subscribe)
        {
            var paged = @params?["paged"]?.GetValue<bool>() == true;
            var selected = @params?["threadId"]?.GetValue<string>() ?? "";
            HostState state;
            long seq;
            lock (_sync)
            {
                state = _snapshot;
                seq = _seq;
                connection.MarkSubscribed(paged, selected, seq);
            }
            if (paged) return new { seq, snapshot = Codec.directorySnapshot(state, selected),
                counts = state.Sessions.ToDictionary(s => s.Id, s => s.Turns.Length) };
            return new SubscribeResult { Seq = seq, Snapshot = AhpSnapshot.Write(state) };
        }
        if (method == AhpMethods.History)
        {
            var id = @params?["threadId"]?.GetValue<string>() ?? "";
            var before = @params?["before"]?.GetValue<string>() ?? "";
            return new { snapshot = Codec.historyPage(_host.Snapshot, id, before) };
        }

        object Dispatch() => AhpMethods.Dispatch(_host, method, @params, connection.Source);
        return GatewayReceipts.Supports(method) && @params is JsonObject args && args.ContainsKey("requestKey")
            ? _receipts.Execute(_instanceId, method, args, Dispatch) : Dispatch();
    }

    private static string? ReadToken(JsonNode? @params)
    {
        if (@params?["token"] is not JsonValue value || !value.TryGetValue<string>(out var token))
        {
            return null;
        }

        return token.Trim();
    }

    internal static bool IsAllowedOrigin(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin))
        {
            return true;
        }

        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return uri.IsLoopback
            || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _host.ActionAppliedStamped -= OnActionApplied;
        _cts.Cancel();
        _ready = false;
        Connection[] connections;
        lock (_connections)
        {
            connections = _connections.ToArray();
            _connections.Clear();
        }

        foreach (var connection in connections)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }

        await _app.StopAsync().ConfigureAwait(false);
        await _app.DisposeAsync().ConfigureAwait(false);
        _cts.Dispose();
    }

    internal sealed class Connection : IAsyncDisposable
    {
        internal const int MaxMessageBytes = 4 * 1024 * 1024;
        private const int MaxOutboundMessages = 256;
        private readonly Channel<Outbound> _outbound = Channel.CreateBounded<Outbound>(
            new BoundedChannelOptions(MaxOutboundMessages)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false
            });
        private readonly CancellationTokenSource _sendCts = new();
        private readonly object _outboundSync = new();
        private readonly Task _sendLoop;
        private readonly Lazy<Task> _shutdown;
        private bool _resyncRequired;

        private sealed record Outbound(string Payload, TaskCompletionSource<bool>? Completion);

        public Connection(WebSocket webSocket)
        {
            WebSocket = webSocket;
            // The identity is minted here, never chosen by an attached peer.
            // Reply on the sender's socket only, before publishing its approval.
            Source = new PromptSource((request, turnId) =>
            {
                if (Authenticated)
                    _ = SendNoticeAsync(this, AhpJson.Notification(AhpMethods.PromptReceipt, new { request, turnId }));
            });
            _sendLoop = SendLoopAsync(_sendCts.Token);
            _shutdown = new(ShutdownAsync);
        }

        public PromptSource Source { get; }
        public WebSocket WebSocket { get; }

        public bool Authenticated { get; set; }

        public bool Subscribed { get; set; }

        internal bool Paged { get; private set; }
        private string _selected = "";
        private long _cursor, _through;

        internal void MarkSubscribed(bool paged = false, string selected = "", long seq = 0)
        {
            lock (_outboundSync)
            {
                Paged = paged;
                _selected = selected;
                _cursor = _through = seq;
                _resyncRequired = false;
                Subscribed = true;
            }
        }

        internal void QueueProjection(ActionNotice notice, HostState state)
        {
            lock (_outboundSync)
            {
                if (notice.Seq <= _through) return;
                var action = notice.Action;
                var id = action.ThreadId;
                if (action.Type is "ThreadDeleted" or "ThreadRolledBack" or "ThreadModeSwitched")
                {
                    TryQueueAction(AhpJson.Notification(AhpMethods.ResyncRequired, new { reason = "structure" }), notice.Seq);
                    return;
                }
                // Only delivered actions advance the per-connection cursor.
                if (id != _selected && state.TrySessionOrNull(id) is { } other)
                {
                    if (action.Type == "TurnUsageUpdated" && other.ParentOrNull == null ||
                        action.Type == "ItemUpserted" && action.ItemKind != "Approval") return;
                    TryQueueAction(AhpJson.Notification("action", new { seq = ++_cursor, row = Codec.directoryRow(state, other),
                        count = other.Turns.Length }), notice.Seq);
                }
                else TryQueueAction(AhpJson.Notification("action", new { seq = ++_cursor, action }), notice.Seq);
            }
        }

        public async Task SendAsync(string payload, CancellationToken cancellationToken)
        {
            if (WebSocket.State != WebSocketState.Open)
            {
                return;
            }

            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_outboundSync)
            {
                if (!_outbound.Writer.TryWrite(new Outbound(payload, completion)))
                {
                    throw new IOException("AHP connection outbound queue is full.");
                }
            }
            using var registration = cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));
            await completion.Task.ConfigureAwait(false);
        }

        internal bool TryQueueAction(string payload, long seq)
        {
            lock (_outboundSync)
            try
            {
                if (!Authenticated || !Subscribed || _resyncRequired)
                {
                    return true;
                }
                if (_outbound.Writer.TryWrite(new Outbound(payload, null)))
                {
                    return true;
                }

                _resyncRequired = true;
                Subscribed = false;
                while (_outbound.Reader.TryRead(out var dropped))
                {
                    dropped.Completion?.TrySetException(new IOException("AHP action queue overflowed."));
                }

                var evidence = GatewayErrors.Describe("AHP_ACTION_QUEUE_OVERFLOW");
                var details = System.Text.Json.JsonSerializer.SerializeToNode(evidence, AhpJson.Options)!.AsObject();
                details["seq"] = seq;
                details["reason"] = "backpressure";
                var notice = AhpJson.Notification(AhpMethods.ResyncRequired, details);
                return _outbound.Writer.TryWrite(new Outbound(notice, null));
            }
            catch
            {
                return false;
            }
        }

        public async Task<string?> ReceiveAsync(CancellationToken cancellationToken)
        {
            var buffer = new ArrayBufferWriter<byte>();
            var chunk = new byte[8192];
            while (true)
            {
                var result = await WebSocket.ReceiveAsync(chunk, cancellationToken).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return null;
                }

                buffer.Write(chunk.AsSpan(0, result.Count));
                if (buffer.WrittenCount > MaxMessageBytes)
                {
                    throw new InvalidOperationException("WebSocket message too large.");
                }
                if (result.EndOfMessage)
                {
                    return Encoding.UTF8.GetString(buffer.WrittenSpan);
                }
            }
        }

        // ServeAsync's finally and server shutdown may both own a reference to this connection.
        public ValueTask DisposeAsync() => new(_shutdown.Value);

        private async Task ShutdownAsync()
        {
            Source.Dispose();
            _outbound.Writer.TryComplete();
            _sendCts.Cancel();
            try
            {
                if (WebSocket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    await WebSocket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", timeout.Token)
                        .ConfigureAwait(false);
                }
            }
            catch
            {
            }

            WebSocket.Dispose();
            try { await _sendLoop.ConfigureAwait(false); }
            catch { }
            _sendCts.Dispose();
        }

        private async Task SendLoopAsync(CancellationToken cancellationToken)
        {
            try
            {
                await foreach (var outbound in _outbound.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                {
                    try
                    {
                        if (WebSocket.State != WebSocketState.Open)
                        {
                            throw new IOException("AHP WebSocket is closed.");
                        }

                        var bytes = Encoding.UTF8.GetBytes(outbound.Payload);
                        await WebSocket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken)
                            .ConfigureAwait(false);
                        outbound.Completion?.TrySetResult(true);
                    }
                    catch (Exception ex)
                    {
                        outbound.Completion?.TrySetException(ex);
                        throw;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
                while (_outbound.Reader.TryRead(out var pending))
                {
                    pending.Completion?.TrySetException(new IOException("AHP send loop stopped."));
                }
            }
        }
    }
}
