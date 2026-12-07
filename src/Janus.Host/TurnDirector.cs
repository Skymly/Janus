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
    private readonly ScopedMcpRegistry _scopedMcp;
    private readonly KnowledgeCatalog _knowledge;
    private readonly HookRegistry _hooks;
    private readonly PluginCatalog _plugins;
    private readonly Dictionary<string, TurnSession> _active = new();

    public TurnDirector(
        ITurnEngine engine,
        HostModelCatalog models,
        Func<Session> session,
        Action<AhpAction> apply,
        Func<RuntimeEvent, Task> onEvent,
        string dataDirectory,
        ScopedMcpRegistry scopedMcp,
        HookRegistry hooks,
        PluginCatalog plugins)
    {
        _engine = engine;
        _models = models;
        _session = session;
        _apply = apply;
        _onEvent = onEvent;
        _dataDirectory = Path.GetFullPath(dataDirectory);
        _scopedMcp = scopedMcp;
        _knowledge = new KnowledgeCatalog(_dataDirectory);
        _hooks = hooks;
        _plugins = plugins;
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
        var plugins = _plugins.Active(workspace);
        var rules = pack.Name is "coding" or "cowork" ? StaticRuleLoader.Load(_dataDirectory, workspace, plugins: plugins) : StaticRulesSnapshot.Empty;
        var workMode = string.Equals(thread.Mode, "coding", StringComparison.OrdinalIgnoreCase)
            ? WorkModes.Resolve(thread.WorkModeOrNull)
            : null;
        var (_, knowledge) = _knowledge.Build(workspace, pack.Name, workMode?.Id, plugins);
        if (!external && SkillCommand.TryRead(text, out var skill))
        {
            try
            {
                if (skill is null || knowledge.Access is null) throw new InvalidOperationException("Use /skill <qualified-id or name> [prompt] with an available Skill.");
                knowledge = knowledge with { RequestedSkill = knowledge.Access.LoadSkill(skill).Id };
            }
            catch (InvalidOperationException ex) { error = ex.Message; return false; }
        }
        knowledge = knowledge with { Hooks = _hooks.Snapshot(thread, workspace, plugins) };
        _apply(started);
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
        var scoped = _scopedMcp.Snapshot(thread, plugins);
        var request = new TurnRequest(
            threadId,
            turnId,
            workspace,
            text,
            pack,
            ThreadHistory.FromCompleted(thread),
            forceCompact,
            scoped,
            model,
            workMode,
            approvalPolicy,
            ApprovalJudge: null,
            ModelOptions: modelOptions,
            ModelCapabilities: capabilities)
        {
            Rules = rules,
            Customizations = knowledge,
            HostManagesMcp = true,
            CreateCompactionClient = resolution is null ? null :
                ChatClientFactory.AuxiliaryClientFactory(resolution, resolution.Catalog.ModelRoutes.Compaction, threadId),
            CreateApprovalClient = resolution is null ? null :
                ChatClientFactory.AuxiliaryClientFactory(resolution, resolution.Catalog.ModelRoutes.Approval, threadId)
        };
        var liveTurn = new TurnSession(_engine, request, approvals, _onEvent);
        _active[threadId] = liveTurn;
        _ = ReleaseMcpAsync(liveTurn, scoped);
        return true;
    }

    private static async Task ReleaseMcpAsync(TurnSession turn, IReadOnlyList<IMcpClient> scoped)
    {
        try { await turn.Completion.ConfigureAwait(false); }
        finally
        {
            foreach (var client in scoped) await client.DisposeAsync().ConfigureAwait(false);
        }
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

        if (live.Request.Customizations.Access is { } access && SkillCommand.TryRead(text, out var skill))
        {
            try
            {
                if (skill is null) throw new InvalidOperationException("Use /skill <qualified-id or name> [prompt].");
                access.LoadSkill(skill);
            }
            catch (InvalidOperationException ex) { error = ex.Message; return false; }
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

    public async ValueTask DisposeAsync()
    {
        foreach (var session in _active.Values.ToArray())
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }

        _active.Clear();
        if (_engine is IAsyncDisposable disposable)
        {
            await disposable.DisposeAsync().ConfigureAwait(false);
        }
    }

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
