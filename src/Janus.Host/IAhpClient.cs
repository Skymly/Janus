using Janus.Ahp;
using Janus.Runtime;
using AhpAction = Janus.Ahp.Action;
using AhpThread = Janus.Ahp.Thread;
using AhpTurn = Janus.Ahp.Turn;

namespace Janus.Host;

public sealed record ThreadMcpDeclaration(string Name, string Command, string Arguments);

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
    CancellationToken Disconnected => CancellationToken.None;
    bool SupportsImagePrompts { get; }
    bool TrySubmitPrompt(string threadId, string text, ImagePrompt? images, Guid request, PromptSource source, out string? error);
    bool ResolvePromptApproval(string threadId, string approvalId, Janus.Runtime.ApprovalDecision decision, PromptSource source) =>
        ResolveApproval(threadId, approvalId, decision);
}

public interface IAhpClient
{
    Session Snapshot { get; }
    string DefaultCoworkWorkspace => Janus.Runtime.Modes.Resolve("cowork").DefaultWorkspace;

    JanusBuild? HostBuild => null;

    event EventHandler? SnapshotChanged;

    event EventHandler<AhpAction>? ActionApplied;

    string CreateThread(string title, string workspace, string? mode = null);

    bool TryCreateThread(string title, string workspace, string? mode, out string? threadId, out string? error);

    bool TryStartTurn(string threadId, string text, out string? error);

    WorkspaceReview ReviewWorkspace(string threadId, bool existingOnly = false) => WorkspaceReview.Unavailable;
    byte[]? ReadFrame(string threadId,string turnId,string artifactId) => null;

    bool TryRecoverTurn(string threadId, string expectedTurnId, bool retry, out string? error)
    {
        error = "此 Host 暂不支持按轮次恢复，请更新后重试。";
        return false;
    }

    bool QueueTurn(string threadId, string text, out string? error);

    bool QueueTurn(string threadId, string text, out string? error, string? inputId) =>
        QueueTurn(threadId, text, out error);

    bool Steer(string threadId, string text, out string? error);

    bool Steer(string threadId, string text, out string? error, string? inputId) =>
        Steer(threadId, text, out error);

    bool Interrupt(string threadId, out string? error);

    bool StopTurn(string threadId, out string? error);

    bool ClearQueue(string threadId, out string? error);

    bool DropQueue(string threadId, out string? error);

    bool ResolveApproval(string threadId, string approvalId, bool accept);

    bool ResolveApproval(string threadId, string approvalId, Janus.Runtime.ApprovalDecision decision);

    string? ForkThread(string threadId, string turnId, out string? error);

    bool RollbackThread(string threadId, int n, out string? error);

    bool SetThreadTitle(string threadId, string title, out string? error);

    bool TryListModels(out string[] modelIds, out string? error);

    bool TryListModelDescriptors(out Janus.Runtime.ModelDescriptor[] descriptors, out string? error);

    bool TryGetModelCatalog(out HostModels catalog, out string? error);

    bool SetModelRoute(string role, string? modelId, out string? error);

    bool SetThreadModel(string threadId, string? modelId, out string? error);

    bool SetThreadModelOptions(string threadId, string? thinkingLevel, int? contextWindowTokens, bool? fastMode, out string? error);

    string? SwitchThreadMode(string threadId, string choice, string workspace, string title, out string? error);

    bool SetThreadWorkMode(string threadId, string? workMode, out string? error);

    bool SetThreadApprovalPolicy(string threadId, string? approvalPolicy, out string? error);

    bool SetThreadPinned(string threadId, bool pinned, out string? error);

    bool SetThreadArchived(string threadId, bool archived, out string? error);

    bool SetThreadWorkspace(string threadId, string workspace, out string? error);

    bool DeleteThread(string threadId, out string? error);
    bool CloseThread(string threadId, out string? error);

    bool CompactThread(string threadId, out string? error);

    bool AttachThreadMcp(string threadId, string name, string command, string? arguments, out string? error);

    bool ReconcileThreadMcp(string threadId, ThreadMcpDeclaration[] declarations, out string? error);

    bool TryDescribeThreadMcp(string threadId, string name, string definitionId, out string preview, out string? error);

    bool TryDiscoverThreadMcp(string threadId, out McpDiscoveryResult discovery, out string? error);

    bool TryDiscoverKnowledge(string threadId, out KnowledgeDiscovery discovery, out string? error);

    bool TryDiscoverPlugins(string threadId, out PluginDiscovery discovery, out string? error);

    bool InstallPlugin(string threadId, KnowledgeScope scope, string sourceDirectory, out string? error);

    bool SetPluginEnabled(string threadId, KnowledgeScope scope, string id, string revision, bool enabled, out string? error);

    bool TryDescribeHook(string threadId, string definitionId, string configHash, out string preview, out string? error);

    bool SetHookTrust(string threadId, string definitionId, string configHash, bool trusted, out string? error);

    bool SetHookOverride(string threadId, string name, HookOverride value, out string? error);

    bool ChangeHookCredential(string threadId, string definitionId, string configHash, string variable, string? secret, out string? error);

    bool TryDescribeMcpDefinition(string threadId, string definitionId, string configHash, out string preview, out string? error);

    bool SetMcpDefinitionTrust(string threadId, string definitionId, string configHash, bool trusted, out string? error);

    bool SetMcpDefinitionEnabled(string threadId, string definitionId, string configHash, bool enabled, out string? error);

    bool SaveMcpCredential(string threadId, string definitionId, string configHash, string variable, string secret, out string? error);

    bool ForgetMcpCredential(string threadId, string definitionId, string configHash, string variable, out string? error);

    bool SetMcpOverride(string threadId, string name, McpOverride value, out string? error);

    bool ReloadCustomizations(string threadId, out string? error);

    bool TryGetCustomizationsDirectory(string threadId, bool workspace, out string path, out string? error);

    bool SetThreadMcpTrust(string threadId, string name, string definitionId, bool trusted, out string? error);

    bool ClearThreadMcp(string threadId, out string? error);

    bool DetachThreadMcp(string threadId, string name, out string? error);

    bool ForgetThreadGrant(string threadId, out string? error);
    bool ForgetGrantKind(string threadId, string kind, out string? error)
    {
        error = "This client does not support selective revocation.";
        return false;
    }

    bool IsTurnActive(string threadId);

    AhpThread? FindThread(string threadId);

    AhpTurn? FindActiveTurn(string threadId);
}
