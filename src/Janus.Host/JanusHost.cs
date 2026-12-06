using System.Text.Json;
using Janus.Ahp;
using Janus.Runtime;
using Microsoft.FSharp.Core;
using AhpAction = Janus.Ahp.Action;
using ApprovalDecision = Janus.Runtime.ApprovalDecision;
using AhpThread = Janus.Ahp.Thread;
using AhpTurn = Janus.Ahp.Turn;

namespace Janus.Host;

public sealed class JanusHost : IAhpClient, IAsyncDisposable
{
    private readonly RolloutStore _rollout;
    private readonly string _dataDirectory;
    private readonly HostModelCatalog _models;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TurnDirector _turns;
    private readonly ThreadMcpDefinitions _mcpDefinitions;
    private readonly Func<string, string?, string, IMcpClient?> _startMcp;
    private readonly List<InProcessAhpClient> _subscribers = [];
    private Session _session;
    private int _disposed;

    public JanusHost(string dataDirectory, ITurnEngine engine, Func<ProviderResolution>? providers = null)
        : this(dataDirectory, engine, providers, ChatClientFactory.TryCreateClient)
    {
    }

    internal JanusHost(string dataDirectory, ITurnEngine engine, Func<ProviderResolution>? providers, Func<string, string?, string, IMcpClient?> startMcp)
    {
        _dataDirectory = Path.GetFullPath(dataDirectory);
        Directory.CreateDirectory(dataDirectory);
        _rollout = new RolloutStore(Path.Combine(dataDirectory, "rollout.jsonl"));
        _models = new HostModelCatalog(providers);
        _mcpDefinitions = new ThreadMcpDefinitions(dataDirectory);
        _startMcp = startMcp;
        var entries = _rollout.ReadAllStamped();
        foreach (var entry in entries)
        {
            if (entry.Action is AhpAction.ThreadMcpAttached attached)
            {
                _mcpDefinitions.RememberLegacy(attached.name, attached.command, attached.arguments);
            }
            else if (entry.Action is AhpAction.ThreadMcpRegistered registered)
            {
                _mcpDefinitions.RememberProtected(registered.definitionId);
            }
        }

        _session = HostResume.ReplayStamped(entries.Where(entry => entry.Action is not AhpAction.ThreadMcpTrustChanged));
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
        _turns = new TurnDirector(engine, _models, () => _session, Apply, OnRuntimeEventAsync, dataDirectory);
        foreach (var action in HostResume.AbortLeftovers(_session))
        {
            Apply(action);
        }
    }

    public Session Snapshot => _session;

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

            var pack = Modes.Resolve(resolvedMode);
            var resolvedWorkspace = string.IsNullOrWhiteSpace(accepted) ? pack.DefaultWorkspace : accepted;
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

    public bool QueueTurn(string threadId, string text, out string? error)
    {
        _gate.Wait();
        try
        {
            return _turns.TryQueue(threadId, text, out error);
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool Steer(string threadId, string text, out string? error)
    {
        _gate.Wait();
        try
        {
            return _turns.TrySteer(threadId, text, out error);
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
        IReadOnlyList<IMcpClient> doomed = [];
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
                doomed = _turns.TakeMcp(threadId);
            }
            Apply(setWorkspace);
            error = null;
            return true;
        }
        finally
        {
            _gate.Release();
            DisposeClients(doomed);
        }
    }

    public bool DeleteThread(string threadId, out string? error)
    {
        IReadOnlyList<IMcpClient> doomed = [];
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

            doomed = _turns.TakeMcp(threadId);
            Apply(deleted);
            error = null;
            ok = true;
        }
        finally
        {
            _gate.Release();
        }

        DisposeClients(doomed);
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

    public bool ResolveApproval(string threadId, string approvalId, ApprovalDecision decision)
    {
        _gate.Wait();
        try
        {
            return _turns.TryResolve(threadId, approvalId, decision, LogDiscard);
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool AttachThreadMcp(string threadId, string name, string command, string? arguments, out string? error)
    {
        IReadOnlyList<IMcpClient> replaced = [];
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

            replaced = _turns.DetachByName(threadId, name);
            Apply(AhpAction.NewThreadMcpRegistered(threadId, name, id));
            error = null;
            return true;
        }
        finally
        {
            _gate.Release();
            DisposeClients(replaced);
        }
    }

    public bool ReconcileThreadMcp(string threadId, ThreadMcpDeclaration[] declarations, out string? error)
    {
        IReadOnlyList<IMcpClient> doomed = [];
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

            doomed = _turns.TakeMcp(threadId);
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
            DisposeClients(doomed);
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
        discovery = McpDiscovery.Read(_dataDirectory, thread);
        error = null;
        return true;
    }

    public bool TryDescribeThreadMcp(string threadId, string name, string definitionId, out string preview, out string? error)
    {
        preview = "";
        IReadOnlyList<IMcpClient> doomed = [];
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
            DisposeClients(doomed);
        }
    }

    public bool SetThreadMcpTrust(string threadId, string name, string definitionId, bool trusted, out string? error)
    {
        IReadOnlyList<IMcpClient> doomed = [];
        _gate.Wait();
        try
        {
            if (!TryFindMcpBinding(threadId, name, definitionId, out var binding, out error)) return false;
            if (!trusted)
            {
                doomed = _turns.DetachByName(threadId, name);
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

            if (binding!.Trust == McpTrust.Trusted && _turns.HasMcp(threadId, name))
            {
                error = null;
                return true;
            }

            IMcpClient? client;
            try
            {
                client = _startMcp(launch.Command, launch.Arguments, name);
            }
            catch (Exception)
            {
                client = null;
            }

            if (client is null)
            {
                error = "Could not start MCP.";
                return false;
            }

            doomed = _turns.AttachReplacing(threadId, new RevocableMcpClient(client));
            Apply(AhpAction.NewThreadMcpTrustChanged(threadId, name, definitionId, McpTrust.Trusted));
            error = null;
            return true;
        }
        finally
        {
            _gate.Release();
            DisposeClients(doomed);
        }
    }

    private IReadOnlyList<IMcpClient> MarkMcpMissing(string threadId, ThreadMcpBinding binding)
    {
        var doomed = _turns.DetachByName(threadId, binding.Name);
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
        IReadOnlyList<IMcpClient> doomed = [];
        var ok = false;
        _gate.Wait();
        try
        {
            if (_disposed != 0)
            {
                error = "Host disposed.";
                return false;
            }

            doomed = _turns.TakeMcp(threadId);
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

        DisposeClients(doomed);
        return ok;
    }

    public bool DetachThreadMcp(string threadId, string name, out string? error)
    {
        IReadOnlyList<IMcpClient> doomed = [];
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

            doomed = _turns.DetachByName(threadId, server);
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

        DisposeClients(doomed);
        return ok;
    }

    public bool ForgetThreadGrant(string threadId, out string? error)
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

            var kinds = ThreadGrants.live(thread);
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
        if (action is not AhpAction.ThreadMcpTrustChanged)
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
        IReadOnlyList<IMcpClient> doomed;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            // Snapshot MCP under the Host gate so Attach cannot race the plain Dictionary.
            // Dispose sessions and processes after release — session teardown posts through OnRuntimeEventAsync which needs _gate.
            doomed = _turns.TakeAllMcp();
        }
        finally
        {
            _gate.Release();
        }

        await DisposeClientsAsync(doomed).ConfigureAwait(false);
        await _turns.DisposeAsync().ConfigureAwait(false);
        _subscribers.Clear();
        _gate.Dispose();
    }

    private static void DisposeClients(IReadOnlyList<IMcpClient> clients) =>
        DisposeClientsAsync(clients).AsTask().GetAwaiter().GetResult();

    private static async ValueTask DisposeClientsAsync(IReadOnlyList<IMcpClient> clients)
    {
        foreach (var client in clients)
        {
            await client.DisposeAsync().ConfigureAwait(false);
        }
    }
}
