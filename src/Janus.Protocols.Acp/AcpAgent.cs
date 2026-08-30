using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using Janus.Ahp;
using Janus.Host;
using AhpAction = Janus.Ahp.Action;

namespace Janus.Protocols.Acp;

public sealed class AcpAgent : IDisposable
{
    private readonly IAhpClient _client;
    private readonly Action<string>? _log;
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly ConcurrentDictionary<string, List<PendingPrompt>> _prompts = new();
    private readonly ConcurrentDictionary<string, Queue<string>> _claims = new();
    private readonly ConcurrentDictionary<string, object> _sessionGates = new();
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
        SessionReconnect.BindMcp(_client, sessionId, @params["mcpServers"]);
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
        if (!SessionReconnect.TryOpen(_client, raw, out var opened, out var errorCode, out var error))
        {
            await WriteAsync(JsonRpcNdjson.Failure(Clone(id), errorCode, error), cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        foreach (var update in SessionReconnect.Replay(opened.Thread))
        {
            await WriteAsync(JsonRpcNdjson.Notification(AcpMethods.SessionUpdate, update), cancellationToken)
                .ConfigureAwait(false);
        }

        await WriteAsync(
                JsonRpcNdjson.Success(Clone(id), new JsonObject { ["title"] = opened.Thread.Title }),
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
        lock (SessionGate(sessionId))
        {
            var busy = _client.IsTurnActive(sessionId) || HasPending(sessionId);
            if (busy)
            {
                lock (_promptGate)
                {
                    Enqueue(sessionId, pending);
                    Claim(sessionId, text);
                }

                if (_client.QueueTurn(sessionId, text, out error))
                {
                    queued = true;
                }
                else
                {
                    lock (_promptGate)
                    {
                        RemovePrompt(sessionId, pending);
                        DropClaim(sessionId, text);
                    }
                }
            }
            else
            {
                lock (_promptGate)
                {
                    Enqueue(sessionId, pending);
                    Claim(sessionId, text);
                }

                if (_client.TryStartTurn(sessionId, text, out error))
                {
                    lock (_promptGate)
                    {
                        BindActivePrompt(sessionId, pending, text);
                    }

                    queued = true;
                }
                else
                {
                    lock (_promptGate)
                    {
                        RemovePrompt(sessionId, pending);
                        DropClaim(sessionId, text);
                    }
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

        if (!_client.Interrupt(sessionId, out _))
        {
            _client.ClearQueue(sessionId, out _);
        }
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
        if (!SessionReconnect.TryOpen(_client, raw, out _, out var errorCode, out var error))
        {
            await WriteAsync(JsonRpcNdjson.Failure(Clone(id), errorCode, error), cancellationToken)
                .ConfigureAwait(false);
            return;
        }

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

            if (action is AhpAction.TurnStarted started)
            {
                BindPrompt(started.threadId, started.turnId, started.userText);
            }
            else if (action is AhpAction.TurnCompleted completed)
            {
                await CompletePromptForTurnAsync(completed.threadId, completed.turnId, "end_turn")
                    .ConfigureAwait(false);
            }
            else if (action is AhpAction.TurnAborted aborted)
            {
                await CompletePromptForTurnAsync(aborted.threadId, aborted.turnId, "cancelled")
                    .ConfigureAwait(false);
            }
            else if (action is AhpAction.TurnFailed failed)
            {
                await CompletePromptForTurnAsync(failed.threadId, failed.turnId, "refusal")
                    .ConfigureAwait(false);
            }
            else if (action is AhpAction.ThreadPromptCleared cleared)
            {
                await CompleteUnboundPromptsAsync(cleared.threadId, "cancelled").ConfigureAwait(false);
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

    private object SessionGate(string sessionId) => _sessionGates.GetOrAdd(sessionId, _ => new object());

    private void BindPrompt(string sessionId, string turnId, string userText)
    {
        lock (_promptGate)
        {
            if (!_claims.TryGetValue(sessionId, out var claims) || claims.Count == 0 || claims.Peek() != userText)
            {
                return;
            }

            claims.Dequeue();
            if (!_prompts.TryGetValue(sessionId, out var list))
            {
                return;
            }

            var pending = list.FirstOrDefault(prompt => prompt.TurnId is null);
            if (pending is not null)
            {
                pending.TurnId = turnId;
            }
        }
    }

    private void BindActivePrompt(string sessionId, PendingPrompt pending, string text)
    {
        if (pending.TurnId is not null)
        {
            return;
        }

        var turnId = _client.FindActiveTurn(sessionId)?.Id;
        if (turnId is null
            || !_claims.TryGetValue(sessionId, out var claims)
            || claims.Count == 0
            || claims.Peek() != text)
        {
            return;
        }

        claims.Dequeue();
        pending.TurnId = turnId;
    }

    private async Task CompletePromptForTurnAsync(string sessionId, string turnId, string stopReason)
    {
        PendingPrompt? pending;
        lock (_promptGate)
        {
            pending = null;
            if (_prompts.TryGetValue(sessionId, out var list))
            {
                pending = list.FirstOrDefault(prompt => prompt.TurnId == turnId);
                if (pending is not null)
                {
                    list.Remove(pending);
                }
            }
        }

        if (pending is null)
        {
            return;
        }

        await WriteAsync(
                JsonRpcNdjson.Success(pending.Id, new JsonObject { ["stopReason"] = stopReason }),
                CancellationToken.None)
            .ConfigureAwait(false);
    }

    private async Task CompleteUnboundPromptsAsync(string sessionId, string stopReason)
    {
        List<PendingPrompt> unbound;
        lock (_promptGate)
        {
            if (_claims.TryGetValue(sessionId, out var claims))
            {
                claims.Clear();
            }

            unbound = [];
            if (_prompts.TryGetValue(sessionId, out var list))
            {
                unbound = list.Where(prompt => prompt.TurnId is null).ToList();
                foreach (var prompt in unbound)
                {
                    list.Remove(prompt);
                }
            }
        }

        foreach (var pending in unbound)
        {
            await WriteAsync(
                    JsonRpcNdjson.Success(pending.Id, new JsonObject { ["stopReason"] = stopReason }),
                    CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    private bool HasPending(string sessionId) =>
        _prompts.TryGetValue(sessionId, out var list) && list.Count > 0;

    private void Enqueue(string sessionId, PendingPrompt pending)
    {
        _prompts.GetOrAdd(sessionId, _ => []).Add(pending);
    }

    private void Claim(string sessionId, string text)
    {
        _claims.GetOrAdd(sessionId, _ => new Queue<string>()).Enqueue(text);
    }

    private void RemovePrompt(string sessionId, PendingPrompt pending)
    {
        if (_prompts.TryGetValue(sessionId, out var list))
        {
            list.Remove(pending);
        }
    }

    private void DropClaim(string sessionId, string text)
    {
        if (!_claims.TryGetValue(sessionId, out var claims) || claims.Count == 0)
        {
            return;
        }

        if (claims.Peek() == text)
        {
            claims.Dequeue();
            return;
        }

        var rest = claims.ToList();
        var index = rest.LastIndexOf(text);
        if (index < 0)
        {
            return;
        }

        rest.RemoveAt(index);
        claims.Clear();
        foreach (var item in rest)
        {
            claims.Enqueue(item);
        }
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
            ["promptCapabilities"] = PromptContent.Capabilities(),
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

    private sealed class PendingPrompt(JsonNode id)
    {
        public JsonNode Id { get; } = id;

        public string? TurnId { get; set; }
    }
}
