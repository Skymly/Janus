using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;
using AhpAction = Janus.Ahp.Action;

namespace Janus.Protocols.Acp;

public sealed class AcpAgent : IDisposable
{
    private readonly IAhpClient _client;
    private readonly Action<string>? _log;
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly ConcurrentDictionary<string, List<PendingPrompt>> _prompts = new();
    private readonly PromptSource _source;
    private readonly ConcurrentDictionary<Guid, (string SessionId, PendingPrompt Pending)> _submissions = new();
    private readonly ConcurrentDictionary<string, object> _sessionGates = new();
    private readonly ConcurrentDictionary<string, byte> _detached = new();
    private readonly Dictionary<string, int> _acpQueueExpect = new();
    private readonly Dictionary<string, Queue<bool>> _queueOwnedByAcp = new();
    private readonly Dictionary<string, bool> _pendingQueueStartOwnership = new();
    private readonly object _promptGate = new();
    private readonly ConcurrentDictionary<int, (string? PrivateTurnId, TaskCompletionSource<JsonObject> Reply)> _clientReplies = new();
    private readonly ConcurrentDictionary<(string Session, string Turn), TurnUpdates> _updates = new();
    private Janus.Ahp.HostState? _lastActionSnapshot;
    private StreamWriter? _output;
    private bool _initialized;
    private bool _images;
    private int _outboundId;

    public AcpAgent(IAhpClient client, Action<string>? log = null)
    {
        _client = client;
        _log = log;
        _source = new PromptSource(OnPromptReceipt);
        _client.ActionApplied += OnActionApplied;
        _client.SnapshotChanged += OnSnapshotChanged;
        if (client is IAhpPromptClient peer) peer.ConnectionLost += ConnectionLost;
    }

    public async Task RunAsync(Stream input, Stream output, CancellationToken cancellationToken)
    {
        using var source = _source;
        using var reader = new StreamReader(input, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
        var lines = new JsonRpcNdjson.LineReader(reader);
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
                line = await lines.ReadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (JsonRpcNdjson.OversizedFrame ex)
            {
                await WriteAsync(JsonRpcNdjson.Failure(ex.Id, JsonRpcNdjson.InvalidParams, ex.Message), cancellationToken)
                    .ConfigureAwait(false);
                continue;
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
        catch (Exception)
        {
            await WriteAsync(JsonRpcNdjson.Failure(null, JsonRpcNdjson.ParseError, "Invalid ACP message."), cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (!envelope.HasMethod)
        {
            if (JsonRpcNdjson.TryGetIntId(envelope.Id, out var replyId) && _clientReplies.TryRemove(replyId, out var waiter))
            {
                waiter.Reply.TrySetResult(envelope.Message);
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
                    if (!_initialized) _images = _client is IAhpPromptClient { SupportsImagePrompts: true };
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
                case AcpInbound.SessionResume:
                    await SessionResumeAsync(envelope.Id, envelope.Params, cancellationToken).ConfigureAwait(false);
                    return;
                case AcpInbound.SessionFork:
                    await SessionForkAsync(envelope.Id, envelope.Params, cancellationToken).ConfigureAwait(false);
                    return;
                case AcpInbound.SessionList:
                    await SessionListAsync(envelope.Id, envelope.Params, cancellationToken).ConfigureAwait(false);
                    return;
            }

            if (SessionHostCommand.Handles(inbound))
            {
                var droppedInputId = inbound == AcpInbound.SessionDropQueue
                    ? CaptureAcpQueuedInputId(envelope.Params)
                    : null;
                var outcome = SessionHostCommand.Run(_client, inbound, envelope.Params);
                if (outcome.Ok)
                {
                    if (inbound == AcpInbound.SessionClose)
                    {
                        var closed = envelope.Params!["sessionId"]!.GetValue<string>();
                        _detached[closed] = 0;
                        ClearQueueOwnership(closed);
                    }
                    await WriteAsync(JsonRpcNdjson.Success(Clone(envelope.Id), outcome.Result ?? new JsonObject()), cancellationToken)
                        .ConfigureAwait(false);
                    if (inbound == AcpInbound.SessionDropQueue && droppedInputId is not null)
                    {
                        await PromptWaiter.AfterHostCommand(
                                inbound,
                                envelope.Params,
                                sessionId => CompletePromptForInputAsync(sessionId, droppedInputId, "cancelled"))
                            .ConfigureAwait(false);
                    }
                }
                else
                {
                    await WriteAsync(
                            JsonRpcNdjson.Failure(Clone(envelope.Id), outcome.Code, outcome.Error ?? "Could not run."),
                            cancellationToken)
                        .ConfigureAwait(false);
                }

                return;
            }
        }
        catch (Exception ex)
        {
            if (envelope.Id is not null)
            {
                await WriteAsync(
                        JsonRpcNdjson.Failure(Clone(envelope.Id), JsonRpcNdjson.InternalError,
                            envelope.Method == "session/prompt" ? "Could not process prompt." : ex.Message),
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
        var sessionId = _client.CreateSession(title, cwd, mode);
        if (!SessionReconnect.BindMcp(_client, sessionId, @params["mcpServers"], true, out var mcpError))
        {
            await WriteAsync(JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.ServerError, mcpError ?? "Could not register MCP."), cancellationToken)
                .ConfigureAwait(false);
            return;
        }
        await WriteAsync(
                JsonRpcNdjson.Success(Clone(id), new JsonObject
                {
                    ["sessionId"] = sessionId,
                    ["modes"] = new JsonObject
                    {
                        ["currentModeId"] = mode,
                        // Mode is chosen at creation. This Session cannot be
                        // converted to another mode through session/set_mode.
                        ["availableModes"] = new JsonArray(AvailableModes().Single(m => m!["id"]!.GetValue<string>() == mode)!.DeepClone())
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

        _detached.TryRemove(opened.Session.Id, out _);
        foreach (var update in SessionReconnect.Replay(opened.Session))
        {
            await WriteAsync(JsonRpcNdjson.Notification(AcpMethods.SessionUpdate, update), cancellationToken)
                .ConfigureAwait(false);
        }

        await WriteAsync(
                JsonRpcNdjson.Success(Clone(id), new JsonObject { ["title"] = opened.Session.Title }),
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
        if (_client.FindSession(sessionId) is null)
        {
            await WriteAsync(JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.ServerError, "Thread not found."), cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        _detached.TryRemove(sessionId, out _);
        string text;
        ImagePrompt? images;
        try { (text, images) = PromptContent.Parse(@params["prompt"], _images); }
        catch (InvalidDataException ex)
        {
            await WriteAsync(JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.InvalidParams, ex.Message), cancellationToken)
                .ConfigureAwait(false);
            return;
        }
        if (string.IsNullOrWhiteSpace(text))
        {
            await WriteAsync(
                    JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.InvalidParams, "prompt must include text or a resource_link."),
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var pending = new PendingPrompt(Clone(id) ?? JsonValue.Create(0)!) { AwaitingImageRequest = images != null };
        string? error = null;
        // Media-capable Hosts return private receipts for both text and images.
        // An app or another ACP client can queue/drop an identical description
        // at any time, so never infer ownership from action timing or text.
        if (_images && _client is IAhpPromptClient peer)
        {
            var request = Guid.NewGuid();
            _submissions[request] = (sessionId, pending);
            try
            {
                if (peer.TrySubmitPrompt(sessionId, text, images, request, _source, out error)) return;
            }
            catch (Exception) when (peer.Disconnected.IsCancellationRequested)
            {
                OnPromptReceipt(request, null);
                return;
            }
            catch
            {
                if (_submissions.TryRemove(request, out _)) throw;
                return;
            }
            // A receipt may arrive before the command reply. Only the path
            // that claims the submission can finish its JSON-RPC request.
            if (_submissions.TryRemove(request, out _))
                await WriteAsync(JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.ServerError, error ?? "Unable to submit prompt."),
                    cancellationToken).ConfigureAwait(false);
            return;
        }

        // Legacy text-only peers do not implement turn/prompt.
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
                var inputId = "acp-queue-" + Guid.NewGuid().ToString("N");
                pending.InputId = inputId;
                lock (_promptGate)
                {
                    Enqueue(sessionId, pending);
                    ExpectAcpQueue(sessionId);
                }

                if (_client.QueueTurn(sessionId, text, out error, inputId))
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
                    pending.AwaitingDirectStart = true;
                    Enqueue(sessionId, pending);
                }

                if (_client.TryStartTurn(sessionId, text, out error))
                {
                    lock (_promptGate)
                    {
                        pending.AwaitingDirectStart = false;
                        BindActiveIfNeeded(sessionId, pending);
                    }

                    queued = true;
                }
                else
                {
                    lock (_promptGate)
                    {
                        pending.AwaitingDirectStart = false;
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

    private void OnPromptReceipt(Guid request, string? turnId)
    {
        PendingPrompt pending;
        lock (_promptGate)
        {
            if (!_submissions.TryRemove(request, out var submission)) return;
            pending = submission.Pending;
            if (turnId != null)
            {
                pending.TurnId = turnId;
                Enqueue(submission.SessionId, pending);
                return;
            }
        }
        _ = WriteAsync(JsonRpcNdjson.Success(pending.Id, new JsonObject { ["stopReason"] = "cancelled" }),
            CancellationToken.None);
    }

    private void ConnectionLost(object? sender, EventArgs args)
    {
        // Neither a receipt nor a terminal action is guaranteed after a disconnect.
        foreach (var request in _submissions.Keys) OnPromptReceipt(request, null);
        (string SessionId, string TurnId)[] bound;
        lock (_promptGate)
            bound = _prompts.SelectMany(pair => pair.Value.Where(p => p.TurnId != null)
                .Select(p => (pair.Key, p.TurnId!))).ToArray();
        foreach (var (session, turn) in bound) _ = CompletePromptForTurnAsync(session, turn, "cancelled");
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

    private async Task SessionResumeAsync(JsonNode? id, JsonNode? raw, CancellationToken cancellationToken)
    {
        if (!SessionReconnect.TryOpen(_client, raw, out var opened, out var errorCode, out var error))
        {
            await WriteAsync(JsonRpcNdjson.Failure(Clone(id), errorCode, error), cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        _detached.TryRemove(opened.Session.Id, out _);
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

        var session = _client.FindSession(sessionId);
        if (session is null)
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
        foreach (var turn in session.Turns)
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

        var forkedId = _client.ForkSession(sessionId, turnId, out var error);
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

    private static string? WorkspaceKey(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return null;
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException) { return null; }
    }

    private async Task SessionListAsync(JsonNode? id, JsonNode? raw, CancellationToken cancellationToken)
    {
        string? filter = null;
        if (raw is JsonObject args && args["cwd"] is { } cwd &&
            (cwd is not JsonValue v || !v.TryGetValue<string>(out var path) || (filter = WorkspaceKey(path)) == null))
        {
            await WriteAsync(JsonRpcNdjson.Failure(Clone(id), JsonRpcNdjson.InvalidParams, "cwd must be an absolute path."),
                cancellationToken).ConfigureAwait(false);
            return;
        }
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var sessions = new JsonArray();
        foreach (var session in _client.Snapshot.Sessions)
        {
            if (filter != null && !string.Equals(WorkspaceKey(session.Workspace), filter, comparison)) continue;
            sessions.Add(new JsonObject
            {
                ["sessionId"] = session.Id,
                ["title"] = session.Title,
                ["cwd"] = session.Workspace
            });
        }

        await WriteAsync(
                JsonRpcNdjson.Success(Clone(id), new JsonObject { ["sessions"] = sessions }),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private void OnActionApplied(object? sender, AhpAction action)
    {
        _lastActionSnapshot = _client.Snapshot;
        if (ActionProjector.SessionId(action) is { } id && _detached.ContainsKey(id)) return;
        _ = HandleActionAsync(action);
    }

    private void OnSnapshotChanged(object? sender, EventArgs args)
    {
        var snapshot = _client.Snapshot;
        if (!ReferenceEquals(snapshot, _lastActionSnapshot)) ReconcileSnapshot(snapshot);
    }

    // A resubscription may replace the projection without replaying the terminal
    // action. Claim completions by exact IDs through the same path as live events.
    internal void ReconcileSnapshot(Janus.Ahp.HostState snapshot)
    {
        (string Session, string? Turn, string? Input)[] waiting;
        lock (_promptGate)
            waiting = _prompts.SelectMany(pair => pair.Value.Select(p =>
                (pair.Key, p.TurnId, p.InputId))).ToArray();
        foreach (var (sessionId, turnId, inputId) in waiting)
        {
            var session = snapshot.TrySessionOrNull(sessionId);
            if (turnId == null)
            {
                if (inputId != null && session?.Inputs.Any(i => i.Id == inputId && i.Status == SessionInputStatus.Cancelled) == true)
                    _ = CompletePromptForInputAsync(sessionId, inputId, "cancelled");
                continue;
            }
            var turn = session?.Turns.FirstOrDefault(t => t.Id == turnId);
            if (turn == null || turn.Status.IsInProgress) continue;
            _ = CompletePromptForTurnAsync(sessionId, turnId, turn.Status.IsCompleted ? "end_turn" :
                turn.Status.IsAborted ? "cancelled" : FailureReason(turn, turn.ErrorOrNull));
        }
    }

    private static string? FailureReason(Turn? turn, string? error)
    {
        if (error?.StartsWith("Turn output budget reached (", StringComparison.Ordinal) == true) return "max_tokens";
        if (error?.StartsWith("Turn exceeded max iterations (", StringComparison.Ordinal) == true) return "max_turn_requests";
        if (turn?.Items.OfType<Item.Approval>().Any(a => a.kind == "SendImage" && a.status.IsDeclined) == true)
            return "refusal";
        return null;
    }

    private async Task HandleActionAsync(AhpAction action)
    {
        try
        {
            // Bind / queue ownership must run before any await so TurnCompleted cannot race past an unbound waiter.
            if (!_images)
            {
                ApplyPromptBookkeeping(action);
                if (action is AhpAction.SessionInputCancelled dropped)
                    await CompletePromptForInputAsync(dropped.sessionId, dropped.inputId, "cancelled").ConfigureAwait(false);
            }

            if (action is AhpAction.ItemUpserted upsert && ActionProjector.ToPermissionParams(action) is { } permission)
            {
                var turn = _client.FindActiveTurn(upsert.sessionId);
                var privateTurn = turn != null && GoalProgress.intent(turn) == ImagePrompt.Intent;
                var parent = _client.FindSession(upsert.sessionId)?.ParentOrNull;
                if (parent != null && _client.FindActiveTurn(parent.ParentSessionId) is { } owner &&
                    owner.Id == parent.ParentTurnId && GoalProgress.intent(owner) == ImagePrompt.Intent)
                    return; // the parent receives the forwarded request
                PendingPrompt? owned;
                lock (_promptGate)
                {
                    owned = _prompts.GetValueOrDefault(upsert.sessionId)?.FirstOrDefault(p => p.TurnId == upsert.turnId);
                    if (owned != null && upsert.item is Item.Approval { kind: "SendImage" })
                        owned.AwaitingImageRequest = false;
                }
                if (owned != null || !privateTurn)
                    _ = RequestPermissionAsync(privateTurn ? upsert.turnId : null, permission);
            }

            var sessionId = ActionProjector.SessionId(action);
            var workspace = sessionId is null ? string.Empty : _client.FindSession(sessionId)?.Workspace ?? string.Empty;
            if (ActionProjector.ToSessionUpdate(action, workspace) is { } update)
            {
                if (action is AhpAction.ItemUpserted item &&
                    !_updates.GetOrAdd((item.sessionId, item.turnId), _ => new TurnUpdates()).Prepare(update))
                    return;
                await WriteAsync(JsonRpcNdjson.Notification(AcpMethods.SessionUpdate, update), CancellationToken.None)
                    .ConfigureAwait(false);
            }

            if (action is AhpAction.TurnCompleted completed)
            {
                await CompletePromptForTurnAsync(completed.sessionId, completed.turnId, "end_turn")
                    .ConfigureAwait(false);
            }
            else if (action is AhpAction.TurnAborted aborted)
            {
                await CompletePromptForTurnAsync(aborted.sessionId, aborted.turnId, "cancelled")
                    .ConfigureAwait(false);
            }
            else if (action is AhpAction.TurnFailed failed)
            {
                await CompletePromptForTurnAsync(failed.sessionId, failed.turnId,
                    FailureReason(_client.FindSession(failed.sessionId)?.Turns.FirstOrDefault(t => t.Id == failed.turnId), failed.error))
                    .ConfigureAwait(false);
            }
            else
            {
                await PromptWaiter.AfterAction(
                        action,
                        sessionId => CompleteUnboundPromptsAsync(sessionId, "cancelled"))
                    .ConfigureAwait(false);
            }
        }
        catch
        {
            // protocol writes are best-effort; the client read loop owns fatal errors
        }
    }

    private async Task RequestPermissionAsync(string? privateTurnId, JsonObject permission)
    {
        var sessionId = permission["sessionId"]?.GetValue<string>();
        var approvalId = permission["toolCall"]?["toolCallId"]?.GetValue<string>();
        if (sessionId is null || approvalId is null)
        {
            return;
        }

        var requestId = Interlocked.Increment(ref _outboundId);
        var waiter = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        _clientReplies[requestId] = (privateTurnId, waiter);
        string? selected = null;
        try
        {
            await WriteAsync(JsonRpcNdjson.Request(requestId, AcpMethods.SessionRequestPermission, permission), CancellationToken.None)
                .ConfigureAwait(false);
            // The Host publishes under its gate. Even an inline reply must leave that
            // call stack before ResolveApproval acquires the same gate.
            var reply = await waiter.Task.WaitAsync(TimeSpan.FromMinutes(10))
                .ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            if (!reply.ContainsKey("error") && reply["jsonrpc"] is JsonValue version &&
                version.TryGetValue<string>(out var rpc) && rpc == JsonRpcNdjson.Version &&
                reply["result"] is JsonObject result && result["outcome"] is JsonObject outcome &&
                outcome["outcome"] is JsonValue value && value.TryGetValue<string>(out var kind) && kind == "selected" &&
                outcome["optionId"] is JsonValue option)
                option.TryGetValue(out selected);
        }
        catch (OperationCanceledException) when (waiter.Task.IsCanceled) { return; }
        catch (Exception ex) when (ex is TimeoutException or ArgumentException or IOException or ObjectDisposedException)
        {
            // Missing or malformed replies never consent. A failed pipe write
            // can be synchronous while the Host still holds its gate.
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        }
        finally
        {
            _clientReplies.TryRemove(requestId, out _);
        }

        var offered = permission["options"]?.AsArray().Any(o => o?["optionId"]?.GetValue<string>() == selected) == true;
        var decision = (offered ? ActionProjector.ToDecision(selected) : null) ?? Janus.Runtime.ApprovalDecision.Decline;
        if (privateTurnId != null && _client is IAhpPromptClient peer)
            peer.ResolvePromptApproval(sessionId, approvalId, decision, _source);
        else
            _client.ResolveApproval(sessionId, approvalId, decision);
    }

    private object SessionGate(string sessionId) => _sessionGates.GetOrAdd(sessionId, _ => new object());

    private void ApplyPromptBookkeeping(AhpAction action)
    {
        switch (action)
        {
            case AhpAction.SessionPromptQueued queued:
                OnSessionPromptQueued(queued.sessionId);
                break;
            case AhpAction.SessionInputSubmitted submitted when submitted.kind == SessionInputKind.Queue:
                OnSessionInputSubmitted(submitted.sessionId, submitted.inputId);
                break;
            case AhpAction.SessionPromptConsumed consumed:
                OnSessionPromptConsumed(consumed.sessionId);
                break;
            case AhpAction.SessionInputDelivered delivered when
                _client.FindSession(delivered.sessionId)?.Inputs.Any(input => input.Id == delivered.inputId) == true:
                BindDeliveredPrompt(delivered.sessionId, delivered.inputId);
                break;
            case AhpAction.TurnStartedFromInput input:
                OnTurnStarted(input.sessionId, input.turnId);
                BindDeliveredPrompt(input.sessionId, input.inputId);
                break;
            case AhpAction.TurnStartedWithIntent resumed:
                OnTurnStarted(resumed.sessionId, resumed.turnId);
                break;
            case AhpAction.TurnStarted started:
                OnTurnStarted(started.sessionId, started.turnId);
                break;
            case AhpAction.TurnCompleted completed:
                ClearStaleQueueStart(completed.sessionId);
                break;
            case AhpAction.TurnAborted aborted:
                ClearStaleQueueStart(aborted.sessionId);
                break;
            case AhpAction.TurnFailed failed:
                ClearStaleQueueStart(failed.sessionId);
                break;
            case AhpAction.SessionPromptCleared cleared:
                ClearQueueOwnership(cleared.sessionId);
                break;
        }
    }

    private void OnSessionPromptQueued(string sessionId)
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

    private void OnSessionInputSubmitted(string sessionId, string inputId)
    {
        lock (_promptGate)
        {
            // Durable submissions carry the exact identity selected by the ACP
            // request. Clear the legacy expectation once that identity arrives
            // so a later app-owned queue cannot consume it.
            if (_prompts.TryGetValue(sessionId, out var list) &&
                list.Any(prompt => prompt.InputId == inputId))
            {
                CancelAcpQueueExpect(sessionId);
            }
        }
    }

    private void OnSessionPromptConsumed(string sessionId)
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

            if (_prompts.TryGetValue(sessionId, out var list))
            {
                var direct = list.FirstOrDefault(prompt =>
                    prompt.TurnId is null && prompt.AwaitingDirectStart);
                if (direct is not null)
                {
                    direct.TurnId = turnId;
                    direct.AwaitingDirectStart = false;
                }
            }
        }
    }

    private void BindDeliveredPrompt(string sessionId, string inputId)
    {
        lock (_promptGate)
        {
            if (!_prompts.TryGetValue(sessionId, out var list))
            {
                return;
            }

            var pending = list.FirstOrDefault(prompt => prompt.InputId == inputId);
            if (pending is not null && pending.TurnId is null)
            {
                pending.TurnId = _client.FindActiveTurn(sessionId)?.Id;
            }
        }
    }

    private void ClearStaleQueueStart(string sessionId)
    {
        lock (_promptGate)
        {
            // DropQueue emits SessionPromptConsumed without TurnStarted. That latch must not
            // attach to a later direct TryStartTurn.
            _pendingQueueStartOwnership.Remove(sessionId);
        }
    }

    private string? CaptureAcpQueuedInputId(JsonNode? raw)
    {
        var sessionId = (raw as JsonObject)?["sessionId"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return null;
        }

        var inputId = _client.FindSession(sessionId)?.Inputs
            .FirstOrDefault(input =>
                input.Kind == SessionInputKind.Queue &&
                input.Status == SessionInputStatus.Pending)
            ?.Id;
        if (inputId is null)
        {
            return null;
        }

        lock (_promptGate)
        {
            return _prompts.TryGetValue(sessionId, out var list) &&
                   list.Any(prompt => prompt.InputId == inputId)
                ? inputId
                : null;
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

    private async Task CompletePromptForTurnAsync(string sessionId, string turnId, string? stopReason)
    {
        _updates.TryRemove((sessionId,turnId), out _);
        foreach (var (key, request) in _clientReplies)
            if (request.PrivateTurnId == turnId && _clientReplies.TryRemove(key, out var pendingReply))
                pendingReply.Reply.TrySetCanceled();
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

        // A queued model/route can become unavailable before the first
        // permission request. Never forward arbitrary provider error details.
        var response = stopReason == null
            ? JsonRpcNdjson.Failure(pending.Id, JsonRpcNdjson.ServerError, pending.AwaitingImageRequest
                ? "Could not start image input. Verify the selected model and mode support images, then resend the full prompt."
                : "The turn failed. Check the Thread for details before retrying.")
            : JsonRpcNdjson.Success(pending.Id, new JsonObject { ["stopReason"] = stopReason });
        await WriteAsync(response, CancellationToken.None).ConfigureAwait(false);
    }


    private async Task CompleteFirstUnboundPromptAsync(string sessionId, string stopReason)
    {
        PendingPrompt? unbound;
        lock (_promptGate)
        {
            unbound = null;
            if (_prompts.TryGetValue(sessionId, out var list))
            {
                unbound = list.FirstOrDefault(prompt => prompt.TurnId is null);
                if (unbound is not null)
                {
                    list.Remove(unbound);
                }
            }
        }

        if (unbound is null)
        {
            return;
        }

        await WriteAsync(
                JsonRpcNdjson.Success(unbound.Id, new JsonObject { ["stopReason"] = stopReason }),
                CancellationToken.None)
            .ConfigureAwait(false);
    }

    private async Task CompletePromptForInputAsync(string sessionId, string inputId, string stopReason)
    {
        PendingPrompt? pending;
        lock (_promptGate)
        {
            pending = null;
            if (_prompts.TryGetValue(sessionId, out var list))
            {
                pending = list.FirstOrDefault(prompt => prompt.InputId == inputId);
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

    private JsonObject InitializeResult() => new()
    {
        ["protocolVersion"] = AcpMethods.ProtocolVersion,
        ["agentCapabilities"] = new JsonObject
        {
            ["loadSession"] = true,
            ["promptCapabilities"] = PromptContent.Capabilities(_images),
            ["sessionCapabilities"] = SessionInbound.Capabilities(),
            ["sessionModes"] = AvailableModes()
        },
        ["agentInfo"] = new JsonObject
        {
            ["name"] = "janus",
            ["title"] = JanusProduct.Name,
            ["version"] = JanusProduct.Version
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
        _client.SnapshotChanged -= OnSnapshotChanged;
        if (_client is IAhpPromptClient peer) peer.ConnectionLost -= ConnectionLost;
        _source.Dispose();
        _submissions.Clear();
        foreach (var waiter in _clientReplies.Values)
        {
            waiter.Reply.TrySetCanceled();
        }

        _write.Dispose();
        _output?.Dispose();
    }

    private sealed class PendingPrompt(JsonNode id)
    {
        public JsonNode Id { get; } = id;
        public bool AwaitingImageRequest { get; set; }
        public bool AwaitingDirectStart { get; set; }

        public string? InputId { get; set; }
        public string? TurnId { get; set; }
    }
}
