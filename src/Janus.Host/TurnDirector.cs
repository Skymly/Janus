using Janus.Ahp;
using Janus.Runtime;
using AhpAction = Janus.Ahp.Action;
using AhpThread = Janus.Ahp.Thread;

namespace Janus.Host;

internal sealed class TurnDirector : IAsyncDisposable
{
    private readonly ITurnEngine _engine;
    private readonly HostModelCatalog _models;
    private readonly Func<Session> _session;
    private readonly Action<AhpAction> _apply;
    private readonly Func<RuntimeEvent, Task> _onEvent;
    private readonly string _dataDirectory;
    private readonly Dictionary<string, TurnSession> _active = new();
    private readonly Dictionary<string, List<RevocableMcpClient>> _threadMcp = new();

    public TurnDirector(
        ITurnEngine engine,
        HostModelCatalog models,
        Func<Session> session,
        Action<AhpAction> apply,
        Func<RuntimeEvent, Task> onEvent,
        string dataDirectory)
    {
        _engine = engine;
        _models = models;
        _session = session;
        _apply = apply;
        _onEvent = onEvent;
        _dataDirectory = Path.GetFullPath(dataDirectory);
    }

    public bool TryStart(string threadId, string text, out string? error) =>
        TryStart(threadId, text, forceCompact: false, out error);

    public bool TryStart(string threadId, string text, bool forceCompact, out string? error)
    {
        error = null;
        var thread = _session().TryThreadOrNull(threadId);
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

        ModelSettings? model = null;
        ProviderResolution? resolution = null;
        var external = thread.Mode == "external";
        if ((!external || forceCompact)
            && !_models.TryResolveTurnModel(thread.ModelOrNull, external, out resolution, out model, out error))
        {
            return false;
        }

        var turnId = Guid.NewGuid().ToString("N");
        var started = AhpAction.NewTurnStarted(threadId, turnId, text);
        var reduced = Reducer.reduce(_session(), started);
        if (reduced.IsError)
        {
            error = reduced.ErrorValue.ToString();
            return false;
        }

        var pack = Modes.Resolve(thread.Mode);
        var workspace = string.IsNullOrWhiteSpace(thread.Workspace) ? pack.DefaultWorkspace : thread.Workspace;
        var rules = pack.Name is "coding" or "cowork" ? StaticRuleLoader.Load(_dataDirectory, workspace) : StaticRulesSnapshot.Empty;
        _apply(started);
        var workMode = string.Equals(thread.Mode, "coding", StringComparison.OrdinalIgnoreCase)
            ? WorkModes.Resolve(thread.WorkModeOrNull)
            : null;
        var approvalPolicy = ApprovalPolicies.Resolve(thread.ApprovalPolicyOrNull).Kind;
        var capabilities = external || resolution is null ? null :
            ChatClientFactory.ResolveCapabilities(resolution, thread.ModelOrNull);

        var thinkingOpt = thread.ThinkingLevelOrNull;
        int? contextOpt = thread.ContextWindowTokensOrNull.HasValue ? thread.ContextWindowTokensOrNull.Value : null;
        bool? fastOpt = thread.FastModeOrNull.HasValue ? thread.FastModeOrNull.Value : null;
        var modelOptions = thinkingOpt is not null || contextOpt is not null || fastOpt is not null
            ? new ModelOptions(thinkingOpt, contextOpt, fastOpt)
            : null;

        var approvals = CreateGate(thread, pack);
        var request = new TurnRequest(
            threadId,
            turnId,
            workspace,
            text,
            pack,
            ThreadHistory.FromCompleted(thread),
            forceCompact,
            McpFor(threadId),
            model,
            workMode,
            approvalPolicy,
            ApprovalJudge: null,
            ModelOptions: modelOptions,
            ModelCapabilities: capabilities)
        {
            Rules = rules,
            CreateCompactionClient = resolution is null ? null :
                ChatClientFactory.AuxiliaryClientFactory(resolution, resolution.Catalog.ModelRoutes.Compaction, threadId),
            CreateApprovalClient = resolution is null ? null :
                ChatClientFactory.AuxiliaryClientFactory(resolution, resolution.Catalog.ModelRoutes.Approval, threadId)
        };
        _active[threadId] = new TurnSession(_engine, request, approvals, _onEvent);
        return true;
    }

    public bool TryQueue(string threadId, string text, out string? error)
    {
        var thread = _session().TryThreadOrNull(threadId);
        if (thread is null)
        {
            error = "Thread not found.";
            return false;
        }

        if (thread.ActiveTurnOrNull is null)
        {
            return TryStart(threadId, text, out error);
        }

        var queued = AhpAction.NewThreadPromptQueued(threadId, text);
        var reduced = Reducer.reduce(_session(), queued);
        if (reduced.IsError)
        {
            error = Describe(reduced.ErrorValue);
            return false;
        }

        _apply(queued);
        error = null;
        return true;
    }

    public bool TrySteer(string threadId, string text, out string? error)
    {
        var turn = _session().TryThreadOrNull(threadId)?.ActiveTurnOrNull;
        if (turn is null || !_active.TryGetValue(threadId, out var live))
        {
            error = "No active turn.";
            return false;
        }

        var itemId = turn.Id + ":user:" + Guid.NewGuid().ToString("N");
        _apply(AhpAction.NewItemUpserted(threadId, turn.Id, Item.NewUserMessage(itemId, text)));
        live.PostSteer(text);
        error = null;
        return true;
    }

    public bool TryInterrupt(string threadId, out string? error)
    {
        if (_session().TryThreadOrNull(threadId)?.ActiveTurnOrNull is null || !_active.TryGetValue(threadId, out var live))
        {
            error = "No active turn.";
            return false;
        }

        ClearQueue(threadId);
        live.Cancel();
        error = null;
        return true;
    }

    public bool TryStop(string threadId, out string? error)
    {
        if (_session().TryThreadOrNull(threadId)?.ActiveTurnOrNull is null || !_active.TryGetValue(threadId, out var live))
        {
            error = "No active turn.";
            return false;
        }

        live.Cancel();
        error = null;
        return true;
    }

    public bool TryResolve(string threadId, string approvalId, Janus.Runtime.ApprovalDecision decision, Action<string> discard)
    {
        var turn = _session().TryThreadOrNull(threadId)?.ActiveTurnOrNull;
        if (turn is null)
        {
            discard(approvalId);
            return false;
        }

        if (!_active.TryGetValue(threadId, out var live) || !live.Approvals.TryResolve(approvalId, decision))
        {
            discard(approvalId);
            return false;
        }

        _apply(AhpAction.NewApprovalResolved(threadId, turn.Id, approvalId, ActionMapper.ToAhp(decision)));
        return true;
    }

    public void HandleRuntimeEvent(RuntimeEvent ev)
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

        var result = Reducer.reduce(_session(), action);
        if (!result.IsError)
        {
            _apply(action);
        }

        if ((ev is TurnCompletedEvent or TurnFailedEvent or TurnAbortedEvent)
            && _active.TryGetValue(ev.ThreadId, out var ended)
            && ended.Request.TurnId == ev.TurnId)
        {
            _active.Remove(ev.ThreadId);
            if (ev is TurnCompletedEvent or TurnFailedEvent or TurnAbortedEvent)
            {
                ConsumeQueue(ev.ThreadId);
            }
        }
    }

    /// <summary>Remove thread MCP clients from the map. Caller disposes outside the Host gate.</summary>
    public IReadOnlyList<IMcpClient> TakeMcp(string threadId)
    {
        if (!_threadMcp.Remove(threadId, out var clients)) return [];
        foreach (var client in clients) client.Revoke();
        return clients;
    }

    public bool HasMcp(string threadId, string name) =>
        _threadMcp.TryGetValue(threadId, out var clients) && clients.Any(client => client.ServerName == name);

    /// <summary>Attach, replacing same-name clients. Caller disposes the returned list outside the Host gate.</summary>
    public IReadOnlyList<IMcpClient> AttachReplacing(string threadId, RevocableMcpClient client)
    {
        if (!_threadMcp.TryGetValue(threadId, out var clients))
        {
            _threadMcp[threadId] = [client];
            return [];
        }

        var replaced = new List<IMcpClient>();
        var remaining = new List<RevocableMcpClient>();
        foreach (var existing in clients)
        {
            if (existing.ServerName == client.ServerName)
            {
                existing.Revoke();
                replaced.Add(existing);
            }
            else
            {
                remaining.Add(existing);
            }
        }

        remaining.Add(client);
        _threadMcp[threadId] = remaining;
        return replaced;
    }

    /// <summary>Detach by server name. Caller disposes the returned list outside the Host gate.</summary>
    public IReadOnlyList<IMcpClient> DetachByName(string threadId, string name)
    {
        if (!_threadMcp.TryGetValue(threadId, out var clients))
        {
            return [];
        }

        var detached = new List<IMcpClient>();
        var remaining = new List<RevocableMcpClient>();
        foreach (var client in clients)
        {
            if (client.ServerName == name)
            {
                client.Revoke();
                detached.Add(client);
            }
            else
            {
                remaining.Add(client);
            }
        }

        if (remaining.Count == 0)
        {
            _threadMcp.Remove(threadId);
        }
        else
        {
            _threadMcp[threadId] = remaining;
        }

        return detached;
    }

    public IReadOnlyList<IMcpClient> TakeAllMcp()
    {
        if (_threadMcp.Count == 0)
        {
            return [];
        }

        var all = new List<IMcpClient>();
        foreach (var clients in _threadMcp.Values)
        {
            foreach (var client in clients) client.Revoke();
            all.AddRange(clients);
        }

        _threadMcp.Clear();
        return all;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var session in _active.Values.ToArray())
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }

        _active.Clear();
        foreach (var client in TakeAllMcp())
        {
            await client.DisposeAsync().ConfigureAwait(false);
        }

        if (_engine is IAsyncDisposable disposable)
        {
            await disposable.DisposeAsync().ConfigureAwait(false);
        }
    }

    private IReadOnlyList<IMcpClient> McpFor(string threadId) =>
        _threadMcp.TryGetValue(threadId, out var clients) ? clients : [];

    public void ClearQueue(string threadId)
    {
        if (_session().TryThreadOrNull(threadId) is null)
        {
            return;
        }

        _apply(AhpAction.NewThreadPromptCleared(threadId));
    }

    public void DropQueue(string threadId)
    {
        if (_session().TryThreadOrNull(threadId) is null)
        {
            return;
        }

        _apply(AhpAction.NewThreadPromptConsumed(threadId));
    }

    public void RevokeGrant(string threadId, string kindName)
    {
        if (!_active.TryGetValue(threadId, out var live))
        {
            return;
        }

        if (Enum.TryParse<ApprovalKind>(kindName, out var kind))
        {
            live.Approvals.Revoke(threadId, kind);
        }
    }

    private void ConsumeQueue(string threadId)
    {
        while (_session().TryThreadOrNull(threadId)?.QueuedTextOrNull is { Length: > 0 } queued)
        {
            _apply(AhpAction.NewThreadPromptConsumed(threadId));
            if (TryStart(threadId, queued, out var error))
            {
                return;
            }

            var turnId = Guid.NewGuid().ToString("N");
            _apply(AhpAction.NewTurnStarted(threadId, turnId, queued));
            _apply(AhpAction.NewTurnFailed(threadId, turnId, error ?? "Could not start queued turn."));
        }
    }

    private static ApprovalGate CreateGate(AhpThread thread, IMode mode)
    {
        var approvals = new ApprovalGate();
        foreach (var kind in mode.DefaultGrants)
        {
            approvals.Grant(thread.Id, kind);
        }

        foreach (var kindName in ThreadGrants.live(thread))
        {
            if (Enum.TryParse<ApprovalKind>(kindName, out var kind))
            {
                approvals.Grant(thread.Id, kind);
            }
        }

        return approvals;
    }

    private static string Describe(ReduceError error) => error switch
    {
        ReduceError.TurnAlreadyActive => "A turn is already in progress.",
        ReduceError.ThreadNotFound => "Thread not found.",
        ReduceError.TurnNotFound => "Turn not found.",
        ReduceError.CannotRollbackPastStart => "Cannot rollback past the start of the thread.",
        _ => error.ToString()
    };
}
