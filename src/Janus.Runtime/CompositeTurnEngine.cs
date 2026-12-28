namespace Janus.Runtime;

public sealed class CompositeTurnEngine : ITurnEngine, IAsyncDisposable
{
    private readonly ITurnEngine _fallback;
    private readonly ITurnEngine? _external;
    private int _disposed;

    public bool IsScripted { get; init; }
    internal bool IsolateSessions { get; init; }
    internal string WorkerExecutable { get; init; } = "Janus.Worker";
    internal Func<Microsoft.Extensions.AI.IChatClient>? ModelClient { get; init; }

    public bool SupportsImageInput(ModelSettings model, string wireModel) => _fallback.SupportsImageInput(model, wireModel);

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

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_fallback is IAsyncDisposable fallback)
        {
            await fallback.DisposeAsync().ConfigureAwait(false);
        }

        if (_external is IAsyncDisposable external)
        {
            await external.DisposeAsync().ConfigureAwait(false);
        }
    }
}
