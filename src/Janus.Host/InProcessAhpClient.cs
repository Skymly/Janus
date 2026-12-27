using Janus.Ahp;
using AhpAction = Janus.Ahp.Action;
using AhpThread = Janus.Ahp.Thread;
using AhpTurn = Janus.Ahp.Turn;

namespace Janus.Host;

public sealed class InProcessAhpClient : IAhpPromptClient, IDisposable
{
    private readonly JanusHost _host;
    private Session _snapshot = SessionModule.empty;
    private bool _disposed;

    internal InProcessAhpClient(JanusHost host)
    {
        _host = host;
    }

    public string DefaultCoworkWorkspace => _host.DefaultCoworkWorkspace;
    public Session Snapshot => _snapshot;
    public JanusBuild HostBuild => _host.HostBuild;

    public event EventHandler? SnapshotChanged;

    public event EventHandler<AhpAction>? ActionApplied;

    public string CreateThread(string title, string workspace, string? mode = null) =>
        _host.CreateThread(title, workspace, mode);

    public bool TryCreateThread(string title, string workspace, string? mode, out string? threadId, out string? error) =>
        _host.TryCreateThread(title, workspace, mode, out threadId, out error);

    public bool TryStartTurn(string threadId, string text, out string? error) =>
        _host.TryStartTurn(threadId, text, out error);

    public bool SupportsImagePrompts => _host.SupportsImagePrompts;

    public bool TrySubmitPrompt(string threadId, string text, Janus.Runtime.ImagePrompt? images, Guid request, PromptSource source, out string? error) =>
        _host.TrySubmitPrompt(threadId, text, images, request, source, out error);

    public bool ResolvePromptApproval(string threadId, string approvalId, Janus.Runtime.ApprovalDecision decision, PromptSource source) =>
        _host.ResolvePromptApproval(threadId, approvalId, decision, source);

    public WorkspaceReview ReviewWorkspace(string threadId, bool existingOnly = false) => _host.ReviewWorkspace(threadId, existingOnly);
    public byte[]? ReadFrame(string threadId,string turnId,string artifactId) => _host.ReadFrame(threadId,turnId,artifactId);

    public bool TryRecoverTurn(string threadId, string expectedTurnId, bool retry, out string? error) =>
        _host.TryRecoverTurn(threadId, expectedTurnId, retry, out error);

    public bool QueueTurn(string threadId, string text, out string? error) =>
        _host.QueueTurn(threadId, text, out error);

    public bool QueueTurn(string threadId, string text, out string? error, string? inputId) =>
        _host.QueueTurn(threadId, text, out error, inputId);

    public bool Steer(string threadId, string text, out string? error) =>
        _host.Steer(threadId, text, out error);

    public bool Steer(string threadId, string text, out string? error, string? inputId) =>
        _host.Steer(threadId, text, out error, inputId);

    public bool Interrupt(string threadId, out string? error) =>
        _host.Interrupt(threadId, out error);

    public bool StopTurn(string threadId, out string? error) =>
        _host.StopTurn(threadId, out error);

    public bool ClearQueue(string threadId, out string? error) =>
        _host.ClearQueue(threadId, out error);

    public bool DropQueue(string threadId, out string? error) =>
        _host.DropQueue(threadId, out error);

    public bool ResolveApproval(string threadId, string approvalId, bool accept) =>
        _host.ResolveApproval(threadId, approvalId, accept);

    public bool ResolveApproval(string threadId, string approvalId, Janus.Runtime.ApprovalDecision decision) =>
        _host.ResolveApproval(threadId, approvalId, decision);

    public string? ForkThread(string threadId, string turnId, out string? error) =>
        _host.ForkThread(threadId, turnId, out error);

    public bool RollbackThread(string threadId, int n, out string? error) =>
        _host.RollbackThread(threadId, n, out error);

    public bool SetThreadTitle(string threadId, string title, out string? error) =>
        _host.SetThreadTitle(threadId, title, out error);

    public bool TryListModels(out string[] modelIds, out string? error) =>
        _host.TryListModels(out modelIds, out error);

    public bool TryGetModelCatalog(out HostModels catalog, out string? error) =>
        _host.TryGetModelCatalog(out catalog, out error);

    public bool SetModelRoute(string role, string? modelId, out string? error) =>
        _host.SetModelRoute(role, modelId, out error);

    public bool TryListModelDescriptors(out Janus.Runtime.ModelDescriptor[] descriptors, out string? error) =>
        _host.TryListModelDescriptors(out descriptors, out error);

    public bool SetThreadModel(string threadId, string? modelId, out string? error) =>
        _host.SetThreadModel(threadId, modelId, out error);

    public bool SetThreadModelOptions(string threadId, string? thinkingLevel, int? contextWindowTokens, bool? fastMode, out string? error) =>
        _host.SetThreadModelOptions(threadId, thinkingLevel, contextWindowTokens, fastMode, out error);

    public string? SwitchThreadMode(string threadId, string choice, string workspace, string title, out string? error) =>
        _host.SwitchThreadMode(threadId, choice, workspace, title, out error);

    public bool SetThreadWorkMode(string threadId, string? workMode, out string? error) =>
        _host.SetThreadWorkMode(threadId, workMode, out error);

    public bool SetThreadApprovalPolicy(string threadId, string? approvalPolicy, out string? error) =>
        _host.SetThreadApprovalPolicy(threadId, approvalPolicy, out error);

    public bool SetThreadPinned(string threadId, bool pinned, out string? error) =>
        _host.SetThreadPinned(threadId, pinned, out error);

    public bool SetThreadArchived(string threadId, bool archived, out string? error) =>
        _host.SetThreadArchived(threadId, archived, out error);

    public bool SetThreadWorkspace(string threadId, string workspace, out string? error) =>
        _host.SetThreadWorkspace(threadId, workspace, out error);

    public bool DeleteThread(string threadId, out string? error) =>
        _host.DeleteThread(threadId, out error);

    public bool CloseThread(string threadId, out string? error) =>
        _host.CloseThread(threadId, out error);

    public bool CompactThread(string threadId, out string? error) =>
        _host.CompactThread(threadId, out error);

    public bool AttachThreadMcp(string threadId, string name, string command, string? arguments, out string? error) =>
        _host.AttachThreadMcp(threadId, name, command, arguments, out error);

    public bool ReconcileThreadMcp(string threadId, ThreadMcpDeclaration[] declarations, out string? error) =>
        _host.ReconcileThreadMcp(threadId, declarations, out error);

    public bool TryDescribeThreadMcp(string threadId, string name, string definitionId, out string preview, out string? error) =>
        _host.TryDescribeThreadMcp(threadId, name, definitionId, out preview, out error);

    public bool TryDiscoverThreadMcp(string threadId, out McpDiscoveryResult discovery, out string? error) =>
        _host.TryDiscoverThreadMcp(threadId, out discovery, out error);

    public bool TryDiscoverKnowledge(string threadId, out Janus.Runtime.KnowledgeDiscovery discovery, out string? error) =>
        _host.TryDiscoverKnowledge(threadId, out discovery, out error);

    public bool TryDiscoverPlugins(string threadId, out PluginDiscovery discovery, out string? error) =>
        _host.TryDiscoverPlugins(threadId, out discovery, out error);

    public bool InstallPlugin(string threadId, Janus.Runtime.KnowledgeScope scope, string sourceDirectory, out string? error) =>
        _host.InstallPlugin(threadId, scope, sourceDirectory, out error);

    public bool SetPluginEnabled(string threadId, Janus.Runtime.KnowledgeScope scope, string id, string revision, bool enabled, out string? error) =>
        _host.SetPluginEnabled(threadId, scope, id, revision, enabled, out error);

    public bool TryDescribeHook(string threadId, string definitionId, string configHash, out string preview, out string? error) =>
        _host.TryDescribeHook(threadId, definitionId, configHash, out preview, out error);

    public bool SetHookTrust(string threadId, string definitionId, string configHash, bool trusted, out string? error) =>
        _host.SetHookTrust(threadId, definitionId, configHash, trusted, out error);

    public bool SetHookOverride(string threadId, string name, Janus.Runtime.HookOverride value, out string? error) =>
        _host.SetHookOverride(threadId, name, value, out error);

    public bool ChangeHookCredential(string threadId, string definitionId, string configHash, string variable, string? secret, out string? error) =>
        _host.ChangeHookCredential(threadId, definitionId, configHash, variable, secret, out error);

    public bool TryDescribeMcpDefinition(string threadId, string definitionId, string configHash, out string preview, out string? error) =>
        _host.TryDescribeMcpDefinition(threadId, definitionId, configHash, out preview, out error);

    public bool SetMcpDefinitionTrust(string threadId, string definitionId, string configHash, bool trusted, out string? error) =>
        _host.SetMcpDefinitionTrust(threadId, definitionId, configHash, trusted, out error);

    public bool SetMcpDefinitionEnabled(string threadId, string definitionId, string configHash, bool enabled, out string? error) =>
        _host.SetMcpDefinitionEnabled(threadId, definitionId, configHash, enabled, out error);

    public bool SaveMcpCredential(string threadId, string definitionId, string configHash, string variable, string secret, out string? error) =>
        _host.SaveMcpCredential(threadId, definitionId, configHash, variable, secret, out error);

    public bool ForgetMcpCredential(string threadId, string definitionId, string configHash, string variable, out string? error) =>
        _host.ForgetMcpCredential(threadId, definitionId, configHash, variable, out error);

    public bool SetMcpOverride(string threadId, string name, McpOverride value, out string? error) =>
        _host.SetMcpOverride(threadId, name, value, out error);

    public bool ReloadCustomizations(string threadId, out string? error) => _host.ReloadCustomizations(threadId, out error);

    public bool TryGetCustomizationsDirectory(string threadId, bool workspace, out string path, out string? error) =>
        _host.TryGetCustomizationsDirectory(threadId, workspace, out path, out error);

    public bool SetThreadMcpTrust(string threadId, string name, string definitionId, bool trusted, out string? error) =>
        _host.SetThreadMcpTrust(threadId, name, definitionId, trusted, out error);

    public bool ClearThreadMcp(string threadId, out string? error) =>
        _host.ClearThreadMcp(threadId, out error);

    public bool DetachThreadMcp(string threadId, string name, out string? error) =>
        _host.DetachThreadMcp(threadId, name, out error);

    public bool ForgetGrantKind(string threadId, string kind, out string? error) =>
        _host.ForgetGrantKind(threadId, kind, out error);

    public bool ForgetThreadGrant(string threadId, out string? error) =>
        _host.ForgetThreadGrant(threadId, out error);

    public bool IsTurnActive(string threadId) => FindActiveTurn(threadId) is not null;

    public AhpThread? FindThread(string threadId) => _snapshot.TryThreadOrNull(threadId);

    public AhpTurn? FindActiveTurn(string threadId) => FindThread(threadId)?.ActiveTurnOrNull;

    internal void ReplaceSnapshot(Session snapshot) => _snapshot = snapshot;

    internal void Receive(AhpAction action, Session snapshot)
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
