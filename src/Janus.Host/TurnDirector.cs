using System.Diagnostics;
using Janus.Ahp;
using Janus.Runtime;
using Microsoft.FSharp.Core;
using AhpAction = Janus.Ahp.Action;
using AhpThread = Janus.Ahp.Thread;

namespace Janus.Host;

internal sealed class TurnDirector : IAsyncDisposable
{
    private sealed record ForwardedApproval(string ChildThreadId, string ChildTurnId, string ParentThreadId, string ParentTurnId, ApprovalKind Kind);
    private sealed record SubagentEntry(string ChildThreadId, string ParentThreadId, string ParentTurnId, string Role, string? TaskId, Stopwatch Watch);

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
    private readonly SemaphoreSlim? _hostGate;
    private readonly Dictionary<string, TurnSession> _active = new();
    private readonly Dictionary<string, List<SubagentEntry>> _subagentsByParentTurn = new();
    private readonly Dictionary<string, ForwardedApproval> _forwardedApprovals = new();

    public TurnDirector(
        ITurnEngine engine,
        HostModelCatalog models,
        Func<Session> session,
        Action<AhpAction> apply,
        Func<RuntimeEvent, Task> onEvent,
        string dataDirectory,
        ScopedMcpRegistry scopedMcp,
        HookRegistry hooks,
        PluginCatalog plugins,
        SemaphoreSlim? hostGate = null)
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
        _hostGate = hostGate;
    }

    public bool TryStart(string threadId, string text, out string? error) =>
        TryStart(threadId, text, forceCompact: false, subagentDepth: 0, out error);

    public bool TryStart(string threadId, string text, bool forceCompact, out string? error) =>
        TryStart(threadId, text, forceCompact, subagentDepth: 0, out error);

    internal bool TryStart(string threadId, string text, bool forceCompact, int subagentDepth, out string? error)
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
        var (initialTaskTitle, initialTasks) = LatestTaskBoard(thread);
        var harnessSettings = HarnessRuntimeSettings.FromEnvironment();
        ISubagentOrchestrator? subagents = !external && _hostGate is not null && subagentDepth < harnessSettings.MaxSubagentDepth
            ? new HostSubagentOrchestrator(this, _hostGate, threadId, turnId, subagentDepth)
            : null;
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
                ChatClientFactory.AuxiliaryClientFactory(resolution, resolution.Catalog.ModelRoutes.Approval, threadId),
            InitialTaskTitle = initialTaskTitle,
            InitialTasks = initialTasks,
            Subagents = subagents,
            SubagentDepth = subagentDepth
        };
        var liveTurn = new TurnSession(_engine, request, approvals, _onEvent);
        _active[threadId] = liveTurn;
        _ = ReleaseMcpAsync(liveTurn, scoped);
        return true;
    }

    private static (string? Title, IReadOnlyList<PlanStepState>? Steps) LatestTaskBoard(AhpThread thread)
    {
        for (var i = thread.Turns.Length - 1; i >= 0; i--)
        {
            var turn = thread.Turns[i];
            if (!turn.Status.IsCompleted) continue;
            for (var j = turn.Items.Length - 1; j >= 0; j--)
            {
                if (turn.Items[j] is Item.Plan plan && plan.steps.Length > 0)
                {
                    var steps = plan.steps.Select(step => new PlanStepState(
                        step.Id,
                        step.Label,
                        FromAhp(step.Status),
                        step.BlockedBy.Length > 0 ? step.BlockedBy.ToArray() : null,
                        step.OwnerOrNull,
                        step.NoteOrNull)).ToArray();
                    return (plan.title, steps);
                }
            }
        }

        return (null, null);
    }

    private static Janus.Runtime.PlanStepStatus FromAhp(Janus.Ahp.PlanStepStatus status) =>
        status.IsInProgress ? Janus.Runtime.PlanStepStatus.InProgress :
        status.IsCompleted ? Janus.Runtime.PlanStepStatus.Completed :
        status.IsBlocked ? Janus.Runtime.PlanStepStatus.Blocked :
        status.IsFailed ? Janus.Runtime.PlanStepStatus.Failed :
        Janus.Runtime.PlanStepStatus.Pending;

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
        if (_session().TryThreadOrNull(threadId)?.ActiveTurnOrNull is not { } turn || !_active.TryGetValue(threadId, out var live))
        {
            error = "No active turn.";
            return false;
        }

        ClearQueue(threadId);
        CancelChildrenForParentTurn(turn.Id);
        live.Cancel();
        error = null;
        return true;
    }

    public bool TryStop(string threadId, out string? error)
    {
        if (_session().TryThreadOrNull(threadId)?.ActiveTurnOrNull is not { } turn || !_active.TryGetValue(threadId, out var live))
        {
            error = "No active turn.";
            return false;
        }

        CancelChildrenForParentTurn(turn.Id);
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

        if (_forwardedApprovals.TryGetValue(approvalId, out var forwarded)
            && string.Equals(forwarded.ParentThreadId, threadId, StringComparison.Ordinal))
        {
            _forwardedApprovals.Remove(approvalId);
            if (!_active.TryGetValue(forwarded.ChildThreadId, out var childLive)
                || !childLive.Approvals.TryResolve(approvalId, decision))
            {
                discard(approvalId);
                return false;
            }

            if (decision == Janus.Runtime.ApprovalDecision.AcceptForSession
                && _active.TryGetValue(threadId, out var parentLive))
            {
                parentLive.Approvals.Grant(threadId, forwarded.Kind);
            }

            var ahpDecision = ActionMapper.ToAhp(decision);
            _apply(AhpAction.NewApprovalResolved(forwarded.ChildThreadId, forwarded.ChildTurnId, approvalId, ahpDecision));
            _apply(AhpAction.NewApprovalResolved(threadId, turn.Id, approvalId, ahpDecision));
            return true;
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

        if (ev is ApprovalRequestedEvent req)
        {
            ForwardChildApprovalToParent(req);
        }

        if ((ev is TurnCompletedEvent or TurnFailedEvent or TurnAbortedEvent)
            && _active.TryGetValue(ev.ThreadId, out var ended)
            && ended.Request.TurnId == ev.TurnId)
        {
            _active.Remove(ev.ThreadId);
            CancelChildrenForParentTurn(ev.TurnId);
            DiscardForwardedApprovalsForChild(ev.ThreadId, ev.TurnId);
            ConsumeQueue(ev.ThreadId);
        }
    }

    internal bool TrySpawnSubagent(
        string parentThreadId,
        string parentTurnId,
        int parentDepth,
        SubagentSpec spec,
        out SubagentStatus? status,
        out string? error)
    {
        status = null;
        var parent = _session().TryThreadOrNull(parentThreadId);
        if (parent is null || parent.ActiveTurnOrNull?.Id != parentTurnId)
        {
            error = "Parent turn is no longer active.";
            return false;
        }

        var settings = HarnessRuntimeSettings.FromEnvironment();
        if (parentDepth >= settings.MaxSubagentDepth)
        {
            error = $"Max subagent recursion depth ({settings.MaxSubagentDepth}) reached.";
            return false;
        }

        if (!_subagentsByParentTurn.TryGetValue(parentTurnId, out var children))
        {
            children = [];
            _subagentsByParentTurn[parentTurnId] = children;
        }

        var runningCount = children.Count(c => _active.ContainsKey(c.ChildThreadId));
        if (runningCount >= settings.MaxConcurrentSubagents)
        {
            error = $"Max concurrent subagents ({settings.MaxConcurrentSubagents}) reached for this turn.";
            return false;
        }

        var role = HostSubagentOrchestrator.NormalizeRole(spec.Role);
        var childWorkMode = HostSubagentOrchestrator.ResolveChildWorkMode(parent, spec, out var childMode);
        var childId = "sub-" + Guid.NewGuid().ToString("N")[..12];
        var title = string.IsNullOrWhiteSpace(spec.TaskId)
            ? $"Subagent · {role}"
            : $"Subagent · {role} ({spec.TaskId.Trim()})";
        var parentRef = new SubagentRef(
            parentThreadId,
            parentTurnId,
            string.IsNullOrWhiteSpace(spec.TaskId) ? FSharpOption<string>.None : FSharpOption<string>.Some(spec.TaskId.Trim()),
            role);

        _apply(AhpAction.NewSubagentThreadCreated(childId, title, parent.Workspace, childMode, parentRef));
        if (string.Equals(childMode, "coding", StringComparison.OrdinalIgnoreCase))
        {
            _apply(AhpAction.NewThreadWorkModeSet(childId, FSharpOption<string>.Some(childWorkMode.Id)));
        }

        if (!string.IsNullOrWhiteSpace(parent.ApprovalPolicyOrNull))
        {
            _apply(AhpAction.NewThreadApprovalPolicySet(childId, FSharpOption<string>.Some(parent.ApprovalPolicyOrNull)));
        }

        var childModel = ResolveSubagentModel(parent, spec.ModelTier);
        if (!string.IsNullOrWhiteSpace(childModel))
        {
            _apply(AhpAction.NewThreadModelSet(childId, FSharpOption<string>.Some(childModel)));
        }

        if (parent.ThinkingLevelOrNull is not null || parent.ContextWindowTokensOrNull.HasValue || parent.FastModeOrNull.HasValue)
        {
            _apply(AhpAction.NewThreadModelOptionsSet(childId, parent.ThinkingLevel, parent.ContextWindowTokens, parent.FastMode));
        }

        var childPrompt = HostSubagentOrchestrator.BuildChildPrompt(spec);
        if (!TryStart(childId, childPrompt, forceCompact: false, subagentDepth: parentDepth + 1, out error))
        {
            return false;
        }

        if (_active.TryGetValue(parentThreadId, out var parentLive) && _active.TryGetValue(childId, out var childLive))
        {
            foreach (var kind in Enum.GetValues<ApprovalKind>())
            {
                if (parentLive.Approvals.IsGranted(parentThreadId, kind))
                {
                    childLive.Approvals.Grant(childId, kind);
                }
            }
        }

        var watch = Stopwatch.StartNew();
        var entry = new SubagentEntry(childId, parentThreadId, parentTurnId, role, parentRef.TaskIdOrNull, watch);
        children.Add(entry);
        status = HostSubagentOrchestrator.ProjectStatus(_session().TryThreadOrNull(childId), childId, role, parentRef.TaskIdOrNull, watch);
        error = null;
        return true;
    }

    internal List<Task> GetSubagentCompletionTasks(string parentThreadId, string parentTurnId, IReadOnlyList<string> subagentIds)
    {
        var tasks = new List<Task>();
        if (!_subagentsByParentTurn.TryGetValue(parentTurnId, out var children))
        {
            return tasks;
        }

        var owned = new HashSet<string>(children.Select(c => c.ChildThreadId), StringComparer.Ordinal);
        foreach (var rawId in subagentIds)
        {
            var id = rawId?.Trim();
            if (string.IsNullOrEmpty(id) || !owned.Contains(id)) continue;
            if (_active.TryGetValue(id, out var live))
            {
                tasks.Add(live.Completion);
            }
        }

        return tasks;
    }

    internal IReadOnlyList<SubagentStatus> ReadSubagentStatuses(string parentThreadId, string parentTurnId, IReadOnlyList<string> subagentIds)
    {
        var byId = _subagentsByParentTurn.TryGetValue(parentTurnId, out var children)
            ? children.ToDictionary(c => c.ChildThreadId, StringComparer.Ordinal)
            : new Dictionary<string, SubagentEntry>(StringComparer.Ordinal);
        var session = _session();
        var results = new List<SubagentStatus>();
        foreach (var rawId in subagentIds)
        {
            var id = rawId?.Trim() ?? string.Empty;
            if (byId.TryGetValue(id, out var entry))
            {
                results.Add(HostSubagentOrchestrator.ProjectStatus(session.TryThreadOrNull(id), id, entry.Role, entry.TaskId, entry.Watch));
            }
            else
            {
                results.Add(new SubagentStatus(id, "unknown", null, "not_found", "Subagent not found for this turn.", 0, 0));
            }
        }

        return results;
    }

    internal IReadOnlyList<SubagentStatus> ListSubagents(string parentThreadId, string parentTurnId)
    {
        if (!_subagentsByParentTurn.TryGetValue(parentTurnId, out var children))
        {
            return [];
        }

        var session = _session();
        return children
            .Select(c => HostSubagentOrchestrator.ProjectStatus(session.TryThreadOrNull(c.ChildThreadId), c.ChildThreadId, c.Role, c.TaskId, c.Watch))
            .ToArray();
    }

    internal bool TrySteerSubagent(string parentThreadId, string parentTurnId, string subagentId, string message, out SubagentStatus? status, out string? error)
    {
        status = null;
        if (!_subagentsByParentTurn.TryGetValue(parentTurnId, out var children)
            || children.FirstOrDefault(c => string.Equals(c.ChildThreadId, subagentId, StringComparison.Ordinal)) is not { } entry)
        {
            error = $"Subagent '{subagentId}' not found for this turn.";
            return false;
        }

        if (!TrySteer(subagentId, message, out error))
        {
            return false;
        }

        status = HostSubagentOrchestrator.ProjectStatus(_session().TryThreadOrNull(subagentId), subagentId, entry.Role, entry.TaskId, entry.Watch);
        return true;
    }

    internal bool TryCancelSubagent(string parentThreadId, string parentTurnId, string subagentId, out string? error)
    {
        if (!_subagentsByParentTurn.TryGetValue(parentTurnId, out var children)
            || !children.Any(c => string.Equals(c.ChildThreadId, subagentId, StringComparison.Ordinal)))
        {
            error = $"Subagent '{subagentId}' not found for this turn.";
            return false;
        }

        if (_active.TryGetValue(subagentId, out var live))
        {
            live.Cancel();
        }

        error = null;
        return true;
    }

    private string? ResolveSubagentModel(AhpThread parent, string? modelTier)
    {
        if (string.Equals(modelTier, "fast", StringComparison.OrdinalIgnoreCase)
            && _models.TryGetCatalog(out var catalog, out _)
            && !string.IsNullOrWhiteSpace(catalog.Routes?.Compaction))
        {
            return catalog.Routes.Compaction;
        }

        return parent.ModelOrNull;
    }

    private void ForwardChildApprovalToParent(ApprovalRequestedEvent requested)
    {
        var child = _session().TryThreadOrNull(requested.ThreadId);
        if (child?.ParentOrNull is not { } parentRef)
        {
            return;
        }

        var parent = _session().TryThreadOrNull(parentRef.ParentThreadId);
        if (parent?.ActiveTurnOrNull?.Id != parentRef.ParentTurnId)
        {
            return;
        }

        _forwardedApprovals[requested.ApprovalId] = new ForwardedApproval(
            requested.ThreadId,
            requested.TurnId,
            parentRef.ParentThreadId,
            parentRef.ParentTurnId,
            requested.Kind);

        var forwardedItem = Item.NewApproval(
            "sub:" + requested.ItemId,
            requested.ApprovalId,
            requested.Kind.ToString(),
            $"[Subagent: {parentRef.Role}] {requested.Summary}",
            ApprovalStatus.Pending);
        var action = AhpAction.NewItemUpserted(parentRef.ParentThreadId, parentRef.ParentTurnId, forwardedItem);
        var reduced = Reducer.reduce(_session(), action);
        if (!reduced.IsError)
        {
            _apply(action);
        }
    }

    private void DiscardForwardedApprovalsForChild(string childThreadId, string childTurnId)
    {
        var stale = _forwardedApprovals
            .Where(kv => string.Equals(kv.Value.ChildThreadId, childThreadId, StringComparison.Ordinal)
                      && string.Equals(kv.Value.ChildTurnId, childTurnId, StringComparison.Ordinal))
            .ToArray();
        foreach (var (approvalId, fwd) in stale)
        {
            _forwardedApprovals.Remove(approvalId);
            var discardAction = AhpAction.NewApprovalDiscarded(fwd.ParentThreadId, fwd.ParentTurnId, approvalId);
            var reduced = Reducer.reduce(_session(), discardAction);
            if (!reduced.IsError)
            {
                _apply(discardAction);
            }
        }
    }

    private void CancelChildrenForParentTurn(string parentTurnId)
    {
        if (!_subagentsByParentTurn.TryGetValue(parentTurnId, out var children))
        {
            return;
        }

        foreach (var entry in children)
        {
            if (_active.TryGetValue(entry.ChildThreadId, out var childLive))
            {
                childLive.Cancel();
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
