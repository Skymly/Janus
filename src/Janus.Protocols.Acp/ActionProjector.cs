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
        PermissionOption("allow_always", "Allow always", "allow_always")
    ];

    public static JsonObject? ToSessionUpdate(AhpAction action, string workspace)
    {
        return action switch
        {
            AhpAction.TurnStarted started => SessionUpdate(
                started.threadId,
                MessageChunk("user_message_chunk", started.turnId + ":user", started.userText)),
            AhpAction.ItemUpserted upserted => ToSessionUpdate(upserted.threadId, upserted.item, workspace),
            _ => null
        };
    }

    public static JsonObject? ToSessionUpdate(string threadId, Item item, string workspace)
    {
        return item switch
        {
            Item.UserMessage user => SessionUpdate(threadId, MessageChunk("user_message_chunk", user.id, user.text)),
            Item.AgentMessage agent => SessionUpdate(threadId, MessageChunk("agent_message_chunk", agent.id, agent.text)),
            Item.Reasoning reasoning => SessionUpdate(threadId, MessageChunk("agent_thought_chunk", reasoning.id, reasoning.text)),
            Item.FileChange file => SessionUpdate(
                threadId,
                ToolCall(
                    file.id,
                    "Edit " + file.path,
                    "edit",
                    FileStatus(file.status),
                    file.patch,
                    AbsolutePath(workspace, file.path))),
            Item.ToolCall call => SessionUpdate(
                threadId,
                ToolCall(
                    call.id,
                    call.server + "/" + call.name,
                    "other",
                    CommandStatus(call.status),
                    string.IsNullOrEmpty(call.output) ? call.arguments : call.output,
                    null)),
            Item.Plan plan => SessionUpdate(
                threadId,
                ToolCall(
                    plan.id,
                    plan.title,
                    "think",
                    PlanStatus(plan.steps),
                    string.Join("\n", plan.steps.Select(step => $"[{step.Status}] {step.Label}")),
                    null)),
            Item.Compaction compaction => SessionUpdate(
                threadId,
                ToolCall(
                    compaction.id,
                    "Compaction",
                    "other",
                    "completed",
                    compaction.summary,
                    null)),
            Item.CommandExecution command => SessionUpdate(
                threadId,
                ToolCall(command.id, command.command, "execute", CommandStatus(command.status), command.output, null)),
            Item.Approval approval when !approval.status.IsPending => SessionUpdate(
                threadId,
                ToolCall(
                    approval.id,
                    approval.summary,
                    ToolKind(approval.kind),
                    approval.status.IsDeclined ? "failed" : "completed",
                    approval.summary,
                    null)),
            _ => null
        };
    }

    public static JsonObject? ToPermissionParams(AhpAction action)
    {
        if (action is not AhpAction.ItemUpserted upserted || upserted.item is not Item.Approval approval || !approval.status.IsPending)
        {
            return null;
        }

        return new JsonObject
        {
            ["sessionId"] = upserted.threadId,
            ["toolCall"] = new JsonObject
            {
                ["toolCallId"] = approval.approvalId,
                ["title"] = approval.summary,
                ["kind"] = ToolKind(approval.kind),
                ["status"] = "pending"
            },
            ["options"] = CreatePermissionOptions()
        };
    }

    public static Janus.Runtime.ApprovalDecision? ToDecision(string? optionId) => optionId switch
    {
        "allow_once" => Janus.Runtime.ApprovalDecision.Accept,
        "reject_once" => Janus.Runtime.ApprovalDecision.Decline,
        "allow_always" => Janus.Runtime.ApprovalDecision.AcceptForSession,
        _ => null
    };

    public static string? ThreadId(AhpAction action) => action switch
    {
        AhpAction.TurnStarted started => started.threadId,
        AhpAction.ItemUpserted upserted => upserted.threadId,
        AhpAction.ApprovalResolved resolved => resolved.threadId,
        AhpAction.TurnCompleted completed => completed.threadId,
        AhpAction.TurnFailed failed => failed.threadId,
        AhpAction.TurnAborted aborted => aborted.threadId,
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
        approvalKind.Contains("Command", StringComparison.OrdinalIgnoreCase) ? "execute" : approvalKind.Contains("Mcp", StringComparison.OrdinalIgnoreCase) ? "other" : "edit";

    private static string FileStatus(FileChangeStatus status)
    {
        if (status.IsApplied)
        {
            return "completed";
        }

        if (status.IsDeclined)
        {
            return "failed";
        }

        return "pending";
    }

    private static string CommandStatus(CommandStatus status)
    {
        if (status.IsCompleted)
        {
            return "completed";
        }

        if (status.IsFailed || status.IsDeclined)
        {
            return "failed";
        }

        return "in_progress";
    }

    private static string AbsolutePath(string workspace, string path) =>
        Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(workspace, path));

    private static string PlanStatus(Microsoft.FSharp.Collections.FSharpList<PlanStep> steps)
    {
        if (steps.Length == 0)
        {
            return "pending";
        }

        if (steps.All(step => step.Status.IsCompleted))
        {
            return "completed";
        }

        if (steps.Any(step => step.Status.IsInProgress))
        {
            return "in_progress";
        }

        return "pending";
    }
}