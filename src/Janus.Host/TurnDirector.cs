using System.Diagnostics;
using Janus.Ahp;
using Janus.Protocols.Worker;
using Janus.Runtime;
using Microsoft.FSharp.Core;
using AhpAction = Janus.Ahp.Action;
using AhpCommandStatus = Janus.Ahp.CommandStatus;

namespace Janus.Host;

internal sealed class TurnDirector : IAsyncDisposable
{
    private sealed record ForwardedApproval(string ChildSessionId, string ChildTurnId, string ParentSessionId, string ParentTurnId, ApprovalKind Kind);
    private sealed class SubagentEntry(
        string childSessionId,
        string parentSessionId,
        string parentTurnId,
        string role,
        string? taskId,
        string childPrompt,
        int parentDepth,
        IReadOnlyList<string>? canonicalWritablePaths,
        IReadOnlyList<string>? relativeWritablePaths)
    {
        public string ChildSessionId { get; } = childSessionId;
        public string ParentSessionId { get; } = parentSessionId;
        public string ParentTurnId { get; } = parentTurnId;
        public string Role { get; } = role;
        public string? TaskId { get; } = taskId;
        public string ChildPrompt { get; } = childPrompt;
        public int ParentDepth { get; } = parentDepth;
        public IReadOnlyList<string>? CanonicalWritablePaths { get; } = canonicalWritablePaths;
        public IReadOnlyList<string>? RelativeWritablePaths { get; } = relativeWritablePaths;
        public Stopwatch Watch { get; } = new();
        public TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Started { get; set; }
        public bool Finished { get; set; }
        public bool CancelledBeforeStart { get; set; }
    }

    private readonly WorkspaceReviews _reviews;
    private readonly ITurnEngine _engine;
    private readonly HostModelCatalog _models;
    private readonly Func<HostState> _hostState;
    private readonly Action<AhpAction> _apply;
    private readonly Func<ExecutionIdentity, RuntimeEvent, Task> _onEvent;
    private long _epoch;
    private readonly WorkerSupervisor? _workers;
    internal WorkerObservation[] Workers => _workers?.Snapshot() ?? [];
    internal bool UsesWorkers => _workers != null;
    internal Dictionary<string, IConnectionObservation[]> ActiveConnections() =>
        _active.ToDictionary(pair => pair.Key, pair => pair.Value.Request.Extra.OfType<IConnectionObservation>().ToArray());
    internal Task<bool>? Restart(Session session, long expected) =>
        _workers?.Restart(session.Id, expected, ++_epoch, session.Mode);
    internal GatewayDiagnostics Diagnostics { get; }
    private readonly string _dataDirectory;
    private readonly ScopedMcpRegistry _scopedMcp;
    private readonly KnowledgeCatalog _knowledge;
    private readonly HookRegistry _hooks;
    private readonly PluginCatalog _plugins;
    private readonly SemaphoreSlim? _hostGate;
    private readonly HarnessRuntimeSettings? _harnessSettings;
    private readonly Dictionary<string, ISessionExecutor> _active = new();
    private ISessionExecutor[]? _closing;
    // The reducer owns queue order and descriptions. These are volatile receipts
    // and payloads only. Two submissions can have identical descriptions.
    private readonly List<(string SessionId, string InputId, QueuedInput Input)> _queuedInputs = [];
    private readonly Dictionary<string, (PromptSource Source, CancellationTokenRegistration Closed)> _imageSenders = [];

    private sealed class QueuedInput
    {
        internal readonly PromptSource Source;
        internal readonly Guid Request;
        internal readonly bool HasImages;
        private readonly CancellationTokenRegistration _closed;
        private ImagePrompt? _images;

        internal QueuedInput(PromptSource source, Guid request, ImagePrompt? images)
        {
            Source = source;
            Request = request;
            HasImages = images != null;
            _images = images;
            // On disconnect release the data immediately. Retain an empty slot
            // until consumed so the next request cannot inherit this position.
            if (HasImages) _closed = source.Closed.Register(() => Interlocked.Exchange(ref _images, null));
        }

        internal ImagePrompt? Take()
        {
            _closed.Unregister();
            return Interlocked.Exchange(ref _images, null);
        }

        internal void Drop()
        {
            Take();
            Source.Bind(Request, null);
        }
    }
    private readonly Dictionary<string, List<SubagentEntry>> _subagentsByParentTurn = new();
    private readonly Dictionary<string, SubagentEntry> _subagentsByChildSessionId = new(StringComparer.Ordinal);
    internal int TrackedSubagentCount => _subagentsByParentTurn.Count + _subagentsByChildSessionId.Count;
    private readonly Dictionary<string, ForwardedApproval> _forwardedApprovals = new();

    public TurnDirector(
        WorkspaceReviews reviews,
        ITurnEngine engine,
        HostModelCatalog models,
        Func<HostState> hostState,
        Action<AhpAction> apply,
        Func<ExecutionIdentity, RuntimeEvent, Task> onEvent,
        string dataDirectory,
        ScopedMcpRegistry scopedMcp,
        HookRegistry hooks,
        PluginCatalog plugins,
        SemaphoreSlim? hostGate = null,
        HarnessRuntimeSettings? harnessSettings = null)
    {
        _reviews = reviews;
        _engine = engine;
        if (engine is CompositeTurnEngine { IsolateSessions: true } composite)
            _workers = new WorkerSupervisor(composite);
        _models = models;
        _hostState = hostState;
        Diagnostics = new GatewayDiagnostics(hostState, scopedMcp, () => Workers);
        _apply = apply;
        _onEvent = onEvent;
        _dataDirectory = Path.GetFullPath(dataDirectory);
        _scopedMcp = scopedMcp;
        _knowledge = new KnowledgeCatalog(_dataDirectory);
        _hooks = hooks;
        _plugins = plugins;
        _hostGate = hostGate;
        _harnessSettings = harnessSettings;
    }

    private HarnessRuntimeSettings EffectiveHarnessSettings =>
        _harnessSettings ?? HarnessRuntimeSettings.FromEnvironment();

    internal int MaxConcurrentSubagents => Math.Max(1, EffectiveHarnessSettings.MaxConcurrentSubagents);
    internal bool SupportsImagePrompts => _models.HasImageModel(_engine);

    public bool TryStart(string sessionId, string text, out string? error) =>
        TryStart(sessionId, text, forceCompact: false, subagentDepth: 0, allowedWritePaths: null, out error);

    public bool TryStart(string sessionId, string text, bool forceCompact, out string? error) =>
        TryStart(sessionId, text, forceCompact, subagentDepth: 0, allowedWritePaths: null, out error);

    public bool TryRecover(string sessionId, string expectedTurnId, bool retry, out string? error)
    {
        var session = _hostState().TrySessionOrNull(sessionId);
        if (session != null && GoalProgress.current(session).Attempts.Any(t => GoalProgress.intent(t) == ImagePrompt.Intent))
        {
            error = "本轮图片输入未保存，请重新附加图片和提示后发送。";
            return false;
        }
        if (session is null || session.ActiveTurnOrNull is not null ||
            session.Turns.LastOrDefault()?.Id != expectedTurnId || session.ParentOrNull is not null ||
            TurnRecovery.From(session, retry) is not { } recovery)
        {
            error = "对话已更新或没有可恢复的轮次，请检查当前任务。";
            return false;
        }

        return TryStart(sessionId, recovery.Input, false, 0, null, out error, recovery);
    }

    private sealed record TurnRoute(ProviderResolution? Resolution, ModelSettings? Model, ModelCapabilities? Capabilities,
        ModelOptions? Options, string? ImageVariant);

    private TurnRoute? ResolveRoute(Session session, bool forceCompact, bool images, out string? error)
    {
        error = null;
        if (images && session.ParentOrNull != null)
        {
            // A child inherits its workspace permissions and forwards approvals
            // to the parent. It cannot also consent on behalf of a new sender.
            error = "Subagent Threads cannot receive image prompts directly.";
            return null;
        }
        var external = session.Mode == "external";
        ModelSettings? model = null;
        ProviderResolution? resolution = null;
        if ((!external || forceCompact) &&
            !_models.TryResolveTurnModel(session.ModelOrNull, external, out resolution, out model, out error))
            return null;

        var capabilities = external || resolution is null || model is null ? null :
            ChatClientFactory.TurnCapabilities(resolution, model);
        var thinking = session.ThinkingLevelOrNull;
        int? context = session.ContextWindowTokensOrNull.HasValue ? session.ContextWindowTokensOrNull.Value : null;
        bool? fast = session.FastModeOrNull.HasValue ? session.FastModeOrNull.Value : null;
        var options = thinking != null || context != null || fast != null ? new ModelOptions(thinking, context, fast) : null;
        var variant = capabilities == null ? null : ModelCapabilityRegistry.ResolveEffective(options, capabilities).FastModelId;
        var imageVariant = variant is { Length: > 0 } && model != null && resolution != null &&
            ChatClientFactory.TurnCapabilities(resolution, model, variant).ImageInput
            ? variant : null;
        if (images && (external || model == null || !_engine.SupportsImageInput(model, variant ?? model.Model) ||
            (variant != null && variant != model.Model ? imageVariant == null : capabilities?.ImageInput != true)))
        {
            error = "The selected model or mode does not support image input.";
            return null;
        }
        return new(resolution, model, capabilities, options, imageVariant);
    }

    internal bool TryStart(
        string sessionId,
        string text,
        bool forceCompact,
        int subagentDepth,
        IReadOnlyList<string>? allowedWritePaths,
        out string? error,
        TurnRecovery? recovery = null,
        ImagePrompt? images = null,
        PromptSource? source = null,
        Guid requestId = default,
        AhpAction? submission = null,
        string? inputId = null,
        Action<string, string?>? baseline = null)
    {
        if (_closing != null) { error = "Host is closing."; return false; }
        error = null;
        var session = _hostState().TrySessionOrNull(sessionId);
        if (session is null)
        {
            error = "Thread not found.";
            return false;
        }

        if (session.ActiveTurnOrNull != null)
        {
            error = "A turn is already in progress.";
            return false;
        }

        var external = session.Mode == "external";
        var route = ResolveRoute(session, forceCompact, images != null, out error);
        if (route == null) return false;
        var (resolution, model, capabilities, modelOptions, imageVariant) = route;

        var turnId = Guid.NewGuid().ToString("N");
        var intent = images != null ? ImagePrompt.Intent :
            recovery?.Intent ?? (forceCompact ? "compact" : "new");
        var started = ActionMapper.StartTurn(sessionId, turnId, text, intent, inputId);
        // For an idle queue submission validate against the proposed state before committing either frame.
        var proposed = _hostState();
        if (submission != null)
        {
            var accepted = Reducer.reduce(proposed, submission);
            if (accepted.IsError) { error = accepted.ErrorValue.ToString(); return false; }
            proposed = accepted.ResultValue;
        }
        var reduced = Reducer.reduce(proposed, started);
        if (reduced.IsError)
        {
            error = reduced.ErrorValue.ToString();
            return false;
        }

        var pack = Modes.Resolve(session.Mode);
        var workspace = WorkspacePath.Resolve(_dataDirectory, session.Mode, session.Workspace);
        var plugins = _plugins.Active(workspace);
        var rules = pack.Name is "coding" or "cowork" ? StaticRuleLoader.Load(_dataDirectory, workspace, plugins: plugins) : StaticRulesSnapshot.Empty;
        var workMode = string.Equals(session.Mode, "coding", StringComparison.OrdinalIgnoreCase)
            ? WorkModes.Resolve(session.WorkModeOrNull)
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
        knowledge = knowledge with { Hooks = _hooks.Snapshot(session, workspace, plugins) };
        if (session.Mode == "coding" && session.ParentOrNull is null && session.Turns.IsEmpty)
            (baseline ?? _reviews.Prepare(workspace))(sessionId, turnId);
        if (submission != null) _apply(submission);
        _apply(started);
        source?.Bind(requestId, turnId);
        var approvalPolicy = ApprovalPolicies.Resolve(session.ApprovalPolicyOrNull).Kind;
        var approvals = CreateGate(session, pack);
        var scoped = _scopedMcp.Snapshot(session, plugins);
        var harnessSettings = EffectiveHarnessSettings;
        ISubagentOrchestrator? subagents = !external && _hostGate is not null && subagentDepth < harnessSettings.MaxSubagentDepth
            ? new HostSubagentOrchestrator(this, _hostGate, sessionId, turnId, subagentDepth)
            : null;
        var prior = SessionHistory.FromCompleted(session);
        var epoch = ++_epoch;
        var request = new TurnRequest(
            sessionId,
            turnId,
            workspace,
            recovery?.Prompt ?? text,
            pack,
            prior,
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
            Diagnostics = area => Diagnostics.Read(sessionId, area, epoch),
            Customizations = knowledge,
            ContextRetention = TurnContextRetention.FromHistory(
                recovery?.Prompt ?? text,
                prior,
                rules.Text) with { StructuredState = recovery?.EarlierScope },
            HostManagesMcp = true,
            CreateCompactionClient = resolution is null ? null :
                ChatClientFactory.AuxiliaryClientFactory(resolution, resolution.Catalog.ModelRoutes.Compaction, sessionId),
            CreateApprovalClient = resolution is null ? null :
                ChatClientFactory.AuxiliaryClientFactory(resolution, resolution.Catalog.ModelRoutes.Approval, sessionId),
            ImagePrompt = images,
            AuditWorkspace = session.Mode=="coding" && session.ParentOrNull==null && workMode is not { AllowRunCommand:false,AllowWriteFile:false }
                ? (edits,token)=>_reviews.Audit(session,turnId,edits,token) : null,
            SaveFrame = bytes => new FrameStore(_dataDirectory).Save(sessionId,turnId,bytes),
            ImageInputVariant = imageVariant,
            VisionRouteConfigured = !string.IsNullOrWhiteSpace(resolution?.Catalog.ModelRoutes.Vision),
            Vision = resolution?.Catalog.ModelRoutes.Vision is { Length: > 0 } vision &&
                vision.Contains('/') && ChatClientFactory.ResolveCapabilities(resolution, vision)?.ImageInput == true
                ? new VisionRoute(vision, ChatClientFactory.AuxiliaryClientFactory(resolution, vision, sessionId)!) : null,
            InitialTaskTitle = recovery?.Title,
            InitialChecks = recovery == null ? null : TurnRecovery.Checks(session),
            InitialTasks = recovery?.Tasks,
            RetiredTasks = recovery?.Intent=="continue" ? TurnRecovery.Retired(session).ToArray() : null,
            Subagents = subagents,
            SubagentDepth = subagentDepth,
            AllowedWritePaths = allowedWritePaths is { Count: > 0 } ? allowedWritePaths : null
        };
        var start = SessionStart.From(request, epoch);
        Diagnostics.Begin(start.Identity, request);
        ISessionExecutor liveTurn = _workers != null
            ? _workers.Dispatch(start, request, approvals, _onEvent)
            : new InProcessSessionExecutor(start, _engine, request, approvals, _onEvent);
        _active[sessionId] = liveTurn;
        if (images != null && source != null)
            _imageSenders[sessionId] = (source, source.Closed.Register(liveTurn.Cancel));
        _ = ReleaseMcpAsync(liveTurn, scoped);
        return true;
    }

    private static async Task ReleaseMcpAsync(ISessionExecutor turn, IReadOnlyList<IMcpClient> scoped)
    {
        try { await turn.Completion.ConfigureAwait(false); }
        finally
        {
            foreach (var client in scoped) await client.DisposeAsync().ConfigureAwait(false);
        }
    }

    internal bool TrySubmitPrompt(string sessionId, string text, ImagePrompt? images, Guid request, PromptSource source, out string? error)
    {
        if (source.Closed.IsCancellationRequested || request == Guid.Empty)
        {
            error = "Invalid or disconnected prompt source.";
            return false;
        }
        if (images != null && _imageSenders.Count + _queuedInputs.Count(q =>
                q.Input.HasImages && !q.Input.Source.Closed.IsCancellationRequested) >= 8)
        {
            error = "Image prompt capacity is full.";
            return false;
        }
        return TryQueue(sessionId, images?.Description ?? text, out error, images, source, request,
            request.ToString("N"));
    }

    public bool TryQueue(string sessionId, string text, out string? error, ImagePrompt? images = null,
        PromptSource? source = null, Guid request = default, string? inputId = null)
    {
        if (_closing != null) { error = "Host is closing."; return false; }
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "A queued prompt must contain text or an image.";
            return false;
        }
        var session = _hostState().TrySessionOrNull(sessionId);
        if (session is null)
        {
            error = "Thread not found.";
            return false;
        }

        var durableId = string.IsNullOrWhiteSpace(inputId)
            ? "queue-" + Guid.NewGuid().ToString("N")
            : inputId.Trim();
        var existing = session.Inputs.FirstOrDefault(input => input.Id == durableId);
        if (existing is not null)
        {
            if (existing.Kind != SessionInputKind.Queue || existing.Text != text ||
                (images is null) != (existing.MediaIdOrNull is null))
            {
                error = "The input id is already used for different content.";
                return false;
            }

            if (existing.Status == SessionInputStatus.Cancelled)
            {
                error = "The input was cancelled.";
                return false;
            }

            error = null;
            return true;
        }

        var queued = AhpAction.NewSessionInputSubmitted(
            sessionId,
            durableId,
            SessionInputKind.Queue,
            text,
            images is null ? FSharpOption<string>.None : FSharpOption<string>.Some(durableId));
        var reduced = Reducer.reduce(_hostState(), queued);
        if (reduced.IsError)
        {
            error = Describe(reduced.ErrorValue);
            return false;
        }

        if (session.ActiveTurnOrNull is null)
        {
            if (!TryStart(sessionId, text, false, 0, null, out error, images: images,
                source: source, requestId: request, submission: queued, inputId: durableId)) return false;
            return true;
        }
        if (images != null && ResolveRoute(session, false, true, out error) == null) return false;
        _apply(queued);
        if (source != null) _queuedInputs.Add((sessionId, durableId, new(source, request, images)));
        error = null;
        return true;
    }

    public bool TrySteer(string sessionId, string text, out string? error, string? inputId = null)
    {
        var turn = _hostState().TrySessionOrNull(sessionId)?.ActiveTurnOrNull;
        if (turn is null || !_active.TryGetValue(sessionId, out var live))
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

        var durableId = string.IsNullOrWhiteSpace(inputId)
            ? "steer-" + Guid.NewGuid().ToString("N")
            : inputId.Trim();
        var existing = _hostState().TrySessionOrNull(sessionId)!.Inputs.FirstOrDefault(input => input.Id == durableId);
        if (existing is not null)
        {
            if (existing.Kind != SessionInputKind.Steer || existing.Text != text)
            {
                error = "The input id is already used for different content.";
                return false;
            }

            if (existing.Status == SessionInputStatus.Cancelled)
            {
                error = "The input was cancelled.";
                return false;
            }

            if (existing.Status == SessionInputStatus.Delivered)
            {
                error = null;
                return true;
            }
        }

        if (_closing != null || !live.TryPostSteer(durableId, text))
        {
            error = "The turn is finishing. Queue this input instead.";
            return false;
        }
        if (existing is null)
        {
            _apply(AhpAction.NewSessionInputSubmitted(
                sessionId,
                durableId,
                SessionInputKind.Steer,
                text,
                FSharpOption<string>.None));
        }

        var itemId = turn.Id + ":user:" + durableId;
        _apply(AhpAction.NewItemUpserted(sessionId, turn.Id, Item.NewUserMessage(itemId, text)));
        error = null;
        return true;
    }

    public bool TryInterrupt(string sessionId, out string? error)
    {
        if (_hostState().TrySessionOrNull(sessionId)?.ActiveTurnOrNull is not { } turn || !_active.TryGetValue(sessionId, out var live))
        {
            error = "No active turn.";
            return false;
        }

        ClearQueue(sessionId);
        CancelChildrenForParentTurn(turn.Id);
        live.Cancel();
        error = null;
        return true;
    }

    public bool TryStop(string sessionId, out string? error)
    {
        if (_hostState().TrySessionOrNull(sessionId)?.ActiveTurnOrNull is not { } turn || !_active.TryGetValue(sessionId, out var live))
        {
            error = "No active turn.";
            return false;
        }

        CancelChildrenForParentTurn(turn.Id);
        live.Cancel();
        error = null;
        return true;
    }

    public bool TryResolve(string sessionId, string approvalId, Janus.Runtime.ApprovalDecision decision, Action<string> discard,
        PromptSource? source = null)
    {
        var turn = _hostState().TrySessionOrNull(sessionId)?.ActiveTurnOrNull;
        if (turn is null)
        {
            discard(approvalId);
            return false;
        }
        bool OwnsApproval(string id) => !_imageSenders.TryGetValue(id, out var sender) ||
            sender.Source == source && !sender.Source.Closed.IsCancellationRequested;
        if (!OwnsApproval(sessionId)) return false;

        if (_forwardedApprovals.TryGetValue(approvalId, out var forwarded))
        {
            if (forwarded.ChildSessionId == sessionId)
            {
                // A child can answer once, but cannot grant a permission to its parent.
                if (decision is not (Janus.Runtime.ApprovalDecision.Accept or Janus.Runtime.ApprovalDecision.Decline))
                    return false;
                sessionId = forwarded.ParentSessionId;
                turn = _hostState().TrySessionOrNull(sessionId)?.ActiveTurnOrNull;
            }
            if (forwarded.ParentSessionId != sessionId || turn?.Id != forwarded.ParentTurnId ||
                !OwnsApproval(sessionId) || !OwnsApproval(forwarded.ChildSessionId)) return false;
            if (decision is not (Janus.Runtime.ApprovalDecision.Accept or Janus.Runtime.ApprovalDecision.Decline)
                && _active.TryGetValue(forwarded.ChildSessionId, out var child) && child.Approvals.RequiresSingleUse(approvalId))
                return false;
            _forwardedApprovals.Remove(approvalId);
            // A durable grant belongs to the approving parent. A later child Turn must
            // inherit the parent's current grants again, including any revocation.
            var childDecision = decision == Janus.Runtime.ApprovalDecision.AcceptForSession
                ? Janus.Runtime.ApprovalDecision.AcceptForTurn : decision;
            if (!_active.TryGetValue(forwarded.ChildSessionId, out var childLive)
                || !childLive.Capabilities.TryResolve(forwarded.ChildTurnId, approvalId, childDecision))
            {
                discard(approvalId);
                return false;
            }

            if (decision is Janus.Runtime.ApprovalDecision.AcceptForSession or Janus.Runtime.ApprovalDecision.AcceptForTurn
                && _active.TryGetValue(sessionId, out var parentLive))
            {
                parentLive.Approvals.Grant(sessionId, forwarded.Kind, decision == Janus.Runtime.ApprovalDecision.AcceptForTurn
                    ? ApprovalOutcomeStatus.TurnGrant : ApprovalOutcomeStatus.SessionGrant);
            }

            var ahpDecision = ActionMapper.ToAhp(decision);
            _apply(AhpAction.NewApprovalResolved(forwarded.ChildSessionId, forwarded.ChildTurnId, approvalId, ActionMapper.ToAhp(childDecision)));
            _apply(AhpAction.NewApprovalResolved(sessionId, turn.Id, approvalId, ahpDecision));
            return true;
        }

        if (decision is not (Janus.Runtime.ApprovalDecision.Accept or Janus.Runtime.ApprovalDecision.Decline)
            && _active.TryGetValue(sessionId, out var pending) && pending.Approvals.RequiresSingleUse(approvalId))
            return false;
        if (!_active.TryGetValue(sessionId, out var live) || !live.Capabilities.TryResolve(turn.Id, approvalId, decision))
        {
            discard(approvalId);
            return false;
        }

        _apply(AhpAction.NewApprovalResolved(sessionId, turn.Id, approvalId, ActionMapper.ToAhp(decision)));
        return true;
    }

    public void HandleRuntimeEvent(ExecutionIdentity identity, RuntimeEvent ev)
    {
        if (ev.SessionId != identity.SessionId || ev.TurnId != identity.TurnId ||
            !_active.TryGetValue(identity.SessionId, out var owner) || owner.Start.Identity != identity)
            return;
        Diagnostics.Observe(identity, ev);
        if (ev is TurnStartedEvent)
        {
            return;
        }

        if (_active.TryGetValue(ev.SessionId, out var active) && active.Request.TurnId == ev.TurnId)
        {
            foreach (var id in active.TakeConsumedSteers())
                _apply(AhpAction.NewSessionInputDelivered(ev.SessionId, id));
            if (ev is TurnCompletedEvent or TurnFailedEvent or TurnAbortedEvent)
            {
                // Non-model engines and cancelled Turns can end without reading
                // the mailbox. Keep the transcript, but never claim delivery.
                foreach (var input in _hostState().TrySessionOrNull(ev.SessionId)!.Inputs)
                    if (input.Kind == SessionInputKind.Steer && input.Status == SessionInputStatus.Pending)
                        _apply(AhpAction.NewSessionInputCancelled(ev.SessionId, input.Id));
            }
        }

        SettleUnfinishedTools(ev);
        var action = ActionMapper.FromEvent(ev);
        if (action is null)
        {
            return;
        }

        if (ev is ApprovalRequestedEvent requested && !owner.Capabilities.Register(requested)) return;

        var result = Reducer.reduce(_hostState(), action);
        if (!result.IsError)
        {
            _apply(action);
            // A failed or killed Worker may never send the end-of-Turn workspace audit.
            // Pair the digest of the committed bytes with the applied change before acknowledging it.
            if (ev is FileChangeEvent { Status: Runtime.FileChangeStatus.Applied, WrittenDigest: { Length: 64 } digest } file &&
                digest.All(char.IsAsciiHexDigit) && !VerificationInputs.PrivatePath(file.Path))
                _apply(AhpAction.NewItemUpserted(ev.SessionId, ev.TurnId,
                    Item.NewToolCall(file.ItemId + ":digest", CheckResult.Server, "EditVersion", digest,
                        AhpCommandStatus.Completed, "已记录写入版本")));
        }

        if (ev is ApprovalRequestedEvent req)
        {
            ForwardChildApprovalToParent(req);
        }

        if ((ev is TurnCompletedEvent or TurnFailedEvent or TurnAbortedEvent)
            && _active.TryGetValue(ev.SessionId, out var ended)
            && ended.Request.TurnId == ev.TurnId)
        {
            ended.Capabilities.Close();
            _active.Remove(ev.SessionId);
            if (_imageSenders.Remove(ev.SessionId, out var sender)) sender.Closed.Unregister();
            CancelChildrenForParentTurn(ev.TurnId);
            ReleaseSettledChildren(ev.TurnId);
            DiscardForwardedApprovalsForChild(ev.SessionId, ev.TurnId);
            OnSubagentTurnEnded(ev.SessionId);
            ConsumeQueue(ev.SessionId);
        }
    }

    private void SettleUnfinishedTools(RuntimeEvent ev)
    {
        if (ev is not (TurnCompletedEvent or TurnFailedEvent or TurnAbortedEvent))
        {
            return;
        }

        var turn = _hostState().TrySessionOrNull(ev.SessionId)?.Turns
            .FirstOrDefault(candidate => candidate.Id == ev.TurnId);
        if (turn is null)
        {
            return;
        }

        var status = ev switch
        {
            TurnAbortedEvent => AhpCommandStatus.Aborted,
            _ => AhpCommandStatus.Unknown
        };
        var output = ev switch
        {
            TurnAbortedEvent => "Tool invocation aborted before settlement.",
            TurnFailedEvent failed => "Tool settlement is unknown after Turn failure: " + failed.Error,
            _ => "Tool claim had no settlement event."
        };

        foreach (var tool in turn.Items.OfType<Item.ToolCall>().Where(item => item.status.IsRunning))
        {
            _apply(AhpAction.NewItemUpserted(
                ev.SessionId,
                ev.TurnId,
                Item.NewToolCall(tool.id, tool.server, tool.name, tool.arguments, status, output)));
        }
        if (ev is TurnFailedEvent)
            foreach (var command in turn.Items.OfType<Item.CommandExecution>().Where(item => item.status.IsRunning))
                _apply(AhpAction.NewItemUpserted(ev.SessionId, ev.TurnId,
                    Item.NewCommandExecution(command.id, command.command, AhpCommandStatus.Unknown, command.output)));
    }

    internal bool TrySpawnSubagent(
        string parentSessionId,
        string parentTurnId,
        int parentDepth,
        SubagentSpec spec,
        out SubagentStatus? status,
        out string? error)
    {
        if (!TrySpawnSubagents(parentSessionId, parentTurnId, parentDepth, [spec], out var statuses, out error)
            || statuses is null
            || statuses.Count == 0)
        {
            status = null;
            return false;
        }

        status = statuses[0];
        return true;
    }

    internal bool TrySpawnSubagents(
        string parentSessionId,
        string parentTurnId,
        int parentDepth,
        IReadOnlyList<SubagentSpec> specs,
        out IReadOnlyList<SubagentStatus>? statuses,
        out string? error)
    {
        statuses = null;
        if (specs is null || specs.Count == 0)
        {
            error = "At least one subagent specification is required.";
            return false;
        }

        var parent = _hostState().TrySessionOrNull(parentSessionId);
        if (parent is null
            || parent.ActiveTurnOrNull?.Id != parentTurnId

            || !_active.TryGetValue(parentSessionId, out var parentLive)
            || parentLive.IsCancellationRequested)
        {
            error = "Parent turn is no longer active.";
            return false;
        }

        var settings = EffectiveHarnessSettings;
        if (parentDepth >= settings.MaxSubagentDepth)
        {
            error = $"Max subagent recursion depth ({settings.MaxSubagentDepth}) reached.";
            return false;
        }

        var maxConcurrent = Math.Max(1, settings.MaxConcurrentSubagents);
        var maxTotalPerTurn = Math.Max(maxConcurrent * 8, 32);

        if (!_subagentsByParentTurn.TryGetValue(parentTurnId, out var children))
        {
            children = [];
            _subagentsByParentTurn[parentTurnId] = children;
        }

        if (children.Count + specs.Count > maxTotalPerTurn)
        {
            error = $"Max subagents per turn ({maxTotalPerTurn}) exceeded.";
            return false;
        }

        var parentWorkspace = WorkspacePath.Resolve(_dataDirectory, parent.Mode, parent.Workspace);
        var parentAllowedPaths = parentLive.Request.AllowedWritePaths;

        // Validate every spec before changing HostState so invalid paths cannot cause partial fan-out.
        var prepared = new List<(SubagentSpec Spec, string Role, WorkModeDescriptor ChildWorkMode, string ChildMode, IReadOnlyList<string>? CanonicalPaths, IReadOnlyList<string>? RelativePaths)>(specs.Count);
        for (var i = 0; i < specs.Count; i++)
        {
            var spec = specs[i];
            if (string.IsNullOrWhiteSpace(spec.Prompt))
            {
                error = $"Subagent prompt at index {i} cannot be empty.";
                return false;
            }

            var role = HostSubagentOrchestrator.NormalizeRole(spec.Role);
            var childWorkMode = HostSubagentOrchestrator.ResolveChildWorkMode(parent, spec, out var childMode);

            IReadOnlyList<string>? canonicalPaths = null;
            IReadOnlyList<string>? relativePaths = null;
            if (!HostSubagentOrchestrator.IsReadOnlyRole(role) && childWorkMode.AllowWriteFile)
            {
                if (spec.WritablePaths is { Count: > 0 })
                {
                    if (string.IsNullOrWhiteSpace(parentWorkspace))
                    {
                        error = "Cannot apply writablePaths without a workspace directory.";
                        return false;
                    }

                    try
                    {
                        canonicalPaths = Janus.Runtime.WorkspacePath.NormalizeAllowedPaths(parentWorkspace, spec.WritablePaths);
                    }
                    catch (InvalidOperationException ex)
                    {
                        error = $"Invalid writablePaths for {role}: {ex.Message}";
                        return false;
                    }

                    if (parentAllowedPaths is { Count: > 0 })
                    {
                        foreach (var candidate in canonicalPaths)
                        {
                            if (!Janus.Runtime.WorkspacePath.IsAllowedWritePath(parentWorkspace, candidate, parentAllowedPaths))
                            {
                                error = $"Subagent writablePaths cannot exceed parent allowed write paths.";
                                return false;
                            }
                        }
                    }

                    relativePaths = Janus.Runtime.WorkspacePath.FormatRelativePaths(parentWorkspace, canonicalPaths);
                }
                else if (parentAllowedPaths is { Count: > 0 })
                {
                    canonicalPaths = parentAllowedPaths;
                    relativePaths = string.IsNullOrWhiteSpace(parentWorkspace)
                        ? parentAllowedPaths
                        : Janus.Runtime.WorkspacePath.FormatRelativePaths(parentWorkspace, parentAllowedPaths);
                }
            }

            prepared.Add((spec, role, childWorkMode, childMode, canonicalPaths, relativePaths));
        }

        var createdEntries = new List<SubagentEntry>(prepared.Count);
        foreach (var item in prepared)
        {
            var childId = "sub-" + Guid.NewGuid().ToString("N")[..12];
            var title = string.IsNullOrWhiteSpace(item.Spec.TaskId)
                ? $"Subagent · {item.Role}"
                : $"Subagent · {item.Role} ({item.Spec.TaskId.Trim()})";
            var parentRef = new SubagentRef(
                parentSessionId,
                parentTurnId,
                string.IsNullOrWhiteSpace(item.Spec.TaskId) ? FSharpOption<string>.None : FSharpOption<string>.Some(item.Spec.TaskId.Trim()),
                item.Role);

            _apply(AhpAction.NewSubagentSessionCreated(childId, title, parent.Workspace, item.ChildMode, parentRef));
            if (string.Equals(item.ChildMode, "coding", StringComparison.OrdinalIgnoreCase))
            {
                _apply(AhpAction.NewSessionWorkModeSet(childId, FSharpOption<string>.Some(item.ChildWorkMode.Id)));
            }

            if (!string.IsNullOrWhiteSpace(parent.ApprovalPolicyOrNull))
            {
                _apply(AhpAction.NewSessionApprovalPolicySet(childId, FSharpOption<string>.Some(parent.ApprovalPolicyOrNull)));
            }

            var childModel = ResolveSubagentModel(parent, item.Spec.ModelTier);
            if (!string.IsNullOrWhiteSpace(childModel))
            {
                _apply(AhpAction.NewSessionModelSet(childId, FSharpOption<string>.Some(childModel)));
            }

            if (parent.ThinkingLevelOrNull is not null || parent.ContextWindowTokensOrNull.HasValue || parent.FastModeOrNull.HasValue)
            {
                _apply(AhpAction.NewSessionModelOptionsSet(childId, parent.ThinkingLevel, parent.ContextWindowTokens, parent.FastMode));
            }

            var childPrompt = HostSubagentOrchestrator.BuildChildPrompt(item.Spec, item.RelativePaths);
            var entry = new SubagentEntry(
                childId,
                parentSessionId,
                parentTurnId,
                item.Role,
                parentRef.TaskIdOrNull,
                childPrompt,
                parentDepth,
                item.CanonicalPaths,
                item.RelativePaths);
            children.Add(entry);
            _subagentsByChildSessionId[childId] = entry;
            createdEntries.Add(entry);
        }

        DrainSubagentQueue(parentSessionId, parentTurnId);

        var hostState = _hostState();
        statuses = createdEntries
            .Select(entry => ProjectSubagentEntry(hostState, children, entry))
            .ToArray();
        error = null;
        return true;
    }

    internal IReadOnlyList<string> GetSubagentIds(string parentSessionId, string parentTurnId)
    {
        if (!_subagentsByParentTurn.TryGetValue(parentTurnId, out var children))
        {
            return [];
        }

        return children.Select(c => c.ChildSessionId).ToArray();
    }

    internal List<Task> GetSubagentCompletionTasks(
        string parentSessionId,
        string parentTurnId,
        IReadOnlyList<string> subagentIds,
        out bool anyAlreadyFinished)
    {
        var tasks = new List<Task>();
        anyAlreadyFinished = false;
        if (!_subagentsByParentTurn.TryGetValue(parentTurnId, out var children))
        {
            return tasks;
        }

        var byId = children.ToDictionary(c => c.ChildSessionId, StringComparer.Ordinal);
        foreach (var rawId in subagentIds)
        {
            var id = rawId?.Trim();
            if (string.IsNullOrEmpty(id) || !byId.TryGetValue(id, out var entry)) continue;
            if (entry.Finished || entry.Completion.Task.IsCompleted)
            {
                anyAlreadyFinished = true;
            }
            else
            {
                tasks.Add(entry.Completion.Task);
            }
        }

        return tasks;
    }

    internal IReadOnlyList<SubagentStatus> ReadSubagentStatuses(string parentSessionId, string parentTurnId, IReadOnlyList<string> subagentIds)
    {
        var children = _subagentsByParentTurn.TryGetValue(parentTurnId, out var list) ? list : [];
        var byId = children.ToDictionary(c => c.ChildSessionId, StringComparer.Ordinal);
        var hostState = _hostState();
        var results = new List<SubagentStatus>();
        foreach (var rawId in subagentIds)
        {
            var id = rawId?.Trim() ?? string.Empty;
            if (byId.TryGetValue(id, out var entry))
            {
                results.Add(ProjectSubagentEntry(hostState, children, entry));
            }
            else
            {
                results.Add(new SubagentStatus(id, "unknown", null, "not_found", "Subagent not found for this turn.", 0, 0));
            }
        }

        return results;
    }

    internal IReadOnlyList<SubagentStatus> ListSubagents(string parentSessionId, string parentTurnId)
    {
        if (!_subagentsByParentTurn.TryGetValue(parentTurnId, out var children))
        {
            return [];
        }

        var hostState = _hostState();
        return children
            .Select(c => ProjectSubagentEntry(hostState, children, c))
            .ToArray();
    }

    internal bool TrySteerSubagent(string parentSessionId, string parentTurnId, string subagentId, string message, out SubagentStatus? status, out string? error)
    {
        status = null;
        if (!_subagentsByParentTurn.TryGetValue(parentTurnId, out var children)
            || children.FirstOrDefault(c => string.Equals(c.ChildSessionId, subagentId, StringComparison.Ordinal)) is not { } entry)
        {
            error = $"Subagent '{subagentId}' not found for this turn.";
            return false;
        }

        if (!entry.Started && !entry.Finished)
        {
            error = $"Subagent '{subagentId}' is queued and has not started yet.";
            return false;
        }

        if (!TrySteer(subagentId, message, out error))
        {
            return false;
        }

        status = ProjectSubagentEntry(_hostState(), children, entry);
        return true;
    }

    internal bool TryCancelSubagent(string parentSessionId, string parentTurnId, string subagentId, out string? error)
    {
        if (!_subagentsByParentTurn.TryGetValue(parentTurnId, out var children)
            || children.FirstOrDefault(c => string.Equals(c.ChildSessionId, subagentId, StringComparison.Ordinal)) is not { } entry)
        {
            error = $"Subagent '{subagentId}' not found for this turn.";
            return false;
        }

        if (!entry.Started && !entry.Finished)
        {
            AbortQueuedSubagent(entry, "Cancelled before start.");
        }
        else if (_active.TryGetValue(subagentId, out var live))
        {
            live.Cancel();
        }

        error = null;
        return true;
    }

    private void OnSubagentTurnEnded(string childSessionId)
    {
        if (!_subagentsByChildSessionId.TryGetValue(childSessionId, out var entry))
        {
            return;
        }

        entry.Watch.Stop();
        entry.Finished = true;
        entry.Completion.TrySetResult(true);
        DrainSubagentQueue(entry.ParentSessionId, entry.ParentTurnId);
        ReleaseSettledChildren(entry.ParentTurnId);
    }

    private void DrainSubagentQueue(string parentSessionId, string parentTurnId)
    {
        if (_closing != null)
        {
            return;
        }

        var parent = _hostState().TrySessionOrNull(parentSessionId);
        if (parent is null
            || parent.ActiveTurnOrNull?.Id != parentTurnId
            || !_active.TryGetValue(parentSessionId, out var parentLive)
            || parentLive.IsCancellationRequested)
        {
            return;
        }

        if (!_subagentsByParentTurn.TryGetValue(parentTurnId, out var children))
        {
            return;
        }

        var maxConcurrent = MaxConcurrentSubagents;
        var runningCount = children.Count(c => c.Started && !c.Finished && _active.ContainsKey(c.ChildSessionId));

        foreach (var entry in children)
        {
            if (runningCount >= maxConcurrent)
            {
                break;
            }

            if (entry.Started || entry.Finished || entry.CancelledBeforeStart)
            {
                continue;
            }

            if (StartSubagentEntry(entry, parentLive))
            {
                runningCount++;
            }
        }
    }

    private bool StartSubagentEntry(SubagentEntry entry, ISessionExecutor parentLive)
    {
        entry.Started = true;
        entry.Watch.Start();
        if (!TryStart(
                entry.ChildSessionId,
                entry.ChildPrompt,
                forceCompact: false,
                subagentDepth: entry.ParentDepth + 1,
                allowedWritePaths: entry.CanonicalWritablePaths,
                out var error))
        {
            entry.Watch.Stop();
            entry.Finished = true;
            var failTurnId = Guid.NewGuid().ToString("N");
            var started = ActionMapper.StartTurn(entry.ChildSessionId, failTurnId, entry.ChildPrompt);
            if (!Reducer.reduce(_hostState(), started).IsError)
            {
                _apply(started);
                _apply(AhpAction.NewTurnFailed(entry.ChildSessionId, failTurnId, error ?? "Unable to start subagent."));
            }

            entry.Completion.TrySetResult(true);
            return false;
        }

        if (_active.TryGetValue(entry.ChildSessionId, out var childLive))
        {
            foreach (var kind in Enum.GetValues<ApprovalKind>())
            {
                if (parentLive.Approvals.Source(entry.ParentSessionId, kind) is { } grant)
                {
                    childLive.Approvals.Grant(entry.ChildSessionId, kind, grant);
                }
            }
        }

        return true;
    }

    private void AbortQueuedSubagent(SubagentEntry entry, string reason)
    {
        if (entry.Finished)
        {
            return;
        }

        entry.CancelledBeforeStart = true;
        entry.Finished = true;
        var turnId = Guid.NewGuid().ToString("N");
        var started = ActionMapper.StartTurn(entry.ChildSessionId, turnId, entry.ChildPrompt);
        if (!Reducer.reduce(_hostState(), started).IsError)
        {
            _apply(started);
            _apply(AhpAction.NewTurnAborted(entry.ChildSessionId, turnId, reason));
        }

        entry.Completion.TrySetResult(true);
    }

    private static SubagentStatus ProjectSubagentEntry(HostState hostState, List<SubagentEntry> siblings, SubagentEntry entry)
    {
        int? queuePosition = null;
        if (!entry.Started && !entry.Finished && !entry.CancelledBeforeStart)
        {
            var pos = 0;
            foreach (var s in siblings)
            {
                if (!s.Started && !s.Finished && !s.CancelledBeforeStart)
                {
                    pos++;
                    if (ReferenceEquals(s, entry))
                    {
                        queuePosition = pos;
                        break;
                    }
                }
            }
        }

        return HostSubagentOrchestrator.ProjectStatus(
            hostState.TrySessionOrNull(entry.ChildSessionId),
            entry.ChildSessionId,
            entry.Role,
            entry.TaskId,
            entry.Watch,
            started: entry.Started,
            cancelledBeforeStart: entry.CancelledBeforeStart,
            queuePosition: queuePosition,
            relativeWritablePaths: entry.RelativeWritablePaths);
    }

    private string? ResolveSubagentModel(Session parent, string? modelTier)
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
        var child = _hostState().TrySessionOrNull(requested.SessionId);
        if (child?.ParentOrNull is not { } parentRef)
        {
            return;
        }

        var parent = _hostState().TrySessionOrNull(parentRef.ParentSessionId);
        if (parent?.ActiveTurnOrNull?.Id != parentRef.ParentTurnId)
        {
            return;
        }

        _forwardedApprovals[requested.ApprovalId] = new ForwardedApproval(
            requested.SessionId,
            requested.TurnId,
            parentRef.ParentSessionId,
            parentRef.ParentTurnId,
            requested.Kind);

        const string prefix = "[仅本次] ";
        var summary = requested.SingleUse && requested.Summary.StartsWith(prefix, StringComparison.Ordinal)
            ? requested.Summary[prefix.Length..] : requested.Summary;
        var forwardedItem = Item.NewApproval(
            "sub:" + requested.ItemId,
            requested.ApprovalId,
            requested.Kind.ToString(),
            (requested.SingleUse ? prefix : "") + $"[Subagent: {parentRef.Role}] {summary}",
            ApprovalStatus.Pending);
        var action = AhpAction.NewItemUpserted(parentRef.ParentSessionId, parentRef.ParentTurnId, forwardedItem);
        var reduced = Reducer.reduce(_hostState(), action);
        if (!reduced.IsError)
        {
            _apply(action);
        }
    }

    private void DiscardForwardedApprovalsForChild(string childSessionId, string childTurnId)
    {
        var stale = _forwardedApprovals
            .Where(kv => string.Equals(kv.Value.ChildSessionId, childSessionId, StringComparison.Ordinal)
                      && string.Equals(kv.Value.ChildTurnId, childTurnId, StringComparison.Ordinal))
            .ToArray();
        foreach (var (approvalId, fwd) in stale)
        {
            _forwardedApprovals.Remove(approvalId);
            var discardAction = AhpAction.NewApprovalDiscarded(fwd.ParentSessionId, fwd.ParentTurnId, approvalId);
            var reduced = Reducer.reduce(_hostState(), discardAction);
            if (!reduced.IsError)
            {
                _apply(discardAction);
            }
        }
    }

    private void ReleaseSettledChildren(string parentTurnId)
    {
        if (!_subagentsByParentTurn.TryGetValue(parentTurnId, out var entries) || entries.Any(e => !e.Finished)) return;
        if (entries.Count > 0 && _active.TryGetValue(entries[0].ParentSessionId, out var parent)
            && parent.Request.TurnId == parentTurnId) return;
        _subagentsByParentTurn.Remove(parentTurnId);
        foreach (var entry in entries) _subagentsByChildSessionId.Remove(entry.ChildSessionId);
    }

    private void CancelChildrenForParentTurn(string parentTurnId)
    {

        if (!_subagentsByParentTurn.TryGetValue(parentTurnId, out var children))
        {
            return;
        }

        foreach (var entry in children)
        {
            if (!entry.Started && !entry.Finished)
            {
                AbortQueuedSubagent(entry, "Parent turn interrupted.");
            }
            else if (_active.TryGetValue(entry.ChildSessionId, out var childLive))
            {
                childLive.Cancel();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var turn in _closing ?? _active.Values.ToArray())
        {
            await turn.DisposeAsync().ConfigureAwait(false);
        }

        _active.Clear();
        if (_workers != null) await _workers.DisposeAsync().ConfigureAwait(false);
        if (_engine is IAsyncDisposable disposable)
        {
            await disposable.DisposeAsync().ConfigureAwait(false);
        }
    }

    internal void ResumePendingInputs()
    {
        foreach (var session in _hostState().Sessions.ToArray())
        {
            if (session.ActiveTurnOrNull is not null)
            {
                continue;
            }

            // The bytes never enter the rollout. Cancel *all* orphaned media
            // before restarting the remaining inputs in their original order.
            foreach (var input in session.Inputs)
                if (input.Status == SessionInputStatus.Pending && input.MediaIdOrNull != null)
                    _apply(AhpAction.NewSessionInputCancelled(session.Id, input.Id));
            ConsumeQueue(session.Id);
        }
    }

    // Called under the Host gate, before cancellation can run terminal callbacks.
    internal void BeginShutdown()
    {
        _closing = _active.Values.ToArray();
        foreach (var turn in _closing) turn.Cancel();
        foreach (var (sessionId, id, input) in _queuedInputs.ToArray())
        {
            if (input.HasImages)
                _apply(AhpAction.NewSessionInputCancelled(sessionId, id));
            input.Drop();
        }
        _queuedInputs.Clear();
    }

    public void ClearQueue(string sessionId)
    {
        if (_hostState().TrySessionOrNull(sessionId) != null)
            _apply(AhpAction.NewSessionPromptCleared(sessionId));
        foreach (var entry in _queuedInputs.Where(q => q.SessionId == sessionId)) entry.Input.Drop();
        _queuedInputs.RemoveAll(q => q.SessionId == sessionId);
    }

    internal void ReleaseDeletedQueues()
    {
        foreach (var id in _queuedInputs.Select(q => q.SessionId).Distinct().ToArray())
            if (_hostState().TrySessionOrNull(id) == null) ClearQueue(id);
    }

    public void DropQueue(string sessionId)
    {
        if (_hostState().TrySessionOrNull(sessionId) is null)
        {
            return;
        }

        var inputId = _hostState().TrySessionOrNull(sessionId)?.Inputs
            .FirstOrDefault(input => input.Kind == SessionInputKind.Queue && input.Status == SessionInputStatus.Pending)?.Id;
        if (inputId is null)
        {
            return;
        }

        _apply(AhpAction.NewSessionInputCancelled(sessionId, inputId));
        TakeQueuedPrompt(sessionId, inputId)?.Drop();
    }

    private QueuedInput? TakeQueuedPrompt(string sessionId, string inputId)
    {
        for (var i = _queuedInputs.Count - 1; i >= 0; i--)
        {
            var entry = _queuedInputs[i];
            if (entry.SessionId == sessionId && entry.InputId == inputId)
            {
                _queuedInputs.RemoveAt(i);
                return entry.Input;
            }
        }

        return null;
    }

    public void RevokeGrant(string sessionId, string kindName)
    {
        if (!_active.TryGetValue(sessionId, out var live))
        {
            return;
        }

        if (Enum.TryParse<ApprovalKind>(kindName, out var kind))
        {
            live.Approvals.Revoke(sessionId, kind);
            foreach (var entry in _subagentsByChildSessionId.Values.Where(e => e.ParentSessionId == sessionId && !e.Finished))
                RevokeGrant(entry.ChildSessionId, kindName);
        }
    }

    private void ConsumeQueue(string sessionId)
    {
        while (_closing == null && _hostState().TrySessionOrNull(sessionId) is { } session)
        {
            // Never continue unattended across a missing side-effect settlement,
            // including the synthetic terminal record written during recovery.
            if (session.Turns.LastOrDefault()?.Items.Any(item => item is
                Item.ToolCall { status.IsUnknown: true } or Item.CommandExecution { status.IsUnknown: true }) == true)
                return;
            var durable = session.Inputs.FirstOrDefault(input => input.Status == SessionInputStatus.Pending);
            if (durable is null)
            {
                return;
            }

            var queued = durable.Text;
            var input = TakeQueuedPrompt(sessionId, durable.Id);
            if (string.IsNullOrWhiteSpace(queued))
            {
                _apply(AhpAction.NewSessionInputCancelled(sessionId, durable.Id));
                input?.Drop();
                continue;
            }
            var images = input?.Take();
            if (durable.MediaIdOrNull != null && (images == null || input == null || input.Source.Closed.IsCancellationRequested))
            {
                _apply(AhpAction.NewSessionInputCancelled(sessionId, durable.Id));
                input?.Drop();
                continue;
            }
            if (TryStart(sessionId, queued, false, 0, null, out var error, images: images,
                source: input?.Source, requestId: input?.Request ?? default, inputId: durable.Id)) return;

            var turnId = Guid.NewGuid().ToString("N");
            _apply(ActionMapper.StartTurn(sessionId, turnId, queued, images == null ? "new" : ImagePrompt.Intent, durable.Id));
            input?.Source.Bind(input.Request, turnId);
            _apply(AhpAction.NewTurnFailed(sessionId, turnId, error ?? "Could not start queued turn."));
        }
    }

    private static ApprovalGate CreateGate(Session session, IMode mode)
    {
        var approvals = new ApprovalGate();
        foreach (var kind in mode.DefaultGrants)
        {
            approvals.Grant(session.Id, kind, ApprovalOutcomeStatus.ModeGrant);
        }

        foreach (var kindName in SessionGrants.live(session))
        {
            if (Enum.TryParse<ApprovalKind>(kindName, out var kind))
            {
                approvals.Grant(session.Id, kind);
            }
        }

        return approvals;
    }

    private static string Describe(ReduceError error) => error switch
    {
        ReduceError.TurnAlreadyActive => "A turn is already in progress.",
        ReduceError.SessionNotFound => "Thread not found.",
        ReduceError.TurnNotFound => "Turn not found.",
        ReduceError.CannotRollbackPastStart => "Cannot rollback past the start of the thread.",
        _ => error.ToString()
    };
}
