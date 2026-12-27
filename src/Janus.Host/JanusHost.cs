using System.Text.Json;
using Janus.Ahp;
using Janus.Runtime;
using Microsoft.FSharp.Core;
using AhpAction = Janus.Ahp.Action;
using ApprovalDecision = Janus.Runtime.ApprovalDecision;
using AhpThread = Janus.Ahp.Thread;
using AhpTurn = Janus.Ahp.Turn;

namespace Janus.Host;

public sealed class JanusHost : IAhpPromptClient, IAsyncDisposable
{
    private readonly RolloutStore _rollout;
    private readonly string _dataDirectory;
    private readonly HostModelCatalog _models;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TurnDirector _turns;
    private readonly WorkspaceReviews _reviews;
    internal int TrackedSubagentCount => _turns.TrackedSubagentCount;
    private readonly ThreadMcpDefinitions _mcpDefinitions;
    private readonly ScopedMcpRegistry _scopedMcp;
    private readonly HookRegistry _hooks;
    private readonly PluginCatalog _plugins;
    private readonly List<InProcessAhpClient> _subscribers = [];
    private Session _session;
    private int _disposed;

    public JanusHost(string dataDirectory, ITurnEngine engine, Func<ProviderResolution>? providers = null)
        : this(dataDirectory, engine, providers, request => request.Remote is { } remote
            ? new McpHttpClient(request.Name, remote.Url, remote.Transport == "sse", request.Environment)
            : ChatClientFactory.TryCreateClient(request.Command, request.Arguments,
            request.Name, request.Environment, string.IsNullOrEmpty(request.Workspace) ? null : request.Workspace),
            harnessSettings: null)
    {
    }

    public JanusHost(string dataDirectory, ITurnEngine engine, HarnessRuntimeSettings harnessSettings, Func<ProviderResolution>? providers = null)
        : this(dataDirectory, engine, providers, request => request.Remote is { } remote
            ? new McpHttpClient(request.Name, remote.Url, remote.Transport == "sse", request.Environment)
            : ChatClientFactory.TryCreateClient(request.Command, request.Arguments,
            request.Name, request.Environment, string.IsNullOrEmpty(request.Workspace) ? null : request.Workspace),
            harnessSettings)
    {
    }

    internal JanusHost(string dataDirectory, ITurnEngine engine, Func<ProviderResolution>? providers, Func<string, string?, string, IMcpClient?> startMcp)
        : this(dataDirectory, engine, providers, request => startMcp(request.Command, request.Arguments, request.Name), harnessSettings: null)
    {
    }

    internal JanusHost(string dataDirectory, ITurnEngine engine, Func<ProviderResolution>? providers, Func<McpStartRequest, IMcpClient?> startMcp, HarnessRuntimeSettings? harnessSettings = null)
    {
        IsScripted = engine is ScriptedTurnEngine or CompositeTurnEngine { IsScripted: true };
        _dataDirectory = Path.GetFullPath(dataDirectory);
        Directory.CreateDirectory(dataDirectory);
        _rollout = new RolloutStore(Path.Combine(dataDirectory, "rollout.jsonl"));
        _models = new HostModelCatalog(providers);
        _mcpDefinitions = new ThreadMcpDefinitions(dataDirectory);
        _plugins = new PluginCatalog(_dataDirectory);
        _scopedMcp = new ScopedMcpRegistry(_dataDirectory, _mcpDefinitions, startMcp, _plugins);
        _hooks = new HookRegistry(_dataDirectory, _plugins);
        _session = HostResume.ReplayStamped(_rollout.ReadAllStamped(), action =>
        {
            if (action is AhpAction.ThreadMcpAttached attached)
            {
                _mcpDefinitions.RememberLegacy(attached.name, attached.command, attached.arguments);
            }
            else if (action is AhpAction.ThreadMcpRegistered registered)
            {
                _mcpDefinitions.RememberProtected(registered.definitionId);
            }
        });
        foreach (var thread in _session.Threads)
        {
            foreach (var binding in thread.McpBindings)
            {
                if (_mcpDefinitions.Find(binding.Name, binding.DefinitionId) is null)
                {
                    var missing = AhpAction.NewThreadMcpTrustChanged(thread.Id, binding.Name, binding.DefinitionId, McpTrust.Missing);
                    _session = Reducer.reduce(_session, missing).ResultValue;
                }
            }
        }
        _reviews = new WorkspaceReviews(_dataDirectory);
        _turns = new TurnDirector(_reviews, engine, _models, () => _session, Apply, OnRuntimeEventAsync, dataDirectory, _scopedMcp, _hooks, _plugins, _gate, harnessSettings);
        foreach (var action in HostResume.AbortLeftovers(_session))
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
    public Session Snapshot => _session;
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
        if (!TryCreateThread(title, workspace, mode, out var threadId, out var error))
        {
            throw new InvalidOperationException(error ?? WorkspacePath.MissingFolder);
        }

        return threadId!;
    }

    public bool TryCreateThread(string title, string workspace, string? mode, out string? threadId, out string? error)
    {
        var resolvedMode = string.IsNullOrWhiteSpace(mode) ? "coding" : mode;
        _gate.Wait();
        try
        {
            if (!WorkspacePath.TryAccept(resolvedMode, workspace, out var accepted, out error))
            {
                threadId = null;
                return false;
            }

            var resolvedWorkspace = WorkspacePath.Resolve(_dataDirectory, resolvedMode, accepted);
            threadId = Guid.NewGuid().ToString("N");
            Apply(AhpAction.NewThreadCreated(threadId, title, resolvedWorkspace, resolvedMode));
            error = null;
            return true;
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
            return _turns.TryStart(threadId, text, out error);
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool SupportsImagePrompts => _turns.SupportsImagePrompts;

    public bool TrySubmitPrompt(string threadId, string text, ImagePrompt? images, Guid request, PromptSource source, out string? error)
    {
        _gate.Wait();
        try
        {
            if (_disposed != 0) { error = "Host disposed."; return false; }
            return _turns.TrySubmitPrompt(threadId, text, images, request, source, out error);
        }
        finally { _gate.Release(); }
    }

    public byte[]? ReadFrame(string threadId,string turnId,string artifactId)
    {
        if (!Guid.TryParseExact(artifactId,"N",out _)) return null;
        var turn = FindThread(threadId)?.Turns.FirstOrDefault(t=>t.Id==turnId);
        if (turn == null) return null;
        foreach (var item in turn.Items.OfType<Item.ToolCall>())
        {
            if (item.server != CheckResult.Server || item.name != "Frame" || !item.status.IsCompleted ||
                !item.id.EndsWith(":frame",StringComparison.Ordinal)) continue;
            try
            {
                if (JsonSerializer.Deserialize<FrameEvidence>(item.arguments) is { } frame && frame.ArtifactId==artifactId)
                    return new FrameStore(_dataDirectory).Read(threadId,turnId,frame);
            }
            catch (JsonException) { }
        }
        return null;
    }

    public WorkspaceReview ReviewWorkspace(string threadId, bool existingOnly = false)
    {
        var snapshot = Snapshot;
        if (snapshot.TryThreadOrNull(threadId) is not { } thread) return WorkspaceReview.Unavailable;
        var recorded = snapshot.RecordedChangesFor(threadId).Where(c => c.Item1?.Value == thread.Workspace).SelectMany(c => c.Item2.Files)
            .Where(f => f.Status.IsApplied).Select(f => f.Path);
        if (existingOnly) return new WorkspaceReview(false, true, WorkspaceReviews.CountExisting(thread.Workspace, recorded), []);
        return _reviews.Review(threadId, thread.Workspace, recorded, thread.Turns.FirstOrDefault()?.Id);
    }

    /// <summary>Pure projection shared with attach clients, including legacy verification recovery.</summary>
    public static bool CanContinue(AhpThread thread) => TurnRecovery.CanContinue(thread);

    /// <summary>Explain a superseded historical verdict without rewriting the original Items.</summary>
    public static string? VerificationReconciliation(AhpThread thread) => TurnRecovery.Reconciliation(thread);

    public bool TryRecoverTurn(string threadId, string expectedTurnId, bool retry, out string? error)
    {
        _gate.Wait();
        try
        {
            return _turns.TryRecover(threadId, expectedTurnId, retry, out error);
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool QueueTurn(string threadId, string text, out string? error) =>
        QueueTurn(threadId, text, out error, null);

    public bool QueueTurn(string threadId, string text, out string? error, string? inputId)
    {
        _gate.Wait();
        try
        {
            return _turns.TryQueue(threadId, text, out error, inputId: inputId);
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool Steer(string threadId, string text, out string? error) =>
        Steer(threadId, text, out error, null);

    public bool Steer(string threadId, string text, out string? error, string? inputId)
    {
        _gate.Wait();
        try
        {
            return _turns.TrySteer(threadId, text, out error, inputId);
        }
        finally
        {
            _gate.Release();
        }
    }

    public string? ForkThread(string threadId, string turnId, out string? error)
    {
        string? forkedThreadId = null;
        _gate.Wait();
        try
        {
            var id = Guid.NewGuid().ToString("N");
            var forked = AhpAction.NewThreadForked(id, threadId, turnId);
            var reduced = Reducer.reduce(_session, forked);
            if (reduced.IsError)
            {
                error = Describe(reduced.ErrorValue);
                return null;
            }

            if (!_scopedMcp.ForkOverrides(threadId, id, out error)) return null;
            if (!_hooks.ForkOverrides(threadId, id, out error)) return null;
            Apply(forked);
            error = null;
            forkedThreadId = id;
        }
        finally
        {
            _gate.Release();
        }

        return forkedThreadId;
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
            if (_session.TryThreadOrNull(threadId)!.Turns.IsEmpty) _reviews.Forget(threadId);
            error = null;
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool SetThreadTitle(string threadId, string title, out string? error)
    {
        _gate.Wait();
        try
        {
            var setTitle = AhpAction.NewThreadTitleSet(threadId, title);
            var reduced = Reducer.reduce(_session, setTitle);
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

    public bool SetThreadPinned(string threadId, bool pinned, out string? error) =>
        SetThreadMark(AhpAction.NewThreadPinnedSet(threadId, pinned), out error);

    public bool SetThreadArchived(string threadId, bool archived, out string? error) =>
        SetThreadMark(AhpAction.NewThreadArchivedSet(threadId, archived), out error);

    private bool SetThreadMark(AhpAction action, out string? error)
    {
        _gate.Wait();
        try
        {
            return TryCommitThreadUpdate(action, out error);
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

    public bool SetThreadModelOptions(string threadId, string? thinkingLevel, int? contextWindowTokens, bool? fastMode, out string? error)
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

            if (string.Equals(thread.Mode, "external", StringComparison.OrdinalIgnoreCase))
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

            return TryCommitThreadUpdate(
                AhpAction.NewThreadModelOptionsSet(threadId, thinkingOpt, contextOpt, fastOpt),
                out error);
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool SetThreadModel(string threadId, string? modelId, out string? error)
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

            if (modelId is not null)
            {
                if (thread.Mode == "external")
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
            return TryCommitThreadUpdate(AhpAction.NewThreadModelSet(threadId, choice), out error);
        }
        finally
        {
            _gate.Release();
        }
    }

    public string? SwitchThreadMode(string threadId, string choice, string workspace, string title, out string? error)
    {
        IReadOnlyList<Task> doomed = [];
        _gate.Wait();
        try
        {
            var source = FindThread(threadId);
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

            // A blank draft keeps its selected project. A new CoWork Thread gets the personal workspace.
            var path = mode == "cowork" ? (Reducer.canSwitchModeInPlace(source) ? source.Workspace : "") : workspace;
            if (!WorkspacePath.TryAccept(mode, path, out var accepted, out error))
                return null;

            var target = Reducer.canSwitchModeInPlace(source) ? threadId : Guid.NewGuid().ToString("N");
            var root = WorkspacePath.Resolve(_dataDirectory, mode, accepted);
            var workMode = mode == "coding" ? FSharpOption<string>.Some(choice) : null;
            var action = AhpAction.NewThreadModeSwitched(threadId, target, title, root, mode, workMode);
            if (!TryCommitThreadUpdate(action, out error))
                return null;

            if (target == threadId)
            {
                doomed = _scopedMcp.RemoveThread(threadId);
                _reviews.Forget(threadId);
            }
            return target;
        }
        finally
        {
            _gate.Release();
            FinishMcpCleanup(doomed);
        }
    }

    public bool SetThreadWorkMode(string threadId, string? workMode, out string? error)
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

            if (!string.Equals(thread.Mode, "coding", StringComparison.OrdinalIgnoreCase))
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

            return TryCommitThreadUpdate(AhpAction.NewThreadWorkModeSet(threadId, choice), out error);
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool SetThreadApprovalPolicy(string threadId, string? approvalPolicy, out string? error)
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

            if (string.Equals(thread.Mode, "external", StringComparison.OrdinalIgnoreCase))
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

            return TryCommitThreadUpdate(AhpAction.NewThreadApprovalPolicySet(threadId, choice), out error);
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool TryCommitThreadUpdate(AhpAction action, out string? error)
    {
        if (_disposed != 0)
        {
            error = "Host disposed.";
            return false;
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var reduced = Reducer.reduceAt(FSharpOption<long>.Some(now), _session, action);
        if (reduced.IsError)
        {
            error = Describe(reduced.ErrorValue);
            return false;
        }

        if (!ReferenceEquals(_session, reduced.ResultValue))
        {
            Commit(action, reduced.ResultValue, now);
        }

        error = null;
        return true;
    }

    public bool SetThreadWorkspace(string threadId, string workspace, out string? error)
    {
        IReadOnlyList<Task> doomed = [];
        _gate.Wait();
        try
        {
            var thread = FindThread(threadId);
            if (thread is null)
            {
                error = "Thread not found.";
                return false;
            }

            if (!WorkspacePath.TryAccept(thread.Mode, workspace, out var accepted, out error))
            {
                return false;
            }

            var setWorkspace = AhpAction.NewThreadWorkspaceSet(threadId, accepted);
            var reduced = Reducer.reduce(_session, setWorkspace);
            if (reduced.IsError)
            {
                error = Describe(reduced.ErrorValue);
                return false;
            }

            if (accepted != thread.Workspace)
            {
                doomed = _scopedMcp.RemoveThread(threadId);
                _reviews.Forget(threadId);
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

    public bool CloseThread(string threadId, out string? error)
    {
        IReadOnlyList<Task> cleanup;
        _gate.Wait();
        try
        {
            var thread = _session.TryThreadOrNull(threadId);
            if (thread == null) { error = "Thread not found."; return false; }
            if (thread.ActiveTurnOrNull != null) { error = "A turn is in progress."; return false; }
            cleanup = _scopedMcp.RemoveThread(threadId, revoke: false);
            error = null;
        }
        finally { _gate.Release(); }
        FinishMcpCleanup(cleanup);
        return true;
    }

    public bool DeleteThread(string threadId, out string? error)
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

            var deleted = AhpAction.NewThreadDeleted(threadId);
            var reduced = Reducer.reduce(_session, deleted);
            if (reduced.IsError)
            {
                error = Describe(reduced.ErrorValue);
                return false;
            }

            doomed = _scopedMcp.RemoveThread(threadId);
            _reviews.Forget(threadId);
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

    public bool CompactThread(string threadId, out string? error)
    {
        _gate.Wait();
        try
        {
            var thread = _session.TryThreadOrNull(threadId);
            if (thread is null)
            {
                error = "Thread not found.";
                return false;
            }

            if (thread.ActiveTurnOrNull is not null)
            {
                error = "A turn is already in progress.";
                return false;
            }

            if (thread.Turns.Length == 0)
            {
                error = "Nothing to compact.";
                return false;
            }

            return _turns.TryStart(threadId, "Compact", forceCompact: true, out error);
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
            return _turns.TryInterrupt(threadId, out error);
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool StopTurn(string threadId, out string? error)
    {
        _gate.Wait();
        try
        {
            return _turns.TryStop(threadId, out error);
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool ClearQueue(string threadId, out string? error)
    {
        _gate.Wait();
        try
        {
            error = null;
            _turns.ClearQueue(threadId);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool DropQueue(string threadId, out string? error)
    {
        _gate.Wait();
        try
        {
            error = null;
            _turns.DropQueue(threadId);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool ResolveApproval(string threadId, string approvalId, bool accept) =>
        ResolveApproval(threadId, approvalId, accept ? ApprovalDecision.Accept : ApprovalDecision.Decline);

    public bool ResolveApproval(string threadId, string approvalId, ApprovalDecision decision) =>
        ResolvePromptApproval(threadId, approvalId, decision, null);

    public bool ResolvePromptApproval(string threadId, string approvalId, ApprovalDecision decision, PromptSource? source)
    {
        _gate.Wait();
        try
        {
            return _turns.TryResolve(threadId, approvalId, decision, LogDiscard, source);
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool AttachThreadMcp(string threadId, string name, string command, string? arguments, out string? error)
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
            if (FindThread(threadId) is null)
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

            replaced = _scopedMcp.RemoveThread(threadId, name, revoke: false);
            Apply(AhpAction.NewThreadMcpRegistered(threadId, name, id));
            error = null;
            return true;
        }
        finally
        {
            _gate.Release();
            FinishMcpCleanup(replaced);
        }
    }

    public bool ReconcileThreadMcp(string threadId, ThreadMcpDeclaration[] declarations, out string? error)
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
            var thread = FindThread(threadId);
            if (thread is null)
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

            doomed = _scopedMcp.RemoveThread(threadId);
            if (declarations.Length == 0)
            {
                foreach (var binding in thread.McpBindings)
                {
                    if (binding.Trust == McpTrust.Trusted)
                    {
                        Apply(AhpAction.NewThreadMcpTrustChanged(threadId, binding.Name, binding.DefinitionId, McpTrust.Pending));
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

                if (!thread.McpBindings.IsEmpty)
                {
                    Apply(AhpAction.NewThreadMcpCleared(threadId));
                }
                foreach (var (name, id, available) in staged)
                {
                    Apply(AhpAction.NewThreadMcpRegistered(threadId, name, id));
                    if (!available)
                    {
                        Apply(AhpAction.NewThreadMcpTrustChanged(threadId, name, id, McpTrust.Missing));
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

    public bool TryDiscoverThreadMcp(string threadId, out McpDiscoveryResult discovery, out string? error)
    {
        var thread = Volatile.Read(ref _session).TryThreadOrNull(threadId);
        if (thread is null)
        {
            discovery = McpDiscoveryResult.Empty;
            error = "Thread not found.";
            return false;
        }
        discovery = _scopedMcp.Discover(thread);
        error = null;
        return true;
    }

    public bool TryDescribeMcpDefinition(string threadId, string definitionId, string configHash, out string preview, out string? error)
    {
        preview = "";
        var thread = Volatile.Read(ref _session).TryThreadOrNull(threadId);
        if (thread is null) { error = "Thread not found."; return false; }
        return _scopedMcp.Describe(thread, definitionId, configHash, out preview, out error);
    }

    public bool TryDiscoverKnowledge(string threadId, out KnowledgeDiscovery discovery, out string? error)
    {
        var thread = Volatile.Read(ref _session).TryThreadOrNull(threadId);
        if (thread is null) { discovery = KnowledgeDiscovery.Empty; error = "Thread not found."; return false; }
        var workspace = CustomizationsWorkspace(thread);
        var plugins = _plugins.Active(workspace);
        discovery = new KnowledgeCatalog(_dataDirectory).Build(workspace, thread.Mode, thread.WorkModeOrNull, plugins).Discovery
            with { Hooks = _hooks.Discover(thread, workspace, plugins) };
        error = null;
        return true;
    }

    public bool TryDiscoverPlugins(string threadId, out PluginDiscovery discovery, out string? error)
    {
        var thread = Volatile.Read(ref _session).TryThreadOrNull(threadId);
        if (thread is null) { discovery = PluginDiscovery.Empty; error = "Thread not found."; return false; }

        var workspace = CustomizationsWorkspace(thread);
        var scan = _plugins.Scan(workspace);
        discovery = scan.View(scan.Packages.IsEmpty ? [] : StandaloneMembers());
        error = null;
        return true;

        IEnumerable<PluginMember> StandaloneMembers()
        {
            var knowledge = new KnowledgeCatalog(_dataDirectory).Build(workspace, thread.Mode, thread.WorkModeOrNull).Discovery;
            foreach (var skill in knowledge.Skills) yield return new(PluginMemberKind.Skill, skill.Name, skill.Location);
            foreach (var hook in _hooks.Discover(thread, workspace, []).Definitions) yield return new(PluginMemberKind.Hook, hook.Name, hook.Location);
            foreach (var server in McpDiscovery.Read(_dataDirectory, thread).Definitions)
            {
                var location = server.Source == McpDefinitionSource.ThreadOverride ? "thread/" + server.Name : server.Location;
                yield return new(PluginMemberKind.McpServer, server.Name, location);
            }
        }
    }

    public bool InstallPlugin(string threadId, KnowledgeScope scope, string sourceDirectory, out string? error) =>
        ChangeCustomizations(threadId, (AhpThread thread, out string? failure) =>
            _plugins.Install(CustomizationsWorkspace(thread), scope, sourceDirectory, out failure), out error);

    public bool SetPluginEnabled(string threadId, KnowledgeScope scope, string id, string revision, bool enabled, out string? error) =>
        ChangeCustomizations(threadId, (AhpThread thread, out string? failure) =>
        {
            if (!_plugins.SetEnabled(CustomizationsWorkspace(thread), scope, id, revision, enabled, out var package, out failure)) return false;
            if (!enabled) _scopedMcp.RetirePlugin(package!);
            return true;
        }, out error);

    public bool TryDescribeHook(string threadId, string definitionId, string configHash, out string preview, out string? error)
    {
        var thread = Volatile.Read(ref _session).TryThreadOrNull(threadId);
        if (thread is null) { preview = ""; error = "Thread not found."; return false; }
        return _hooks.Describe(CustomizationsWorkspace(thread), definitionId, configHash, out preview, out error);
    }

    public bool SetHookTrust(string threadId, string definitionId, string configHash, bool trusted, out string? error) =>
        ChangeCustomizations(threadId, (AhpThread thread, out string? failure) =>
            _hooks.SetTrust(CustomizationsWorkspace(thread), definitionId, configHash, trusted, out failure), out error);

    public bool SetHookOverride(string threadId, string name, HookOverride value, out string? error) =>
        ChangeCustomizations(threadId, (AhpThread thread, out string? failure) =>
            _hooks.SetOverride(thread.Id, CustomizationsWorkspace(thread), name, value, out failure), out error);

    public bool ChangeHookCredential(string threadId, string definitionId, string configHash, string variable, string? secret, out string? error) =>
        ChangeCustomizations(threadId, (AhpThread thread, out string? failure) =>
            _hooks.ChangeCredential(CustomizationsWorkspace(thread), definitionId, configHash, variable, secret, out failure), out error);

    private string CustomizationsWorkspace(AhpThread thread) =>
        WorkspacePath.Resolve(_dataDirectory, thread.Mode, thread.Workspace);

    public bool SetMcpDefinitionTrust(string threadId, string definitionId, string configHash, bool trusted, out string? error)
    {
        var binding = FindThread(threadId)?.McpBindings.FirstOrDefault(b => b.DefinitionId == definitionId);
        if (binding is not null)
        {
            if (configHash != definitionId) { error = "MCP definition changed. Review it again."; return false; }
            return SetThreadMcpTrust(threadId, binding.Name, definitionId, trusted, out error);
        }
        return ChangeCustomizations(threadId, (AhpThread thread, out string? failure) =>
            _scopedMcp.SetTrust(thread, definitionId, configHash, trusted, out failure), out error);
    }

    public bool SetMcpDefinitionEnabled(string threadId, string definitionId, string configHash, bool enabled, out string? error) =>
        ChangeCustomizations(threadId, (AhpThread thread, out string? failure) =>
            _scopedMcp.SetEnabled(thread, definitionId, configHash, enabled, out failure), out error);

    public bool SaveMcpCredential(string threadId, string definitionId, string configHash, string variable, string secret, out string? error) =>
        ChangeCustomizations(threadId, (AhpThread thread, out string? failure) =>
            _scopedMcp.SaveCredential(thread, definitionId, configHash, variable, secret, out failure), out error);

    public bool ForgetMcpCredential(string threadId, string definitionId, string configHash, string variable, out string? error) =>
        ChangeCustomizations(threadId, (AhpThread thread, out string? failure) =>
            _scopedMcp.ForgetCredential(thread, definitionId, configHash, variable, out failure), out error);

    public bool SetMcpOverride(string threadId, string name, McpOverride value, out string? error) =>
        ChangeCustomizations(threadId, (AhpThread thread, out string? failure) => _scopedMcp.SetOverride(thread, name, value, out failure), out error);

    public bool ReloadCustomizations(string threadId, out string? error) =>
        ChangeCustomizations(threadId, (AhpThread thread, out string? failure) =>
        {
            _scopedMcp.Discover(thread);
            TryDiscoverKnowledge(thread.Id, out _, out _);
            failure = null;
            return true;
        }, out error);

    public bool TryGetCustomizationsDirectory(string threadId, bool workspace, out string path, out string? error)
    {
        path = "";
        var thread = Volatile.Read(ref _session).TryThreadOrNull(threadId);
        if (thread is null) { error = "Thread not found."; return false; }
        try
        {
            var root = workspace ? CustomizationsWorkspace(thread) : _dataDirectory;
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

    private delegate bool CustomizationChange(AhpThread thread, out string? error);

    private bool ChangeCustomizations(string threadId, CustomizationChange change, out string? error)
    {
        _gate.Wait();
        try
        {
            if (_disposed != 0) { error = "Host disposed."; return false; }
            var thread = FindThread(threadId);
            if (thread is null) { error = "Thread not found."; return false; }
            if (!change(thread, out error)) return false;
            Apply(AhpAction.CustomizationsChanged);
            return true;
        }
        finally
        {
            _gate.Release();
            FinishMcpCleanup(_scopedMcp.TakeCleanup());
        }
    }

    public bool TryDescribeThreadMcp(string threadId, string name, string definitionId, out string preview, out string? error)
    {
        preview = "";
        IReadOnlyList<Task> doomed = [];
        _gate.Wait();
        try
        {
            if (!TryFindMcpBinding(threadId, name, definitionId, out var binding, out error)) return false;
            var launch = _mcpDefinitions.Find(name, definitionId);
            if (launch is null)
            {
                doomed = MarkMcpMissing(threadId, binding!);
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

    public bool SetThreadMcpTrust(string threadId, string name, string definitionId, bool trusted, out string? error)
    {
        IReadOnlyList<Task> doomed = [];
        _gate.Wait();
        try
        {
            if (!TryFindMcpBinding(threadId, name, definitionId, out var binding, out error)) return false;
            if (!trusted)
            {
                doomed = _scopedMcp.RemoveThread(threadId, name);
                var state = binding!.Trust == McpTrust.Missing ? McpTrust.Missing : McpTrust.Pending;
                if (binding.Trust != state)
                {
                    Apply(AhpAction.NewThreadMcpTrustChanged(threadId, name, definitionId, state));
                }
                error = null;
                return true;
            }

            var launch = _mcpDefinitions.Find(name, definitionId);
            if (launch is null)
            {
                doomed = MarkMcpMissing(threadId, binding!);
                error = "MCP definition is missing; register it again.";
                return false;
            }

            if (!_scopedMcp.PrepareThread(FindThread(threadId)!, name, definitionId, out error)) return false;
            Apply(AhpAction.NewThreadMcpTrustChanged(threadId, name, definitionId, McpTrust.Trusted));
            error = null;
            return true;
        }
        finally
        {
            _gate.Release();
            FinishMcpCleanup(doomed);
        }
    }

    private IReadOnlyList<Task> MarkMcpMissing(string threadId, ThreadMcpBinding binding)
    {
        var doomed = _scopedMcp.RemoveThread(threadId, binding.Name);
        if (binding.Trust != McpTrust.Missing)
        {
            Apply(AhpAction.NewThreadMcpTrustChanged(threadId, binding.Name, binding.DefinitionId, McpTrust.Missing));
        }
        return doomed;
    }

    private bool TryFindMcpBinding(string threadId, string name, string definitionId, out ThreadMcpBinding? binding, out string? error)
    {
        binding = null;
        if (_disposed != 0)
        {
            error = "Host disposed.";
            return false;
        }
        var thread = FindThread(threadId);
        if (thread is null)
        {
            error = "Thread not found.";
            return false;
        }
        if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(definitionId))
        {
            binding = thread.McpBindings.FirstOrDefault(item => item.Name == name && item.DefinitionId == definitionId);
        }
        if (binding is null)
        {
            error = "MCP definition does not match the current binding.";
            return false;
        }
        error = null;
        return true;
    }

    public bool ClearThreadMcp(string threadId, out string? error)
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

            doomed = _scopedMcp.RemoveThread(threadId, revoke: false);
            if (FindThread(threadId) is not null)
            {
                Apply(AhpAction.NewThreadMcpCleared(threadId));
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

    public bool DetachThreadMcp(string threadId, string name, out string? error)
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

            doomed = _scopedMcp.RemoveThread(threadId, server, revoke: false);
            if (FindThread(threadId) is not null)
            {
                Apply(AhpAction.NewThreadMcpDetached(threadId, server));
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

    public bool ForgetThreadGrant(string threadId, out string? error) =>
        ForgetGrantKind(threadId, "", out error);

    public bool ForgetGrantKind(string threadId, string selected, out string? error)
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

            var kinds = ThreadGrants.effective(thread).Where(k => selected.Length == 0 || selected == k).ToArray();
            if (kinds.Length == 0)
            {
                error = "Nothing to forget.";
                return false;
            }

            foreach (var kind in kinds)
            {
                var revoked = AhpAction.NewThreadGrantRevoked(threadId, kind);
                var reduced = Reducer.reduce(_session, revoked);
                if (reduced.IsError)
                {
                    error = Describe(reduced.ErrorValue);
                    return false;
                }

                Apply(revoked);
                _turns.RevokeGrant(threadId, kind);
            }

            error = null;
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
        ReduceError.EmptyTitle => "Title must not be blank.",
        _ => error.ToString()
    };

    private void LogDiscard(string approvalId)
    {
        DiscardedApprovals = [.. DiscardedApprovals, approvalId];
    }

    private async Task OnRuntimeEventAsync(RuntimeEvent ev)
    {
        await _gate.WaitAsync();
        try
        {
            _turns.HandleRuntimeEvent(ev);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void Apply(AhpAction action)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var result = Reducer.reduceAt(FSharpOption<long>.Some(now), _session, action);
        if (result.IsError)
        {
            throw new InvalidOperationException(result.ErrorValue.ToString());
        }

        Commit(action, result.ResultValue, now);
    }

    private void Commit(AhpAction action, Session session, long timestampUtc)
    {
        if (action is not AhpAction.ThreadMcpTrustChanged && !action.IsCustomizationsChanged)
        {
            _rollout.Append(action, timestampUtc);
        }
        _session = session;
        foreach (var subscriber in _subscribers.ToArray())
        {
            subscriber.Receive(action, _session);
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
            // Dispose sessions and processes after release — session teardown posts through OnRuntimeEventAsync which needs _gate.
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
