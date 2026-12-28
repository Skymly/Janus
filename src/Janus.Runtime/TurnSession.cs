namespace Janus.Runtime;

public sealed class TurnSession : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly SteerMailbox _mailbox = new();
    private readonly Task _loop;

    public TurnSession(
        ITurnEngine engine,
        TurnRequest request,
        ApprovalGate approvals,
        Func<RuntimeEvent, Task> onEvent)
    {
        Request = request;
        Approvals = approvals;
        // An engine can block synchronously before its first yield. Never enter
        // it on the Gateway's dispatch stack.
        _loop = Task.Run(() => RunAsync(engine, request, approvals, onEvent));
    }

    public TurnRequest Request { get; }
    public ApprovalGate Approvals { get; }
    public Task Completion => _loop;
    public bool IsCancellationRequested => _cts.IsCancellationRequested;

    public void Cancel() => _ = _cts.CancelAsync();

    internal bool TryPostSteer(string inputId, string text) =>
        !_cts.IsCancellationRequested && _mailbox.TryPost(inputId, text);

    internal string[] TakeConsumedSteers() => _mailbox.TakeConsumed();

    public void PostSteer(string text) => _mailbox.Post(text);

    public void PostSteer(string inputId, string text) => _mailbox.Post(inputId, text);

    private async Task RunAsync(
        ITurnEngine engine,
        TurnRequest request,
        ApprovalGate approvals,
        Func<RuntimeEvent, Task> onEvent)
    {
        try
        {
            await foreach (var ev in engine.RunAsync(request, approvals, _mailbox, _cts.Token))
            {
                await onEvent(ev);
            }
        }
        catch (OperationCanceledException)
        {
            await onEvent(new TurnAbortedEvent(request.SessionId, request.TurnId));
        }
        catch (Exception ex)
        {
            await onEvent(new TurnFailedEvent(request.SessionId, request.TurnId, ex.Message));
        }
        finally
        {
            approvals.CancelAll();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        try
        {
            await _loop;
        }
        catch
        {
            // surfaced via TurnAbortedEvent / TurnFailedEvent
        }

        _cts.Dispose();
    }
}
