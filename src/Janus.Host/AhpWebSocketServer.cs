using System.Buffers;
using System.Net.Sockets;
using Janus.Ahp;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Janus.Runtime;
using AhpAction = Janus.Ahp.Action;

namespace Janus.Host;

internal sealed class AhpWebSocketServer : IAsyncDisposable
{
    private readonly JanusHost _host;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Connection> _connections = [];
    private readonly object _sync = new();
    private Session _snapshot;
    private long _seq;
    private Task? _accept;
    private bool _disposed;

    public AhpWebSocketServer(JanusHost host, TcpListener listener)
    {
        _host = host;
        _listener = listener;
        _snapshot = host.Snapshot;
        host.ActionApplied += OnActionApplied;
    }

    public void Start()
    {
        _accept = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    private void OnActionApplied(object? sender, AhpAction action)
    {
        ActionNotice notice;
        Connection[] connections;
        lock (_sync)
        {
            _snapshot = _host.Snapshot;
            _seq++;
            notice = new ActionNotice { Seq = _seq, Action = Codec.toDto(action) };
        }

        lock (_connections)
        {
            connections = _connections.Where(connection => connection.Subscribed).ToArray();
        }

        var payload = AhpJson.Notification("action", notice);
        foreach (var connection in connections)
        {
            connection.SendAsync(payload, CancellationToken.None).GetAwaiter().GetResult();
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

            _ = Task.Run(() => ServeAsync(tcp, cancellationToken), cancellationToken);
        }
    }

    private async Task ServeAsync(TcpClient tcp, CancellationToken cancellationToken)
    {
        Connection? connection = null;
        try
        {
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

            var message = JsonNode.Parse(text);
            var method = message?["method"]?.GetValue<string>();
            var id = AhpJson.ReadId(message);
            if (string.IsNullOrEmpty(method) || id is null)
            {
                continue;
            }

            var result = Handle(connection, method, message?["params"]);
            await connection.SendAsync(AhpJson.Response(id, result), cancellationToken).ConfigureAwait(false);
        }
    }

    private object Handle(Connection connection, string method, JsonNode? @params)
    {
        switch (method)
        {
            case "initialize":
                return new InitializeResult { SessionId = _host.Snapshot.Id };
            case "session/subscribe":
                lock (_sync)
                {
                    connection.Subscribed = true;
                    return new SubscribeResult { Seq = _seq, Snapshot = AhpSnapshot.Write(_snapshot) };
                }
            case "thread/create":
                return new ThreadIdResult
                {
                    ThreadId = _host.CreateThread(
                        ReadString(@params, "title"),
                        ReadString(@params, "workspace"),
                        ReadString(@params, "mode")),
                    Ok = true
                };
            case "turn/start":
                return _host.TryStartTurn(ReadString(@params, "threadId"), ReadString(@params, "text"), out var startError)
                    ? OkResult.Success()
                    : OkResult.Fail(startError);
            case "turn/queue":
                return _host.QueueTurn(ReadString(@params, "threadId"), ReadString(@params, "text"), out var queueError)
                    ? OkResult.Success()
                    : OkResult.Fail(queueError);
            case "turn/steer":
                return _host.Steer(ReadString(@params, "threadId"), ReadString(@params, "text"), out var steerError)
                    ? OkResult.Success()
                    : OkResult.Fail(steerError);
            case "turn/interrupt":
                return _host.Interrupt(ReadString(@params, "threadId"), out var interruptError)
                    ? OkResult.Success()
                    : OkResult.Fail(interruptError);
            case "approval/resolve":
                return new OkResult
                {
                    Ok = _host.ResolveApproval(
                        ReadString(@params, "threadId"),
                        ReadString(@params, "approvalId"),
                        ReadDecision(@params))
                };
            case "thread/fork":
            {
                var forked = _host.ForkThread(
                    ReadString(@params, "threadId"),
                    ReadString(@params, "turnId"),
                    out var forkError);
                return new ThreadIdResult { ThreadId = forked, Ok = forked is not null, Error = forkError };
            }
            case "thread/rollback":
                return _host.RollbackThread(
                    ReadString(@params, "threadId"),
                    ReadCount(@params),
                    out var rollbackError)
                    ? OkResult.Success()
                    : OkResult.Fail(rollbackError);
            default:
                return OkResult.Fail("Unknown method: " + method);
        }
    }

    private static string ReadString(JsonNode? @params, string name) =>
        @params?[name]?.GetValue<string>() ?? "";

    private static int ReadCount(JsonNode? @params)
    {
        if (@params?["count"] is JsonValue count && count.TryGetValue<int>(out var value))
        {
            return value;
        }

        if (@params?["n"] is JsonValue n && n.TryGetValue<int>(out var nValue))
        {
            return nValue;
        }

        return 0;
    }

    private static Janus.Runtime.ApprovalDecision ReadDecision(JsonNode? @params)
    {
        var decision = @params?["decision"]?.GetValue<string>();
        return decision switch
        {
            "Decline" => Janus.Runtime.ApprovalDecision.Decline,
            "AcceptForSession" => Janus.Runtime.ApprovalDecision.AcceptForSession,
            _ => Janus.Runtime.ApprovalDecision.Accept
        };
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

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _host.ActionApplied -= OnActionApplied;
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
        private readonly TcpClient _tcp;
        private readonly SemaphoreSlim _send = new(1, 1);

        public Connection(TcpClient tcp, WebSocket webSocket)
        {
            _tcp = tcp;
            WebSocket = webSocket;
        }

        public WebSocket WebSocket { get; }

        public bool Subscribed { get; set; }

        public async Task SendAsync(string payload, CancellationToken cancellationToken)
        {
            if (WebSocket.State != WebSocketState.Open)
            {
                return;
            }

            var bytes = Encoding.UTF8.GetBytes(payload);
            await _send.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (WebSocket.State == WebSocketState.Open)
                {
                    await WebSocket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            catch (WebSocketException)
            {
            }
            finally
            {
                _send.Release();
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
                if (result.EndOfMessage)
                {
                    return Encoding.UTF8.GetString(buffer.WrittenSpan);
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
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
            _send.Dispose();
            _tcp.Dispose();
        }
    }
}


