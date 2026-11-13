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
    private int _nextId;
    private readonly Task _pump;
    private bool _disposed;

    public AcpClient(Stream input, Stream output)
    {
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
        return result?.AsObject() ?? [];
    }

    public async Task<string> SessionNewAsync(string cwd, CancellationToken cancellationToken)
    {
        var result = await RequestAsync(
            AcpMethods.SessionNew,
            new JsonObject { ["cwd"] = cwd, ["mcpServers"] = new JsonArray() },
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
        await _send.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var payload = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(result, JsonRpcNdjson.Options));
            await _output.WriteLineAsync(JsonRpcNdjson.Encode(JsonRpcNdjson.Success(id?.DeepClone(), payload)))
                .ConfigureAwait(false);
        }
        finally
        {
            _send.Release();
        }
    }

    private async Task NotifyAsync(string method, JsonNode? @params, CancellationToken cancellationToken)
    {
        await _send.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _output.WriteLineAsync(JsonRpcNdjson.Encode(JsonRpcNdjson.Notification(method, @params)))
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
            _pending[id] = tcs;
        }

        await _send.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _output.WriteLineAsync(JsonRpcNdjson.Encode(JsonRpcNdjson.Request(id, method, @params)))
                .ConfigureAwait(false);
        }
        finally
        {
            _send.Release();
        }

        using var reg = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
        return await tcs.Task.ConfigureAwait(false);
    }

    private async Task PumpAsync()
    {
        try
        {
            while (await _input.ReadLineAsync().ConfigureAwait(false) is { } line)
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

                    tcs?.TrySetResult(envelope.Message["result"]);
                }
            }
        }
        catch
        {
        }
        finally
        {
            _updates.Writer.TryComplete();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _input.Dispose();
        _output.Dispose();
        try { await _pump.ConfigureAwait(false); } catch { }
    }
}
