using Microsoft.Extensions.AI;

namespace Janus.Runtime;

public sealed record TurnRequest(
    string ThreadId,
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
    public Func<IChatClient>? CreateCompactionClient { get; init; }
    public Func<IChatClient>? CreateApprovalClient { get; init; }

    public IReadOnlyList<HistoryItem> Prior => History ?? [];

    public IReadOnlyList<IMcpClient> Extra => ExtraMcp ?? [];
}

public interface ITurnEngine
{
    IAsyncEnumerable<RuntimeEvent> RunAsync(
        TurnRequest request,
        ApprovalGate approvals,
        SteerMailbox mailbox,
        CancellationToken cancellationToken);
}
