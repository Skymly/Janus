using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace Janus.Protocols.Acp;

public sealed class AcpClient : IAsyncDisposable
{
    private readonly StreamWriter _output;
    private readonly StreamReader _input;
    private readonly SemaphoreSlim _send = new(1, 1);
    private readonly Dictionary<int, TaskCompletionSource<JsonNode?>> _pending = new();
    private readonly Channel<JsonObject> _updates = Channel.CreateUnbounded<JsonObject>();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Func<ValueTask>? _disconnect;
    private int _nextId;
    private readonly Task _pump;
    private bool _inputClosed;
    private int _disposed;

    public AcpClient(Stream input, Stream output) : this(input, output, disconnect: null) { }

    internal AcpClient(Stream input, Stream output, Func<ValueTask>? disconnect)
    {
        _disconnect = disconnect;
        _input = new StreamReader(input, new UTF8Encoding(false), false, 1024, leaveOpen: true);
        _output = new StreamWriter(output, new UTF8Encoding(false), 1024, leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n"
        };
        _pump = Task.Run(PumpAsync);
    }

    public async Task<JsonObject> InitializeAsync(CancellationToken cancellationToken)
    {
        var result = await RequestAsync(AcpMethods.Initialize, new JsonObject { ["protocolVersion"] = AcpMethods.ProtocolVersion }, cancellationToken)
            .ConfigureAwait(false);
        if (result is not JsonObject initialized || initialized["protocolVersion"] is not JsonValue version ||
            !version.TryGetValue<int>(out var number) || number != AcpMethods.ProtocolVersion)
            throw new InvalidDataException("Unsupported ACP protocol version.");
        return initialized;
    }

    public Task<string> SessionNewAsync(string cwd, CancellationToken cancellationToken) =>
        SessionNewAsync(cwd, new JsonArray(), cancellationToken);

    internal async Task<string> SessionNewAsync(string cwd, JsonArray mcpServers, CancellationToken cancellationToken)
    {
        var result = await RequestAsync(
            AcpMethods.SessionNew,
            new JsonObject { ["cwd"] = cwd, ["mcpServers"] = mcpServers },
            cancellationToken).ConfigureAwait(false);
        return result?["sessionId"]?.GetValue<string>()
            ?? throw new InvalidOperationException("session/new returned no sessionId.");
    }

    public async Task<JsonObject> PromptAsync(string sessionId, string text, CancellationToken cancellationToken)
    {
        var result = await RequestAsync(
            AcpMethods.SessionPrompt,
            new JsonObject
            {
                ["sessionId"] = sessionId,
                ["prompt"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } }
            },
            cancellationToken).ConfigureAwait(false);
        return result?.AsObject() ?? [];
    }

    public Task CancelAsync(string sessionId, CancellationToken cancellationToken) =>
        NotifyAsync(AcpMethods.SessionCancel, new JsonObject { ["sessionId"] = sessionId }, cancellationToken);

    public async Task<JsonObject?> TryReadNotificationAsync(CancellationToken cancellationToken)
    {
        if (await _updates.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false)
            && _updates.Reader.TryRead(out var item))
        {
            return item;
        }

        return null;
    }

    public Task<bool> WaitForNotificationAsync(CancellationToken cancellationToken) =>
        _updates.Reader.WaitToReadAsync(cancellationToken).AsTask();

    public bool TryTakeNotification(out JsonObject? notice)
    {
        if (_updates.Reader.TryRead(out var item))
        {
            notice = item;
            return true;
        }

        notice = null;
        return false;
    }

    public async Task RespondAsync(JsonNode? id, object result, CancellationToken cancellationToken)
    {
        var payload = System.Text.Json.JsonSerializer.SerializeToNode(result, JsonRpcNdjson.Options);
        await SendAsync(JsonRpcNdjson.Success(id, payload), cancellationToken).ConfigureAwait(false);
    }

    private Task NotifyAsync(string method, JsonNode? @params, CancellationToken cancellationToken) =>
        SendAsync(JsonRpcNdjson.Notification(method, @params), cancellationToken);

    private async Task SendAsync(JsonObject message, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        await _send.WaitAsync(stop.Token).ConfigureAwait(false);
        try
        {
            await _output.WriteLineAsync(JsonRpcNdjson.Encode(message).AsMemory(), stop.Token)
                .ConfigureAwait(false);
        }
        finally
        {
            _send.Release();
        }
    }

    private async Task<JsonNode?> RequestAsync(string method, JsonNode? @params, CancellationToken cancellationToken)
    {
        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_pending)
        {
            if (_inputClosed) throw new IOException("External ACP agent disconnected.");
            _pending[id] = tcs;
        }

        try
        {
            await SendAsync(JsonRpcNdjson.Request(id, method, @params), cancellationToken).ConfigureAwait(false);
            return await tcs.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_pending) _pending.Remove(id);
        }
    }

    private async Task PumpAsync()
    {
        try
        {
            while (await _input.ReadLineAsync(_lifetime.Token).ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                var envelope = JsonRpcNdjson.Read(line);
                if (envelope.HasMethod)
                {
                    await _updates.Writer.WriteAsync(envelope.Message).ConfigureAwait(false);
                    continue;
                }

                if (JsonRpcNdjson.TryGetIntId(envelope.Id, out var id))
                {
                    TaskCompletionSource<JsonNode?>? tcs;
                    lock (_pending)
                    {
                        _pending.Remove(id, out tcs);
                    }

                    if (envelope.Message["error"] is not null)
                        tcs?.TrySetException(new InvalidOperationException("External ACP agent returned a request error."));
                    else tcs?.TrySetResult(envelope.Message["result"]);
                }
            }
        }
        catch
        {
        }
        finally
        {
            lock (_pending)
            {
                _inputClosed = true;
                foreach (var waiter in _pending.Values) waiter.TrySetException(new IOException("External ACP agent disconnected."));
                _pending.Clear();
            }
            _updates.Writer.TryComplete();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _lifetime.CancelAsync().ConfigureAwait(false);
        if (_disconnect is not null) await _disconnect().ConfigureAwait(false);
        await _pump.ConfigureAwait(false);
        await _send.WaitAsync().ConfigureAwait(false);
        try
        {
            _input.Dispose();
            try { _output.Dispose(); } catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
            _lifetime.Dispose();
        }
        finally { _send.Release(); }
    }
}
