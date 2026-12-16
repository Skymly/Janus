using System.Text.Json.Nodes;
using Janus.Ahp;
using AhpAction = Janus.Ahp.Action;

namespace Janus.Protocols.Acp;

public static class ActionProjector
{
    public static JsonArray CreatePermissionOptions() =>
    [
        PermissionOption("allow_once", "Allow once", "allow_once"),
        PermissionOption("reject_once", "Reject once", "reject_once"),
        PermissionOption("allow_turn", "Allow this category for this turn", "allow_once"),
        PermissionOption("allow_always", "Allow this category for this thread, including future turns", "allow_always")
    ];

    public static JsonObject? ToSessionUpdate(AhpAction action, string workspace)
    {
        return action switch
        {
            AhpAction.TurnStartedWithIntent resumed => SessionUpdate(
                resumed.threadId,
                MessageChunk("user_message_chunk", resumed.turnId + ":user", resumed.userText)),
            AhpAction.TurnStarted started => SessionUpdate(
                started.threadId,
                MessageChunk("user_message_chunk", started.turnId + ":user", started.userText)),
            AhpAction.ItemUpserted upserted => ToSessionUpdate(upserted.threadId, upserted.item, workspace),
            _ => null
        };
    }

    public static JsonObject? ToSessionUpdate(string threadId, Item item, string workspace)
    {
        var surface = ItemModule.surface(item);
        if (surface.Role.IsApprovalView && surface.Status == "Pending")
        {
            return null;
        }

        if (surface.Role.IsUserText)
        {
            return SessionUpdate(threadId, MessageChunk("user_message_chunk", surface.Id, surface.Detail));
        }

        if (surface.Role.IsAgentText)
        {
            return SessionUpdate(threadId, MessageChunk("agent_message_chunk", surface.Id, surface.Detail));
        }

        if (surface.Role.IsThought)
        {
            return SessionUpdate(threadId, MessageChunk("agent_thought_chunk", surface.Id, surface.Detail));
        }

        if (surface.Role.IsFileEdit)
        {
            return SessionUpdate(
                threadId,
                ToolCall(
                    surface.Id,
                    "Edit " + surface.Title,
                    "edit",
                    MapFileStatus(surface.Status),
                    surface.Detail,
                    AbsolutePath(workspace, surface.Path)));
        }

        if (surface.Role.IsToolUse)
        {
            return SessionUpdate(
                threadId,
                ToolCall(
                    surface.Id,
                    surface.Title,
                    "other",
                    MapCommandStatus(surface.Status),
                    string.IsNullOrEmpty(surface.Detail) ? surface.Kind : surface.Detail,
                    null));
        }

        if (surface.Role.IsPlanView)
        {
            return SessionUpdate(
                threadId,
                ToolCall(surface.Id, surface.Title, "think", MapPlanStatus(surface.Status), surface.Detail, null));
        }

        if (surface.Role.IsCompact)
        {
            return SessionUpdate(
                threadId,
                ToolCall(surface.Id, "Compaction", "other", "completed", surface.Detail, null));
        }

        if (surface.Role.IsCommandLine)
        {
            return SessionUpdate(
                threadId,
                ToolCall(surface.Id, surface.Title, "execute", MapCommandStatus(surface.Status), surface.Detail, null));
        }

        if (surface.Role.IsApprovalView)
        {
            return SessionUpdate(
                threadId,
                ToolCall(
                    surface.Id,
                    surface.Title,
                    ToolKind(surface.Kind),
                    surface.Status == "Declined" ? "failed" : "completed",
                    surface.Detail,
                    null));
        }

        return null;
    }

    public static JsonObject? ToPermissionParams(AhpAction action)
    {
        if (action is not AhpAction.ItemUpserted upserted)
        {
            return null;
        }

        var surface = ItemModule.surface(upserted.item);
        if (!surface.Role.IsApprovalView || surface.Status != "Pending")
        {
            return null;
        }

        return new JsonObject
        {
            ["sessionId"] = upserted.threadId,
            ["toolCall"] = new JsonObject
            {
                ["toolCallId"] = surface.ApprovalId,
                ["title"] = surface.Title,
                ["kind"] = ToolKind(surface.Kind),
                ["status"] = "pending"
            },
            ["options"] = surface.Title.StartsWith("[仅本次]", StringComparison.Ordinal)
                ? new JsonArray(PermissionOption("allow_once", "Allow once", "allow_once"),
                    PermissionOption("reject_once", "Reject once", "reject_once"))
                : CreatePermissionOptions()
        };
    }

    public static Janus.Runtime.ApprovalDecision? ToDecision(string? optionId) => optionId switch
    {
        "allow_once" => Janus.Runtime.ApprovalDecision.Accept,
        "reject_once" => Janus.Runtime.ApprovalDecision.Decline,
        "allow_turn" => Janus.Runtime.ApprovalDecision.AcceptForTurn,
        "allow_always" => Janus.Runtime.ApprovalDecision.AcceptForSession,
        _ => null
    };

    public static string? ThreadId(AhpAction action) => action switch
    {
        AhpAction.TurnStartedWithIntent resumed => resumed.threadId,
        AhpAction.TurnStarted started => started.threadId,
        AhpAction.ItemUpserted upserted => upserted.threadId,
        AhpAction.ApprovalResolved resolved => resolved.threadId,
        AhpAction.TurnCompleted completed => completed.threadId,
        AhpAction.TurnFailed failed => failed.threadId,
        AhpAction.TurnAborted aborted => aborted.threadId,
        AhpAction.ThreadPromptQueued queued => queued.threadId,
        AhpAction.ThreadPromptConsumed consumed => consumed.threadId,
        AhpAction.ThreadPromptCleared cleared => cleared.threadId,
        AhpAction.ThreadCreated created => created.threadId,
        _ => null
    };

    private static JsonObject SessionUpdate(string sessionId, JsonObject update) => new()
    {
        ["sessionId"] = sessionId,
        ["update"] = update
    };

    private static JsonObject MessageChunk(string kind, string messageId, string text) => new()
    {
        ["sessionUpdate"] = kind,
        ["messageId"] = messageId,
        ["content"] = new JsonObject
        {
            ["type"] = "text",
            ["text"] = text
        }
    };

    private static JsonObject ToolCall(
        string toolCallId,
        string title,
        string kind,
        string status,
        string? detail,
        string? path)
    {
        var update = new JsonObject
        {
            ["sessionUpdate"] = "tool_call",
            ["toolCallId"] = toolCallId,
            ["title"] = title,
            ["kind"] = kind,
            ["status"] = status
        };
        if (!string.IsNullOrEmpty(detail))
        {
            update["content"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "content",
                    ["content"] = new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = detail
                    }
                }
            };
        }

        if (!string.IsNullOrWhiteSpace(path))
        {
            update["locations"] = new JsonArray
            {
                new JsonObject { ["path"] = path }
            };
        }

        return update;
    }

    private static JsonObject PermissionOption(string optionId, string name, string kind) => new()
    {
        ["optionId"] = optionId,
        ["name"] = name,
        ["kind"] = kind
    };

    private static string ToolKind(string approvalKind) =>
        approvalKind.Contains("Command", StringComparison.OrdinalIgnoreCase) || approvalKind == "RunHook" ? "execute"
            : approvalKind.Contains("Mcp", StringComparison.OrdinalIgnoreCase) ? "other" : "edit";

    private static string MapFileStatus(string status) => status switch
    {
        "Applied" => "completed",
        "Declined" => "failed",
        _ => "pending"
    };

    private static string MapCommandStatus(string status) => status switch
    {
        "Completed" => "completed",
        "Failed" or "Declined" => "failed",
        _ => "in_progress"
    };

    private static string MapPlanStatus(string status) => status switch
    {
        "Completed" => "completed",
        "InProgress" => "in_progress",
        _ => "pending"
    };

    private static string AbsolutePath(string workspace, string path) =>
        Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(workspace, path));
}
