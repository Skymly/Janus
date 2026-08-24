namespace Janus.Runtime;

public sealed record TurnRequest(
    string ThreadId,
    string TurnId,
    string Workspace,
    string UserText,
    IMode Mode);

public interface ITurnEngine
{
    IAsyncEnumerable<RuntimeEvent> RunAsync(
        TurnRequest request,
        ApprovalGate approvals,
        SteerMailbox mailbox,
        CancellationToken cancellationToken);
}
