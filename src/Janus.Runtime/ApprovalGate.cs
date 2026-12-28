namespace Janus.Runtime;

public sealed class ApprovalGate
{
    internal Func<ApprovalKind, ApprovalOutcomeStatus?>? CurrentGrant { get; set; }
    // The Host registers before publishing; the engine may wait after the client replies.
    // Keep the decision readable until the Turn ends.
    private readonly Dictionary<string, Request> _requests = new();
    private readonly Dictionary<(string SessionId, ApprovalKind Kind), ApprovalOutcomeStatus> _grants = [];
    private readonly object _gate = new();

    public async Task<ApprovalDecision> WaitAsync(
        string sessionId,
        ApprovalKind kind,
        string approvalId,
        CancellationToken cancellationToken, bool singleUse = false, bool requirePrompt = false)
    {
        TaskCompletionSource<ApprovalDecision> source;
        lock (_gate)
        {
            if (_requests.TryGetValue(approvalId, out var existing))
            {
                if (existing.SessionId != sessionId || existing.Kind != kind || singleUse && !existing.SingleUse)
                    throw new InvalidOperationException("Approval identity mismatch.");
                source = existing.Source;
            }
            else if (!singleUse && !requirePrompt && CurrentGrant == null && _grants.ContainsKey((sessionId, kind)))
            {
                return ApprovalDecision.Accept;
            }
            else
            {
                source = new TaskCompletionSource<ApprovalDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
                _requests[approvalId] = new Request(source, sessionId, kind, singleUse);
            }
        }

        using var wait = JanusTelemetry.Start("Approval.Wait");
        using var registration = cancellationToken.Register(() => source.TrySetCanceled(cancellationToken));
        return await source.Task.ConfigureAwait(false);
    }

    public bool IsGranted(string sessionId, ApprovalKind kind) => Source(sessionId, kind) != null;

    internal ApprovalOutcomeStatus? Source(string sessionId, ApprovalKind kind)
    {
        if (CurrentGrant != null) return CurrentGrant(kind);
        lock (_gate) return _grants.TryGetValue((sessionId, kind), out var source) ? source : null;
    }

    internal bool RequiresSingleUse(string id)
    {
        lock (_gate) return _requests.TryGetValue(id, out var request) && request.SingleUse;
    }

    public void Grant(string sessionId, ApprovalKind kind, ApprovalOutcomeStatus source = ApprovalOutcomeStatus.SessionGrant)
    {
        lock (_gate)
        {
            _grants[(sessionId, kind)] = source;
        }
    }

    public void Revoke(string sessionId, ApprovalKind kind)
    {
        lock (_gate)
        {
            _grants.Remove((sessionId, kind));
        }
    }

    public bool TryResolve(string approvalId, bool accept) =>
        TryResolve(approvalId, accept ? ApprovalDecision.Accept : ApprovalDecision.Decline);

    public bool TryResolve(string approvalId, ApprovalDecision decision)
    {
        lock (_gate)
        {
            if (!_requests.TryGetValue(approvalId, out var request) || !Enum.IsDefined(decision)
                || request.SingleUse && decision is not (ApprovalDecision.Accept or ApprovalDecision.Decline)
                || !request.Source.TrySetResult(decision))
            {
                return false;
            }

            if (decision is ApprovalDecision.AcceptForSession or ApprovalDecision.AcceptForTurn)
            {
                _grants[(request.SessionId, request.Kind)] = decision == ApprovalDecision.AcceptForTurn
                    ? ApprovalOutcomeStatus.TurnGrant : ApprovalOutcomeStatus.SessionGrant;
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
            _grants.Clear();
        }

        foreach (var source in sources)
        {
            source.TrySetCanceled();
        }
    }

    private sealed record Request(
        TaskCompletionSource<ApprovalDecision> Source,
        string SessionId,
        ApprovalKind Kind,
        bool SingleUse);
}
