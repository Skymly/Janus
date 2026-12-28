using System.Text.Json;
using Janus.Ahp;
using Janus.Protocols.Worker;
using Janus.Runtime;
using Microsoft.FSharp.Core;
using AhpAction = Janus.Ahp.Action;
using ApprovalDecision = Janus.Runtime.ApprovalDecision;
using AhpTurn = Janus.Ahp.Turn;

namespace Janus.Host;

public sealed partial class JanusHost : IAhpPromptClient, IAsyncDisposable
{
    private readonly RolloutStore _rollout;
    private readonly string _dataDirectory;
    private readonly HostModelCatalog _models;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TurnDirector _turns;
    private readonly WorkspaceReviews _reviews;
    internal int TrackedSubagentCount => _turns.TrackedSubagentCount;
    private readonly SessionMcpDefinitions _mcpDefinitions;
    private readonly ScopedMcpRegistry _scopedMcp;
    private readonly HookRegistry _hooks;
    private readonly PluginCatalog _plugins;
    private readonly List<InProcessAhpClient> _subscribers = [];
    private HostState _hostState;
    private int _disposed;

    internal static IMcpClient? StartMcp(McpStartRequest request) =>
        request.Remote is { } remote
            ? new McpHttpClient(request.Name, remote.Url, remote.Transport == "sse", request.Environment)
            : ChatClientFactory.TryCreateClient(request.Command, request.Arguments,
                request.Name, request.Environment, string.IsNullOrEmpty(request.Workspace) ? null : request.Workspace);

    public JanusHost(string dataDirectory, ITurnEngine engine, Func<ProviderResolution>? providers = null)
        : this(dataDirectory, engine, providers, StartMcp, harnessSettings: null)
    {
    }

    public JanusHost(string dataDirectory, ITurnEngine engine, HarnessRuntimeSettings harnessSettings, Func<ProviderResolution>? providers = null)
        : this(dataDirectory, engine, providers, StartMcp, harnessSettings)
    {
    }

    internal JanusHost(string dataDirectory, ITurnEngine engine, Func<ProviderResolution>? providers, Func<string, string?, string, IMcpClient?> startMcp)
        : this(dataDirectory, engine, providers, request => startMcp(request.Command, request.Arguments, request.Name), harnessSettings: null)
    {
    }

    internal JanusHost(string dataDirectory, ITurnEngine engine, Func<ProviderResolution>? providers, Func<McpStartRequest, IMcpClient?> startMcp, HarnessRuntimeSettings? harnessSettings = null, TimeProvider? clock = null)
    {
        _repairClock = clock ?? TimeProvider.System;
        IsScripted = engine is ScriptedTurnEngine or CompositeTurnEngine { IsScripted: true };
        _dataDirectory = Path.GetFullPath(dataDirectory);
        Directory.CreateDirectory(dataDirectory);
        _rollout = new RolloutStore(Path.Combine(dataDirectory, "rollout.jsonl"));
        _models = new HostModelCatalog(providers);
        _mcpDefinitions = new SessionMcpDefinitions(dataDirectory);
        _plugins = new PluginCatalog(_dataDirectory);
        _scopedMcp = new ScopedMcpRegistry(_dataDirectory, _mcpDefinitions, startMcp, _plugins);
        _hooks = new HookRegistry(_dataDirectory, _plugins);
        _hostState = HostResume.ReplayStamped(_rollout.ReadAllStamped(), action =>
        {
            if (action is AhpAction.SessionMcpAttached attached)
            {
                _mcpDefinitions.RememberLegacy(attached.name, attached.command, attached.arguments);
            }
            else if (action is AhpAction.SessionMcpRegistered registered)
            {
                _mcpDefinitions.RememberProtected(registered.definitionId);
            }
        });
        foreach (var session in _hostState.Sessions)
        {
            foreach (var binding in session.McpBindings)
            {
                if (_mcpDefinitions.Find(binding.Name, binding.DefinitionId) is null)
                {
                    var missing = AhpAction.NewSessionMcpTrustChanged(session.Id, binding.Name, binding.DefinitionId, McpTrust.Missing);
                    _hostState = Reducer.reduce(_hostState, missing).ResultValue;
                }
            }
        }
        _reviews = new WorkspaceReviews(_dataDirectory);
        _turns = new TurnDirector(_reviews, engine, _models, () => _hostState, Apply, OnRuntimeEventAsync, dataDirectory, _scopedMcp, _hooks, _plugins, _gate, harnessSettings);
        foreach (var action in HostResume.AbortLeftovers(_hostState))
        {
            Apply(action);
        }
        // Use the same gate as a live submission. A synchronous engine may
        // complete before startup has registered the recovered Turn.
        _gate.Wait();
        try { _turns.ResumePendingInputs(); }
        finally { _gate.Release(); }
    }

    internal bool IsScripted { get; }
    public string DefaultCoworkWorkspace => WorkspacePath.Resolve(_dataDirectory, "cowork", "");
    public HostState Snapshot => _hostState;
    public WorkerObservation[] Workers => _turns.Workers;
    public DiagnosticSnapshot GetDiagnostics(string sessionId, string area) => _turns.Diagnostics.Read(sessionId, area);
    public JanusBuild HostBuild => JanusBuildInfo.Current;

    public event EventHandler? SnapshotChanged;

    public event EventHandler<AhpAction>? ActionApplied;

    internal event EventHandler<(AhpAction Action, long TimestampUtc)>? ActionAppliedStamped;

    public IReadOnlyList<string> DiscardedApprovals { get; private set; } = [];

    public InProcessAhpClient Subscribe()
    {
        _gate.Wait();
        try
        {
            var client = new InProcessAhpClient(this);
            client.ReplaceSnapshot(_hostState);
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

    public string CreateSession(string title, string workspace, string? mode = null)
    {
        if (!TryCreateSession(title, workspace, mode, out var sessionId, out var error))
        {
            throw new InvalidOperationException(error ?? WorkspacePath.MissingFolder);
        }

        return sessionId!;
    }

    public bool TryCreateSession(string title, string workspace, string? mode, out string? sessionId, out string? error)
    {
        var resolvedMode = string.IsNullOrWhiteSpace(mode) ? "coding" : mode;
        _gate.Wait();
        try
        {
            if (!WorkspacePath.TryAccept(resolvedMode, workspace, out var accepted, out error))
            {
                sessionId = null;
                return false;
            }

            var resolvedWorkspace = WorkspacePath.Resolve(_dataDirectory, resolvedMode, accepted);
            sessionId = Guid.NewGuid().ToString("N");
            Apply(AhpAction.NewSessionCreated(sessionId, title, resolvedWorkspace, resolvedMode));
            error = null;
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool TryStartTurn(string sessionId, string text, out string? error)
    {
        var observed = FindSession(sessionId);
        var baseline = observed is { Mode: "coding", ParentOrNull: null, Turns.IsEmpty: true }
            ? _reviews.Prepare(WorkspacePath.Resolve(_dataDirectory, observed.Mode, observed.Workspace)) : null;
        _gate.Wait();
        try
        {
            if (baseline != null && !ReferenceEquals(observed, FindSession(sessionId)))
            {
                error = "Session changed during workspace capture. Check the current state.";
                return false;
            }
            return _turns.TryStart(sessionId, text, false, 0, null, out error, baseline: baseline);
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool SupportsImagePrompts => _turns.SupportsImagePrompts;

    public bool TrySubmitPrompt(string sessionId, string text, ImagePrompt? images, Guid request, PromptSource source, out string? error)
    {
        _gate.Wait();
        try
        {
            if (_disposed != 0) { error = "Host disposed."; return false; }
            return _turns.TrySubmitPrompt(sessionId, text, images, request, source, out error);
        }
        finally { _gate.Release(); }
    }

    public byte[]? ReadFrame(string sessionId,string turnId,string artifactId)
    {
        if (!Guid.TryParseExact(artifactId,"N",out _)) return null;
        var turn = FindSession(sessionId)?.Turns.FirstOrDefault(t=>t.Id==turnId);
        if (turn == null) return null;
        foreach (var item in turn.Items.OfType<Item.ToolCall>())
        {
            if (item.server != CheckResult.Server || item.name != "Frame" || !item.status.IsCompleted ||
                !item.id.EndsWith(":frame",StringComparison.Ordinal)) continue;
            try
            {
                if (JsonSerializer.Deserialize<FrameEvidence>(item.arguments) is { } frame && frame.ArtifactId==artifactId)
                    return new FrameStore(_dataDirectory).Read(sessionId,turnId,frame);
            }
            catch (JsonException) { }
        }
        return null;
    }

    public WorkspaceReview ReviewWorkspace(string sessionId, bool existingOnly = false)
    {
        var snapshot = Snapshot;
        if (snapshot.TrySessionOrNull(sessionId) is not { } session) return WorkspaceReview.Unavailable;
        var recorded = snapshot.RecordedChangesFor(sessionId).Where(c => c.Item1?.Value == session.Workspace).SelectMany(c => c.Item2.Files)
            .Where(f => f.Status.IsApplied).Select(f => f.Path);
        if (existingOnly) return new WorkspaceReview(false, true, WorkspaceReviews.CountExisting(session.Workspace, recorded), []);
        return _reviews.Review(sessionId, session.Workspace, recorded, session.Turns.FirstOrDefault()?.Id);
    }

    /// <summary>Pure projection shared with attach clients, including legacy verification recovery.</summary>
    public static bool CanContinue(Session session) => TurnRecovery.CanContinue(session);

    /// <summary>Explain a superseded historical verdict without rewriting the original Items.</summary>
    public static string? VerificationReconciliation(Session session) => TurnRecovery.Reconciliation(session);

    public bool TryRecoverTurn(string sessionId, string expectedTurnId, bool retry, out string? error)
    {
        _gate.Wait();
        try
        {
            return _turns.TryRecover(sessionId, expectedTurnId, retry, out error);
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool QueueTurn(string sessionId, string text, out string? error) =>
        QueueTurn(sessionId, text, out error, null);

    public bool QueueTurn(string sessionId, string text, out string? error, string? inputId)
    {
        _gate.Wait();
        try
        {
            return _turns.TryQueue(sessionId, text, out error, inputId: inputId);
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool Steer(string sessionId, string text, out string? error) =>
        Steer(sessionId, text, out error, null);

    public bool Steer(string sessionId, string text, out string? error, string? inputId)
    {
        _gate.Wait();
        try
        {
            return _turns.TrySteer(sessionId, text, out error, inputId);
        }
        finally
        {
            _gate.Release();
        }
    }

    public string? ForkSession(string sessionId, string turnId, out string? error)
    {
        string? forkedSessionId = null;
        _gate.Wait();
        try
        {
            var id = Guid.NewGuid().ToString("N");
            var forked = AhpAction.NewSessionForked(id, sessionId, turnId);
            var reduced = Reducer.reduce(_hostState, forked);
            if (reduced.IsError)
            {
                error = Describe(reduced.ErrorValue);
                return null;
            }

            if (!_scopedMcp.ForkOverrides(sessionId, id, out error)) return null;
            if (!_hooks.ForkOverrides(sessionId, id, out error)) return null;
            Apply(forked);
            error = null;
            forkedSessionId = id;
        }
        finally
        {
            _gate.Release();
        }

        return forkedSessionId;
    }

    public bool RollbackSession(string sessionId, int n, out string? error)
    {
        _gate.Wait();
        try
        {
            var rolledBack = AhpAction.NewSessionRolledBack(sessionId, n);
            var reduced = Reducer.reduce(_hostState, rolledBack);
            if (reduced.IsError)
            {
                error = Describe(reduced.ErrorValue);
                return false;
            }

            Apply(rolledBack);
            if (_hostState.TrySessionOrNull(sessionId)!.Turns.IsEmpty) _reviews.Forget(sessionId);
            error = null;
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool SetSessionTitle(string sessionId, string title, out string? error)
    {
        _gate.Wait();
        try
        {
            var setTitle = AhpAction.NewSessionTitleSet(sessionId, title);
            var reduced = Reducer.reduce(_hostState, setTitle);
            if (reduced.IsError)
            {
                error = Describe(reduced.ErrorValue);
                return false;
            }

            Apply(setTitle);
            error = null;
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool SetSessionPinned(string sessionId, bool pinned, out string? error) =>
        SetSessionMark(AhpAction.NewSessionPinnedSet(sessionId, pinned), out error);

    public bool SetSessionArchived(string sessionId, bool archived, out string? error) =>
        SetSessionMark(AhpAction.NewSessionArchivedSet(sessionId, archived), out error);

    private bool SetSessionMark(AhpAction action, out string? error)
    {
        _gate.Wait();
        try
        {
            return TryCommitSessionUpdate(action, out error);
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool TryListModels(out string[] modelIds, out string? error) => _models.TryList(out modelIds, out error);

    public bool TryGetModelCatalog(out HostModels catalog, out string? error) => _models.TryGetCatalog(out catalog, out error);

    public bool SetModelRoute(string role, string? modelId, out string? error) => _models.SetRoute(role, modelId, out error);

    public bool TryListModelDescriptors(out ModelDescriptor[] descriptors, out string? error) =>
        _models.TryListDescriptors(out descriptors, out error);

    public bool SetSessionModelOptions(string sessionId, string? thinkingLevel, int? contextWindowTokens, bool? fastMode, out string? error)
    {
        _gate.Wait();
        try
        {
            var session = FindSession(sessionId);
            if (session is null)
            {
                error = "Thread not found.";
                return false;
            }

            if (string.Equals(session.Mode, "external", StringComparison.OrdinalIgnoreCase))
            {
                error = "External Threads manage model options in the external agent.";
                return false;
            }

            string? normalizedThinking = null;
            if (!string.IsNullOrWhiteSpace(thinkingLevel))
            {
                if (!ModelCapabilityRegistry.IsCanonicalThinkingLevel(thinkingLevel))
                {
                    error = $"Unsupported thinking level '{thinkingLevel}'.";
                    return false;
                }

                normalizedThinking = thinkingLevel.Trim().ToLowerInvariant();
            }

            if (contextWindowTokens is int tokens && tokens <= 0)
            {
                error = "Context window tokens must be positive.";
                return false;
            }

            var thinkingOpt = normalizedThinking is null
                ? FSharpOption<string>.None
                : FSharpOption<string>.Some(normalizedThinking);
            var contextOpt = contextWindowTokens is int cw
                ? FSharpOption<int>.Some(cw)
                : FSharpOption<int>.None;
            var fastOpt = fastMode is bool fm
                ? FSharpOption<bool>.Some(fm)
                : FSharpOption<bool>.None;

            return TryCommitSessionUpdate(
                AhpAction.NewSessionModelOptionsSet(sessionId, thinkingOpt, contextOpt, fastOpt),
                out error);
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool SetSessionModel(string sessionId, string? modelId, out string? error)
    {
        _gate.Wait();
        try
        {
            var session = FindSession(sessionId);
            if (session is null)
            {
                error = "Thread not found.";
                return false;
            }

            if (modelId is not null)
            {
                if (session.Mode == "external")
                {
                    error = "External Threads use the model selected by the external agent.";
                    return false;
                }

                if (!_models.TryList(out var modelIds, out error))
                {
                    return false;
                }

                if (!modelIds.Contains(modelId, StringComparer.Ordinal))
                {
                    error = $"Model '{modelId}' is unavailable in the Host catalog.";
                    return false;
                }
            }

            var choice = modelId is null ? FSharpOption<string>.None : FSharpOption<string>.Some(modelId);
            return TryCommitSessionUpdate(AhpAction.NewSessionModelSet(sessionId, choice), out error);
        }
        finally
        {
            _gate.Release();
        }
    }

    public string? SwitchSessionMode(string sessionId, string choice, string workspace, string title, out string? error)
    {
        IReadOnlyList<Task> doomed = [];
        _gate.Wait();
        try
        {
            var source = FindSession(sessionId);
            if (source is null)
            {
                error = "Thread not found.";
                return null;
            }

            var mode = choice == "cowork" ? "cowork" : "coding";
            var expected = mode == "coding" ? "cowork" : "coding";
            if (!string.Equals(source.Mode, expected, StringComparison.OrdinalIgnoreCase)
                || choice is not ("ask" or "plan" or "code" or "cowork"))
            {
                error = "Unsupported mode transition.";
                return null;
            }

            // A blank draft keeps its selected project. A new CoWork Session gets the personal workspace.
            var path = mode == "cowork" ? (Reducer.canSwitchModeInPlace(source) ? source.Workspace : "") : workspace;
            if (!WorkspacePath.TryAccept(mode, path, out var accepted, out error))
                return null;

            var target = Reducer.canSwitchModeInPlace(source) ? sessionId : Guid.NewGuid().ToString("N");
            var root = WorkspacePath.Resolve(_dataDirectory, mode, accepted);
            var workMode = mode == "coding" ? FSharpOption<string>.Some(choice) : null;
            var action = AhpAction.NewSessionModeSwitched(sessionId, target, title, root, mode, workMode);
            if (!TryCommitSessionUpdate(action, out error))
                return null;

            if (target == sessionId)
            {
                doomed = _scopedMcp.RemoveSession(sessionId);
                _reviews.Forget(sessionId);
            }
            return target;
        }
        finally
        {
            _gate.Release();
            FinishMcpCleanup(doomed);
        }
    }

    public bool SetSessionWorkMode(string sessionId, string? workMode, out string? error)
    {
        _gate.Wait();
        try
        {
            var session = FindSession(sessionId);
            if (session is null)
            {
                error = "Thread not found.";
                return false;
            }

            if (!string.Equals(session.Mode, "coding", StringComparison.OrdinalIgnoreCase))
            {
                error = "Work mode is only supported for coding Threads.";
                return false;
            }

            FSharpOption<string> choice;
            if (workMode is null)
            {
                choice = FSharpOption<string>.None;
            }
            else if (WorkModes.TryResolve(workMode, out var resolved) && resolved is not null)
            {
                choice = FSharpOption<string>.Some(resolved.Id);
            }
            else
            {
                error = $"Unsupported coding work mode '{workMode}'.";
                return false;
            }

            return TryCommitSessionUpdate(AhpAction.NewSessionWorkModeSet(sessionId, choice), out error);
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool SetSessionApprovalPolicy(string sessionId, string? approvalPolicy, out string? error)
    {
        _gate.Wait();
        try
        {
            var session = FindSession(sessionId);
            if (session is null)
            {
                error = "Thread not found.";
                return false;
            }

            if (string.Equals(session.Mode, "external", StringComparison.OrdinalIgnoreCase))
            {
                error = "Approval policy is managed by the external agent.";
                return false;
            }

            FSharpOption<string> choice;
            if (approvalPolicy is null)
            {
                choice = FSharpOption<string>.None;
            }
            else if (ApprovalPolicies.TryResolve(approvalPolicy, out var resolved) && resolved is not null)
            {
                choice = FSharpOption<string>.Some(resolved.Id);
            }
            else
            {
                error = $"Unsupported approval policy '{approvalPolicy}'.";
                return false;
            }

            return TryCommitSessionUpdate(AhpAction.NewSessionApprovalPolicySet(sessionId, choice), out error);
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool TryCommitSessionUpdate(AhpAction action, out string? error)
    {
        if (_disposed != 0)
        {
            error = "Host disposed.";
            return false;
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var reduced = Reducer.reduceAt(FSharpOption<long>.Some(now), _hostState, action);
        if (reduced.IsError)
        {
            error = Describe(reduced.ErrorValue);
            return false;
        }

        if (!ReferenceEquals(_hostState, reduced.ResultValue))
        {
            Commit(action, reduced.ResultValue, now);
        }

        error = null;
        return true;
    }

    public bool SetSessionWorkspace(string sessionId, string workspace, out string? error)
    {
        IReadOnlyList<Task> doomed = [];
        _gate.Wait();
        try
        {
            var session = FindSession(sessionId);
            if (session is null)
            {
                error = "Thread not found.";
                return false;
            }

            if (!WorkspacePath.TryAccept(session.Mode, workspace, out var accepted, out error))
            {
                return false;
            }

            var setWorkspace = AhpAction.NewSessionWorkspaceSet(sessionId, accepted);
            var reduced = Reducer.reduce(_hostState, setWorkspace);
            if (reduced.IsError)
            {
                error = Describe(reduced.ErrorValue);
                return false;
            }

            if (accepted != session.Workspace)
            {
                doomed = _scopedMcp.RemoveSession(sessionId);
                _reviews.Forget(sessionId);
            }
            Apply(setWorkspace);
            error = null;
            return true;
        }
        finally
        {
            _gate.Release();
            FinishMcpCleanup(doomed);
        }
    }

    public bool CloseSession(string sessionId, out string? error)
    {
        IReadOnlyList<Task> cleanup;
        _gate.Wait();
        try
        {
            var session = _hostState.TrySessionOrNull(sessionId);
            if (session == null) { error = "Thread not found."; return false; }
            if (session.ActiveTurnOrNull != null) { error = "A turn is in progress."; return false; }
            cleanup = _scopedMcp.RemoveSession(sessionId, revoke: false);
            error = null;
        }
        finally { _gate.Release(); }
        FinishMcpCleanup(cleanup);
        return true;
    }

    public bool DeleteSession(string sessionId, out string? error)
    {
        IReadOnlyList<Task> doomed = [];
        var ok = false;
        _gate.Wait();
        try
        {
            if (_disposed != 0)
            {
                error = "Host disposed.";
                return false;
            }

            var deleted = AhpAction.NewSessionDeleted(sessionId);
            var reduced = Reducer.reduce(_hostState, deleted);
            if (reduced.IsError)
            {
                error = Describe(reduced.ErrorValue);
                return false;
            }

            doomed = _scopedMcp.RemoveSession(sessionId);
            _reviews.Forget(sessionId);
            Apply(deleted);
            _turns.ReleaseDeletedQueues();
            error = null;
            ok = true;
        }
        finally
        {
            _gate.Release();
        }

        FinishMcpCleanup(doomed);
        return ok;
    }

    public bool CompactSession(string sessionId, out string? error)
    {
        _gate.Wait();
        try
        {
            var session = _hostState.TrySessionOrNull(sessionId);
            if (session is null)
            {
                error = "Thread not found.";
                return false;
            }

            if (session.ActiveTurnOrNull is not null)
            {
                error = "A turn is already in progress.";
                return false;
            }

            if (session.Turns.Length == 0)
            {
                error = "Nothing to compact.";
                return false;
            }

            return _turns.TryStart(sessionId, "Compact", forceCompact: true, out error);
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool Interrupt(string sessionId, out string? error)
    {
        _gate.Wait();
        try
        {
            return _turns.TryInterrupt(sessionId, out error);
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool StopTurn(string sessionId, out string? error)
    {
        _gate.Wait();
        try
        {
            return _turns.TryStop(sessionId, out error);
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool ClearQueue(string sessionId, out string? error)
    {
        _gate.Wait();
        try
        {
            error = null;
            _turns.ClearQueue(sessionId);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool DropQueue(string sessionId, out string? error)
    {
        _gate.Wait();
        try
        {
            error = null;
            _turns.DropQueue(sessionId);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool ResolveApproval(string sessionId, string approvalId, bool accept) =>
        ResolveApproval(sessionId, approvalId, accept ? ApprovalDecision.Accept : ApprovalDecision.Decline);

    public bool ResolveApproval(string sessionId, string approvalId, ApprovalDecision decision) =>
        ResolvePromptApproval(sessionId, approvalId, decision, null);

    public bool ResolvePromptApproval(string sessionId, string approvalId, ApprovalDecision decision, PromptSource? source)
    {
        _gate.Wait();
        try
        {
            return _turns.TryResolve(sessionId, approvalId, decision, LogDiscard, source);
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool AttachSessionMcp(string sessionId, string name, string command, string? arguments, out string? error)
    {
        IReadOnlyList<Task> replaced = [];
        _gate.Wait();
        try
        {
            if (_disposed != 0)
            {
                error = "Host disposed.";
                return false;
            }
            if (FindSession(sessionId) is null)
            {
                error = "Thread not found.";
                return false;
            }
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(command))
            {
                error = "MCP name and command are required.";
                return false;
            }

            name = name.Trim();
            if (!_mcpDefinitions.TryRegister(name, command, arguments ?? "", out var id, out error))
            {
                return false;
            }

            replaced = _scopedMcp.RemoveSession(sessionId, name, revoke: false);
            Apply(AhpAction.NewSessionMcpRegistered(sessionId, name, id));
            error = null;
            return true;
        }
        finally
        {
            _gate.Release();
            FinishMcpCleanup(replaced);
        }
    }

    public bool ReconcileSessionMcp(string sessionId, SessionMcpDeclaration[] declarations, out string? error)
    {
        IReadOnlyList<Task> doomed = [];
        _gate.Wait();
        try
        {
            if (_disposed != 0)
            {
                error = "Host disposed.";
                return false;
            }
            var session = FindSession(sessionId);
            if (session is null)
            {
                error = "Thread not found.";
                return false;
            }
            if (declarations is null || declarations.Any(declaration =>
                declaration is null || string.IsNullOrWhiteSpace(declaration.Name) ||
                string.IsNullOrWhiteSpace(declaration.Command) || declaration.Arguments is null))
            {
                error = "Invalid MCP declarations.";
                return false;
            }

            doomed = _scopedMcp.RemoveSession(sessionId);
            if (declarations.Length == 0)
            {
                foreach (var binding in session.McpBindings)
                {
                    if (binding.Trust == McpTrust.Trusted)
                    {
                        Apply(AhpAction.NewSessionMcpTrustChanged(sessionId, binding.Name, binding.DefinitionId, McpTrust.Pending));
                    }
                }
            }
            else
            {
                var staged = new List<(string Name, string Id, bool Available)>(declarations.Length);
                foreach (var declaration in declarations)
                {
                    var name = declaration.Name.Trim();
                    var available = _mcpDefinitions.TryRegister(name, declaration.Command, declaration.Arguments, out var id, out _);
                    if (!available) _mcpDefinitions.RememberProtected(id);
                    staged.Add((name, id, available));
                }

                if (!session.McpBindings.IsEmpty)
                {
                    Apply(AhpAction.NewSessionMcpCleared(sessionId));
                }
                foreach (var (name, id, available) in staged)
                {
                    Apply(AhpAction.NewSessionMcpRegistered(sessionId, name, id));
                    if (!available)
                    {
                        Apply(AhpAction.NewSessionMcpTrustChanged(sessionId, name, id, McpTrust.Missing));
                    }
                }
            }

            error = null;
            return true;
        }
        finally
        {
            _gate.Release();
            FinishMcpCleanup(doomed);
        }
    }

    public bool TryDiscoverSessionMcp(string sessionId, out McpDiscoveryResult discovery, out string? error)
    {
        var session = Volatile.Read(ref _hostState).TrySessionOrNull(sessionId);
        if (session is null)
        {
            discovery = McpDiscoveryResult.Empty;
            error = "Thread not found.";
            return false;
        }
        discovery = _scopedMcp.Discover(session);
        error = null;
        return true;
    }

    public bool TryDescribeMcpDefinition(string sessionId, string definitionId, string configHash, out string preview, out string? error)
    {
        preview = "";
        var session = Volatile.Read(ref _hostState).TrySessionOrNull(sessionId);
        if (session is null) { error = "Thread not found."; return false; }
        return _scopedMcp.Describe(session, definitionId, configHash, out preview, out error);
    }

    public bool TryDiscoverKnowledge(string sessionId, out KnowledgeDiscovery discovery, out string? error)
    {
        var session = Volatile.Read(ref _hostState).TrySessionOrNull(sessionId);
        if (session is null) { discovery = KnowledgeDiscovery.Empty; error = "Thread not found."; return false; }
        var workspace = CustomizationsWorkspace(session);
        var plugins = _plugins.Active(workspace);
        discovery = new KnowledgeCatalog(_dataDirectory).Build(workspace, session.Mode, session.WorkModeOrNull, plugins).Discovery
            with { Hooks = _hooks.Discover(session, workspace, plugins) };
        error = null;
        return true;
    }

    public bool TryDiscoverPlugins(string sessionId, out PluginDiscovery discovery, out string? error)
    {
        var session = Volatile.Read(ref _hostState).TrySessionOrNull(sessionId);
        if (session is null) { discovery = PluginDiscovery.Empty; error = "Thread not found."; return false; }

        var workspace = CustomizationsWorkspace(session);
        var scan = _plugins.Scan(workspace);
        discovery = scan.View(scan.Packages.IsEmpty ? [] : StandaloneMembers());
        error = null;
        return true;

        IEnumerable<PluginMember> StandaloneMembers()
        {
            var knowledge = new KnowledgeCatalog(_dataDirectory).Build(workspace, session.Mode, session.WorkModeOrNull).Discovery;
            foreach (var skill in knowledge.Skills) yield return new(PluginMemberKind.Skill, skill.Name, skill.Location);
            foreach (var hook in _hooks.Discover(session, workspace, []).Definitions) yield return new(PluginMemberKind.Hook, hook.Name, hook.Location);
            foreach (var server in McpDiscovery.Read(_dataDirectory, session).Definitions)
            {
                var location = server.Source == McpDefinitionSource.SessionOverride ? "thread/" + server.Name : server.Location;
                yield return new(PluginMemberKind.McpServer, server.Name, location);
            }
        }
    }

    public bool InstallPlugin(string sessionId, KnowledgeScope scope, string sourceDirectory, out string? error) =>
        ChangeCustomizations(sessionId, (Session session, out string? failure) =>
            _plugins.Install(CustomizationsWorkspace(session), scope, sourceDirectory, out failure), out error);

    public bool SetPluginEnabled(string sessionId, KnowledgeScope scope, string id, string revision, bool enabled, out string? error) =>
        ChangeCustomizations(sessionId, (Session session, out string? failure) =>
        {
            if (!_plugins.SetEnabled(CustomizationsWorkspace(session), scope, id, revision, enabled, out var package, out failure)) return false;
            if (!enabled) _scopedMcp.RetirePlugin(package!);
            return true;
        }, out error);

    public bool TryDescribeHook(string sessionId, string definitionId, string configHash, out string preview, out string? error)
    {
        var session = Volatile.Read(ref _hostState).TrySessionOrNull(sessionId);
        if (session is null) { preview = ""; error = "Thread not found."; return false; }
        return _hooks.Describe(CustomizationsWorkspace(session), definitionId, configHash, out preview, out error);
    }

    public bool SetHookTrust(string sessionId, string definitionId, string configHash, bool trusted, out string? error) =>
        ChangeCustomizations(sessionId, (Session session, out string? failure) =>
            _hooks.SetTrust(CustomizationsWorkspace(session), definitionId, configHash, trusted, out failure), out error);

    public bool SetHookOverride(string sessionId, string name, HookOverride value, out string? error) =>
        ChangeCustomizations(sessionId, (Session session, out string? failure) =>
            _hooks.SetOverride(session.Id, CustomizationsWorkspace(session), name, value, out failure), out error);

    public bool ChangeHookCredential(string sessionId, string definitionId, string configHash, string variable, string? secret, out string? error) =>
        ChangeCustomizations(sessionId, (Session session, out string? failure) =>
            _hooks.ChangeCredential(CustomizationsWorkspace(session), definitionId, configHash, variable, secret, out failure), out error);

    private string CustomizationsWorkspace(Session session) =>
        WorkspacePath.Resolve(_dataDirectory, session.Mode, session.Workspace);

    public bool SetMcpDefinitionTrust(string sessionId, string definitionId, string configHash, bool trusted, out string? error)
    {
        var binding = FindSession(sessionId)?.McpBindings.FirstOrDefault(b => b.DefinitionId == definitionId);
        if (binding is not null)
        {
            if (configHash != definitionId) { error = "MCP definition changed. Review it again."; return false; }
            return SetSessionMcpTrust(sessionId, binding.Name, definitionId, trusted, out error);
        }
        return ChangeCustomizations(sessionId, (Session session, out string? failure) =>
            _scopedMcp.SetTrust(session, definitionId, configHash, trusted, out failure), out error);
    }

    public bool SetMcpDefinitionEnabled(string sessionId, string definitionId, string configHash, bool enabled, out string? error) =>
        ChangeCustomizations(sessionId, (Session session, out string? failure) =>
            _scopedMcp.SetEnabled(session, definitionId, configHash, enabled, out failure), out error);

    public bool SaveMcpCredential(string sessionId, string definitionId, string configHash, string variable, string secret, out string? error) =>
        ChangeCustomizations(sessionId, (Session session, out string? failure) =>
            _scopedMcp.SaveCredential(session, definitionId, configHash, variable, secret, out failure), out error);

    public bool ForgetMcpCredential(string sessionId, string definitionId, string configHash, string variable, out string? error) =>
        ChangeCustomizations(sessionId, (Session session, out string? failure) =>
            _scopedMcp.ForgetCredential(session, definitionId, configHash, variable, out failure), out error);

    public bool SetMcpOverride(string sessionId, string name, McpOverride value, out string? error) =>
        ChangeCustomizations(sessionId, (Session session, out string? failure) => _scopedMcp.SetOverride(session, name, value, out failure), out error);

    public bool ReloadCustomizations(string sessionId, out string? error) =>
        ChangeCustomizations(sessionId, (Session session, out string? failure) =>
        {
            _scopedMcp.Discover(session);
            TryDiscoverKnowledge(session.Id, out _, out _);
            failure = null;
            return true;
        }, out error);

    public bool TryGetCustomizationsDirectory(string sessionId, bool workspace, out string path, out string? error)
    {
        path = "";
        var session = Volatile.Read(ref _hostState).TrySessionOrNull(sessionId);
        if (session is null) { error = "Thread not found."; return false; }
        try
        {
            var root = workspace ? CustomizationsWorkspace(session) : _dataDirectory;
            var directory = Janus.Runtime.WorkspacePath.Resolve(root, workspace ? ".janus" : "customizations");
            Directory.CreateDirectory(Janus.Runtime.WorkspacePath.Resolve(root, Path.GetRelativePath(root, Path.Combine(directory, "mcp"))));
            Directory.CreateDirectory(Janus.Runtime.WorkspacePath.Resolve(root, Path.GetRelativePath(root, Path.Combine(directory, "rules"))));
            Directory.CreateDirectory(Janus.Runtime.WorkspacePath.Resolve(root, Path.GetRelativePath(root, Path.Combine(directory, "skills"))));
            Directory.CreateDirectory(Janus.Runtime.WorkspacePath.Resolve(root, Path.GetRelativePath(root, Path.Combine(directory, "memory"))));
            Directory.CreateDirectory(Janus.Runtime.WorkspacePath.Resolve(root, Path.GetRelativePath(root, Path.Combine(directory, "hooks"))));
            Directory.CreateDirectory(Janus.Runtime.WorkspacePath.Resolve(root, PluginCatalog.DirectoryFor(workspace ? KnowledgeScope.Workspace : KnowledgeScope.Global)));
            path = directory;
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            error = "Customizations directory is inaccessible or outside its scope.";
            return false;
        }
    }

    private delegate bool CustomizationChange(Session session, out string? error);

    private bool ChangeCustomizations(string sessionId, CustomizationChange change, out string? error)
    {
        _gate.Wait();
        try
        {
            if (_disposed != 0) { error = "Host disposed."; return false; }
            var session = FindSession(sessionId);
            if (session is null) { error = "Thread not found."; return false; }
            if (!change(session, out error)) return false;
            Apply(AhpAction.CustomizationsChanged);
            return true;
        }
        finally
        {
            _gate.Release();
            FinishMcpCleanup(_scopedMcp.TakeCleanup());
        }
    }

    public bool TryDescribeSessionMcp(string sessionId, string name, string definitionId, out string preview, out string? error)
    {
        preview = "";
        IReadOnlyList<Task> doomed = [];
        _gate.Wait();
        try
        {
            if (!TryFindMcpBinding(sessionId, name, definitionId, out var binding, out error)) return false;
            var launch = _mcpDefinitions.Find(name, definitionId);
            if (launch is null)
            {
                doomed = MarkMcpMissing(sessionId, binding!);
                error = "MCP definition is missing; register it again.";
                return false;
            }

            preview = JsonSerializer.Serialize(new { command = launch.Command, arguments = launch.Arguments });
            error = null;
            return true;
        }
        finally
        {
            _gate.Release();
            FinishMcpCleanup(doomed);
        }
    }

    public bool SetSessionMcpTrust(string sessionId, string name, string definitionId, bool trusted, out string? error)
    {
        IReadOnlyList<Task> doomed = [];
        _gate.Wait();
        try
        {
            if (!TryFindMcpBinding(sessionId, name, definitionId, out var binding, out error)) return false;
            if (!trusted)
            {
                doomed = _scopedMcp.RemoveSession(sessionId, name);
                var state = binding!.Trust == McpTrust.Missing ? McpTrust.Missing : McpTrust.Pending;
                if (binding.Trust != state)
                {
                    Apply(AhpAction.NewSessionMcpTrustChanged(sessionId, name, definitionId, state));
                }
                error = null;
                return true;
            }

            var launch = _mcpDefinitions.Find(name, definitionId);
            if (launch is null)
            {
                doomed = MarkMcpMissing(sessionId, binding!);
                error = "MCP definition is missing; register it again.";
                return false;
            }

            if (!_scopedMcp.PrepareSession(FindSession(sessionId)!, name, definitionId, out error)) return false;
            Apply(AhpAction.NewSessionMcpTrustChanged(sessionId, name, definitionId, McpTrust.Trusted));
            error = null;
            return true;
        }
        finally
        {
            _gate.Release();
            FinishMcpCleanup(doomed);
        }
    }

    private IReadOnlyList<Task> MarkMcpMissing(string sessionId, SessionMcpBinding binding)
    {
        var doomed = _scopedMcp.RemoveSession(sessionId, binding.Name);
        if (binding.Trust != McpTrust.Missing)
        {
            Apply(AhpAction.NewSessionMcpTrustChanged(sessionId, binding.Name, binding.DefinitionId, McpTrust.Missing));
        }
        return doomed;
    }

    private bool TryFindMcpBinding(string sessionId, string name, string definitionId, out SessionMcpBinding? binding, out string? error)
    {
        binding = null;
        if (_disposed != 0)
        {
            error = "Host disposed.";
            return false;
        }
        var session = FindSession(sessionId);
        if (session is null)
        {
            error = "Thread not found.";
            return false;
        }
        if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(definitionId))
        {
            binding = session.McpBindings.FirstOrDefault(item => item.Name == name && item.DefinitionId == definitionId);
        }
        if (binding is null)
        {
            error = "MCP definition does not match the current binding.";
            return false;
        }
        error = null;
        return true;
    }

    public bool ClearSessionMcp(string sessionId, out string? error)
    {
        IReadOnlyList<Task> doomed = [];
        var ok = false;
        _gate.Wait();
        try
        {
            if (_disposed != 0)
            {
                error = "Host disposed.";
                return false;
            }

            doomed = _scopedMcp.RemoveSession(sessionId, revoke: false);
            if (FindSession(sessionId) is not null)
            {
                Apply(AhpAction.NewSessionMcpCleared(sessionId));
            }

            error = null;
            ok = true;
        }
        finally
        {
            _gate.Release();
        }

        FinishMcpCleanup(doomed);
        return ok;
    }

    public bool DetachSessionMcp(string sessionId, string name, out string? error)
    {
        IReadOnlyList<Task> doomed = [];
        var ok = false;
        var server = string.IsNullOrWhiteSpace(name) ? "desktop" : name.Trim();
        _gate.Wait();
        try
        {
            if (_disposed != 0)
            {
                error = "Host disposed.";
                return false;
            }

            doomed = _scopedMcp.RemoveSession(sessionId, server, revoke: false);
            if (FindSession(sessionId) is not null)
            {
                Apply(AhpAction.NewSessionMcpDetached(sessionId, server));
            }

            error = null;
            ok = true;
        }
        finally
        {
            _gate.Release();
        }

        FinishMcpCleanup(doomed);
        return ok;
    }

    public bool ForgetSessionGrant(string sessionId, out string? error) =>
        ForgetGrantKind(sessionId, "", out error);

    public bool ForgetGrantKind(string sessionId, string selected, out string? error)
    {
        _gate.Wait();
        try
        {
            var session = FindSession(sessionId);
            if (session is null)
            {
                error = "Thread not found.";
                return false;
            }

            var kinds = SessionGrants.effective(session).Where(k => selected.Length == 0 || selected == k).ToArray();
            if (kinds.Length == 0)
            {
                error = "Nothing to forget.";
                return false;
            }

            foreach (var kind in kinds)
            {
                var revoked = AhpAction.NewSessionGrantRevoked(sessionId, kind);
                var reduced = Reducer.reduce(_hostState, revoked);
                if (reduced.IsError)
                {
                    error = Describe(reduced.ErrorValue);
                    return false;
                }

                Apply(revoked);
                _turns.RevokeGrant(sessionId, kind);
            }

            error = null;
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool IsTurnActive(string sessionId) => FindSession(sessionId)?.ActiveTurn is not null;

    public Session? FindSession(string sessionId) => _hostState.TrySessionOrNull(sessionId);

    public AhpTurn? FindActiveTurn(string sessionId) => FindSession(sessionId)?.ActiveTurnOrNull;

    private static string Describe(ReduceError error) => error switch
    {
        ReduceError.TurnAlreadyActive => "A turn is already in progress.",
        ReduceError.SessionNotFound => "Thread not found.",
        ReduceError.TurnNotFound => "Turn not found.",
        ReduceError.CannotRollbackPastStart => "Cannot rollback past the start of the thread.",
        ReduceError.EmptyTitle => "Title must not be blank.",
        _ => error.ToString()
    };

    private void LogDiscard(string approvalId)
    {
        DiscardedApprovals = [.. DiscardedApprovals, approvalId];
    }

    private async Task OnRuntimeEventAsync(ExecutionIdentity identity, RuntimeEvent ev)
    {
        await _gate.WaitAsync();
        try
        {
            _turns.HandleRuntimeEvent(identity, ev);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void Apply(AhpAction action)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var result = Reducer.reduceAt(FSharpOption<long>.Some(now), _hostState, action);
        if (result.IsError)
        {
            throw new InvalidOperationException(result.ErrorValue.ToString());
        }

        Commit(action, result.ResultValue, now);
    }

    private void Commit(AhpAction action, HostState hostState, long timestampUtc)
    {
        if (action is not AhpAction.SessionMcpTrustChanged && !action.IsCustomizationsChanged)
        {
            using var commit = JanusTelemetry.Start("Rollout.Commit");
            _rollout.Append(action, timestampUtc);
        }
        _hostState = hostState;
        foreach (var subscriber in _subscribers.ToArray())
        {
            subscriber.Receive(action, _hostState);
        }

        ActionAppliedStamped?.Invoke(this, (action, timestampUtc));
        ActionApplied?.Invoke(this, action);
        SnapshotChanged?.Invoke(this, EventArgs.Empty);
    }

    public async ValueTask DisposeAsync()
    {
        IReadOnlyList<Task> doomed;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            // Revoke pooled handles under the Host gate; perform transport teardown outside it.
            // Dispose sessions and processes after release — hostState teardown posts through OnRuntimeEventAsync which needs _gate.
            _turns.BeginShutdown();
            doomed = _scopedMcp.RevokeAll();
        }
        finally
        {
            _gate.Release();
        }

        await FinishMcpCleanupAsync(doomed).ConfigureAwait(false);
        await _turns.DisposeAsync().ConfigureAwait(false);
        _reviews.FlushPending();
        _rollout.Dispose();
        await _scopedMcp.DisposeAsync().ConfigureAwait(false);
        _subscribers.Clear();
        _gate.Dispose();
    }

    private static void FinishMcpCleanup(IReadOnlyList<Task> cleanupTasks) =>
        FinishMcpCleanupAsync(cleanupTasks).AsTask().GetAwaiter().GetResult();

    private static async ValueTask FinishMcpCleanupAsync(IReadOnlyList<Task> cleanupTasks)
    {
        foreach (var cleanup in cleanupTasks)
        {
            await cleanup.ConfigureAwait(false);
        }
    }
}
