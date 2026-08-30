using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using Janus.Ahp;
using Janus.Host;
using AhpAction = Janus.Ahp.Action;
using AhpThread = Janus.Ahp.Thread;

namespace Janus.Protocols.Acp;

public sealed class AcpAgent : IDisposable
{
    private readonly IAhpClient _client;
    private readonly Action<string>? _log;
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly ConcurrentDictionary<string, ConcurrentQueue<PendingPrompt>> _prompts = new();
    private readonly object _promptGate = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonObject>> _clientReplies = new();
    private StreamWriter? _output;
    private bool _initialized;
    private int _outboundId;

    public AcpAgent(IAhpClient client, Action<string>? log = null)
    {
        _client = client;
        _log = log;
        _client.ActionApplied += OnActionApplied;
    }

    public async Task RunAsync(Stream input, Stream output, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(input, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
        _output = new StreamWriter(output, new UTF8Encoding(false), bufferSize: 1024, leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n"
        };

        while (!cancellationToken.IsCancellationRequested)
        {
            string? line;
            try
            {
                line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (line is null)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            await HandleLineAsync(line, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task HandleLineAsync(string line, CancellationToken cancellationToken)
    {
        JsonRpcNdjson.Envelope envelope;
        try
        {
            envelope = JsonRpcNdjson.Read(line);
        }
        catch (Exception ex)
        {
            await WriteAsync(JsonRpcNdjson.Failure(null, JsonRpcNdjson.ParseError, ex.Message), cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (!envelope.HasMethod)
        {
            if (JsonRpcNdjson.TryGetIntId(envelope.Id, out var replyId) && _clientReplies.TryRemove(replyId, out var waiter))
            {
                waiter.TrySetResult(envelope.Message);
            }

            return;
        }

        try
        {
            if (!AcpMethods.TryMatch(envelope.Method, out var inbound))
            {
                if (envelope.Id is null)
                {
                    return;
                }

                if (!_initialized)
                {
                    await WriteAsync(
                            JsonRpcNdjson.Failure(Clone(envelope.Id), JsonRpcNdjson.ServerError, "initialize first."),
                            cancellationToken)
                        .ConfigureAwait(false);
                    return;
                }

                await WriteAsync(
                        JsonRpcNdjson.Failure(
                            Clone(envelope.Id),
                            JsonRpcNdjson.MethodNotFound,
                            "Method not found: " + envelope.Method),
                        cancellationToken)
                    .ConfigureAwait(false);
                return;
            }

            if (AcpMethods.RequiresInitialize(inbound) && !_initialized)
            {
                if (envelope.Id is not null)
                {
                    await WriteAsync(
                            JsonRpcNdjson.Failure(Clone(envelope.Id), JsonRpcNdjson.ServerError, "initialize first."),
                            cancellationToken)
                        .ConfigureAwait(false);
                }

                return;
            }

            switch (inbound)
            {
                case AcpInbound.Initialize:
                    _initialized = true;
                    await WriteAsync(JsonRpcNdjson.Success(Clone(envelope.Id), InitializeResult()), cancellationToken)
                        .ConfigureAwait(false);
                    return;
                case AcpInbound.SessionNew:
                    await SessionNewAsync(envelope.Id, envelope.Params, cancellationToken).ConfigureAwait(false);
                    return;
                case AcpInbound.SessionLoad:
                    await SessionLoadAsync(envelope.Id, envelope.Params, cancellationToken).ConfigureAwait(false);
                    return;
                case AcpInbound.SessionPrompt:
                    await SessionPromptAsync(envelope.Id, envelope.Params, cancellationToken).ConfigureAwait(false);
                    return;
                case AcpInbound.SessionCancel:
                    SessionCancel(envelope.Params);
                    return;
                case AcpInbound.SessionClose:
                    await SessionCloseAsync(envelope.Id, envelope.Params, cancellationToken).ConfigureAwait(false);
                    return;
                case AcpInbound.SessionResume:
                    await SessionResumeAsync(envelope.Id, envelope.Params, cancellationToken).ConfigureAwait(false);
                    return;
            }
        }
        catch (Exception ex)
        {
            if (envelope.Id is not null)
            {
                await WriteAsync(
                        JsonRpcNdjson.Failure(Clone(envelope.Id), JsonRpcNdjson.InternalError, ex.Message),
                        cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }

    private async Task SessionNewAsync(JsonNode? id, JsonNode? raw, CancellationToken cancellationToken)
    {
        if (raw is not JsonObject @params || string.IsNullOrWhiteSpace(@params["cwd"]?.GetValue<string>()))
        {
            await WriteAsync(JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.InvalidParams, "cwd is required."), cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var cwd = @params["cwd"]!.GetValue<string>();
        var title = @params["title"]?.GetValue<string>()?.Trim();
        if (string.IsNullOrWhiteSpace(title))
        {
            title = Path.GetFileName(cwd.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }

        if (string.IsNullOrWhiteSpace(title))
        {
            title = "Thread";
        }

        var mode = ResolveMode(@params["mode"]?.GetValue<string>());
        var sessionId = _client.CreateThread(title, cwd, mode);
        BindMcp(sessionId, @params["mcpServers"]);
        await WriteAsync(
                JsonRpcNdjson.Success(Clone(id), new JsonObject
                {
                    ["sessionId"] = sessionId,
                    ["modes"] = new JsonObject
                    {
                        ["currentModeId"] = mode,
                        ["availableModes"] = AvailableModes()
                    }
                }),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task SessionLoadAsync(JsonNode? id, JsonNode? raw, CancellationToken cancellationToken)
    {
        if (raw is not JsonObject @params || string.IsNullOrWhiteSpace(@params["sessionId"]?.GetValue<string>()))
        {
            await WriteAsync(JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.InvalidParams, "sessionId is required."), cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var sessionId = @params["sessionId"]!.GetValue<string>();
        var thread = _client.FindThread(sessionId);
        if (thread is null)
        {
            await WriteAsync(JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.ServerError, "Thread not found."), cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        BindMcp(sessionId, @params["mcpServers"]);
        foreach (var update in Replay(thread))
        {
            await WriteAsync(JsonRpcNdjson.Notification(AcpMethods.SessionUpdate, update), cancellationToken)
                .ConfigureAwait(false);
        }

        await WriteAsync(
                JsonRpcNdjson.Success(Clone(id), new JsonObject { ["title"] = thread.Title }),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task SessionPromptAsync(JsonNode? id, JsonNode? raw, CancellationToken cancellationToken)
    {
        if (raw is not JsonObject @params || string.IsNullOrWhiteSpace(@params["sessionId"]?.GetValue<string>()))
        {
            await WriteAsync(JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.InvalidParams, "sessionId is required."), cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var sessionId = @params["sessionId"]!.GetValue<string>();
        if (_client.FindThread(sessionId) is null)
        {
            await WriteAsync(JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.ServerError, "Thread not found."), cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var text = PromptText.Flatten(@params["prompt"]);
        if (string.IsNullOrWhiteSpace(text))
        {
            await WriteAsync(
                    JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.InvalidParams, "prompt must include text or a resource_link."),
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var pending = new PendingPrompt(Clone(id) ?? JsonValue.Create(0)!);
        string? error = null;
        var queued = false;
        lock (_promptGate)
        {
            var busy = _client.IsTurnActive(sessionId) || HasPending(sessionId);
            if (busy)
            {
                if (!_client.QueueTurn(sessionId, text, out error))
                {
                    queued = false;
                }
                else
                {
                    Enqueue(sessionId, pending);
                    queued = true;
                }
            }
            else
            {
                Enqueue(sessionId, pending);
                if (!_client.TryStartTurn(sessionId, text, out error))
                {
                    TryDequeue(sessionId, out _);
                }
                else
                {
                    queued = true;
                }
            }
        }

        if (queued)
        {
            return;
        }

        await WriteAsync(
                JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.ServerError, error ?? "Unable to start turn."),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private void SessionCancel(JsonNode? raw)
    {
        var sessionId = (raw as JsonObject)?["sessionId"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

        _client.Interrupt(sessionId, out _);
    }

    private async Task SessionCloseAsync(JsonNode? id, JsonNode? raw, CancellationToken cancellationToken)
    {
        var sessionId = (raw as JsonObject)?["sessionId"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            await WriteAsync(
                    JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.InvalidParams, "sessionId is required."),
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (!_client.DeleteThread(sessionId, out var error))
        {
            await WriteAsync(
                    JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.ServerError, error ?? "Could not close."),
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        await WriteAsync(JsonRpcNdjson.Success(Clone(id), new JsonObject()), cancellationToken).ConfigureAwait(false);
    }

    private async Task SessionResumeAsync(JsonNode? id, JsonNode? raw, CancellationToken cancellationToken)
    {
        if (raw is not JsonObject @params || string.IsNullOrWhiteSpace(@params["sessionId"]?.GetValue<string>()))
        {
            await WriteAsync(JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.InvalidParams, "sessionId is required."), cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var sessionId = @params["sessionId"]!.GetValue<string>();
        var thread = _client.FindThread(sessionId);
        if (thread is null)
        {
            await WriteAsync(JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.ServerError, "Thread not found."), cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        BindMcp(sessionId, @params["mcpServers"]);
        await WriteAsync(JsonRpcNdjson.Success(Clone(id), new JsonObject()), cancellationToken).ConfigureAwait(false);
    }

    private void OnActionApplied(object? sender, AhpAction action) => _ = HandleActionAsync(action);

    private async Task HandleActionAsync(AhpAction action)
    {
        try
        {
            if (ActionProjector.ToPermissionParams(action) is { } permission)
            {
                _ = RequestPermissionAsync(permission);
            }

            var threadId = ActionProjector.ThreadId(action);
            var workspace = threadId is null ? string.Empty : _client.FindThread(threadId)?.Workspace ?? string.Empty;
            if (ActionProjector.ToSessionUpdate(action, workspace) is { } update)
            {
                await WriteAsync(JsonRpcNdjson.Notification(AcpMethods.SessionUpdate, update), CancellationToken.None)
                    .ConfigureAwait(false);
            }

            if (action is AhpAction.TurnCompleted completed)
            {
                await CompletePromptAsync(completed.threadId, "end_turn").ConfigureAwait(false);
            }
            else if (action is AhpAction.TurnAborted aborted)
            {
                while (await CompletePromptAsync(aborted.threadId, "cancelled").ConfigureAwait(false))
                {
                }
            }
            else if (action is AhpAction.TurnFailed failed)
            {
                await CompletePromptAsync(failed.threadId, "refusal").ConfigureAwait(false);
            }
        }
        catch
        {
            // protocol writes are best-effort; the client read loop owns fatal errors
        }
    }

    private async Task RequestPermissionAsync(JsonObject permission)
    {
        var sessionId = permission["sessionId"]?.GetValue<string>();
        var approvalId = permission["toolCall"]?["toolCallId"]?.GetValue<string>();
        if (sessionId is null || approvalId is null)
        {
            return;
        }

        var requestId = Interlocked.Increment(ref _outboundId);
        var waiter = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        _clientReplies[requestId] = waiter;
        await WriteAsync(JsonRpcNdjson.Request(requestId, AcpMethods.SessionRequestPermission, permission), CancellationToken.None)
            .ConfigureAwait(false);

        JsonObject reply;
        try
        {
            reply = await waiter.Task.WaitAsync(TimeSpan.FromMinutes(10)).ConfigureAwait(false);
        }
        catch
        {
            _clientReplies.TryRemove(requestId, out _);
            return;
        }

        var outcome = reply["result"]?["outcome"];
        if (outcome?["outcome"]?.GetValue<string>() != "selected")
        {
            return;
        }

        var decision = ActionProjector.ToDecision(outcome["optionId"]?.GetValue<string>());
        if (decision is { } value)
        {
            _client.ResolveApproval(sessionId, approvalId, value);
        }
    }

    private async Task<bool> CompletePromptAsync(string sessionId, string stopReason)
    {
        if (!TryDequeue(sessionId, out var pending) || pending is null)
        {
            return false;
        }

        await WriteAsync(
                JsonRpcNdjson.Success(pending.Id, new JsonObject { ["stopReason"] = stopReason }),
                CancellationToken.None)
            .ConfigureAwait(false);
        return true;
    }

    private bool HasPending(string sessionId) =>
        _prompts.TryGetValue(sessionId, out var queue) && !queue.IsEmpty;

    private void Enqueue(string sessionId, PendingPrompt pending)
    {
        _prompts.GetOrAdd(sessionId, _ => new ConcurrentQueue<PendingPrompt>()).Enqueue(pending);
    }

    private bool TryDequeue(string sessionId, out PendingPrompt? pending)
    {
        pending = null;
        return _prompts.TryGetValue(sessionId, out var queue) && queue.TryDequeue(out pending);
    }

    private IEnumerable<JsonObject> Replay(AhpThread thread)
    {
        foreach (var turn in thread.Turns)
        {
            foreach (var item in turn.Items)
            {
                if (ActionProjector.ToSessionUpdate(thread.Id, item, thread.Workspace) is { } update)
                {
                    yield return update;
                }
            }
        }
    }

    private void BindMcp(string threadId, JsonNode? servers)
    {
        _client.ClearThreadMcp(threadId, out _);
        if (servers is not JsonArray array)
        {
            return;
        }

        foreach (var item in array)
        {
            var name = item?["name"]?.GetValue<string>();
            var command = item?["command"]?.GetValue<string>();
            _client.AttachThreadMcp(
                threadId,
                string.IsNullOrWhiteSpace(name) ? "acp" : name,
                command ?? "",
                JoinArgs(item?["args"]),
                out _);
        }
    }

    private static string JoinArgs(JsonNode? args)
    {
        if (args is JsonArray array)
        {
            return string.Join(" ", array.Select(node => node?.GetValue<string>()).Where(value => !string.IsNullOrWhiteSpace(value)));
        }

        return args?.GetValue<string>() ?? "";
    }

    private static string ResolveMode(string? mode) =>
        mode is "coding" or "cowork" or "external" ? mode : "coding";

    private static JsonArray AvailableModes() =>
    [
        new JsonObject { ["id"] = "coding", ["name"] = "Coding" },
        new JsonObject { ["id"] = "cowork", ["name"] = "CoWork" },
        new JsonObject { ["id"] = "external", ["name"] = "External" }
    ];

    private static JsonObject InitializeResult() => new()
    {
        ["protocolVersion"] = AcpMethods.ProtocolVersion,
        ["agentCapabilities"] = new JsonObject
        {
            ["loadSession"] = true,
            ["promptCapabilities"] = new JsonObject(),
            ["sessionCapabilities"] = new JsonObject
            {
                ["resume"] = new JsonObject()
            },
            ["sessionModes"] = AvailableModes()
        },
        ["agentInfo"] = new JsonObject
        {
            ["name"] = "janus",
            ["title"] = "Janus",
            ["version"] = "0.2.0"
        }
    };

    private async Task WriteAsync(JsonObject message, CancellationToken cancellationToken)
    {
        await _write.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_output is null)
            {
                return;
            }

            await _output.WriteLineAsync(JsonRpcNdjson.Encode(message)).ConfigureAwait(false);
        }
        finally
        {
            _write.Release();
        }
    }

    private static JsonNode? Clone(JsonNode? node) => node?.DeepClone();

    public void Dispose()
    {
        _client.ActionApplied -= OnActionApplied;
        foreach (var waiter in _clientReplies.Values)
        {
            waiter.TrySetCanceled();
        }

        _write.Dispose();
        _output?.Dispose();
    }

    private sealed record PendingPrompt(JsonNode Id);
}
