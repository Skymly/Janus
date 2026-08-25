namespace Janus.Runtime;

public sealed class CompositeTurnEngine : ITurnEngine
{
    private readonly ITurnEngine _fallback;
    private readonly ITurnEngine? _external;

    public CompositeTurnEngine(ITurnEngine fallback, ITurnEngine? external = null)
    {
        _fallback = fallback;
        _external = external;
    }

    public IAsyncEnumerable<RuntimeEvent> RunAsync(
        TurnRequest request,
        ApprovalGate approvals,
        SteerMailbox mailbox,
        CancellationToken cancellationToken)
    {
        var engine = request.Mode.Name == "external" && _external is not null ? _external : _fallback;
        return engine.RunAsync(request, approvals, mailbox, cancellationToken);
    }
}
