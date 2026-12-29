using Microsoft.Extensions.AI;

namespace Janus.Runtime;

public sealed record StaticRulesSnapshot(string Text, bool Truncated = false)
{
    public static StaticRulesSnapshot Empty { get; } = new(string.Empty);
}

public sealed record TurnRequest(
    string SessionId,
    string TurnId,
    string Workspace,
    string UserText,
    IMode Mode,
    IReadOnlyList<HistoryItem>? History = null,
    bool ForceCompact = false,
    IReadOnlyList<IMcpClient>? ExtraMcp = null,
    ModelSettings? Model = null,
    WorkModeDescriptor? WorkMode = null,
    ApprovalPolicyKind ApprovalPolicy = ApprovalPolicyKind.Default,
    IApprovalJudge? ApprovalJudge = null,
    ModelOptions? ModelOptions = null,
    ModelCapabilities? ModelCapabilities = null)
{
    public StaticRulesSnapshot Rules { get; init; } = StaticRulesSnapshot.Empty;
    public CustomizationSnapshot Customizations { get; init; } = CustomizationSnapshot.Empty;
    public TurnContextRetention ContextRetention { get; init; } = TurnContextRetention.Empty;
    public bool HostManagesMcp { get; init; }
    public Func<IChatClient>? CreateCompactionClient { get; init; }
    public Func<IChatClient>? CreateApprovalClient { get; init; }
    internal string? ImageInputVariant { get; init; }
    internal ImagePrompt? ImagePrompt { get; init; }
    internal VisionRoute? Vision { get; init; }
    internal Func<IReadOnlyDictionary<string,string>,CancellationToken,WorkspaceAudit>? AuditWorkspace { get; init; }
    internal Func<byte[],string?>? SaveFrame { get; init; }
    internal Func<string, DiagnosticSnapshot>? Diagnostics { get; init; }
    internal VisionSelection VisionMode { get; init; }
    public TimeProvider Clock { get; init; } = TimeProvider.System;
    internal IEnumerable<string>? RetiredTasks { get; init; }
    internal VerificationLedger? InitialChecks { get; init; }
    public IReadOnlyList<PlanStepState>? InitialTasks { get; init; }
    public string? InitialTaskTitle { get; init; }
    public ISubagentOrchestrator? Subagents { get; init; }
    public int SubagentDepth { get; init; }
    public IReadOnlyList<string>? AllowedWritePaths { get; init; }

    public IReadOnlyList<HistoryItem> Prior => History ?? [];

    public IReadOnlyList<IMcpClient> Extra => ExtraMcp ?? [];
}

public interface ITurnEngine
{
    bool SupportsImageInput(ModelSettings model, string wireModel) => false;

    IAsyncEnumerable<RuntimeEvent> RunAsync(
        TurnRequest request,
        ApprovalGate approvals,
        SteerMailbox mailbox,
        CancellationToken cancellationToken);
}
