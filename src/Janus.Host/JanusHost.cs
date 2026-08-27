using Janus.Ahp;
using Janus.Runtime;
using AhpAction = Janus.Ahp.Action;
using ApprovalDecision = Janus.Runtime.ApprovalDecision;
using AhpThread = Janus.Ahp.Thread;
using AhpTurn = Janus.Ahp.Turn;

namespace Janus.Host;

public sealed class JanusHost : IAhpClient, IAsyncDisposable
{
    private readonly ITurnEngine _engine;
    private readonly RolloutStore _rollout;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, TurnSession> _active = new();
    private readonly List<InProcessAhpClient> _subscribers = [];
    private Session _session;

    public JanusHost(string dataDirectory, ITurnEngine engine)
    {
        _engine = engine;
        Directory.CreateDirectory(dataDirectory);
        _rollout = new RolloutStore(Path.Combine(dataDirectory, "rollout.jsonl"));
        _session = Reducer.replay(Microsoft.FSharp.Collections.ListModule.OfSeq(_rollout.ReadAll()));
    }

    public Session Snapshot => _session;

    public event EventHandler? SnapshotChanged;

    public event EventHandler<AhpAction>? ActionApplied;

    public IReadOnlyList<string> DiscardedApprovals { get; private set; } = [];

    public InProcessAhpClient Subscribe()
    {
        _gate.Wait();
        try
        {
            var client = new InProcessAhpClient(this);
            client.ReplaceSnapshot(_session);
            _subscribers.Add(client);
            return client;
        }
        finally
        {
            _gate.Release();
        }
    }

    internal void Unsubscribe(InProcessAhpClient client)
    {
        _gate.Wait();
        try
        {
            _subscribers.Remove(client);
        }
        finally
        {
            _gate.Release();
        }
    }

    public string CreateThread(string title, string workspace, string? mode = null)
    {
        var resolvedMode = string.IsNullOrWhiteSpace(mode) ? "coding" : mode;
        var pack = Modes.Resolve(resolvedMode);
        var resolvedWorkspace = string.IsNullOrWhiteSpace(workspace) ? pack.DefaultWorkspace : workspace;
        _gate.Wait();
        try
        {
            var threadId = Guid.NewGuid().ToString("N");
            Apply(AhpAction.NewThreadCreated(threadId, title, resolvedWorkspace, resolvedMode));
            return threadId;
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool TryStartTurn(string threadId, string text, out string? error)
    {
        _gate.Wait();
        try
        {
            return StartTurnLocked(threadId, text, out error);
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool QueueTurn(string threadId, string text, out string? error)
    {
        _gate.Wait();
        try
        {
            var thread = FindThread(threadId);
            if (thread is null)
            {
                error = "Thread not found.";
                return false;
            }

            if (thread.ActiveTurnOrNull is null)
            {
                return StartTurnLocked(threadId, text, out error);
            }

            var queued = AhpAction.NewThreadPromptQueued(threadId, text);
            var reduced = Reducer.reduce(_session, queued);
            if (reduced.IsError)
            {
                error = Describe(reduced.ErrorValue);
                return false;
            }

            Apply(queued);
            error = null;
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool StartTurnLocked(string threadId, string text, out string? error)
    {
        error = null;
        var thread = FindThread(threadId);
        if (thread is null)
        {
            error = "Thread not found.";
            return false;
        }

        if (thread.ActiveTurnOrNull != null)
        {
            error = "A turn is already in progress.";
            return false;
        }

        var turnId = Guid.NewGuid().ToString("N");
        var started = AhpAction.NewTurnStarted(threadId, turnId, text);
        var reduced = Reducer.reduce(_session, started);
        if (reduced.IsError)
        {
            error = reduced.ErrorValue.ToString();
            return false;
        }

        Apply(started);
        var pack = Modes.Resolve(thread.Mode);
        var approvals = CreateGate(thread, pack);
        var request = new TurnRequest(
            threadId,
            turnId,
            thread.Workspace,
            text,
            pack,
            ThreadHistory.FromCompleted(thread));
        _active[threadId] = new TurnSession(_engine, request, approvals, OnRuntimeEventAsync);
        return true;
    }

    public bool Steer(string threadId, string text, out string? error)
    {
        _gate.Wait();
        try
        {
            var turn = FindActiveTurn(threadId);
            if (turn is null || !_active.TryGetValue(threadId, out var session))
            {
                error = "No active turn.";
                return false;
            }

            var itemId = turn.Id + ":user:" + Guid.NewGuid().ToString("N");
            Apply(AhpAction.NewItemUpserted(threadId, turn.Id, Item.NewUserMessage(itemId, text)));
            session.PostSteer(text);
            error = null;
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public string? ForkThread(string threadId, string turnId, out string? error)
    {
        _gate.Wait();
        try
        {
            var forkedThreadId = Guid.NewGuid().ToString("N");
            var forked = AhpAction.NewThreadForked(forkedThreadId, threadId, turnId);
            var reduced = Reducer.reduce(_session, forked);
            if (reduced.IsError)
            {
                error = Describe(reduced.ErrorValue);
                return null;
            }

            Apply(forked);
            error = null;
            return forkedThreadId;
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool RollbackThread(string threadId, int n, out string? error)
    {
        _gate.Wait();
        try
        {
            var rolledBack = AhpAction.NewThreadRolledBack(threadId, n);
            var reduced = Reducer.reduce(_session, rolledBack);
            if (reduced.IsError)
            {
                error = Describe(reduced.ErrorValue);
                return false;
            }

            Apply(rolledBack);
            error = null;
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool Interrupt(string threadId, out string? error)
    {
        _gate.Wait();
        try
        {
            if (FindActiveTurn(threadId) is null || !_active.TryGetValue(threadId, out var session))
            {
                error = "No active turn.";
                return false;
            }

            ClearQueueLocked(threadId);
            session.Cancel();
            error = null;
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool ResolveApproval(string threadId, string approvalId, bool accept) =>
        ResolveApproval(threadId, approvalId, accept ? ApprovalDecision.Accept : ApprovalDecision.Decline);

    public bool ResolveApproval(string threadId, string approvalId, ApprovalDecision decision)
    {
        _gate.Wait();
        try
        {
            var thread = FindThread(threadId);
            var turn = thread?.ActiveTurnOrNull;
            if (turn is null)
            {
                LogDiscard(approvalId);
                return false;
            }

            if (!_active.TryGetValue(threadId, out var session) || !session.Approvals.TryResolve(approvalId, decision))
            {
                LogDiscard(approvalId);
                return false;
            }

            Apply(AhpAction.NewApprovalResolved(threadId, turn.Id, approvalId, ActionMapper.ToAhp(decision)));
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool IsTurnActive(string threadId) => FindThread(threadId)?.ActiveTurn is not null;

    public AhpThread? FindThread(string threadId) => _session.TryThreadOrNull(threadId);

    public AhpTurn? FindActiveTurn(string threadId) => FindThread(threadId)?.ActiveTurnOrNull;

    private static string Describe(ReduceError error) => error switch
    {
        ReduceError.TurnAlreadyActive => "A turn is already in progress.",
        ReduceError.ThreadNotFound => "Thread not found.",
        ReduceError.TurnNotFound => "Turn not found.",
        ReduceError.CannotRollbackPastStart => "Cannot rollback past the start of the thread.",
        ReduceError.QueueAlreadyPending => "A prompt is already queued.",
        _ => error.ToString()
    };

    private static ApprovalGate CreateGate(AhpThread thread, IMode mode)
    {
        var approvals = new ApprovalGate();
        foreach (var kind in mode.DefaultGrants)
        {
            approvals.Grant(thread.Id, kind);
        }

        foreach (var kindName in thread.GrantedKinds)
        {
            if (Enum.TryParse<ApprovalKind>(kindName, out var kind))
            {
                approvals.Grant(thread.Id, kind);
            }
        }

        return approvals;
    }

    private void ClearQueueLocked(string threadId)
    {
        var thread = FindThread(threadId);
        if (thread is null || thread.QueuedTextOrNull is null)
        {
            return;
        }

        Apply(AhpAction.NewThreadPromptCleared(threadId));
    }

    private void ConsumeQueueLocked(string threadId)
    {
        var thread = FindThread(threadId);
        var queued = thread?.QueuedTextOrNull;
        if (string.IsNullOrEmpty(queued))
        {
            return;
        }

        Apply(AhpAction.NewThreadPromptCleared(threadId));
        _ = StartTurnLocked(threadId, queued, out _);
    }

    private void LogDiscard(string approvalId)
    {
        DiscardedApprovals = [.. DiscardedApprovals, approvalId];
    }

    private async Task OnRuntimeEventAsync(RuntimeEvent ev)
    {
        await _gate.WaitAsync();
        try
        {
            if (ev is TurnStartedEvent)
            {
                return;
            }

            var action = ActionMapper.FromEvent(ev);
            if (action is null)
            {
                return;
            }

            if (ev is ApprovalRequestedEvent requested
                && _active.TryGetValue(ev.ThreadId, out var live)
                && live.Request.TurnId == ev.TurnId)
            {
                _ = live.Approvals.WaitAsync(
                    requested.ThreadId,
                    requested.Kind,
                    requested.ApprovalId,
                    CancellationToken.None);
            }

            var result = Reducer.reduce(_session, action);
            if (!result.IsError)
            {
                Apply(action);
            }

            if ((ev is TurnCompletedEvent or TurnFailedEvent or TurnAbortedEvent)
                && _active.TryGetValue(ev.ThreadId, out var session)
                && session.Request.TurnId == ev.TurnId)
            {
                _active.Remove(ev.ThreadId);
                if (ev is TurnCompletedEvent or TurnFailedEvent)
                {
                    ConsumeQueueLocked(ev.ThreadId);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private void Apply(AhpAction action)
    {
        var result = Reducer.reduce(_session, action);
        if (result.IsError)
        {
            throw new InvalidOperationException(result.ErrorValue.ToString());
        }

        _session = result.ResultValue;
        _rollout.Append(action);
        foreach (var subscriber in _subscribers.ToArray())
        {
            subscriber.Receive(action, _session);
        }

        ActionApplied?.Invoke(this, action);
        SnapshotChanged?.Invoke(this, EventArgs.Empty);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var session in _active.Values.ToArray())
        {
            await session.DisposeAsync();
        }

        _active.Clear();
        _subscribers.Clear();
        _gate.Dispose();
    }
}


