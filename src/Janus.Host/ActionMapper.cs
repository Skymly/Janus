using System.Text.Json;
using Janus.Ahp;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Janus.Runtime;
using AhpAction = Janus.Ahp.Action;
using AhpDecision = Janus.Ahp.ApprovalDecision;
using AhpCommandStatus = Janus.Ahp.CommandStatus;
using AhpFileStatus = Janus.Ahp.FileChangeStatus;
using AhpPlanStatus = Janus.Ahp.PlanStepStatus;
using RuntimeFileStatus = Janus.Runtime.FileChangeStatus;
using RuntimePlanStatus = Janus.Runtime.PlanStepStatus;

namespace Janus.Host;

internal static class ActionMapper
{
    private static readonly FSharpOption<JanusBuild> HostBuild = FSharpOption<JanusBuild>.Some(JanusBuildInfo.Current);

    public static AhpAction StartTurn(string sessionId, string turnId, string text, string intent = "new", string? inputId = null) =>
        inputId == null ? AhpAction.NewTurnStartedWithIntent(sessionId, turnId, text, intent, HostBuild)
            : AhpAction.NewTurnStartedFromInput(sessionId, turnId, text, intent, HostBuild, inputId);

    public static AhpAction? FromEvent(RuntimeEvent ev) => ev switch
    {
        TurnStartedEvent started => StartTurn(started.SessionId, started.TurnId, started.UserText),
        AgentMessageEvent message => AhpAction.NewItemUpserted(
            message.SessionId,
            message.TurnId,
            Item.NewAgentMessage(message.ItemId, message.Text)),
        ReasoningEvent reasoning => AhpAction.NewItemUpserted(
            reasoning.SessionId,
            reasoning.TurnId,
            Item.NewReasoning(reasoning.ItemId, reasoning.Text)),
        CommandExecutionEvent command => AhpAction.NewItemUpserted(
            command.SessionId,
            command.TurnId,
            Item.NewCommandExecution(
                command.ItemId,
                command.Command,
                ToAhp(command.Status),
                command.Output)),
        FileChangeEvent change => AhpAction.NewItemUpserted(
            change.SessionId,
            change.TurnId,
            Item.NewFileChange(
                change.ItemId,
                change.Path,
                change.Patch,
                ToAhp(change.Status))),
        ApprovalRequestedEvent approval => AhpAction.NewItemUpserted(
            approval.SessionId,
            approval.TurnId,
            Item.NewApproval(
                approval.ItemId,
                approval.ApprovalId,
                approval.Kind.ToString(),
                approval.Summary,
                ApprovalStatus.Pending)),
        CustomizationEvent customization => AhpAction.NewItemUpserted(customization.SessionId, customization.TurnId,
            Item.NewToolCall(customization.ItemId, "customizations", customization.Operation, customization.Metadata, ToAhp(customization.Status), customization.Summary)),
        HookRunEvent hook => ProjectHook(hook),
        AttemptDetailEvent detail => FromEvent(detail.Snapshot),
        ModelAttemptEvent attempt => AhpAction.NewItemUpserted(attempt.SessionId, attempt.TurnId,
            Item.NewModelAttempt(attempt.ItemId, attempt.Name, JsonSerializer.Serialize(new
            {
                attempt.Step, attempt.Attempt, attempt.LastActivityUtcMs, attempt.HttpAttempts,
                attempt.Category, attempt.DelayMs, attempt.Input, attempt.Output, attempt.Cached,
                attempt.CacheHitPercent, attempt.Prefix,
                attempt.ElapsedMs, attempt.FirstUpdateMs, attempt.Updates, attempt.Frames,
                attempt.Body, attempt.Sse, attempt.Sdk, attempt.Consumed, attempt.Text, attempt.TextBuffered, attempt.SnapshotUtcMs,
                attempt.SentMs,attempt.ArgumentDeltas,attempt.ArgumentsMs,attempt.ExecutableMs,attempt.PublishedMs,attempt.DispatchMs,
                attempt.ApprovalStartMs,attempt.ApprovalEndMs,attempt.ToolEndMs,attempt.FinishMs,attempt.TextTailMs
            }), attempt.Name switch
            {
                "Waiting" or "Streaming" or "Retry" => AhpCommandStatus.Running,
                "Completed" or "Recovered" => AhpCommandStatus.Completed,
                _ => AhpCommandStatus.Failed
            }, attempt.Summary)),
        ToolCallEvent call => AhpAction.NewItemUpserted(
            call.SessionId,
            call.TurnId,
            Item.NewToolCall(
                call.ItemId,
                call.Server,
                call.Name,
                call.Arguments,
                ToAhp(call.Status),
                call.Output)),
        ToolClaimedEvent claimed => AhpAction.NewItemUpserted(
            claimed.SessionId,
            claimed.TurnId,
            Item.NewToolCall(
                claimed.ItemId,
                claimed.Server,
                claimed.Name,
                claimed.Arguments,
                AhpCommandStatus.Running,
                "Tool claimed; settlement pending.")),
        PlanUpdatedEvent plan => AhpAction.NewItemUpserted(
            plan.SessionId,
            plan.TurnId,
            Item.NewPlan(
                plan.ItemId,
                plan.Title,
                ListModule.OfSeq(plan.Steps.Select(ToPlanStep)))),
        ApprovalResolvedEvent resolved => AhpAction.NewApprovalResolved(
            resolved.SessionId,
            resolved.TurnId,
            resolved.ApprovalId,
            ToAhp(resolved.Decision)),
        ApprovalEvaluatedEvent evaluated => AhpAction.NewItemUpserted(
            evaluated.SessionId,
            evaluated.TurnId,
            Item.NewApproval(
                evaluated.ItemId,
                evaluated.ApprovalId,
                evaluated.Kind.ToString(),
                evaluated.Summary,
                ToAhp(evaluated.Status))),
        TurnCompletedEvent completed => AhpAction.NewTurnCompleted(completed.SessionId, completed.TurnId),
        TurnFailedEvent failed => AhpAction.NewTurnFailed(failed.SessionId, failed.TurnId, failed.Error),
        TurnAbortedEvent aborted => AhpAction.NewTurnAborted(aborted.SessionId, aborted.TurnId, "interrupted"),
        CompactionEvent compaction => AhpAction.NewItemUpserted(
            compaction.SessionId,
            compaction.TurnId,
            Item.NewCompaction(compaction.ItemId, compaction.Summary, compaction.CompactedThroughTurnId)),
        TurnUsageEvent usage => AhpAction.NewTurnUsageUpdated(
            usage.SessionId,
            usage.TurnId,
            new TurnUsage(
                usage.InputTokens,
                usage.OutputTokens,
                usage.CachedInputTokens,
                usage.ContextTokens,
                usage.ElapsedMs,
                usage.Iterations,
                Microsoft.FSharp.Core.FSharpOption<TurnMetrics>.Some(new TurnMetrics(
                    usage.Provider, usage.Model, usage.Thinking, usage.Window, usage.GrowthStep, usage.Growth,
                    usage is { ApprovalMs:long approval, ModelMs:long model, ToolMs:long tools }
                        ? new TurnTiming(approval,model,tools) : null)))),
        _ => null
    };

    private static AhpAction ProjectHook(HookRunEvent hook)
    {
        var status = hook.Outcome switch
        {
            HookOutcome.Running => AhpCommandStatus.Running,
            HookOutcome.Completed => AhpCommandStatus.Completed,
            HookOutcome.Blocked or HookOutcome.Declined or HookOutcome.Revoked => AhpCommandStatus.Declined,
            _ => AhpCommandStatus.Failed
        };
        var summary = hook.Outcome switch
        {
            HookOutcome.Running => "Hook is running.",
            HookOutcome.Completed => "Hook completed.",
            HookOutcome.Blocked => "Hook blocked the operation.",
            HookOutcome.TimedOut => "Hook timed out.",
            HookOutcome.OutputLimitExceeded => "Hook exceeded its output limit.",
            HookOutcome.Declined => "Hook approval declined.",
            HookOutcome.Revoked => "Hook trust was revoked.",
            HookOutcome.Cancelled => "Hook cancelled.",
            _ => hook.ExitCode is int code ? $"Hook exited with code {code}." : "Hook could not run."
        };
        var metadata = JsonSerializer.Serialize(new { hook.DefinitionId, hook.Stage, hook.Tool, hook.Outcome, hook.ExitCode }, AhpJson.Options);
        return AhpAction.NewItemUpserted(hook.SessionId, hook.TurnId,
            Item.NewToolCall(hook.ItemId, HookRunEvent.ItemServer, hook.Name, metadata, status, hook.Stage + " · " + summary));
    }

    internal static AhpDecision ToAhp(Janus.Runtime.ApprovalDecision decision) => decision switch
    {
        Janus.Runtime.ApprovalDecision.Accept => AhpDecision.Accept,
        Janus.Runtime.ApprovalDecision.Decline => AhpDecision.Decline,
        Janus.Runtime.ApprovalDecision.AcceptForTurn => AhpDecision.AcceptForTurn,
        Janus.Runtime.ApprovalDecision.AcceptForSession => AhpDecision.AcceptForSession,
        _ => throw new ArgumentOutOfRangeException(nameof(decision), decision, null)
    };

    private static ApprovalStatus ToAhp(ApprovalOutcomeStatus status) => status switch
    {
        ApprovalOutcomeStatus.TurnGrant => ApprovalStatus.TurnGrant,
        ApprovalOutcomeStatus.SessionGrant => ApprovalStatus.SessionGrant,
        ApprovalOutcomeStatus.ModeGrant => ApprovalStatus.ModeGrant,
        ApprovalOutcomeStatus.FullAccess => ApprovalStatus.FullAccess,
        ApprovalOutcomeStatus.AutoApproved => ApprovalStatus.AutoApproved,
        ApprovalOutcomeStatus.AssistApproved => ApprovalStatus.AssistApproved,
        ApprovalOutcomeStatus.Declined => ApprovalStatus.Declined,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
    };

    private static PlanStep ToPlanStep(PlanStepState step) =>
        new(
            step.Id,
            step.Label,
            ToAhp(step.Status),
            step.BlockedBy is { Count: > 0 } deps ? ListModule.OfSeq(deps) : FSharpList<string>.Empty,
            string.IsNullOrWhiteSpace(step.Owner) ? Microsoft.FSharp.Core.FSharpOption<string>.None : Microsoft.FSharp.Core.FSharpOption<string>.Some(step.Owner.Trim()),
            string.IsNullOrWhiteSpace(step.Note) ? Microsoft.FSharp.Core.FSharpOption<string>.None : Microsoft.FSharp.Core.FSharpOption<string>.Some(step.Note.Trim()));

    private static AhpCommandStatus ToAhp(CommandExecutionStatus status) => status switch
    {
        CommandExecutionStatus.Completed => AhpCommandStatus.Completed,
        CommandExecutionStatus.Failed => AhpCommandStatus.Failed,
        CommandExecutionStatus.Declined => AhpCommandStatus.Declined,
        CommandExecutionStatus.Aborted => AhpCommandStatus.Aborted,
        CommandExecutionStatus.Unknown => AhpCommandStatus.Unknown,
        _ => AhpCommandStatus.Running
    };

    private static AhpFileStatus ToAhp(RuntimeFileStatus status) => status switch
    {
        RuntimeFileStatus.Applied => AhpFileStatus.Applied,
        RuntimeFileStatus.Declined => AhpFileStatus.Declined,
        _ => AhpFileStatus.Proposed
    };

    private static AhpPlanStatus ToAhp(RuntimePlanStatus status) => status switch
    {
        RuntimePlanStatus.InProgress => AhpPlanStatus.InProgress,
        RuntimePlanStatus.Completed => AhpPlanStatus.Completed,
        RuntimePlanStatus.Blocked => AhpPlanStatus.Blocked,
        RuntimePlanStatus.Failed => AhpPlanStatus.Failed,
        _ => AhpPlanStatus.Pending
    };
}
