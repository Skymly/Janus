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
    private readonly ConcurrentDictionary<string, object> _sessionGates = new();
    private readonly Dictionary<string, int> _acpQueueExpect = new();
    private readonly Dictionary<string, Queue<bool>> _queueOwnedByAcp = new();
    private readonly Dictionary<string, bool> _pendingQueueStartOwnership = new();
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
                case AcpInbound.SessionFork:
                    await SessionForkAsync(envelope.Id, envelope.Params, cancellationToken).ConfigureAwait(false);
                    return;
                case AcpInbound.SessionList:
                    await SessionListAsync(envelope.Id, cancellationToken).ConfigureAwait(false);
                    return;
                case AcpInbound.SessionRollback:
                    await SessionRollbackAsync(envelope.Id, envelope.Params, cancellationToken).ConfigureAwait(false);
                    return;
                case AcpInbound.SessionSetTitle:
                    await SessionSetTitleAsync(envelope.Id, envelope.Params, cancellationToken).ConfigureAwait(false);
                    return;
                case AcpInbound.SessionSetCwd:
                    await SessionSetCwdAsync(envelope.Id, envelope.Params, cancellationToken).ConfigureAwait(false);
                    return;
                case AcpInbound.SessionCompact:
                    await SessionCompactAsync(envelope.Id, envelope.Params, cancellationToken).ConfigureAwait(false);
                    return;
                case AcpInbound.SessionForgetGrant:
                    await SessionForgetGrantAsync(envelope.Id, envelope.Params, cancellationToken).ConfigureAwait(false);
                    return;
                case AcpInbound.SessionRetry:
                    await SessionRetryAsync(envelope.Id, envelope.Params, cancellationToken).ConfigureAwait(false);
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
            bool busy;
            lock (_promptGate)
            {
                busy = _client.IsTurnActive(sessionId) || HasPendingUnlocked(sessionId);
            }

            if (busy)
            {
                lock (_promptGate)
                {
                    Enqueue(sessionId, pending);
                    ExpectAcpQueue(sessionId);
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
                        CancelAcpQueueExpect(sessionId);
                    }
                }
            }
            else
            {
                lock (_promptGate)
                {
                    Enqueue(sessionId, pending);
                }

                if (_client.TryStartTurn(sessionId, text, out error))
                {
                    lock (_promptGate)
                    {
                        BindActiveIfNeeded(sessionId, pending);
                    }

                    queued = true;
                }
                else
                {
                    lock (_promptGate)
                    {
                        RemovePrompt(sessionId, pending);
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

    private async Task SessionForkAsync(JsonNode? id, JsonNode? raw, CancellationToken cancellationToken)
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

        var thread = _client.FindThread(sessionId);
        if (thread is null)
        {
            await WriteAsync(
                    JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.ServerError, "Thread not found."),
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (_client.IsTurnActive(sessionId))
        {
            await WriteAsync(
                    JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.ServerError, "A turn is already in progress."),
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        string? turnId = null;
        foreach (var turn in thread.Turns)
        {
            if (turn.Status.IsCompleted)
            {
                turnId = turn.Id;
            }
        }

        if (turnId is null)
        {
            await WriteAsync(
                    JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.ServerError, "No completed turn."),
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var forkedId = _client.ForkThread(sessionId, turnId, out var error);
        if (forkedId is null)
        {
            await WriteAsync(
                    JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.ServerError, error ?? "Could not fork."),
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        await WriteAsync(
                JsonRpcNdjson.Success(Clone(id), new JsonObject { ["sessionId"] = forkedId }),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task SessionListAsync(JsonNode? id, CancellationToken cancellationToken)
    {
        var sessions = new JsonArray();
        foreach (var thread in _client.Snapshot.Threads)
        {
            sessions.Add(new JsonObject
            {
                ["sessionId"] = thread.Id,
                ["title"] = thread.Title,
                ["cwd"] = thread.Workspace
            });
        }

        await WriteAsync(
                JsonRpcNdjson.Success(Clone(id), new JsonObject { ["sessions"] = sessions }),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task SessionRollbackAsync(JsonNode? id, JsonNode? raw, CancellationToken cancellationToken)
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

        if (!_client.RollbackThread(sessionId, 1, out var error))
        {
            await WriteAsync(
                    JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.ServerError, error ?? "Could not rollback."),
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        await WriteAsync(JsonRpcNdjson.Success(Clone(id), new JsonObject()), cancellationToken).ConfigureAwait(false);
    }

    private async Task SessionSetTitleAsync(JsonNode? id, JsonNode? raw, CancellationToken cancellationToken)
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

        var title = (raw as JsonObject)?["title"]?.GetValue<string>();
        if (title is null)
        {
            await WriteAsync(
                    JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.InvalidParams, "title is required."),
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (!_client.SetThreadTitle(sessionId, title, out var error))
        {
            await WriteAsync(
                    JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.ServerError, error ?? "Could not set title."),
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        await WriteAsync(JsonRpcNdjson.Success(Clone(id), new JsonObject()), cancellationToken).ConfigureAwait(false);
    }

    private async Task SessionSetCwdAsync(JsonNode? id, JsonNode? raw, CancellationToken cancellationToken)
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

        var cwd = (raw as JsonObject)?["cwd"]?.GetValue<string>();
        if (cwd is null)
        {
            await WriteAsync(
                    JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.InvalidParams, "cwd is required."),
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (!_client.SetThreadWorkspace(sessionId, cwd, out var error))
        {
            await WriteAsync(
                    JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.ServerError, error ?? "Could not set workspace."),
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        await WriteAsync(JsonRpcNdjson.Success(Clone(id), new JsonObject()), cancellationToken).ConfigureAwait(false);
    }

    private async Task SessionCompactAsync(JsonNode? id, JsonNode? raw, CancellationToken cancellationToken)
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

        if (!_client.CompactThread(sessionId, out var error))
        {
            await WriteAsync(
                    JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.ServerError, error ?? "Could not compact."),
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        await WriteAsync(JsonRpcNdjson.Success(Clone(id), new JsonObject()), cancellationToken).ConfigureAwait(false);
    }

    private async Task SessionForgetGrantAsync(JsonNode? id, JsonNode? raw, CancellationToken cancellationToken)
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

        if (!_client.ForgetThreadGrant(sessionId, out var error))
        {
            await WriteAsync(
                    JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.ServerError, error ?? "Could not forget grant."),
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        await WriteAsync(JsonRpcNdjson.Success(Clone(id), new JsonObject()), cancellationToken).ConfigureAwait(false);
    }

    private async Task SessionRetryAsync(JsonNode? id, JsonNode? raw, CancellationToken cancellationToken)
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

        var thread = _client.FindThread(sessionId);
        if (thread is null)
        {
            await WriteAsync(
                    JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.ServerError, "Thread not found."),
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (_client.IsTurnActive(sessionId))
        {
            await WriteAsync(
                    JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.ServerError, "A turn is already in progress."),
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (thread.Turns.Length == 0)
        {
            await WriteAsync(
                    JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.ServerError, "Nothing to retry."),
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var last = thread.Turns[^1];
        if (!(last.Status.IsCompleted || last.Status.IsFailed || last.Status.IsAborted))
        {
            await WriteAsync(
                    JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.ServerError, "Nothing to retry."),
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var text = last.Items.OfType<Item.UserMessage>().Select(item => item.text).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(text))
        {
            await WriteAsync(
                    JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.ServerError, "Nothing to retry."),
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (!_client.TryStartTurn(sessionId, text, out var error))
        {
            await WriteAsync(
                    JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.ServerError, error ?? "Could not retry."),
                    cancellationToken)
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
            // Bind / queue ownership must run before any await so TurnCompleted cannot race past an unbound waiter.
            ApplyPromptBookkeeping(action);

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

    private void ApplyPromptBookkeeping(AhpAction action)
    {
        switch (action)
        {
            case AhpAction.ThreadPromptQueued queued:
                OnThreadPromptQueued(queued.threadId);
                break;
            case AhpAction.ThreadPromptConsumed consumed:
                OnThreadPromptConsumed(consumed.threadId);
                break;
            case AhpAction.TurnStarted started:
                OnTurnStarted(started.threadId, started.turnId);
                break;
            case AhpAction.TurnCompleted completed:
                ClearStaleQueueStart(completed.threadId);
                break;
            case AhpAction.TurnAborted aborted:
                ClearStaleQueueStart(aborted.threadId);
                break;
            case AhpAction.TurnFailed failed:
                ClearStaleQueueStart(failed.threadId);
                break;
            case AhpAction.ThreadPromptCleared cleared:
                ClearQueueOwnership(cleared.threadId);
                break;
        }
    }

    private void OnThreadPromptQueued(string sessionId)
    {
        lock (_promptGate)
        {
            if (_acpQueueExpect.TryGetValue(sessionId, out var expect) && expect > 0)
            {
                _acpQueueExpect[sessionId] = expect - 1;
                QueueOwnership(sessionId).Enqueue(true);
            }
            else
            {
                QueueOwnership(sessionId).Enqueue(false);
            }
        }
    }

    private void OnThreadPromptConsumed(string sessionId)
    {
        lock (_promptGate)
        {
            if (QueueOwnership(sessionId).TryDequeue(out var ownedByAcp))
            {
                _pendingQueueStartOwnership[sessionId] = ownedByAcp;
            }
        }
    }

    private void OnTurnStarted(string sessionId, string turnId)
    {
        lock (_promptGate)
        {
            if (_pendingQueueStartOwnership.Remove(sessionId, out var ownedByAcp))
            {
                if (ownedByAcp)
                {
                    BindFirstUnbound(sessionId, turnId);
                }

                return;
            }

            BindFirstUnbound(sessionId, turnId);
        }
    }

    private void ClearStaleQueueStart(string sessionId)
    {
        lock (_promptGate)
        {
            // DropQueue emits ThreadPromptConsumed without TurnStarted. That latch must not
            // attach to a later direct TryStartTurn.
            _pendingQueueStartOwnership.Remove(sessionId);
        }
    }

    private void BindActiveIfNeeded(string sessionId, PendingPrompt pending)
    {
        if (pending.TurnId is not null)
        {
            return;
        }

        var turnId = _client.FindActiveTurn(sessionId)?.Id;
        if (turnId is not null)
        {
            pending.TurnId = turnId;
        }
    }

    private void BindFirstUnbound(string sessionId, string turnId)
    {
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
            ClearQueueOwnershipUnlocked(sessionId);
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

    private bool HasPendingUnlocked(string sessionId) =>
        _prompts.TryGetValue(sessionId, out var list) && list.Count > 0;

    private void Enqueue(string sessionId, PendingPrompt pending)
    {
        _prompts.GetOrAdd(sessionId, _ => []).Add(pending);
    }

    private void ExpectAcpQueue(string sessionId) =>
        _acpQueueExpect[sessionId] = _acpQueueExpect.TryGetValue(sessionId, out var expect) ? expect + 1 : 1;

    private void CancelAcpQueueExpect(string sessionId)
    {
        if (!_acpQueueExpect.TryGetValue(sessionId, out var expect) || expect <= 0)
        {
            return;
        }

        _acpQueueExpect[sessionId] = expect - 1;
    }

    private void RemovePrompt(string sessionId, PendingPrompt pending)
    {
        if (_prompts.TryGetValue(sessionId, out var list))
        {
            list.Remove(pending);
        }
    }

    private Queue<bool> QueueOwnership(string sessionId)
    {
        if (!_queueOwnedByAcp.TryGetValue(sessionId, out var queue))
        {
            queue = new Queue<bool>();
            _queueOwnedByAcp[sessionId] = queue;
        }

        return queue;
    }

    private void ClearQueueOwnership(string sessionId)
    {
        lock (_promptGate)
        {
            ClearQueueOwnershipUnlocked(sessionId);
        }
    }

    private void ClearQueueOwnershipUnlocked(string sessionId)
    {
        _acpQueueExpect.Remove(sessionId);
        _pendingQueueStartOwnership.Remove(sessionId);
        if (_queueOwnedByAcp.TryGetValue(sessionId, out var queue))
        {
            queue.Clear();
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
            ["sessionCapabilities"] = SessionInbound.Capabilities(),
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
