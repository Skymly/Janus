namespace Janus.Runtime;

public sealed class ApprovalGate
{
    private readonly Dictionary<string, TaskCompletionSource<bool>> _pending = new();
    private readonly object _gate = new();

    public Task<bool> WaitAsync(string approvalId, CancellationToken cancellationToken)
    {
        TaskCompletionSource<bool> source;
        lock (_gate)
        {
            if (_pending.TryGetValue(approvalId, out var existing))
            {
                source = existing;
            }
            else
            {
                source = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _pending[approvalId] = source;
            }
        }

        cancellationToken.Register(() => source.TrySetCanceled(cancellationToken));
        return source.Task;
    }

    public bool TryResolve(string approvalId, bool accept)
    {
        TaskCompletionSource<bool>? source;
        lock (_gate)
        {
            if (!_pending.Remove(approvalId, out source))
            {
                return false;
            }
        }

        return source.TrySetResult(accept);
    }

    public void CancelAll()
    {
        List<TaskCompletionSource<bool>> sources;
        lock (_gate)
        {
            sources = _pending.Values.ToList();
            _pending.Clear();
        }

        foreach (var source in sources)
        {
            source.TrySetCanceled();
        }
    }
}
