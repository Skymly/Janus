using Janus.Ahp;
using Janus.Runtime;
using AhpAction = Janus.Ahp.Action;
using AhpTurn = Janus.Ahp.Turn;

namespace Janus.Host;

public sealed record SessionMcpDeclaration(string Name, string Command, string Arguments);

/// <summary>Local identity of a prompt sender. A receipt binds its request to
/// the actual Turn, or to null when dropped. Neither travels in the rollout.</summary>
public sealed class PromptSource(Action<Guid, string?> receipt) : IDisposable
{
    private readonly CancellationTokenSource _closed = new();
    private Action<Guid, string?>? _receipt = receipt;
    internal CancellationToken Closed => _closed.Token;
    internal void Bind(Guid request, string? turnId) => _receipt?.Invoke(request, turnId);

    public void Dispose()
    {
        _receipt = null;
        _closed.Cancel();
    }
}

/// <summary>Optional, connection-scoped submissions. Older AHP clients retain
/// their text-only contract and cannot silently accept an image description.</summary>
public interface IAhpPromptClient : IAhpClient
{
    event EventHandler? ConnectionLost { add { } remove { } }
    CancellationToken Disconnected => CancellationToken.None;
    bool SupportsImagePrompts { get; }
    bool TrySubmitPrompt(string sessionId, string text, ImagePrompt? images, Guid request, PromptSource source, out string? error);
    bool ResolvePromptApproval(string sessionId, string approvalId, Janus.Runtime.ApprovalDecision decision, PromptSource source) =>
        ResolveApproval(sessionId, approvalId, decision);
}

public interface IAhpClient
{
    bool UsesTransport => false;
    AgentObservation[] ObserveAgents() => [];
    void SelectHistory(string sessionId) { }
    void LoadEarlier(string sessionId) { }
    Microsoft.FSharp.Collections.FSharpList<AhpTurn> ReadTurns(string sessionId) =>
        FindSession(sessionId)?.Turns ?? throw new InvalidOperationException("Thread not found.");
    string[] SearchHistory(string query) => [];
    MentionFileList MentionFiles(string sessionId, string directory = "", CancellationToken cancellationToken = default) =>
        WorkspaceTools.MentionFiles(FindSession(sessionId)?.Workspace ?? "", directory, cancellationToken);
    string? MentionExcerpt(string sessionId) => AhpMethods.MentionExcerpt(FindSession(sessionId));
    int TurnCount(string sessionId) => Snapshot.TrySessionOrNull(sessionId)?.Turns.Length ?? 0;
    DiagnosticSnapshot GetDiagnostics(string sessionId, string area) => DiagnosticSnapshot.Missing(area);
    RepairProposal? ProposeRepair(string sessionId, string action, string target) => null;
    RepairResult DecideRepair(Guid id, bool approve) => new("unconfirmed", null);
    HostState Snapshot { get; }
    string DefaultCoworkWorkspace => Janus.Runtime.Modes.Resolve("cowork").DefaultWorkspace;

    JanusBuild? HostBuild => null;

    event EventHandler? SnapshotChanged;

    event EventHandler<AhpAction>? ActionApplied;

    string CreateSession(string title, string workspace, string? mode = null);

    bool TryCreateSession(string title, string workspace, string? mode, out string? sessionId, out string? error);

    bool TryStartTurn(string sessionId, string text, out string? error);

    WorkspaceReview ReviewWorkspace(string sessionId, bool existingOnly = false) => WorkspaceReview.Unavailable;
    byte[]? ReadFrame(string sessionId,string turnId,string artifactId) => null;

    bool TryRecoverTurn(string sessionId, string expectedTurnId, bool retry, out string? error)
    {
        error = "此 Host 暂不支持按轮次恢复，请更新后重试。";
        return false;
    }

    bool QueueTurn(string sessionId, string text, out string? error);

    bool QueueTurn(string sessionId, string text, out string? error, string? inputId) =>
        QueueTurn(sessionId, text, out error);

    bool Steer(string sessionId, string text, out string? error);

    bool Steer(string sessionId, string text, out string? error, string? inputId) =>
        Steer(sessionId, text, out error);

    bool Interrupt(string sessionId, out string? error);

    bool StopTurn(string sessionId, out string? error);

    bool ClearQueue(string sessionId, out string? error);

    bool DropQueue(string sessionId, out string? error);

    bool ResolveApproval(string sessionId, string approvalId, bool accept);

    bool ResolveApproval(string sessionId, string approvalId, Janus.Runtime.ApprovalDecision decision);

    string? ForkSession(string sessionId, string turnId, out string? error);

    bool RollbackSession(string sessionId, int n, out string? error);

    bool SetSessionTitle(string sessionId, string title, out string? error);

    bool TryListModels(out string[] modelIds, out string? error);

    bool TryListModelDescriptors(out Janus.Runtime.ModelDescriptor[] descriptors, out string? error);

    bool TryGetModelCatalog(out HostModels catalog, out string? error);

    bool SetModelRoute(string role, string? modelId, out string? error);

    bool SetSessionModel(string sessionId, string? modelId, out string? error);

    bool SetSessionModelOptions(string sessionId, string? thinkingLevel, int? contextWindowTokens, bool? fastMode, out string? error);

    string? SwitchSessionMode(string sessionId, string choice, string workspace, string title, out string? error);

    bool SetSessionWorkMode(string sessionId, string? workMode, out string? error);

    bool SetSessionApprovalPolicy(string sessionId, string? approvalPolicy, out string? error);

    bool SetSessionPinned(string sessionId, bool pinned, out string? error);

    bool SetSessionArchived(string sessionId, bool archived, out string? error);

    bool SetSessionWorkspace(string sessionId, string workspace, out string? error);

    bool DeleteSession(string sessionId, out string? error);
    bool CloseSession(string sessionId, out string? error);

    bool CompactSession(string sessionId, out string? error);

    bool AttachSessionMcp(string sessionId, string name, string command, string? arguments, out string? error);

    bool ReconcileSessionMcp(string sessionId, SessionMcpDeclaration[] declarations, out string? error);

    bool TryDescribeSessionMcp(string sessionId, string name, string definitionId, out string preview, out string? error);

    bool TryDiscoverSessionMcp(string sessionId, out McpDiscoveryResult discovery, out string? error);

    bool TryDiscoverKnowledge(string sessionId, out KnowledgeDiscovery discovery, out string? error);

    bool TryDiscoverPlugins(string sessionId, out PluginDiscovery discovery, out string? error);

    bool InstallPlugin(string sessionId, KnowledgeScope scope, string sourceDirectory, out string? error);

    bool SetPluginEnabled(string sessionId, KnowledgeScope scope, string id, string revision, bool enabled, out string? error);

    bool TryDescribeHook(string sessionId, string definitionId, string configHash, out string preview, out string? error);

    bool SetHookTrust(string sessionId, string definitionId, string configHash, bool trusted, out string? error);

    bool SetHookOverride(string sessionId, string name, HookOverride value, out string? error);

    bool ChangeHookCredential(string sessionId, string definitionId, string configHash, string variable, string? secret, out string? error);

    bool TryDescribeMcpDefinition(string sessionId, string definitionId, string configHash, out string preview, out string? error);

    bool SetMcpDefinitionTrust(string sessionId, string definitionId, string configHash, bool trusted, out string? error);

    bool SetMcpDefinitionEnabled(string sessionId, string definitionId, string configHash, bool enabled, out string? error);

    bool SaveMcpCredential(string sessionId, string definitionId, string configHash, string variable, string secret, out string? error);

    bool ForgetMcpCredential(string sessionId, string definitionId, string configHash, string variable, out string? error);

    bool SetMcpOverride(string sessionId, string name, McpOverride value, out string? error);

    bool ReloadCustomizations(string sessionId, out string? error);

    bool TryGetCustomizationsDirectory(string sessionId, bool workspace, out string path, out string? error);

    bool SetSessionMcpTrust(string sessionId, string name, string definitionId, bool trusted, out string? error);

    bool ClearSessionMcp(string sessionId, out string? error);

    bool DetachSessionMcp(string sessionId, string name, out string? error);

    bool ForgetSessionGrant(string sessionId, out string? error);
    bool ForgetGrantKind(string sessionId, string kind, out string? error)
    {
        error = "This client does not support selective revocation.";
        return false;
    }

    bool IsTurnActive(string sessionId);

    Session? FindSession(string sessionId);

    AhpTurn? FindActiveTurn(string sessionId);
}
