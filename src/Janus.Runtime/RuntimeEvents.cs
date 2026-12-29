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
    SessionGrant,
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

public abstract record RuntimeEvent(string SessionId, string TurnId);

public sealed record TurnStartedEvent(string SessionId, string TurnId, string UserText)
    : RuntimeEvent(SessionId, TurnId);

public sealed record AgentMessageEvent(string SessionId, string TurnId, string ItemId, string Text)
    : RuntimeEvent(SessionId, TurnId);

public sealed record ReasoningEvent(string SessionId, string TurnId, string ItemId, string Text)
    : RuntimeEvent(SessionId, TurnId);

public sealed record CommandExecutionEvent(
    string SessionId,
    string TurnId,
    string ItemId,
    string Command,
    CommandExecutionStatus Status,
    string Output) : RuntimeEvent(SessionId, TurnId);

public sealed record FileChangeEvent(
    string SessionId,
    string TurnId,
    string ItemId,
    string Path,
    string Patch,
    FileChangeStatus Status) : RuntimeEvent(SessionId, TurnId)
{
    public string? WrittenDigest { get; init; }
}

public sealed record ApprovalRequestedEvent(
    string SessionId,
    string TurnId,
    string ItemId,
    string ApprovalId,
    ApprovalKind Kind,
    string Summary,
    bool SingleUse = false) : RuntimeEvent(SessionId, TurnId);

public sealed record ApprovalResolvedEvent(
    string SessionId,
    string TurnId,
    string ApprovalId,
    ApprovalDecision Decision) : RuntimeEvent(SessionId, TurnId)
{
    public bool Accepted => Decision != ApprovalDecision.Decline;
}

public sealed record ApprovalEvaluatedEvent(
    string SessionId,
    string TurnId,
    string ItemId,
    string ApprovalId,
    ApprovalKind Kind,
    string Summary,
    ApprovalOutcomeStatus Status) : RuntimeEvent(SessionId, TurnId);

public sealed record TurnCompletedEvent(string SessionId, string TurnId)
    : RuntimeEvent(SessionId, TurnId);

public sealed record TurnFailedEvent(string SessionId, string TurnId, string Error)
    : RuntimeEvent(SessionId, TurnId);

public sealed record ToolCallEvent(
    string SessionId,
    string TurnId,
    string ItemId,
    string Server,
    string Name,
    string Arguments,
    CommandExecutionStatus Status,
    string Output) : RuntimeEvent(SessionId, TurnId);

public sealed record ToolClaimedEvent(
    string SessionId,
    string TurnId,
    string ItemId,
    string Server,
    string Name,
    string Arguments) : RuntimeEvent(SessionId, TurnId)
{
    internal TaskCompletionSource? Projected { get; init; }
}

public sealed record CustomizationEvent(string SessionId, string TurnId, string ItemId, string Operation, string Metadata,
    CommandExecutionStatus Status, string Summary) : RuntimeEvent(SessionId, TurnId);

public sealed record PlanStepState(
    string Id,
    string Label,
    PlanStepStatus Status,
    IReadOnlyList<string>? BlockedBy = null,
    string? Owner = null,
    string? Note = null);

public sealed record PlanUpdatedEvent(
    string SessionId,
    string TurnId,
    string ItemId,
    string Title,
    IReadOnlyList<PlanStepState> Steps) : RuntimeEvent(SessionId, TurnId);

public sealed record TurnAbortedEvent(string SessionId, string TurnId)
    : RuntimeEvent(SessionId, TurnId);

public sealed record CompactionEvent(
    string SessionId,
    string TurnId,
    string ItemId,
    string Summary,
    string CompactedThroughTurnId) : RuntimeEvent(SessionId, TurnId);

public sealed record TurnUsageEvent(
    string SessionId,
    string TurnId,
    long InputTokens,
    long OutputTokens,
    long CachedInputTokens,
    long ContextTokens,
    long ElapsedMs,
    int Iterations) : RuntimeEvent(SessionId, TurnId)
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
