namespace Janus.Runtime;

public enum ApprovalKind
{
    WriteFile,
    RunCommand,
    McpTool,
    WriteMemory,
    RunHook,
    SendImage,
    ConfirmRevision
}

public enum ApprovalOutcomeStatus
{
    AutoApproved,
    AssistApproved,
    TurnGrant,
    ThreadGrant,
    ModeGrant,
    FullAccess,
    Declined
}

public enum CommandExecutionStatus
{
    Running,
    Completed,
    Failed,
    Declined,
    Aborted,
    Unknown
}

public enum FileChangeStatus
{
    Proposed,
    Applied,
    Declined
}

public enum PlanStepStatus
{
    Pending,
    InProgress,
    Completed,
    Blocked,
    Failed
}

public abstract record RuntimeEvent(string ThreadId, string TurnId);

public sealed record TurnStartedEvent(string ThreadId, string TurnId, string UserText)
    : RuntimeEvent(ThreadId, TurnId);

public sealed record AgentMessageEvent(string ThreadId, string TurnId, string ItemId, string Text)
    : RuntimeEvent(ThreadId, TurnId);

public sealed record ReasoningEvent(string ThreadId, string TurnId, string ItemId, string Text)
    : RuntimeEvent(ThreadId, TurnId);

public sealed record CommandExecutionEvent(
    string ThreadId,
    string TurnId,
    string ItemId,
    string Command,
    CommandExecutionStatus Status,
    string Output) : RuntimeEvent(ThreadId, TurnId);

public sealed record FileChangeEvent(
    string ThreadId,
    string TurnId,
    string ItemId,
    string Path,
    string Patch,
    FileChangeStatus Status) : RuntimeEvent(ThreadId, TurnId);

public sealed record ApprovalRequestedEvent(
    string ThreadId,
    string TurnId,
    string ItemId,
    string ApprovalId,
    ApprovalKind Kind,
    string Summary,
    bool SingleUse = false) : RuntimeEvent(ThreadId, TurnId);

public sealed record ApprovalResolvedEvent(
    string ThreadId,
    string TurnId,
    string ApprovalId,
    ApprovalDecision Decision) : RuntimeEvent(ThreadId, TurnId)
{
    public bool Accepted => Decision != ApprovalDecision.Decline;
}

public sealed record ApprovalEvaluatedEvent(
    string ThreadId,
    string TurnId,
    string ItemId,
    string ApprovalId,
    ApprovalKind Kind,
    string Summary,
    ApprovalOutcomeStatus Status) : RuntimeEvent(ThreadId, TurnId);

public sealed record TurnCompletedEvent(string ThreadId, string TurnId)
    : RuntimeEvent(ThreadId, TurnId);

public sealed record TurnFailedEvent(string ThreadId, string TurnId, string Error)
    : RuntimeEvent(ThreadId, TurnId);

public sealed record ToolCallEvent(
    string ThreadId,
    string TurnId,
    string ItemId,
    string Server,
    string Name,
    string Arguments,
    CommandExecutionStatus Status,
    string Output) : RuntimeEvent(ThreadId, TurnId);

public sealed record ToolClaimedEvent(
    string ThreadId,
    string TurnId,
    string ItemId,
    string Server,
    string Name,
    string Arguments) : RuntimeEvent(ThreadId, TurnId);

public sealed record CustomizationEvent(string ThreadId, string TurnId, string ItemId, string Operation, string Metadata,
    CommandExecutionStatus Status, string Summary) : RuntimeEvent(ThreadId, TurnId);

public sealed record PlanStepState(
    string Id,
    string Label,
    PlanStepStatus Status,
    IReadOnlyList<string>? BlockedBy = null,
    string? Owner = null,
    string? Note = null);

public sealed record PlanUpdatedEvent(
    string ThreadId,
    string TurnId,
    string ItemId,
    string Title,
    IReadOnlyList<PlanStepState> Steps) : RuntimeEvent(ThreadId, TurnId);

public sealed record TurnAbortedEvent(string ThreadId, string TurnId)
    : RuntimeEvent(ThreadId, TurnId);

public sealed record CompactionEvent(
    string ThreadId,
    string TurnId,
    string ItemId,
    string Summary,
    string CompactedThroughTurnId) : RuntimeEvent(ThreadId, TurnId);

public sealed record TurnUsageEvent(
    string ThreadId,
    string TurnId,
    long InputTokens,
    long OutputTokens,
    long CachedInputTokens,
    long ContextTokens,
    long ElapsedMs,
    int Iterations) : RuntimeEvent(ThreadId, TurnId)
{
    public string Provider { get; init; } = "";
    public string Model { get; init; } = "";
    public string Thinking { get; init; } = "";
    public int Window { get; init; }
    public int GrowthStep { get; init; }
    public long Growth { get; init; }
    public long? ApprovalMs { get; init; }
    public long? ModelMs { get; init; }
    public long? ToolMs { get; init; }
}
