namespace Janus.Runtime;

public sealed class ApprovalGate
{
    // The Host registers before publishing; the engine may wait after the client replies.
    // Keep the decision readable until the Turn ends.
    private readonly Dictionary<string, Request> _requests = new();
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
            if (_requests.TryGetValue(approvalId, out var existing))
            {
                source = existing.Source;
            }
            else if (_grants.Contains((threadId, kind)))
            {
                return ApprovalDecision.Accept;
            }
            else
            {
                source = new TaskCompletionSource<ApprovalDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
                _requests[approvalId] = new Request(source, threadId, kind);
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
        lock (_gate)
        {
            if (!_requests.TryGetValue(approvalId, out var request) || !request.Source.TrySetResult(decision))
            {
                return false;
            }

            if (decision == ApprovalDecision.AcceptForSession)
            {
                _grants.Add((request.ThreadId, request.Kind));
            }

            return true;
        }
    }

    public void CancelAll()
    {
        List<TaskCompletionSource<ApprovalDecision>> sources;
        lock (_gate)
        {
            sources = _requests.Values.Select(request => request.Source).ToList();
            _requests.Clear();
        }

        foreach (var source in sources)
        {
            source.TrySetCanceled();
        }
    }

    private sealed record Request(
        TaskCompletionSource<ApprovalDecision> Source,
        string ThreadId,
        ApprovalKind Kind);
}
