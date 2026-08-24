using Janus.Ahp;
using Janus.Runtime;
using AhpAction = Janus.Ahp.Action;

namespace Janus.Host;

internal static class ActionMapper
{
    public static AhpAction? FromEvent(RuntimeEvent ev) => ev switch
    {
        TurnStartedEvent started => AhpAction.NewTurnStarted(started.ThreadId, started.TurnId, started.UserText),
        AgentMessageEvent message => AhpAction.NewItemUpserted(
            message.ThreadId,
            message.TurnId,
            Item.NewAgentMessage(message.ItemId, message.Text)),
        ReasoningEvent reasoning => AhpAction.NewItemUpserted(
            reasoning.ThreadId,
            reasoning.TurnId,
            Item.NewReasoning(reasoning.ItemId, reasoning.Text)),
        CommandExecutionEvent command => AhpAction.NewItemUpserted(
            command.ThreadId,
            command.TurnId,
            Item.NewCommandExecution(
                command.ItemId,
                command.Command,
                ParseCommandStatus(command.Status),
                command.Output)),
        FileChangeEvent change => AhpAction.NewItemUpserted(
            change.ThreadId,
            change.TurnId,
            Item.NewFileChange(
                change.ItemId,
                change.Path,
                change.Patch,
                ParseFileStatus(change.Status))),
        ApprovalRequestedEvent approval => AhpAction.NewItemUpserted(
            approval.ThreadId,
            approval.TurnId,
            Item.NewApproval(
                approval.ItemId,
                approval.ApprovalId,
                approval.Kind.ToString(),
                approval.Summary,
                ApprovalStatus.Pending)),
        ApprovalResolvedEvent resolved => AhpAction.NewApprovalResolved(
            resolved.ThreadId,
            resolved.TurnId,
            resolved.ApprovalId,
            resolved.Accepted),
        TurnCompletedEvent completed => AhpAction.NewTurnCompleted(completed.ThreadId, completed.TurnId),
        TurnFailedEvent failed => AhpAction.NewTurnFailed(failed.ThreadId, failed.TurnId, failed.Error),
        TurnAbortedEvent aborted => AhpAction.NewTurnAborted(aborted.ThreadId, aborted.TurnId),
        _ => null
    };

    private static CommandStatus ParseCommandStatus(string status) => status switch
    {
        "Completed" => CommandStatus.Completed,
        "Failed" => CommandStatus.Failed,
        "Declined" => CommandStatus.Declined,
        _ => CommandStatus.Running
    };

    private static FileChangeStatus ParseFileStatus(string status) => status switch
    {
        "Applied" => FileChangeStatus.Applied,
        "Declined" => FileChangeStatus.Declined,
        _ => FileChangeStatus.Proposed
    };
}
