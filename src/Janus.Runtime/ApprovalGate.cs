namespace Janus.Runtime;

public sealed class ApprovalGate
{
    private readonly Dictionary<string, Pending> _pending = new();
    private readonly HashSet<(string ThreadId, ApprovalKind Kind)> _grants = [];
    private readonly object _gate = new();

    public async Task<ApprovalDecision> WaitAsync(
        string threadId,
        ApprovalKind kind,
        string approvalId,
        CancellationToken cancellationToken)
    {
        TaskCompletionSource<ApprovalDecision> source;
        lock (_gate)
        {
            if (_grants.Contains((threadId, kind)))
            {
                return ApprovalDecision.Accept;
            }

            if (_pending.TryGetValue(approvalId, out var existing))
            {
                source = existing.Source;
            }
            else
            {
                source = new TaskCompletionSource<ApprovalDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
                _pending[approvalId] = new Pending(source, threadId, kind);
            }
        }

        using var registration = cancellationToken.Register(() => source.TrySetCanceled(cancellationToken));
        return await source.Task.ConfigureAwait(false);
    }

    public bool IsGranted(string threadId, ApprovalKind kind)
    {
        lock (_gate)
        {
            return _grants.Contains((threadId, kind));
        }
    }

    public void Grant(string threadId, ApprovalKind kind)
    {
        lock (_gate)
        {
            _grants.Add((threadId, kind));
        }
    }

    public void Revoke(string threadId, ApprovalKind kind)
    {
        lock (_gate)
        {
            _grants.Remove((threadId, kind));
        }
    }

    public bool TryResolve(string approvalId, bool accept) =>
        TryResolve(approvalId, accept ? ApprovalDecision.Accept : ApprovalDecision.Decline);

    public bool TryResolve(string approvalId, ApprovalDecision decision)
    {
        Pending? pending;
        lock (_gate)
        {
            if (!_pending.Remove(approvalId, out pending))
            {
                return false;
            }

            if (decision == ApprovalDecision.AcceptForSession)
            {
                _grants.Add((pending.ThreadId, pending.Kind));
            }
        }

        return pending.Source.TrySetResult(decision);
    }

    public void CancelAll()
    {
        List<TaskCompletionSource<ApprovalDecision>> sources;
        lock (_gate)
        {
            sources = _pending.Values.Select(pending => pending.Source).ToList();
            _pending.Clear();
        }

        foreach (var source in sources)
        {
            source.TrySetCanceled();
        }
    }

    private sealed record Pending(
        TaskCompletionSource<ApprovalDecision> Source,
        string ThreadId,
        ApprovalKind Kind);
}
