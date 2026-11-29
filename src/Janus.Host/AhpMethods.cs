using System.Text.Json.Nodes;
using Janus.Ahp;

namespace Janus.Host;

internal static class AhpMethods
{
    public const string Initialize = "initialize";
    public const string Subscribe = "session/subscribe";
    public const string ThreadCreate = "thread/create";
    public const string TurnStart = "turn/start";
    public const string TurnQueue = "turn/queue";
    public const string TurnQueueClear = "turn/queue-clear";
    public const string TurnQueueDrop = "turn/queue-drop";
    public const string TurnSteer = "turn/steer";
    public const string TurnInterrupt = "turn/interrupt";
    public const string TurnStop = "turn/stop";
    public const string ApprovalResolve = "approval/resolve";
    public const string ThreadFork = "thread/fork";
    public const string ThreadRollback = "thread/rollback";
    public const string ThreadSetTitle = "thread/set-title";
    public const string ThreadSetModel = "thread/set-model";
    public const string ModelList = "model/list";
    public const string ThreadSetPinned = "thread/set-pinned";
    public const string ThreadSetArchived = "thread/set-archived";
    public const string ThreadSetWorkspace = "thread/set-workspace";
    public const string ThreadDelete = "thread/delete";
    public const string ThreadCompact = "thread/compact";
    public const string ThreadMcpAttach = "thread/mcp-attach";
    public const string ThreadMcpClear = "thread/mcp-clear";
    public const string ThreadMcpDetach = "thread/mcp-detach";
    public const string ThreadGrantForget = "thread/grant-forget";

    public static readonly string[] HostMethodNames =
    [
        ThreadCreate,
        TurnStart,
        TurnQueue,
        TurnQueueClear,
        TurnQueueDrop,
        TurnSteer,
        TurnInterrupt,
        TurnStop,
        ApprovalResolve,
        ThreadFork,
        ThreadRollback,
        ThreadSetTitle,
        ThreadSetModel,
        ModelList,
        ThreadSetPinned,
        ThreadSetArchived,
        ThreadSetWorkspace,
        ThreadDelete,
        ThreadCompact,
        ThreadMcpAttach,
        ThreadMcpClear,
        ThreadMcpDetach,
        ThreadGrantForget
    ];

    public static object Dispatch(IAhpClient host, string method, JsonNode? @params) =>
        method switch
        {
            ThreadCreate => Create(host, @params),

            TurnStart => host.TryStartTurn(ReadString(@params, "threadId"), ReadString(@params, "text"), out var startError)
                ? OkResult.Success()
                : OkResult.Fail(startError),
            TurnQueue => host.QueueTurn(ReadString(@params, "threadId"), ReadString(@params, "text"), out var queueError)
                ? OkResult.Success()
                : OkResult.Fail(queueError),
            TurnQueueClear => host.ClearQueue(ReadString(@params, "threadId"), out var clearQueueError)
                ? OkResult.Success()
                : OkResult.Fail(clearQueueError),
            TurnQueueDrop => host.DropQueue(ReadString(@params, "threadId"), out var dropQueueError)
                ? OkResult.Success()
                : OkResult.Fail(dropQueueError),
            TurnSteer => host.Steer(ReadString(@params, "threadId"), ReadString(@params, "text"), out var steerError)
                ? OkResult.Success()
                : OkResult.Fail(steerError),
            TurnInterrupt => host.Interrupt(ReadString(@params, "threadId"), out var interruptError)
                ? OkResult.Success()
                : OkResult.Fail(interruptError),
            TurnStop => host.StopTurn(ReadString(@params, "threadId"), out var stopError)
                ? OkResult.Success()
                : OkResult.Fail(stopError),
            ApprovalResolve => new OkResult
            {
                Ok = host.ResolveApproval(
                    ReadString(@params, "threadId"),
                    ReadString(@params, "approvalId"),
                    ReadDecision(@params))
            },
            ThreadFork => Fork(host, @params),
            ThreadRollback => host.RollbackThread(ReadString(@params, "threadId"), ReadCount(@params), out var rollbackError)
                ? OkResult.Success()
                : OkResult.Fail(rollbackError),
            ThreadSetTitle => host.SetThreadTitle(ReadString(@params, "threadId"), ReadString(@params, "title"), out var titleError)
                ? OkResult.Success()
                : OkResult.Fail(titleError),
            ThreadSetModel => SetModel(host, @params),
            ModelList => host.TryListModels(out var modelIds, out var catalogError)
                ? new { Ok = true, Models = modelIds }
                : OkResult.Fail(catalogError),
            ThreadSetPinned when TryReadBoolean(@params, "pinned", out var pinned) =>
                host.SetThreadPinned(ReadString(@params, "threadId"), pinned, out var pinError)
                    ? OkResult.Success()
                    : OkResult.Fail(pinError),
            ThreadSetArchived when TryReadBoolean(@params, "archived", out var archived) =>
                host.SetThreadArchived(ReadString(@params, "threadId"), archived, out var archiveError)
                    ? OkResult.Success()
                    : OkResult.Fail(archiveError),
            ThreadSetPinned => OkResult.Fail("pinned must be a boolean."),
            ThreadSetArchived => OkResult.Fail("archived must be a boolean."),
            ThreadSetWorkspace => host.SetThreadWorkspace(
                    ReadString(@params, "threadId"),
                    ReadString(@params, "workspace"),
                    out var workspaceError)
                ? OkResult.Success()
                : OkResult.Fail(workspaceError),
            ThreadDelete => host.DeleteThread(ReadString(@params, "threadId"), out var deleteError)
                ? OkResult.Success()
                : OkResult.Fail(deleteError),
            ThreadCompact => host.CompactThread(ReadString(@params, "threadId"), out var compactError)
                ? OkResult.Success()
                : OkResult.Fail(compactError),
            ThreadMcpAttach => host.AttachThreadMcp(
                    ReadString(@params, "threadId"),
                    ReadString(@params, "name"),
                    ReadString(@params, "command"),
                    ReadString(@params, "arguments"),
                    out var mcpError)
                ? OkResult.Success()
                : OkResult.Fail(mcpError),
            ThreadMcpClear => host.ClearThreadMcp(ReadString(@params, "threadId"), out var clearError)
                ? OkResult.Success()
                : OkResult.Fail(clearError),
            ThreadMcpDetach => host.DetachThreadMcp(
                    ReadString(@params, "threadId"),
                    ReadString(@params, "name"),
                    out var detachError)
                ? OkResult.Success()
                : OkResult.Fail(detachError),
            ThreadGrantForget => host.ForgetThreadGrant(ReadString(@params, "threadId"), out var forgetError)
                ? OkResult.Success()
                : OkResult.Fail(forgetError),
            _ => OkResult.Fail("Unknown method: " + method)
        };

    private static OkResult SetModel(IAhpClient host, JsonNode? @params)
    {
        if (@params is not JsonObject args || !args.TryGetPropertyValue("modelId", out var rawModel))
        {
            return OkResult.Fail("modelId must be a string or null.");
        }

        string? modelId = null;
        if (rawModel is not null && (rawModel is not JsonValue value || !value.TryGetValue(out modelId)))
        {
            return OkResult.Fail("modelId must be a string or null.");
        }

        return host.SetThreadModel(ReadString(args, "threadId"), modelId, out var error)
            ? OkResult.Success()
            : OkResult.Fail(error);
    }

    private static ThreadIdResult Create(IAhpClient host, JsonNode? @params)
    {
        var created = host.TryCreateThread(
            ReadString(@params, "title"),
            ReadString(@params, "workspace"),
            ReadString(@params, "mode"),
            out var threadId,
            out var error);
        return new ThreadIdResult { ThreadId = threadId, Ok = created, Error = error };
    }
    private static ThreadIdResult Fork(IAhpClient host, JsonNode? @params)
    {
        var forked = host.ForkThread(ReadString(@params, "threadId"), ReadString(@params, "turnId"), out var forkError);
        return new ThreadIdResult { ThreadId = forked, Ok = forked is not null, Error = forkError };
    }

    private static string ReadString(JsonNode? @params, string name) =>
        @params?[name]?.GetValue<string>() ?? "";

    private static bool TryReadBoolean(JsonNode? @params, string name, out bool value)
    {
        value = false;
        return @params is JsonObject args && args[name] is JsonValue field && field.TryGetValue(out value);
    }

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
}
