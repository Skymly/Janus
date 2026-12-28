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
            AhpAction.TurnStartedFromInput resumed => SessionUpdate(
                resumed.sessionId,
                MessageChunk("user_message_chunk", resumed.turnId + ":user", resumed.userText)),
            AhpAction.TurnStartedWithIntent resumed => SessionUpdate(
                resumed.sessionId,
                MessageChunk("user_message_chunk", resumed.turnId + ":user", resumed.userText)),
            AhpAction.TurnStarted started => SessionUpdate(
                started.sessionId,
                MessageChunk("user_message_chunk", started.turnId + ":user", started.userText)),
            AhpAction.ItemUpserted upserted => ToSessionUpdate(upserted.sessionId, upserted.item, workspace),
            _ => null
        };
    }

    public static JsonObject? ToSessionUpdate(string sessionId, Item item, string workspace)
    {
        var surface = ItemModule.surface(item);
        if (surface.Role.IsApprovalView && surface.Status == "Pending")
        {
            return null;
        }

        if (surface.Role.IsUserText)
        {
            return SessionUpdate(sessionId, MessageChunk("user_message_chunk", surface.Id, surface.Detail));
        }

        if (surface.Role.IsAgentText)
        {
            return SessionUpdate(sessionId, MessageChunk("agent_message_chunk", surface.Id, surface.Detail));
        }

        if (surface.Role.IsThought)
        {
            return SessionUpdate(sessionId, MessageChunk("agent_thought_chunk", surface.Id, surface.Detail));
        }

        if (surface.Role.IsFileEdit)
        {
            return SessionUpdate(
                sessionId,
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
                sessionId,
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
                sessionId,
                ToolCall(surface.Id, surface.Title, "think", MapPlanStatus(surface.Status), surface.Detail, null));
        }

        if (surface.Role.IsCompact)
        {
            return SessionUpdate(
                sessionId,
                ToolCall(surface.Id, "Compaction", "other", "completed", surface.Detail, null));
        }

        if (surface.Role.IsCommandLine)
        {
            return SessionUpdate(
                sessionId,
                ToolCall(surface.Id, surface.Title, "execute", MapCommandStatus(surface.Status), surface.Detail, null));
        }

        if (surface.Role.IsApprovalView)
        {
            return SessionUpdate(
                sessionId,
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
            ["sessionId"] = upserted.sessionId,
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

    public static string? SessionId(AhpAction action) => action switch
    {
        AhpAction.TurnStartedFromInput resumed => resumed.sessionId,
        AhpAction.TurnStartedWithIntent resumed => resumed.sessionId,
        AhpAction.TurnStarted started => started.sessionId,
        AhpAction.ItemUpserted upserted => upserted.sessionId,
        AhpAction.ApprovalResolved resolved => resolved.sessionId,
        AhpAction.TurnCompleted completed => completed.sessionId,
        AhpAction.TurnFailed failed => failed.sessionId,
        AhpAction.TurnAborted aborted => aborted.sessionId,
        AhpAction.SessionPromptQueued queued => queued.sessionId,
        AhpAction.SessionPromptConsumed consumed => consumed.sessionId,
        AhpAction.SessionPromptCleared cleared => cleared.sessionId,
        AhpAction.SessionCreated created => created.sessionId,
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
            : approvalKind == "ConfirmRevision" || approvalKind.Contains("Mcp", StringComparison.OrdinalIgnoreCase) ? "other" : "edit";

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

// AHP upserts carry the complete latest value. ACP live text is append-only,
// while replay uses the stateless projector above on each final Item.
internal sealed class TurnUpdates
{
    private readonly Dictionary<(string Kind, string Id), (string Text, int Revision)> _messages = [];
    private readonly HashSet<string> _tools = [];

    internal bool Prepare(JsonObject envelope)
    {
        var update = envelope["update"]!.AsObject();
        var kind = update["sessionUpdate"]!.GetValue<string>();
        lock (_messages)
        {
            if (kind == "tool_call")
            {
                if (!_tools.Add(update["toolCallId"]!.GetValue<string>()))
                    update["sessionUpdate"] = "tool_call_update";
                return true;
            }
            if (update["messageId"] is not JsonValue id || update["content"]?["text"] is not JsonValue value)
                return true;
            var key = (kind, id.GetValue<string>());
            var text = value.GetValue<string>();
            var revision = 0;
            if (_messages.TryGetValue(key, out var prior))
            {
                revision = prior.Revision;
                if (text == prior.Text) return false;
                if (text.StartsWith(prior.Text, StringComparison.Ordinal))
                    update["content"]!["text"] = text[prior.Text.Length..];
                else
                    revision++; // A replacement cannot be appended to the old message.
            }
            _messages[key] = (text, revision);
            if (revision > 0) update["messageId"] = $"{key.Item2}:revision:{revision}";
            return text.Length != 0;
        }
    }
}
