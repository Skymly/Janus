using Janus.Ahp;
using Microsoft.FSharp.Collections;
using Janus.Runtime;
using AhpAction = Janus.Ahp.Action;
using AhpDecision = Janus.Ahp.ApprovalDecision;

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
        ToolCallEvent call => AhpAction.NewItemUpserted(
            call.ThreadId,
            call.TurnId,
            Item.NewToolCall(
                call.ItemId,
                call.Server,
                call.Name,
                call.Arguments,
                ParseCommandStatus(call.Status),
                call.Output)),
        PlanUpdatedEvent plan => AhpAction.NewItemUpserted(
            plan.ThreadId,
            plan.TurnId,
            Item.NewPlan(
                plan.ItemId,
                plan.Title,
                ListModule.OfSeq(plan.Steps.Select(ToPlanStep)))),
        ApprovalResolvedEvent resolved => AhpAction.NewApprovalResolved(
            resolved.ThreadId,
            resolved.TurnId,
            resolved.ApprovalId,
            ToAhp(resolved.Decision)),
        TurnCompletedEvent completed => AhpAction.NewTurnCompleted(completed.ThreadId, completed.TurnId),
        TurnFailedEvent failed => AhpAction.NewTurnFailed(failed.ThreadId, failed.TurnId, failed.Error),
        TurnAbortedEvent aborted => AhpAction.NewTurnAborted(aborted.ThreadId, aborted.TurnId),
        CompactionEvent compaction => AhpAction.NewItemUpserted(
            compaction.ThreadId,
            compaction.TurnId,
            Item.NewCompaction(compaction.ItemId, compaction.Summary, compaction.CompactedThroughTurnId)),
        _ => null
    };

    internal static AhpDecision ToAhp(Janus.Runtime.ApprovalDecision decision) => decision switch
    {
        Janus.Runtime.ApprovalDecision.Accept => AhpDecision.Accept,
        Janus.Runtime.ApprovalDecision.Decline => AhpDecision.Decline,
        Janus.Runtime.ApprovalDecision.AcceptForSession => AhpDecision.AcceptForSession,
        _ => throw new ArgumentOutOfRangeException(nameof(decision), decision, null)
    };

    private static PlanStep ToPlanStep(PlanStepState step) =>
        new(step.Id, step.Label, ParsePlanStatus(step.Status));

    private static PlanStepStatus ParsePlanStatus(string status) => status switch
    {
        "InProgress" => PlanStepStatus.InProgress,
        "Completed" => PlanStepStatus.Completed,
        _ => PlanStepStatus.Pending
    };

    private static CommandStatus ParseCommandStatus(string status)
 => status switch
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

