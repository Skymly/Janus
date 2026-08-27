namespace Janus.Runtime;

public sealed record HistoryItem(string Kind, string Text, string TurnId = "");

public sealed record TurnRequest(
    string ThreadId,
    string TurnId,
    string Workspace,
    string UserText,
    IMode Mode,
    IReadOnlyList<HistoryItem>? History = null)
{
    public IReadOnlyList<HistoryItem> Prior => History ?? [];
}

public interface ITurnEngine
{
    IAsyncEnumerable<RuntimeEvent> RunAsync(
        TurnRequest request,
        ApprovalGate approvals,
        SteerMailbox mailbox,
        CancellationToken cancellationToken);
}
