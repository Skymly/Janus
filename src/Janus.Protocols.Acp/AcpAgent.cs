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
    private readonly ConcurrentDictionary<string, PendingPrompt> _prompts = new();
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
        JsonObject message;
        try
        {
            message = JsonRpcNdjson.Parse(line);
        }
        catch (Exception ex)
        {
            await WriteAsync(JsonRpcNdjson.Failure(null, -32700, ex.Message), cancellationToken).ConfigureAwait(false);
            return;
        }

        var id = message["id"];
        var method = message["method"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(method))
        {
            if (JsonRpcNdjson.TryGetIntId(id, out var replyId) && _clientReplies.TryRemove(replyId, out var waiter))
            {
                waiter.TrySetResult(message);
            }

            return;
        }

        try
        {
            switch (method)
            {
                case "initialize":
                    _initialized = true;
                    await WriteAsync(JsonRpcNdjson.Success(Clone(id), InitializeResult()), cancellationToken)
                        .ConfigureAwait(false);
                    return;
                case "session/new" when _initialized:
                    await SessionNewAsync(id, message["params"], cancellationToken).ConfigureAwait(false);
                    return;
                case "session/load" when _initialized:
                    await SessionLoadAsync(id, message["params"], cancellationToken).ConfigureAwait(false);
                    return;
                case "session/prompt" when _initialized:
                    await SessionPromptAsync(id, message["params"], cancellationToken).ConfigureAwait(false);
                    return;
                case "session/cancel" when _initialized:
                    SessionCancel(message["params"]);
                    return;
            }

            if (!_initialized)
            {
                if (id is not null)
                {
                    await WriteAsync(JsonRpcNdjson.Failure(Clone(id), -32000, "initialize first."), cancellationToken)
                        .ConfigureAwait(false);
                }

                return;
            }

            if (id is not null)
            {
                await WriteAsync(JsonRpcNdjson.Failure(Clone(id), -32601, "Method not found: " + method), cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            if (id is not null)
            {
                await WriteAsync(JsonRpcNdjson.Failure(Clone(id), -32603, ex.Message), cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }

    private async Task SessionNewAsync(JsonNode? id, JsonNode? raw, CancellationToken cancellationToken)
    {
        if (raw is not JsonObject @params || string.IsNullOrWhiteSpace(@params["cwd"]?.GetValue<string>()))
        {
            await WriteAsync(JsonRpcNdjson.Failure(Clone(id), -32602, "cwd is required."), cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var cwd = @params["cwd"]!.GetValue<string>();
        LogUnusedMcp(@params["mcpServers"]);
        var title = Path.GetFileName(cwd.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(title))
        {
            title = "Thread";
        }

        var mode = ResolveMode(@params["mode"]?.GetValue<string>());
        var sessionId = _client.CreateThread(title, cwd, mode);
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
            await WriteAsync(JsonRpcNdjson.Failure(Clone(id), -32602, "sessionId is required."), cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var sessionId = @params["sessionId"]!.GetValue<string>();
        var thread = _client.FindThread(sessionId);
        if (thread is null)
        {
            await WriteAsync(JsonRpcNdjson.Failure(Clone(id), -32000, "Thread not found."), cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        LogUnusedMcp(@params["mcpServers"]);
        foreach (var update in Replay(thread))
        {
            await WriteAsync(JsonRpcNdjson.Notification("session/update", update), cancellationToken)
                .ConfigureAwait(false);
        }

        await WriteAsync(JsonRpcNdjson.Success(Clone(id), new JsonObject()), cancellationToken).ConfigureAwait(false);
    }

    private async Task SessionPromptAsync(JsonNode? id, JsonNode? raw, CancellationToken cancellationToken)
    {
        if (raw is not JsonObject @params || string.IsNullOrWhiteSpace(@params["sessionId"]?.GetValue<string>()))
        {
            await WriteAsync(JsonRpcNdjson.Failure(Clone(id), -32602, "sessionId is required."), cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var sessionId = @params["sessionId"]!.GetValue<string>();
        if (_client.FindThread(sessionId) is null)
        {
            await WriteAsync(JsonRpcNdjson.Failure(Clone(id), -32000, "Thread not found."), cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (_client.IsTurnActive(sessionId) || _prompts.ContainsKey(sessionId))
        {
            await WriteAsync(
                    JsonRpcNdjson.Failure(Clone(id), -32000, "A turn is already in progress."),
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var text = PromptText.Flatten(@params["prompt"]);
        if (string.IsNullOrWhiteSpace(text))
        {
            await WriteAsync(
                    JsonRpcNdjson.Failure(Clone(id), -32602, "prompt must include text or a resource_link."),
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var pending = new PendingPrompt(Clone(id) ?? JsonValue.Create(0)!);
        if (!_prompts.TryAdd(sessionId, pending))
        {
            await WriteAsync(
                    JsonRpcNdjson.Failure(Clone(id), -32000, "A turn is already in progress."),
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (_client.TryStartTurn(sessionId, text, out var error))
        {
            return;
        }

        _prompts.TryRemove(sessionId, out _);
        await WriteAsync(JsonRpcNdjson.Failure(Clone(id), -32000, error ?? "Unable to start turn."), cancellationToken)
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
                await WriteAsync(JsonRpcNdjson.Notification("session/update", update), CancellationToken.None)
                    .ConfigureAwait(false);
            }

            if (action is AhpAction.TurnCompleted completed)
            {
                await CompletePromptAsync(completed.threadId, "end_turn").ConfigureAwait(false);
            }
            else if (action is AhpAction.TurnAborted aborted)
            {
                await CompletePromptAsync(aborted.threadId, "cancelled").ConfigureAwait(false);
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
        await WriteAsync(JsonRpcNdjson.Request(requestId, "session/request_permission", permission), CancellationToken.None)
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

    private async Task CompletePromptAsync(string sessionId, string stopReason)
    {
        if (!_prompts.TryRemove(sessionId, out var pending))
        {
            return;
        }

        await WriteAsync(
                JsonRpcNdjson.Success(pending.Id, new JsonObject { ["stopReason"] = stopReason }),
                CancellationToken.None)
            .ConfigureAwait(false);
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

    private void LogUnusedMcp(JsonNode? servers)
    {
        if (servers is JsonArray array && array.Count > 0)
        {
            _log?.Invoke("Ignoring " + array.Count + " MCP server(s); Janus does not execute MCP.");
        }
    }

    private static string ResolveMode(string? mode) =>
        mode is "coding" or "cowork" ? mode : "coding";

    private static JsonArray AvailableModes() =>
    [
        new JsonObject { ["id"] = "coding", ["name"] = "Coding" },
        new JsonObject { ["id"] = "cowork", ["name"] = "CoWork" }
    ];

    private static JsonObject InitializeResult() => new()
    {
        ["protocolVersion"] = 1,
        ["agentCapabilities"] = new JsonObject
        {
            ["loadSession"] = true,
            ["promptCapabilities"] = new JsonObject(),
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
