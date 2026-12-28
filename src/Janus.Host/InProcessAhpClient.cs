using Janus.Ahp;
using AhpAction = Janus.Ahp.Action;
using AhpTurn = Janus.Ahp.Turn;

namespace Janus.Host;

public sealed class InProcessAhpClient : IAhpPromptClient, IDisposable
{
    private readonly JanusHost _host;
    private HostState _snapshot = HostStateModule.empty;
    private bool _disposed;

    internal InProcessAhpClient(JanusHost host)
    {
        _host = host;
    }

    public string DefaultCoworkWorkspace => _host.DefaultCoworkWorkspace;
    public HostState Snapshot => _snapshot;
    public Runtime.DiagnosticSnapshot GetDiagnostics(string sessionId, string area) => _host.GetDiagnostics(sessionId, area);
    public JanusBuild HostBuild => _host.HostBuild;
    public AgentObservation[] ObserveAgents() => _host.ObserveAgents();
    public RepairProposal? ProposeRepair(string sessionId, string action, string target) =>
        _host.ProposeRepair(sessionId, action, target, this);
    public RepairResult DecideRepair(Guid id, bool approve) => _host.DecideRepair(id, approve, this);

    public event EventHandler? SnapshotChanged;

    public event EventHandler<AhpAction>? ActionApplied;

    public string CreateSession(string title, string workspace, string? mode = null) =>
        _host.CreateSession(title, workspace, mode);

    public bool TryCreateSession(string title, string workspace, string? mode, out string? sessionId, out string? error) =>
        _host.TryCreateSession(title, workspace, mode, out sessionId, out error);

    public bool TryStartTurn(string sessionId, string text, out string? error) =>
        _host.TryStartTurn(sessionId, text, out error);

    public bool SupportsImagePrompts => _host.SupportsImagePrompts;

    public bool TrySubmitPrompt(string sessionId, string text, Janus.Runtime.ImagePrompt? images, Guid request, PromptSource source, out string? error) =>
        _host.TrySubmitPrompt(sessionId, text, images, request, source, out error);

    public bool ResolvePromptApproval(string sessionId, string approvalId, Janus.Runtime.ApprovalDecision decision, PromptSource source) =>
        _host.ResolvePromptApproval(sessionId, approvalId, decision, source);

    public WorkspaceReview ReviewWorkspace(string sessionId, bool existingOnly = false) => _host.ReviewWorkspace(sessionId, existingOnly);
    public byte[]? ReadFrame(string sessionId,string turnId,string artifactId) => _host.ReadFrame(sessionId,turnId,artifactId);

    public bool TryRecoverTurn(string sessionId, string expectedTurnId, bool retry, out string? error) =>
        _host.TryRecoverTurn(sessionId, expectedTurnId, retry, out error);

    public bool QueueTurn(string sessionId, string text, out string? error) =>
        _host.QueueTurn(sessionId, text, out error);

    public bool QueueTurn(string sessionId, string text, out string? error, string? inputId) =>
        _host.QueueTurn(sessionId, text, out error, inputId);

    public bool Steer(string sessionId, string text, out string? error) =>
        _host.Steer(sessionId, text, out error);

    public bool Steer(string sessionId, string text, out string? error, string? inputId) =>
        _host.Steer(sessionId, text, out error, inputId);

    public bool Interrupt(string sessionId, out string? error) =>
        _host.Interrupt(sessionId, out error);

    public bool StopTurn(string sessionId, out string? error) =>
        _host.StopTurn(sessionId, out error);

    public bool ClearQueue(string sessionId, out string? error) =>
        _host.ClearQueue(sessionId, out error);

    public bool DropQueue(string sessionId, out string? error) =>
        _host.DropQueue(sessionId, out error);

    public bool ResolveApproval(string sessionId, string approvalId, bool accept) =>
        _host.ResolveApproval(sessionId, approvalId, accept);

    public bool ResolveApproval(string sessionId, string approvalId, Janus.Runtime.ApprovalDecision decision) =>
        _host.ResolveApproval(sessionId, approvalId, decision);

    public string? ForkSession(string sessionId, string turnId, out string? error) =>
        _host.ForkSession(sessionId, turnId, out error);

    public bool RollbackSession(string sessionId, int n, out string? error) =>
        _host.RollbackSession(sessionId, n, out error);

    public bool SetSessionTitle(string sessionId, string title, out string? error) =>
        _host.SetSessionTitle(sessionId, title, out error);

    public bool TryListModels(out string[] modelIds, out string? error) =>
        _host.TryListModels(out modelIds, out error);

    public bool TryGetModelCatalog(out HostModels catalog, out string? error) =>
        _host.TryGetModelCatalog(out catalog, out error);

    public bool SetModelRoute(string role, string? modelId, out string? error) =>
        _host.SetModelRoute(role, modelId, out error);

    public bool TryListModelDescriptors(out Janus.Runtime.ModelDescriptor[] descriptors, out string? error) =>
        _host.TryListModelDescriptors(out descriptors, out error);

    public bool SetSessionModel(string sessionId, string? modelId, out string? error) =>
        _host.SetSessionModel(sessionId, modelId, out error);

    public bool SetSessionModelOptions(string sessionId, string? thinkingLevel, int? contextWindowTokens, bool? fastMode, out string? error) =>
        _host.SetSessionModelOptions(sessionId, thinkingLevel, contextWindowTokens, fastMode, out error);

    public string? SwitchSessionMode(string sessionId, string choice, string workspace, string title, out string? error) =>
        _host.SwitchSessionMode(sessionId, choice, workspace, title, out error);

    public bool SetSessionWorkMode(string sessionId, string? workMode, out string? error) =>
        _host.SetSessionWorkMode(sessionId, workMode, out error);

    public bool SetSessionApprovalPolicy(string sessionId, string? approvalPolicy, out string? error) =>
        _host.SetSessionApprovalPolicy(sessionId, approvalPolicy, out error);

    public bool SetSessionPinned(string sessionId, bool pinned, out string? error) =>
        _host.SetSessionPinned(sessionId, pinned, out error);

    public bool SetSessionArchived(string sessionId, bool archived, out string? error) =>
        _host.SetSessionArchived(sessionId, archived, out error);

    public bool SetSessionWorkspace(string sessionId, string workspace, out string? error) =>
        _host.SetSessionWorkspace(sessionId, workspace, out error);

    public bool DeleteSession(string sessionId, out string? error) =>
        _host.DeleteSession(sessionId, out error);

    public bool CloseSession(string sessionId, out string? error) =>
        _host.CloseSession(sessionId, out error);

    public bool CompactSession(string sessionId, out string? error) =>
        _host.CompactSession(sessionId, out error);

    public bool AttachSessionMcp(string sessionId, string name, string command, string? arguments, out string? error) =>
        _host.AttachSessionMcp(sessionId, name, command, arguments, out error);

    public bool ReconcileSessionMcp(string sessionId, SessionMcpDeclaration[] declarations, out string? error) =>
        _host.ReconcileSessionMcp(sessionId, declarations, out error);

    public bool TryDescribeSessionMcp(string sessionId, string name, string definitionId, out string preview, out string? error) =>
        _host.TryDescribeSessionMcp(sessionId, name, definitionId, out preview, out error);

    public bool TryDiscoverSessionMcp(string sessionId, out McpDiscoveryResult discovery, out string? error) =>
        _host.TryDiscoverSessionMcp(sessionId, out discovery, out error);

    public bool TryDiscoverKnowledge(string sessionId, out Janus.Runtime.KnowledgeDiscovery discovery, out string? error) =>
        _host.TryDiscoverKnowledge(sessionId, out discovery, out error);

    public bool TryDiscoverPlugins(string sessionId, out PluginDiscovery discovery, out string? error) =>
        _host.TryDiscoverPlugins(sessionId, out discovery, out error);

    public bool InstallPlugin(string sessionId, Janus.Runtime.KnowledgeScope scope, string sourceDirectory, out string? error) =>
        _host.InstallPlugin(sessionId, scope, sourceDirectory, out error);

    public bool SetPluginEnabled(string sessionId, Janus.Runtime.KnowledgeScope scope, string id, string revision, bool enabled, out string? error) =>
        _host.SetPluginEnabled(sessionId, scope, id, revision, enabled, out error);

    public bool TryDescribeHook(string sessionId, string definitionId, string configHash, out string preview, out string? error) =>
        _host.TryDescribeHook(sessionId, definitionId, configHash, out preview, out error);

    public bool SetHookTrust(string sessionId, string definitionId, string configHash, bool trusted, out string? error) =>
        _host.SetHookTrust(sessionId, definitionId, configHash, trusted, out error);

    public bool SetHookOverride(string sessionId, string name, Janus.Runtime.HookOverride value, out string? error) =>
        _host.SetHookOverride(sessionId, name, value, out error);

    public bool ChangeHookCredential(string sessionId, string definitionId, string configHash, string variable, string? secret, out string? error) =>
        _host.ChangeHookCredential(sessionId, definitionId, configHash, variable, secret, out error);

    public bool TryDescribeMcpDefinition(string sessionId, string definitionId, string configHash, out string preview, out string? error) =>
        _host.TryDescribeMcpDefinition(sessionId, definitionId, configHash, out preview, out error);

    public bool SetMcpDefinitionTrust(string sessionId, string definitionId, string configHash, bool trusted, out string? error) =>
        _host.SetMcpDefinitionTrust(sessionId, definitionId, configHash, trusted, out error);

    public bool SetMcpDefinitionEnabled(string sessionId, string definitionId, string configHash, bool enabled, out string? error) =>
        _host.SetMcpDefinitionEnabled(sessionId, definitionId, configHash, enabled, out error);

    public bool SaveMcpCredential(string sessionId, string definitionId, string configHash, string variable, string secret, out string? error) =>
        _host.SaveMcpCredential(sessionId, definitionId, configHash, variable, secret, out error);

    public bool ForgetMcpCredential(string sessionId, string definitionId, string configHash, string variable, out string? error) =>
        _host.ForgetMcpCredential(sessionId, definitionId, configHash, variable, out error);

    public bool SetMcpOverride(string sessionId, string name, McpOverride value, out string? error) =>
        _host.SetMcpOverride(sessionId, name, value, out error);

    public bool ReloadCustomizations(string sessionId, out string? error) => _host.ReloadCustomizations(sessionId, out error);

    public bool TryGetCustomizationsDirectory(string sessionId, bool workspace, out string path, out string? error) =>
        _host.TryGetCustomizationsDirectory(sessionId, workspace, out path, out error);

    public bool SetSessionMcpTrust(string sessionId, string name, string definitionId, bool trusted, out string? error) =>
        _host.SetSessionMcpTrust(sessionId, name, definitionId, trusted, out error);

    public bool ClearSessionMcp(string sessionId, out string? error) =>
        _host.ClearSessionMcp(sessionId, out error);

    public bool DetachSessionMcp(string sessionId, string name, out string? error) =>
        _host.DetachSessionMcp(sessionId, name, out error);

    public bool ForgetGrantKind(string sessionId, string kind, out string? error) =>
        _host.ForgetGrantKind(sessionId, kind, out error);

    public bool ForgetSessionGrant(string sessionId, out string? error) =>
        _host.ForgetSessionGrant(sessionId, out error);

    public bool IsTurnActive(string sessionId) => FindActiveTurn(sessionId) is not null;

    public Session? FindSession(string sessionId) => _snapshot.TrySessionOrNull(sessionId);

    public AhpTurn? FindActiveTurn(string sessionId) => FindSession(sessionId)?.ActiveTurnOrNull;

    internal void ReplaceSnapshot(HostState snapshot) => _snapshot = snapshot;

    internal void Receive(AhpAction action, HostState snapshot)
    {
        _snapshot = snapshot;
        ActionApplied?.Invoke(this, action);
        SnapshotChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _host.Unsubscribe(this);
    }
}
