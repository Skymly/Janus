using Janus.Runtime;

namespace Janus.Host;

internal sealed record ExecutionIdentity(string SessionId, string TurnId, long Epoch);
internal sealed record WorkspaceReference(string Id, string LocalRoot);

// Explicit allowlist. Never serialize TurnRequest: it owns live clients,
// credentials, delegates, and the Gateway's capability implementations.
internal sealed record SessionStart(int Version, ExecutionIdentity Identity, WorkspaceReference Workspace,
    string UserText, string Mode, WorkModeDescriptor? WorkMode, ApprovalPolicyKind ApprovalPolicy,
    bool ForceCompact, int SubagentDepth, string[]? AllowedWritePaths, StaticRulesSnapshot Rules)
{
    internal static SessionStart From(TurnRequest request, long epoch) => new(1,
        new(request.SessionId, request.TurnId, epoch), new(request.SessionId, Path.GetFullPath(request.Workspace)),
        request.UserText, request.Mode.Name, request.WorkMode, request.ApprovalPolicy, request.ForceCompact,
        request.SubagentDepth, request.AllowedWritePaths?.ToArray(), request.Rules);
}

internal interface ISessionExecutor : IAsyncDisposable
{
    SessionStart Start { get; }
    ExecutionCapabilities Capabilities { get; }
    TurnRequest Request { get; }
    ApprovalGate Approvals { get; }
    Task Completion { get; }
    bool IsCancellationRequested { get; }
    bool TryPostSteer(string id, string text);
    string[] TakeConsumedSteers();
    void Cancel();
}

internal sealed class InProcessSessionExecutor : ISessionExecutor
{
    private readonly TurnSession _turn;
    public SessionStart Start { get; }
    public ExecutionCapabilities Capabilities { get; }
    public TurnRequest Request => _turn.Request;
    public ApprovalGate Approvals => _turn.Approvals;
    public Task Completion => _turn.Completion;
    public bool IsCancellationRequested => _turn.IsCancellationRequested;

    internal InProcessSessionExecutor(SessionStart start, ITurnEngine engine, TurnRequest request, ApprovalGate approvals,
        Func<ExecutionIdentity, RuntimeEvent, Task> publish)
    {
        Start = start;
        Capabilities = new(start, request, approvals);
        _turn = new TurnSession(engine, request, approvals, ev => publish(start.Identity, ev));
    }

    public bool TryPostSteer(string id, string text) => _turn.TryPostSteer(id, text);
    public string[] TakeConsumedSteers() => _turn.TakeConsumedSteers();
    public void Cancel() => _turn.Cancel();
    public ValueTask DisposeAsync() => _turn.DisposeAsync();
}

// Registration and adjudication run under the Gateway gate. The execution
// identity comes from the transport, never from a model-supplied selector.
internal sealed class ExecutionCapabilities(SessionStart start, TurnRequest request, ApprovalGate approvals)
{
    private readonly Dictionary<string, ApprovalRequestedEvent> _pending = new(StringComparer.Ordinal);
    private volatile bool _closed;

    internal bool Register(ApprovalRequestedEvent operation)
    {
        if (_closed || operation.SessionId != start.Identity.SessionId || operation.TurnId != start.Identity.TurnId ||
            !_pending.TryAdd(operation.ApprovalId, operation)) return false;
        _ = approvals.WaitAsync(operation.SessionId, operation.Kind, operation.ApprovalId,
            CancellationToken.None, operation.SingleUse, requirePrompt: true);
        return true;
    }

    internal bool TryResolve(string turnId, string id, ApprovalDecision decision)
    {
        if (_closed || !_pending.TryGetValue(id, out var bound) || bound.TurnId != turnId ||
            !approvals.TryResolve(id, decision)) return false;
        _pending.Remove(id);
        return true;
    }

    internal IMcpClient ResolveMcp(ExecutionIdentity caller, int handle)
    {
        if (_closed || caller != start.Identity || start.WorkMode is { AllowMcpTools: false } ||
            (uint)handle >= request.Extra.Count || !request.Extra[handle].IsAvailable)
            throw new InvalidOperationException("MCP capability unavailable.");
        // TurnLease also rechecks revocation atomically at invocation.
        return request.Extra[handle];
    }

    internal void Close()
    {
        _closed = true;
        _pending.Clear();
    }
}
