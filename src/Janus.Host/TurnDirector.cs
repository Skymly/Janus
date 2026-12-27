using System.Diagnostics;
using Janus.Ahp;
using Janus.Runtime;
using Microsoft.FSharp.Core;
using AhpAction = Janus.Ahp.Action;
using AhpCommandStatus = Janus.Ahp.CommandStatus;
using AhpThread = Janus.Ahp.Thread;

namespace Janus.Host;

internal sealed class TurnDirector : IAsyncDisposable
{
    private sealed record ForwardedApproval(string ChildThreadId, string ChildTurnId, string ParentThreadId, string ParentTurnId, ApprovalKind Kind);
    private sealed class SubagentEntry(
        string childThreadId,
        string parentThreadId,
        string parentTurnId,
        string role,
        string? taskId,
        string childPrompt,
        int parentDepth,
        IReadOnlyList<string>? canonicalWritablePaths,
        IReadOnlyList<string>? relativeWritablePaths)
    {
        public string ChildThreadId { get; } = childThreadId;
        public string ParentThreadId { get; } = parentThreadId;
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
    private readonly Func<Session> _session;
    private readonly Action<AhpAction> _apply;
    private readonly Func<RuntimeEvent, Task> _onEvent;
    private readonly string _dataDirectory;
    private readonly ScopedMcpRegistry _scopedMcp;
    private readonly KnowledgeCatalog _knowledge;
    private readonly HookRegistry _hooks;
    private readonly PluginCatalog _plugins;
    private readonly SemaphoreSlim? _hostGate;
    private readonly HarnessRuntimeSettings? _harnessSettings;
    private readonly Dictionary<string, TurnSession> _active = new();
    private TurnSession[]? _closing;
    // The reducer owns queue order and descriptions. These are volatile receipts
    // and payloads only. Two submissions can have identical descriptions.
    private readonly List<(string ThreadId, string InputId, QueuedInput Input)> _queuedInputs = [];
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
    private readonly Dictionary<string, SubagentEntry> _subagentsByChildThreadId = new(StringComparer.Ordinal);
    internal int TrackedSubagentCount => _subagentsByParentTurn.Count + _subagentsByChildThreadId.Count;
    private readonly Dictionary<string, ForwardedApproval> _forwardedApprovals = new();

    public TurnDirector(
        WorkspaceReviews reviews,
        ITurnEngine engine,
        HostModelCatalog models,
        Func<Session> session,
        Action<AhpAction> apply,
        Func<RuntimeEvent, Task> onEvent,
        string dataDirectory,
        ScopedMcpRegistry scopedMcp,
        HookRegistry hooks,
        PluginCatalog plugins,
        SemaphoreSlim? hostGate = null,
        HarnessRuntimeSettings? harnessSettings = null)
    {
        _reviews = reviews;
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
        _harnessSettings = harnessSettings;
    }

    private HarnessRuntimeSettings EffectiveHarnessSettings =>
        _harnessSettings ?? HarnessRuntimeSettings.FromEnvironment();

    internal int MaxConcurrentSubagents => Math.Max(1, EffectiveHarnessSettings.MaxConcurrentSubagents);
    internal bool SupportsImagePrompts => _models.HasImageModel(_engine);

    public bool TryStart(string threadId, string text, out string? error) =>
        TryStart(threadId, text, forceCompact: false, subagentDepth: 0, allowedWritePaths: null, out error);

    public bool TryStart(string threadId, string text, bool forceCompact, out string? error) =>
        TryStart(threadId, text, forceCompact, subagentDepth: 0, allowedWritePaths: null, out error);

    public bool TryRecover(string threadId, string expectedTurnId, bool retry, out string? error)
    {
        var thread = _session().TryThreadOrNull(threadId);
        if (thread != null && GoalProgress.current(thread).Attempts.Any(t => GoalProgress.intent(t) == ImagePrompt.Intent))
        {
            error = "本轮图片输入未保存，请重新附加图片和提示后发送。";
            return false;
        }
        if (thread is null || thread.ActiveTurnOrNull is not null ||
            thread.Turns.LastOrDefault()?.Id != expectedTurnId || thread.ParentOrNull is not null ||
            TurnRecovery.From(thread, retry) is not { } recovery)
        {
            error = "对话已更新或没有可恢复的轮次，请检查当前任务。";
            return false;
        }

        return TryStart(threadId, recovery.Input, false, 0, null, out error, recovery);
    }

    private sealed record TurnRoute(ProviderResolution? Resolution, ModelSettings? Model, ModelCapabilities? Capabilities,
        ModelOptions? Options, string? ImageVariant);

    private TurnRoute? ResolveRoute(AhpThread thread, bool forceCompact, bool images, out string? error)
    {
        error = null;
        if (images && thread.ParentOrNull != null)
        {
            // A child inherits its workspace permissions and forwards approvals
            // to the parent. It cannot also consent on behalf of a new sender.
            error = "Subagent Threads cannot receive image prompts directly.";
            return null;
        }
        var external = thread.Mode == "external";
        ModelSettings? model = null;
        ProviderResolution? resolution = null;
        if ((!external || forceCompact) &&
            !_models.TryResolveTurnModel(thread.ModelOrNull, external, out resolution, out model, out error))
            return null;

        var capabilities = external || resolution is null || model is null ? null :
            ChatClientFactory.TurnCapabilities(resolution, model);
        var thinking = thread.ThinkingLevelOrNull;
        int? context = thread.ContextWindowTokensOrNull.HasValue ? thread.ContextWindowTokensOrNull.Value : null;
        bool? fast = thread.FastModeOrNull.HasValue ? thread.FastModeOrNull.Value : null;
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
        string threadId,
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
        string? inputId = null)
    {
        if (_closing != null) { error = "Host is closing."; return false; }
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

        var external = thread.Mode == "external";
        var route = ResolveRoute(thread, forceCompact, images != null, out error);
        if (route == null) return false;
        var (resolution, model, capabilities, modelOptions, imageVariant) = route;

        var turnId = Guid.NewGuid().ToString("N");
        var intent = images != null ? ImagePrompt.Intent :
            recovery?.Intent ?? (forceCompact ? "compact" : "new");
        var started = ActionMapper.StartTurn(threadId, turnId, text, intent, inputId);
        // For an idle queue submission validate against the proposed state before committing either frame.
        var proposed = _session();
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

        var pack = Modes.Resolve(thread.Mode);
        var workspace = WorkspacePath.Resolve(_dataDirectory, thread.Mode, thread.Workspace);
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
        if (thread.Mode == "coding" && thread.ParentOrNull is null && thread.Turns.IsEmpty)
            _reviews.Start(threadId, workspace, turnId);
        if (submission != null) _apply(submission);
        _apply(started);
        source?.Bind(requestId, turnId);
        var approvalPolicy = ApprovalPolicies.Resolve(thread.ApprovalPolicyOrNull).Kind;
        var approvals = CreateGate(thread, pack);
        var scoped = _scopedMcp.Snapshot(thread, plugins);
        var harnessSettings = EffectiveHarnessSettings;
        ISubagentOrchestrator? subagents = !external && _hostGate is not null && subagentDepth < harnessSettings.MaxSubagentDepth
            ? new HostSubagentOrchestrator(this, _hostGate, threadId, turnId, subagentDepth)
            : null;
        var prior = ThreadHistory.FromCompleted(thread);
        var request = new TurnRequest(
            threadId,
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
            Customizations = knowledge,
            ContextRetention = TurnContextRetention.FromHistory(
                recovery?.Prompt ?? text,
                prior,
                rules.Text) with { StructuredState = recovery?.EarlierScope },
            HostManagesMcp = true,
            CreateCompactionClient = resolution is null ? null :
                ChatClientFactory.AuxiliaryClientFactory(resolution, resolution.Catalog.ModelRoutes.Compaction, threadId),
            CreateApprovalClient = resolution is null ? null :
                ChatClientFactory.AuxiliaryClientFactory(resolution, resolution.Catalog.ModelRoutes.Approval, threadId),
            ImagePrompt = images,
            AuditWorkspace = thread.Mode=="coding" && thread.ParentOrNull==null && workMode is not { AllowRunCommand:false,AllowWriteFile:false }
                ? (edits,token)=>_reviews.Audit(thread,turnId,edits,token) : null,
            SaveFrame = bytes => new FrameStore(_dataDirectory).Save(threadId,turnId,bytes),
            ImageInputVariant = imageVariant,
            VisionRouteConfigured = !string.IsNullOrWhiteSpace(resolution?.Catalog.ModelRoutes.Vision),
            Vision = resolution?.Catalog.ModelRoutes.Vision is { Length: > 0 } vision &&
                vision.Contains('/') && ChatClientFactory.ResolveCapabilities(resolution, vision)?.ImageInput == true
                ? new VisionRoute(vision, ChatClientFactory.AuxiliaryClientFactory(resolution, vision, threadId)!) : null,
            InitialTaskTitle = recovery?.Title,
            InitialChecks = recovery == null ? null : TurnRecovery.Checks(thread),
            InitialTasks = recovery?.Tasks,
            RetiredTasks = recovery?.Intent=="continue" ? TurnRecovery.Retired(thread).ToArray() : null,
            Subagents = subagents,
            SubagentDepth = subagentDepth,
            AllowedWritePaths = allowedWritePaths is { Count: > 0 } ? allowedWritePaths : null
        };
        var liveTurn = new TurnSession(_engine, request, approvals, _onEvent);
        _active[threadId] = liveTurn;
        if (images != null && source != null)
            _imageSenders[threadId] = (source, source.Closed.Register(liveTurn.Cancel));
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

    internal bool TrySubmitPrompt(string threadId, string text, ImagePrompt? images, Guid request, PromptSource source, out string? error)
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
        return TryQueue(threadId, images?.Description ?? text, out error, images, source, request,
            request.ToString("N"));
    }

    public bool TryQueue(string threadId, string text, out string? error, ImagePrompt? images = null,
        PromptSource? source = null, Guid request = default, string? inputId = null)
    {
        if (_closing != null) { error = "Host is closing."; return false; }
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "A queued prompt must contain text or an image.";
            return false;
        }
        var thread = _session().TryThreadOrNull(threadId);
        if (thread is null)
        {
            error = "Thread not found.";
            return false;
        }

        var durableId = string.IsNullOrWhiteSpace(inputId)
            ? "queue-" + Guid.NewGuid().ToString("N")
            : inputId.Trim();
        var existing = thread.Inputs.FirstOrDefault(input => input.Id == durableId);
        if (existing is not null)
        {
            if (existing.Kind != ThreadInputKind.Queue || existing.Text != text ||
                (images is null) != (existing.MediaIdOrNull is null))
            {
                error = "The input id is already used for different content.";
                return false;
            }

            if (existing.Status == ThreadInputStatus.Cancelled)
            {
                error = "The input was cancelled.";
                return false;
            }

            error = null;
            return true;
        }

        var queued = AhpAction.NewThreadInputSubmitted(
            threadId,
            durableId,
            ThreadInputKind.Queue,
            text,
            images is null ? FSharpOption<string>.None : FSharpOption<string>.Some(durableId));
        var reduced = Reducer.reduce(_session(), queued);
        if (reduced.IsError)
        {
            error = Describe(reduced.ErrorValue);
            return false;
        }

        if (thread.ActiveTurnOrNull is null)
        {
            if (!TryStart(threadId, text, false, 0, null, out error, images: images,
                source: source, requestId: request, submission: queued, inputId: durableId)) return false;
            return true;
        }
        if (images != null && ResolveRoute(thread, false, true, out error) == null) return false;
        _apply(queued);
        if (source != null) _queuedInputs.Add((threadId, durableId, new(source, request, images)));
        error = null;
        return true;
    }

    public bool TrySteer(string threadId, string text, out string? error, string? inputId = null)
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

        var durableId = string.IsNullOrWhiteSpace(inputId)
            ? "steer-" + Guid.NewGuid().ToString("N")
            : inputId.Trim();
        var existing = _session().TryThreadOrNull(threadId)!.Inputs.FirstOrDefault(input => input.Id == durableId);
        if (existing is not null)
        {
            if (existing.Kind != ThreadInputKind.Steer || existing.Text != text)
            {
                error = "The input id is already used for different content.";
                return false;
            }

            if (existing.Status == ThreadInputStatus.Cancelled)
            {
                error = "The input was cancelled.";
                return false;
            }

            if (existing.Status == ThreadInputStatus.Delivered)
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
            _apply(AhpAction.NewThreadInputSubmitted(
                threadId,
                durableId,
                ThreadInputKind.Steer,
                text,
                FSharpOption<string>.None));
        }

        var itemId = turn.Id + ":user:" + durableId;
        _apply(AhpAction.NewItemUpserted(threadId, turn.Id, Item.NewUserMessage(itemId, text)));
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

    public bool TryResolve(string threadId, string approvalId, Janus.Runtime.ApprovalDecision decision, Action<string> discard,
        PromptSource? source = null)
    {
        var turn = _session().TryThreadOrNull(threadId)?.ActiveTurnOrNull;
        if (turn is null)
        {
            discard(approvalId);
            return false;
        }
        bool OwnsApproval(string id) => !_imageSenders.TryGetValue(id, out var sender) ||
            sender.Source == source && !sender.Source.Closed.IsCancellationRequested;
        if (!OwnsApproval(threadId)) return false;

        if (_forwardedApprovals.TryGetValue(approvalId, out var forwarded))
        {
            if (forwarded.ChildThreadId == threadId)
            {
                // A child can answer once, but cannot grant a permission to its parent.
                if (decision is not (Janus.Runtime.ApprovalDecision.Accept or Janus.Runtime.ApprovalDecision.Decline))
                    return false;
                threadId = forwarded.ParentThreadId;
                turn = _session().TryThreadOrNull(threadId)?.ActiveTurnOrNull;
            }
            if (forwarded.ParentThreadId != threadId || turn?.Id != forwarded.ParentTurnId ||
                !OwnsApproval(threadId) || !OwnsApproval(forwarded.ChildThreadId)) return false;
            if (decision is not (Janus.Runtime.ApprovalDecision.Accept or Janus.Runtime.ApprovalDecision.Decline)
                && _active.TryGetValue(forwarded.ChildThreadId, out var child) && child.Approvals.RequiresSingleUse(approvalId))
                return false;
            _forwardedApprovals.Remove(approvalId);
            // A durable grant belongs to the approving parent. A later child Turn must
            // inherit the parent's current grants again, including any revocation.
            var childDecision = decision == Janus.Runtime.ApprovalDecision.AcceptForSession
                ? Janus.Runtime.ApprovalDecision.AcceptForTurn : decision;
            if (!_active.TryGetValue(forwarded.ChildThreadId, out var childLive)
                || !childLive.Approvals.TryResolve(approvalId, childDecision))
            {
                discard(approvalId);
                return false;
            }

            if (decision is Janus.Runtime.ApprovalDecision.AcceptForSession or Janus.Runtime.ApprovalDecision.AcceptForTurn
                && _active.TryGetValue(threadId, out var parentLive))
            {
                parentLive.Approvals.Grant(threadId, forwarded.Kind, decision == Janus.Runtime.ApprovalDecision.AcceptForTurn
                    ? ApprovalOutcomeStatus.TurnGrant : ApprovalOutcomeStatus.ThreadGrant);
            }

            var ahpDecision = ActionMapper.ToAhp(decision);
            _apply(AhpAction.NewApprovalResolved(forwarded.ChildThreadId, forwarded.ChildTurnId, approvalId, ActionMapper.ToAhp(childDecision)));
            _apply(AhpAction.NewApprovalResolved(threadId, turn.Id, approvalId, ahpDecision));
            return true;
        }

        if (decision is not (Janus.Runtime.ApprovalDecision.Accept or Janus.Runtime.ApprovalDecision.Decline)
            && _active.TryGetValue(threadId, out var pending) && pending.Approvals.RequiresSingleUse(approvalId))
            return false;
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

        if (_active.TryGetValue(ev.ThreadId, out var active) && active.Request.TurnId == ev.TurnId)
        {
            foreach (var id in active.TakeConsumedSteers())
                _apply(AhpAction.NewThreadInputDelivered(ev.ThreadId, id));
            if (ev is TurnCompletedEvent or TurnFailedEvent or TurnAbortedEvent)
            {
                // Non-model engines and cancelled Turns can end without reading
                // the mailbox. Keep the transcript, but never claim delivery.
                foreach (var input in _session().TryThreadOrNull(ev.ThreadId)!.Inputs)
                    if (input.Kind == ThreadInputKind.Steer && input.Status == ThreadInputStatus.Pending)
                        _apply(AhpAction.NewThreadInputCancelled(ev.ThreadId, input.Id));
            }
        }

        SettleUnfinishedTools(ev);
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
                CancellationToken.None, requested.SingleUse, requirePrompt: true);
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
            if (_imageSenders.Remove(ev.ThreadId, out var sender)) sender.Closed.Unregister();
            CancelChildrenForParentTurn(ev.TurnId);
            ReleaseSettledChildren(ev.TurnId);
            DiscardForwardedApprovalsForChild(ev.ThreadId, ev.TurnId);
            OnSubagentTurnEnded(ev.ThreadId);
            ConsumeQueue(ev.ThreadId);
        }
    }

    private void SettleUnfinishedTools(RuntimeEvent ev)
    {
        if (ev is not (TurnCompletedEvent or TurnFailedEvent or TurnAbortedEvent))
        {
            return;
        }

        var turn = _session().TryThreadOrNull(ev.ThreadId)?.Turns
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
                ev.ThreadId,
                ev.TurnId,
                Item.NewToolCall(tool.id, tool.server, tool.name, tool.arguments, status, output)));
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
        if (!TrySpawnSubagents(parentThreadId, parentTurnId, parentDepth, [spec], out var statuses, out error)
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
        string parentThreadId,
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

        var parent = _session().TryThreadOrNull(parentThreadId);
        if (parent is null
            || parent.ActiveTurnOrNull?.Id != parentTurnId

            || !_active.TryGetValue(parentThreadId, out var parentLive)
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

        // Pre-validate every spec before mutating session state so batch fan-out is atomic on invalid paths.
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
                parentThreadId,
                parentTurnId,
                string.IsNullOrWhiteSpace(item.Spec.TaskId) ? FSharpOption<string>.None : FSharpOption<string>.Some(item.Spec.TaskId.Trim()),
                item.Role);

            _apply(AhpAction.NewSubagentThreadCreated(childId, title, parent.Workspace, item.ChildMode, parentRef));
            if (string.Equals(item.ChildMode, "coding", StringComparison.OrdinalIgnoreCase))
            {
                _apply(AhpAction.NewThreadWorkModeSet(childId, FSharpOption<string>.Some(item.ChildWorkMode.Id)));
            }

            if (!string.IsNullOrWhiteSpace(parent.ApprovalPolicyOrNull))
            {
                _apply(AhpAction.NewThreadApprovalPolicySet(childId, FSharpOption<string>.Some(parent.ApprovalPolicyOrNull)));
            }

            var childModel = ResolveSubagentModel(parent, item.Spec.ModelTier);
            if (!string.IsNullOrWhiteSpace(childModel))
            {
                _apply(AhpAction.NewThreadModelSet(childId, FSharpOption<string>.Some(childModel)));
            }

            if (parent.ThinkingLevelOrNull is not null || parent.ContextWindowTokensOrNull.HasValue || parent.FastModeOrNull.HasValue)
            {
                _apply(AhpAction.NewThreadModelOptionsSet(childId, parent.ThinkingLevel, parent.ContextWindowTokens, parent.FastMode));
            }

            var childPrompt = HostSubagentOrchestrator.BuildChildPrompt(item.Spec, item.RelativePaths);
            var entry = new SubagentEntry(
                childId,
                parentThreadId,
                parentTurnId,
                item.Role,
                parentRef.TaskIdOrNull,
                childPrompt,
                parentDepth,
                item.CanonicalPaths,
                item.RelativePaths);
            children.Add(entry);
            _subagentsByChildThreadId[childId] = entry;
            createdEntries.Add(entry);
        }

        DrainSubagentQueue(parentThreadId, parentTurnId);

        var session = _session();
        statuses = createdEntries
            .Select(entry => ProjectSubagentEntry(session, children, entry))
            .ToArray();
        error = null;
        return true;
    }

    internal IReadOnlyList<string> GetSubagentIds(string parentThreadId, string parentTurnId)
    {
        if (!_subagentsByParentTurn.TryGetValue(parentTurnId, out var children))
        {
            return [];
        }

        return children.Select(c => c.ChildThreadId).ToArray();
    }

    internal List<Task> GetSubagentCompletionTasks(
        string parentThreadId,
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

        var byId = children.ToDictionary(c => c.ChildThreadId, StringComparer.Ordinal);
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

    internal IReadOnlyList<SubagentStatus> ReadSubagentStatuses(string parentThreadId, string parentTurnId, IReadOnlyList<string> subagentIds)
    {
        var children = _subagentsByParentTurn.TryGetValue(parentTurnId, out var list) ? list : [];
        var byId = children.ToDictionary(c => c.ChildThreadId, StringComparer.Ordinal);
        var session = _session();
        var results = new List<SubagentStatus>();
        foreach (var rawId in subagentIds)
        {
            var id = rawId?.Trim() ?? string.Empty;
            if (byId.TryGetValue(id, out var entry))
            {
                results.Add(ProjectSubagentEntry(session, children, entry));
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
            .Select(c => ProjectSubagentEntry(session, children, c))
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

        if (!entry.Started && !entry.Finished)
        {
            error = $"Subagent '{subagentId}' is queued and has not started yet.";
            return false;
        }

        if (!TrySteer(subagentId, message, out error))
        {
            return false;
        }

        status = ProjectSubagentEntry(_session(), children, entry);
        return true;
    }

    internal bool TryCancelSubagent(string parentThreadId, string parentTurnId, string subagentId, out string? error)
    {
        if (!_subagentsByParentTurn.TryGetValue(parentTurnId, out var children)
            || children.FirstOrDefault(c => string.Equals(c.ChildThreadId, subagentId, StringComparison.Ordinal)) is not { } entry)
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

    private void OnSubagentTurnEnded(string childThreadId)
    {
        if (!_subagentsByChildThreadId.TryGetValue(childThreadId, out var entry))
        {
            return;
        }

        entry.Watch.Stop();
        entry.Finished = true;
        entry.Completion.TrySetResult(true);
        DrainSubagentQueue(entry.ParentThreadId, entry.ParentTurnId);
        ReleaseSettledChildren(entry.ParentTurnId);
    }

    private void DrainSubagentQueue(string parentThreadId, string parentTurnId)
    {
        if (_closing != null)
        {
            return;
        }

        var parent = _session().TryThreadOrNull(parentThreadId);
        if (parent is null
            || parent.ActiveTurnOrNull?.Id != parentTurnId
            || !_active.TryGetValue(parentThreadId, out var parentLive)
            || parentLive.IsCancellationRequested)
        {
            return;
        }

        if (!_subagentsByParentTurn.TryGetValue(parentTurnId, out var children))
        {
            return;
        }

        var maxConcurrent = MaxConcurrentSubagents;
        var runningCount = children.Count(c => c.Started && !c.Finished && _active.ContainsKey(c.ChildThreadId));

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

    private bool StartSubagentEntry(SubagentEntry entry, TurnSession parentLive)
    {
        entry.Started = true;
        entry.Watch.Start();
        if (!TryStart(
                entry.ChildThreadId,
                entry.ChildPrompt,
                forceCompact: false,
                subagentDepth: entry.ParentDepth + 1,
                allowedWritePaths: entry.CanonicalWritablePaths,
                out var error))
        {
            entry.Watch.Stop();
            entry.Finished = true;
            var failTurnId = Guid.NewGuid().ToString("N");
            var started = ActionMapper.StartTurn(entry.ChildThreadId, failTurnId, entry.ChildPrompt);
            if (!Reducer.reduce(_session(), started).IsError)
            {
                _apply(started);
                _apply(AhpAction.NewTurnFailed(entry.ChildThreadId, failTurnId, error ?? "Unable to start subagent."));
            }

            entry.Completion.TrySetResult(true);
            return false;
        }

        if (_active.TryGetValue(entry.ChildThreadId, out var childLive))
        {
            foreach (var kind in Enum.GetValues<ApprovalKind>())
            {
                if (parentLive.Approvals.Source(entry.ParentThreadId, kind) is { } grant)
                {
                    childLive.Approvals.Grant(entry.ChildThreadId, kind, grant);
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
        var started = ActionMapper.StartTurn(entry.ChildThreadId, turnId, entry.ChildPrompt);
        if (!Reducer.reduce(_session(), started).IsError)
        {
            _apply(started);
            _apply(AhpAction.NewTurnAborted(entry.ChildThreadId, turnId, reason));
        }

        entry.Completion.TrySetResult(true);
    }

    private static SubagentStatus ProjectSubagentEntry(Session session, List<SubagentEntry> siblings, SubagentEntry entry)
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
            session.TryThreadOrNull(entry.ChildThreadId),
            entry.ChildThreadId,
            entry.Role,
            entry.TaskId,
            entry.Watch,
            started: entry.Started,
            cancelledBeforeStart: entry.CancelledBeforeStart,
            queuePosition: queuePosition,
            relativeWritablePaths: entry.RelativeWritablePaths);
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

        const string prefix = "[仅本次] ";
        var summary = requested.SingleUse && requested.Summary.StartsWith(prefix, StringComparison.Ordinal)
            ? requested.Summary[prefix.Length..] : requested.Summary;
        var forwardedItem = Item.NewApproval(
            "sub:" + requested.ItemId,
            requested.ApprovalId,
            requested.Kind.ToString(),
            (requested.SingleUse ? prefix : "") + $"[Subagent: {parentRef.Role}] {summary}",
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

    private void ReleaseSettledChildren(string parentTurnId)
    {
        if (!_subagentsByParentTurn.TryGetValue(parentTurnId, out var entries) || entries.Any(e => !e.Finished)) return;
        if (entries.Count > 0 && _active.TryGetValue(entries[0].ParentThreadId, out var parent)
            && parent.Request.TurnId == parentTurnId) return;
        _subagentsByParentTurn.Remove(parentTurnId);
        foreach (var entry in entries) _subagentsByChildThreadId.Remove(entry.ChildThreadId);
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
            else if (_active.TryGetValue(entry.ChildThreadId, out var childLive))
            {
                childLive.Cancel();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var session in _closing ?? _active.Values.ToArray())
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }

        _active.Clear();
        if (_engine is IAsyncDisposable disposable)
        {
            await disposable.DisposeAsync().ConfigureAwait(false);
        }
    }

    internal void ResumePendingInputs()
    {
        foreach (var thread in _session().Threads.ToArray())
        {
            if (thread.ActiveTurnOrNull is not null)
            {
                continue;
            }

            // The bytes never enter the rollout. Cancel *all* orphaned media
            // before restarting the remaining inputs in their original order.
            foreach (var input in thread.Inputs)
                if (input.Status == ThreadInputStatus.Pending && input.MediaIdOrNull != null)
                    _apply(AhpAction.NewThreadInputCancelled(thread.Id, input.Id));
            ConsumeQueue(thread.Id);
        }
    }

    // Called under the Host gate, before cancellation can run terminal callbacks.
    internal void BeginShutdown()
    {
        _closing = _active.Values.ToArray();
        foreach (var (threadId, id, input) in _queuedInputs.ToArray())
        {
            if (input.HasImages)
                _apply(AhpAction.NewThreadInputCancelled(threadId, id));
            input.Drop();
        }
        _queuedInputs.Clear();
    }

    public void ClearQueue(string threadId)
    {
        if (_session().TryThreadOrNull(threadId) != null)
            _apply(AhpAction.NewThreadPromptCleared(threadId));
        foreach (var entry in _queuedInputs.Where(q => q.ThreadId == threadId)) entry.Input.Drop();
        _queuedInputs.RemoveAll(q => q.ThreadId == threadId);
    }

    internal void ReleaseDeletedQueues()
    {
        foreach (var id in _queuedInputs.Select(q => q.ThreadId).Distinct().ToArray())
            if (_session().TryThreadOrNull(id) == null) ClearQueue(id);
    }

    public void DropQueue(string threadId)
    {
        if (_session().TryThreadOrNull(threadId) is null)
        {
            return;
        }

        var inputId = _session().TryThreadOrNull(threadId)?.Inputs
            .FirstOrDefault(input => input.Kind == ThreadInputKind.Queue && input.Status == ThreadInputStatus.Pending)?.Id;
        if (inputId is null)
        {
            return;
        }

        _apply(AhpAction.NewThreadInputCancelled(threadId, inputId));
        TakeQueuedPrompt(threadId, inputId)?.Drop();
    }

    private QueuedInput? TakeQueuedPrompt(string threadId, string inputId)
    {
        for (var i = _queuedInputs.Count - 1; i >= 0; i--)
        {
            var entry = _queuedInputs[i];
            if (entry.ThreadId == threadId && entry.InputId == inputId)
            {
                _queuedInputs.RemoveAt(i);
                return entry.Input;
            }
        }

        return null;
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
            foreach (var entry in _subagentsByChildThreadId.Values.Where(e => e.ParentThreadId == threadId && !e.Finished))
                RevokeGrant(entry.ChildThreadId, kindName);
        }
    }

    private void ConsumeQueue(string threadId)
    {
        while (_closing == null && _session().TryThreadOrNull(threadId) is { } thread)
        {
            var durable = thread.Inputs.FirstOrDefault(input => input.Status == ThreadInputStatus.Pending);
            if (durable is null)
            {
                return;
            }

            var queued = durable.Text;
            var input = TakeQueuedPrompt(threadId, durable.Id);
            if (string.IsNullOrWhiteSpace(queued))
            {
                _apply(AhpAction.NewThreadInputCancelled(threadId, durable.Id));
                input?.Drop();
                continue;
            }
            var images = input?.Take();
            if (durable.MediaIdOrNull != null && (images == null || input == null || input.Source.Closed.IsCancellationRequested))
            {
                _apply(AhpAction.NewThreadInputCancelled(threadId, durable.Id));
                input?.Drop();
                continue;
            }
            if (TryStart(threadId, queued, false, 0, null, out var error, images: images,
                source: input?.Source, requestId: input?.Request ?? default, inputId: durable.Id)) return;

            var turnId = Guid.NewGuid().ToString("N");
            _apply(ActionMapper.StartTurn(threadId, turnId, queued, images == null ? "new" : ImagePrompt.Intent, durable.Id));
            input?.Source.Bind(input.Request, turnId);
            _apply(AhpAction.NewTurnFailed(threadId, turnId, error ?? "Could not start queued turn."));
        }
    }

    private static ApprovalGate CreateGate(AhpThread thread, IMode mode)
    {
        var approvals = new ApprovalGate();
        foreach (var kind in mode.DefaultGrants)
        {
            approvals.Grant(thread.Id, kind, ApprovalOutcomeStatus.ModeGrant);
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
