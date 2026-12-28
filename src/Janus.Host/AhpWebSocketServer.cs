using System.Buffers;
using System.Net.Sockets;
using Janus.Ahp;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Janus.Runtime;
using AhpAction = Janus.Ahp.Action;

namespace Janus.Host;

internal sealed class AhpWebSocketServer : IAsyncDisposable
{
    private readonly JanusHost _host;
    private readonly TcpListener _listener;
    private readonly string _token;
    private readonly Guid _instanceId;
    private readonly GatewayReceipts _receipts = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Connection> _connections = [];
    private readonly object _sync = new();
    private HostState _snapshot;
    private long _seq;
    private Task? _accept;
    private bool _disposed;

    public AhpWebSocketServer(JanusHost host, TcpListener listener, string token, Guid instanceId)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new ArgumentException("AHP token is required.", nameof(token));
        }

        _host = host;
        _listener = listener;
        _token = token;
        _instanceId = instanceId;
        _snapshot = host.Snapshot;
        host.ActionAppliedStamped += OnActionApplied;
    }

    public void Start()
    {
        // Arm the asynchronous accept before the first attaching client can arrive.
        _accept = AcceptLoopAsync(_cts.Token);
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

        var payload = AhpJson.Notification("action", notice);
        foreach (var connection in connections)
        {
            connection.TryQueueAction(payload, notice.Seq);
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

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient tcp;
            try
            {
                tcp = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                continue;
            }

            _ = ServeAsync(tcp, cancellationToken);
        }
    }

    private async Task ServeAsync(TcpClient tcp, CancellationToken cancellationToken)
    {
        Connection? connection = null;
        try
        {
            tcp.NoDelay = true;
            var webSocket = await AcceptWebSocketAsync(tcp, cancellationToken).ConfigureAwait(false);
            connection = new Connection(tcp, webSocket);
            lock (_connections)
            {
                _connections.Add(connection);
            }

            await ReadLoopAsync(connection, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (WebSocketException)
        {
        }
        catch (IOException)
        {
        }
        finally
        {
            if (connection is not null)
            {
                lock (_connections)
                {
                    _connections.Remove(connection);
                }

                await connection.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                tcp.Dispose();
            }
        }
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
            try
            {
                result = Handle(connection, method, message?["params"]);
            }
            catch (Exception ex)
            {
                result = OkResult.Fail(method == AhpMethods.TurnPrompt ? "Unable to submit prompt." : ex.Message);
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
                return OkResult.Fail("AHP token rejected.");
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
            lock (_sync)
            {
                connection.MarkSubscribed();
                return new SubscribeResult { Seq = _seq, Snapshot = AhpSnapshot.Write(_snapshot) };
            }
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

    private static async Task<WebSocket> AcceptWebSocketAsync(TcpClient tcp, CancellationToken cancellationToken)
    {
        var stream = tcp.GetStream();
        var request = await ReadHeadersAsync(stream, cancellationToken).ConfigureAwait(false);
        var key = FindHeader(request, "Sec-WebSocket-Key");
        if (string.IsNullOrEmpty(key))
        {
            throw new InvalidOperationException("Missing Sec-WebSocket-Key.");
        }

        if (!IsAllowedOrigin(FindHeader(request, "Origin")))
        {
            var deny = Encoding.ASCII.GetBytes(
                "HTTP/1.1 403 Forbidden\r\nConnection: close\r\nContent-Length: 0\r\n\r\n");
            await stream.WriteAsync(deny, cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException("WebSocket origin is not allowed.");
        }

        var accept = Convert.ToBase64String(
            SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        var response =
            "HTTP/1.1 101 Switching Protocols\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            "Sec-WebSocket-Accept: " + accept + "\r\n\r\n";
        var bytes = Encoding.ASCII.GetBytes(response);
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        return WebSocket.CreateFromStream(stream, new WebSocketCreationOptions
        {
            IsServer = true,
            KeepAliveInterval = TimeSpan.FromSeconds(30)
        });
    }

    private static async Task<string> ReadHeadersAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new MemoryStream();
        var one = new byte[1];
        while (buffer.Length < 8192)
        {
            var read = await stream.ReadAsync(one, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new IOException("Connection closed during handshake.");
            }

            buffer.Write(one, 0, 1);
            if (buffer.Length >= 4)
            {
                var bytes = buffer.GetBuffer();
                var end = (int)buffer.Length;
                if (bytes[end - 4] == '\r' && bytes[end - 3] == '\n' && bytes[end - 2] == '\r' && bytes[end - 1] == '\n')
                {
                    return Encoding.ASCII.GetString(bytes, 0, end);
                }
            }
        }

        throw new InvalidOperationException("HTTP headers too large.");
    }

    private static string? FindHeader(string request, string name)
    {
        foreach (var line in request.Split("\r\n"))
        {
            var separator = line.IndexOf(':');
            if (separator < 0)
            {
                continue;
            }

            if (line[..separator].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return line[(separator + 1)..].Trim();
            }
        }

        return null;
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
        _listener.Stop();
        if (_accept is not null)
        {
            try
            {
                await _accept.ConfigureAwait(false);
            }
            catch
            {
            }
        }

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

        _cts.Dispose();
    }

    internal sealed class Connection : IAsyncDisposable
    {
        internal const int MaxMessageBytes = 4 * 1024 * 1024;
        private const int MaxOutboundMessages = 256;
        private readonly TcpClient _tcp;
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

        public Connection(TcpClient tcp, WebSocket webSocket)
        {
            _tcp = tcp;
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

        internal void MarkSubscribed()
        {
            lock (_outboundSync)
            {
                _resyncRequired = false;
                Subscribed = true;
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

                var notice = AhpJson.Notification(
                    AhpMethods.ResyncRequired,
                    new
                    {
                        seq,
                        reason = "backpressure",
                        code = "AHP_ACTION_QUEUE_OVERFLOW",
                        retryable = true
                    });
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
                    await WebSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None)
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
            _tcp.Dispose();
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
