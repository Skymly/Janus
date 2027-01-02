using System.Buffers;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Janus.Ahp;
using Janus.Runtime;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using AhpAction = Janus.Ahp.Action;
using AhpTurn = Janus.Ahp.Turn;

namespace Janus.Host;

internal sealed class WebSocketAhpClient : IAhpPromptClient, IAsyncDisposable
{
    private ClientWebSocket _webSocket = new();
    private CancellationTokenSource _cts = new();
    private readonly CancellationTokenSource _lifetime = new();
    private Task? _reconnect;
    private Guid _instance;
    private volatile bool _ready;
    public event EventHandler? ConnectionLost;
    public bool UsesTransport => true;
    public AgentObservation[] ObserveAgents() =>
        SendRequest(AhpMethods.Monitor, null)?["agents"]?.Deserialize<AgentObservation[]>(AhpJson.Options)
            ?? throw new IOException("Monitor unavailable.");
    public RepairProposal? ProposeRepair(string sessionId, string action, string target) =>
        SendRequest(AhpMethods.RepairPropose, new { threadId = sessionId, action, target })?["proposal"]
            ?.Deserialize<RepairProposal>(AhpJson.Options);
    public RepairResult DecideRepair(Guid id, bool approve) =>
        SendRequest(AhpMethods.RepairDecide, new { id, approve })?["decision"]?.Deserialize<RepairResult>(AhpJson.Options)
            ?? new("unconfirmed", null);
    public Runtime.DiagnosticSnapshot GetDiagnostics(string sessionId, string area) =>
        SendRequest(AhpMethods.Diagnostics, new { threadId = sessionId, area })?["snapshot"]
            ?.Deserialize<Runtime.DiagnosticSnapshot>(AhpJson.Options) ?? Runtime.DiagnosticSnapshot.Missing(area, "query-failed");
    private readonly SemaphoreSlim _send = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonNode?>> _pending = new();
    private readonly ConcurrentDictionary<Guid, PromptSource> _prompts = new();
    private readonly object _state = new();
    private readonly SemaphoreSlim _subscribe = new(1, 1);
    private readonly bool _paged;
    private string _selected = "";
    private Dictionary<string, int> _counts = [];
    private HostState _snapshot = HostStateModule.empty;
    private long _lastSeq = -1;
    private long _highestSeen;
    private bool _subscribed;
    private bool _resubscribeInFlight;
    private long _nextId;
    private Task? _receive;
    private bool _disposed;

    private WebSocketAhpClient(bool paged) => _paged = paged;

    public static async Task<WebSocketAhpClient> ConnectAsync(
        int port,
        string dataDirectory,
        CancellationToken cancellationToken,
        bool requireScripted = false,
        GatewayInfo? expected = null, bool paged = false, bool reconnect = true)
    {
        var client = new WebSocketAhpClient(paged);
        try
        {
            await client.OpenAsync(port, dataDirectory, cancellationToken, requireScripted, expected).ConfigureAwait(false);
            if (expected != null && reconnect)
                client._reconnect = client.ReconnectAsync(dataDirectory, expected, client._lifetime.Token);
            return client;
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task OpenAsync(int port, string directory, CancellationToken cancellationToken,
        bool requireScripted, GatewayInfo? expected)
    {
        var token = AhpToken.Read(directory);
        _webSocket.Options.Proxy = null;
        await _webSocket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/"), cancellationToken).ConfigureAwait(false);
        _receive = ReceiveLoopAsync(_cts.Token);
        using var handshake = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cts.Token);
        var initialized = await SendRequestAsync(AhpMethods.Initialize,
            new { protocolVersion = AhpJson.ProtocolVersion, token }, handshake.Token).ConfigureAwait(false);
        if (initialized?["ok"]?.GetValue<bool>() == false)
            throw new InvalidOperationException(initialized["error"]?.GetValue<string>() ?? "AHP token rejected.");
        if (requireScripted && initialized?["scripted"]?.GetValue<bool>() != true)
            throw new InvalidOperationException("The existing Host has not confirmed scripted mode. Stop it before starting Janus with --fake.");
        DefaultCoworkWorkspace = initialized?["defaultCoworkWorkspace"]?.GetValue<string>() ?? DefaultCoworkWorkspace;
        SupportsImagePrompts = initialized?["imagePrompts"]?.GetValue<bool>() == true;
        HostBuild = initialized?["hostBuild"]?.Deserialize<JanusBuild>(AhpJson.Options);
        _instance = initialized?["instanceId"]?.GetValue<Guid>() ?? Guid.Empty;
        if (expected != null &&
            (_instance != expected.InstanceId || initialized?["protocolVersion"]?.GetValue<string>() != AhpJson.ProtocolVersion ||
             initialized?["scripted"]?.GetValue<bool>() != expected.Scripted || HostBuild?.Version != expected.Version))
            throw new InvalidOperationException("Gateway identity, version or scripted mode mismatch.");
        await SubscribeAsync(handshake.Token).ConfigureAwait(false);
    }

    private async Task ReconnectAsync(string directory, GatewayInfo original, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try { await _receive!.ConfigureAwait(false); }
            catch (Exception) when (!stop.IsCancellationRequested) { }
            var delay = 100;
            while (!stop.IsCancellationRequested)
            {
                await Task.Delay(delay, stop).ConfigureAwait(false);
                delay = Math.Min(3000, delay * 2);
                try
                {
                    using var probe = GatewayLease.TryLock(directory, "gateway.lock");
                    if (probe != null || GatewayLease.Read(directory) is not { } info) continue;
                    LocalGateway.Validate(info, original.Port, original.Scripted);
                    _webSocket.Dispose();
                    _webSocket = new ClientWebSocket();
                    _cts.Dispose();
                    _cts = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    lock (_state)
                    {
                        _subscribed = _resubscribeInFlight = false;
                        _highestSeen = 0;
                        _lastSeq = -1;
                    }
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    timeout.CancelAfter(TimeSpan.FromSeconds(15));
                    await OpenAsync(info.Port, directory, timeout.Token, info.Scripted, info).ConfigureAwait(false);
                    break;
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or WebSocketException
                    or OperationCanceledException or JsonException)
                {
                    _cts.Cancel();
                    _webSocket.Abort();
                    try { await _receive!.ConfigureAwait(false); } catch { }
                }
            }
        }
    }

    public string DefaultCoworkWorkspace { get; private set; } = Janus.Runtime.Modes.Resolve("cowork").DefaultWorkspace;
    public HostState Snapshot
    {
        get
        {
            lock (_state)
            {
                return _snapshot;
            }
        }
    }

    public event EventHandler? SnapshotChanged;

    public event EventHandler<AhpAction>? ActionApplied;

    public string CreateSession(string title, string workspace, string? mode = null)
    {
        if (!TryCreateSession(title, workspace, mode, out var threadId, out var error))
        {
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error)
                ? "thread/create returned no threadId."
                : error);
        }

        return threadId!;
    }

    public bool TryCreateSession(string title, string workspace, string? mode, out string? threadId, out string? error)
    {
        var result = SendRequest(
            AhpMethods.SessionCreate,
            new { title, workspace, mode = string.IsNullOrWhiteSpace(mode) ? "coding" : mode });
        threadId = result?["threadId"]?.GetValue<string>();
        error = result?["error"]?.GetValue<string>();
        return result?["ok"]?.GetValue<bool>() == true && !string.IsNullOrWhiteSpace(threadId);
    }

    public bool TryStartTurn(string threadId, string text, out string? error) =>
        ReadOk(SendRequest(AhpMethods.TurnStart, new { threadId, text }), out error);

    public bool SupportsImagePrompts { get; private set; }
    public JanusBuild? HostBuild { get; private set; }
    public CancellationToken Disconnected => _cts.Token;

    public bool TrySubmitPrompt(string threadId, string text, ImagePrompt? images, Guid request, PromptSource source, out string? error)
    {
        if (!SupportsImagePrompts)
        {
            error = "The attached Host does not support image prompts.";
            return false;
        }
        if (!_prompts.TryAdd(request, source))
        {
            error = "Duplicate prompt id.";
            return false;
        }
        var accepted = false;
        try
        {
            var result = SendRequest(AhpMethods.TurnPrompt, new
            {
                threadId, request, text = images == null ? text : null, parts = images?.Parts
            });
            return accepted = ReadOk(result, out error);
        }
        finally
        {
            if (!accepted) _prompts.TryRemove(request, out _);
        }
    }

    public byte[]? ReadFrame(string threadId,string turnId,string artifactId) =>
        SendRequest(AhpMethods.FrameRead,new { threadId,turnId,artifactId })?["png"]?.Deserialize<byte[]>(AhpJson.Options);

    public WorkspaceReview ReviewWorkspace(string threadId, bool existingOnly = false)
    {
        var result = SendRequest(AhpMethods.WorkspaceReview, new { threadId, existingOnly });
        return result?["review"]?.Deserialize<WorkspaceReview>(AhpJson.Options) ?? WorkspaceReview.Unavailable;
    }

    public bool TryRecoverTurn(string threadId, string expectedTurnId, bool retry, out string? error) =>
        ReadOk(SendRequest(AhpMethods.TurnRecover, new { threadId, expectedTurnId, retry }), out error);

    public bool QueueTurn(string threadId, string text, out string? error) =>
        QueueTurn(threadId, text, out error, null);

    public bool QueueTurn(string threadId, string text, out string? error, string? inputId) =>
        ReadOk(SendRequest(AhpMethods.TurnQueue, new { threadId, text, inputId }), out error);

    public bool Steer(string threadId, string text, out string? error) =>
        Steer(threadId, text, out error, null);

    public bool Steer(string threadId, string text, out string? error, string? inputId) =>
        ReadOk(SendRequest(AhpMethods.TurnSteer, new { threadId, text, inputId }), out error);

    public bool Interrupt(string threadId, out string? error) =>
        ReadOk(SendRequest(AhpMethods.TurnInterrupt, new { threadId }), out error);

    public bool StopTurn(string threadId, out string? error) =>
        ReadOk(SendRequest(AhpMethods.TurnStop, new { threadId }), out error);

    public bool ClearQueue(string threadId, out string? error) =>
        ReadOk(SendRequest(AhpMethods.TurnQueueClear, new { threadId }), out error);

    public bool DropQueue(string threadId, out string? error) =>
        ReadOk(SendRequest(AhpMethods.TurnQueueDrop, new { threadId }), out error);

    public bool ResolveApproval(string threadId, string approvalId, bool accept) =>
        ResolveApproval(threadId, approvalId, accept ? Janus.Runtime.ApprovalDecision.Accept : Janus.Runtime.ApprovalDecision.Decline);

    public bool ResolveApproval(string threadId, string approvalId, Janus.Runtime.ApprovalDecision decision)
    {
        var result = SendRequest(AhpMethods.ApprovalResolve, new { threadId, approvalId, decision = decision.ToString() });
        return result?["ok"]?.GetValue<bool>() ?? false;
    }

    public string? ForkSession(string threadId, string turnId, out string? error)
    {
        var result = SendRequest(AhpMethods.SessionFork, new { threadId, turnId });
        error = result?["error"]?.GetValue<string>();
        return result?["threadId"]?.GetValue<string>();
    }

    public bool RollbackSession(string threadId, int n, out string? error) =>
        ReadOk(SendRequest(AhpMethods.SessionRollback, new { threadId, count = n }), out error);

    public bool SetSessionTitle(string threadId, string title, out string? error) =>
        ReadOk(SendRequest(AhpMethods.SessionSetTitle, new { threadId, title }), out error);

    public bool TryListModels(out string[] modelIds, out string? error)
    {
        var result = SendRequest(AhpMethods.ModelList, null);
        var ok = ReadOk(result, out error);
        modelIds = ok ? result?["models"]?.Deserialize<string[]>(AhpJson.Options) ?? [] : [];
        return ok;
    }

    public bool TryGetModelCatalog(out HostModels catalog, out string? error)
    {
        var result = SendRequest(AhpMethods.ModelList, null);
        var ok = ReadOk(result, out error);
        catalog = ok ? new(
            result?["models"]?.Deserialize<string[]>(AhpJson.Options) ?? [],
            result?["descriptors"]?.Deserialize<Janus.Runtime.ModelDescriptor[]>(AhpJson.Options) ?? [],
            result?["routes"]?.Deserialize<Janus.Runtime.ModelRoutes>(AhpJson.Options))
            { CatalogPath = result?["catalogPath"]?.GetValue<string>() } : new([], [], null);
        return ok;
    }

    public bool SetModelRoute(string role, string? modelId, out string? error) =>
        ReadOk(SendRequest(AhpMethods.ModelSetRoute, new JsonObject
        {
            ["role"] = role,
            ["modelId"] = modelId
        }), out error);

    public bool TryListModelDescriptors(out Janus.Runtime.ModelDescriptor[] descriptors, out string? error)
    {
        var result = SendRequest(AhpMethods.ModelList, null);
        var ok = ReadOk(result, out error);
        descriptors = ok
            ? result?["descriptors"]?.Deserialize<Janus.Runtime.ModelDescriptor[]>(AhpJson.Options) ?? []
            : [];
        return ok;
    }

    public bool SetSessionModel(string threadId, string? modelId, out string? error) =>
        ReadOk(SendRequest(AhpMethods.SessionSetModel, new JsonObject
        {
            ["threadId"] = threadId,
            ["modelId"] = modelId
        }), out error);

    public bool SetSessionModelOptions(string threadId, string? thinkingLevel, int? contextWindowTokens, bool? fastMode, out string? error) =>
        ReadOk(SendRequest(AhpMethods.SessionSetModelOptions, new JsonObject
        {
            ["threadId"] = threadId,
            ["thinkingLevel"] = thinkingLevel,
            ["contextWindowTokens"] = contextWindowTokens,
            ["fastMode"] = fastMode
        }), out error);

    public string? SwitchSessionMode(string threadId, string choice, string workspace, string title, out string? error)
    {
        var result = SendRequest(AhpMethods.SessionSwitchMode, new { threadId, choice, workspace, title });
        error = result?["error"]?.GetValue<string>();
        return result?["ok"]?.GetValue<bool>() == true ? result["threadId"]?.GetValue<string>() : null;
    }

    public bool SetSessionWorkMode(string threadId, string? workMode, out string? error) =>
        ReadOk(SendRequest(AhpMethods.SessionSetWorkMode, new JsonObject
        {
            ["threadId"] = threadId,
            ["workMode"] = workMode
        }), out error);

    public bool SetSessionApprovalPolicy(string threadId, string? approvalPolicy, out string? error) =>
        ReadOk(SendRequest(AhpMethods.SessionSetApprovalPolicy, new JsonObject
        {
            ["threadId"] = threadId,
            ["approvalPolicy"] = approvalPolicy
        }), out error);

    public bool SetSessionPinned(string threadId, bool pinned, out string? error) =>
        ReadOk(SendRequest(AhpMethods.SessionSetPinned, new { threadId, pinned }), out error);

    public bool SetSessionArchived(string threadId, bool archived, out string? error) =>
        ReadOk(SendRequest(AhpMethods.SessionSetArchived, new { threadId, archived }), out error);

    public bool SetSessionWorkspace(string threadId, string workspace, out string? error) =>
        ReadOk(SendRequest(AhpMethods.SessionSetWorkspace, new { threadId, workspace }), out error);

    public bool DeleteSession(string threadId, out string? error) =>
        ReadOk(SendRequest(AhpMethods.SessionDelete, new { threadId }), out error);

    public bool CloseSession(string threadId, out string? error) =>
        ReadOk(SendRequest(AhpMethods.SessionClose, new { threadId }), out error);

    public bool CompactSession(string threadId, out string? error) =>
        ReadOk(SendRequest(AhpMethods.SessionCompact, new { threadId }), out error);

    public bool AttachSessionMcp(string threadId, string name, string command, string? arguments, out string? error) =>
        ReadOk(SendRequest(AhpMethods.SessionMcpAttach, new { threadId, name, command, arguments }), out error);

    public bool ReconcileSessionMcp(string threadId, SessionMcpDeclaration[] declarations, out string? error) =>
        ReadOk(SendRequest(AhpMethods.SessionMcpReconcile, new { threadId, declarations }), out error);

    public bool TryDiscoverSessionMcp(string threadId, out McpDiscoveryResult discovery, out string? error)
    {
        var result = SendRequest(AhpMethods.SessionMcpDiscover, new { threadId });
        var ok = ReadOk(result, out error);
        var received = ok ? result?["discovery"]?.Deserialize<McpDiscoveryResult>(AhpJson.Options) : null;
        discovery = received ?? McpDiscoveryResult.Empty;
        if (ok && received is null)
        {
            error = "MCP discovery result is missing.";
            return false;
        }
        return ok;
    }

    public bool TryDiscoverKnowledge(string threadId, out KnowledgeDiscovery discovery, out string? error)
    {
        var result = SendRequest(AhpMethods.CustomizationsKnowledge, new { threadId });
        var ok = ReadOk(result, out error);
        var received = ok ? result?["discovery"]?.Deserialize<KnowledgeDiscovery>(AhpJson.Options) : null;
        discovery = received ?? KnowledgeDiscovery.Empty;
        if (ok && received is null) { error = "Knowledge discovery result is missing."; return false; }
        return ok;
    }

    public bool TryDiscoverPlugins(string threadId, out PluginDiscovery discovery, out string? error)
    {
        var result = SendRequest(AhpMethods.CustomizationsPlugins, new { threadId });
        var ok = ReadOk(result, out error);
        var received = ok ? result?["discovery"]?.Deserialize<PluginDiscovery>(AhpJson.Options) : null;
        discovery = received ?? PluginDiscovery.Empty;
        if (ok && received is null) { error = "Plugin discovery result is missing."; return false; }
        return ok;
    }

    public bool InstallPlugin(string threadId, KnowledgeScope scope, string sourceDirectory, out string? error) =>
        ReadOk(SendRequest(AhpMethods.PluginInstall, new { threadId, scope = scope.ToString(), sourceDirectory }), out error);

    public bool SetPluginEnabled(string threadId, KnowledgeScope scope, string id, string revision, bool enabled, out string? error) =>
        ReadOk(SendRequest(AhpMethods.PluginSetEnabled, new { threadId, scope = scope.ToString(), id, revision, enabled }), out error);

    public bool TryDescribeSessionMcp(string threadId, string name, string definitionId, out string preview, out string? error)
    {
        var result = SendRequest(AhpMethods.SessionMcpDescribe, new { threadId, name, definitionId });
        var ok = ReadOk(result, out error);
        preview = result?["preview"]?.GetValue<string>() ?? "";
        return ok;
    }

    public bool TryDescribeMcpDefinition(string threadId, string definitionId, string configHash, out string preview, out string? error)
    {
        var result = SendRequest(AhpMethods.McpDefinitionDescribe, new { threadId, definitionId, configHash });
        var ok = ReadOk(result, out error);
        preview = ok ? result?["preview"]?.GetValue<string>() ?? "" : "";
        return ok;
    }

    public bool TryDescribeHook(string threadId, string definitionId, string configHash, out string preview, out string? error)
    {
        var result = SendRequest(AhpMethods.HookDescribe, new { threadId, definitionId, configHash });
        var ok = ReadOk(result, out error);
        preview = ok ? result?["preview"]?.GetValue<string>() ?? "" : "";
        return ok;
    }

    public bool SetHookTrust(string threadId, string definitionId, string configHash, bool trusted, out string? error) =>
        ReadOk(SendRequest(AhpMethods.HookSetTrust, new { threadId, definitionId, configHash, trusted }), out error);

    public bool SetHookOverride(string threadId, string name, HookOverride value, out string? error) =>
        ReadOk(SendRequest(AhpMethods.HookSetOverride, new { threadId, name, value = value.ToString() }), out error);

    public bool ChangeHookCredential(string threadId, string definitionId, string configHash, string variable, string? secret, out string? error) =>
        ReadOk(SendRequest(secret is null ? AhpMethods.HookCredentialForget : AhpMethods.HookCredentialSave,
            new { threadId, definitionId, configHash, variable, secret }), out error);

    public bool SetMcpDefinitionTrust(string threadId, string definitionId, string configHash, bool trusted, out string? error) =>
        ReadOk(SendRequest(AhpMethods.McpDefinitionSetTrust, new { threadId, definitionId, configHash, trusted }), out error);

    public bool SetMcpDefinitionEnabled(string threadId, string definitionId, string configHash, bool enabled, out string? error) =>
        ReadOk(SendRequest(AhpMethods.McpDefinitionSetEnabled, new { threadId, definitionId, configHash, enabled }), out error);

    public bool SaveMcpCredential(string threadId, string definitionId, string configHash, string variable, string secret, out string? error) =>
        ReadOk(SendRequest(AhpMethods.McpCredentialSave, new { threadId, definitionId, configHash, variable, secret }), out error);

    public bool ForgetMcpCredential(string threadId, string definitionId, string configHash, string variable, out string? error) =>
        ReadOk(SendRequest(AhpMethods.McpCredentialForget, new { threadId, definitionId, configHash, variable }), out error);

    public bool SetMcpOverride(string threadId, string name, McpOverride value, out string? error) =>
        ReadOk(SendRequest(AhpMethods.McpSetOverride, new { threadId, name, value = value.ToString() }), out error);

    public bool ReloadCustomizations(string threadId, out string? error) =>
        ReadOk(SendRequest(AhpMethods.CustomizationsReload, new { threadId }), out error);

    public bool TryGetCustomizationsDirectory(string threadId, bool workspace, out string path, out string? error)
    {
        var result = SendRequest(AhpMethods.CustomizationsDirectory, new { threadId, workspace });
        var ok = ReadOk(result, out error);
        path = ok ? result?["path"]?.GetValue<string>() ?? "" : "";
        return ok;
    }

    public bool SetSessionMcpTrust(string threadId, string name, string definitionId, bool trusted, out string? error) =>
        ReadOk(SendRequest(AhpMethods.SessionMcpSetTrust, new { threadId, name, definitionId, trusted }), out error);

    public bool ClearSessionMcp(string threadId, out string? error) =>
        ReadOk(SendRequest(AhpMethods.SessionMcpClear, new { threadId }), out error);

    public bool DetachSessionMcp(string threadId, string name, out string? error) =>
        ReadOk(SendRequest(AhpMethods.SessionMcpDetach, new { threadId, name }), out error);

    public bool ForgetGrantKind(string threadId, string kind, out string? error) =>
        ReadOk(SendRequest(AhpMethods.SessionGrantForget, new { threadId, kind }), out error);

    public bool ForgetSessionGrant(string threadId, out string? error) =>
        ReadOk(SendRequest(AhpMethods.SessionGrantForget, new { threadId }), out error);

    public bool IsTurnActive(string threadId) => FindActiveTurn(threadId) is not null;

    public Session? FindSession(string threadId) => Snapshot.TrySessionOrNull(threadId);

    public AhpTurn? FindActiveTurn(string threadId) => FindSession(threadId)?.ActiveTurnOrNull;

    private static bool ReadOk(JsonNode? result, out string? error)
    {
        error = result?["error"]?.GetValue<string>();
        return result?["ok"]?.GetValue<bool>() ?? false;
    }

    private JsonNode? SendRequest(string method, object? @params)
    {
        var connection = _cts.Token;
        if (!_ready) throw new InvalidOperationException("Gateway disconnected. Wait for a fresh snapshot.");
        if (_instance != Guid.Empty && GatewayReceipts.Supports(method))
        {
            var args = JsonSerializer.SerializeToNode(@params, AhpJson.Options)!.AsObject();
            args["instanceId"] = _instance;
            args["requestKey"] = Guid.NewGuid();
            return SubmitOnceAsync(method, args, connection).GetAwaiter().GetResult();
        }
        return SendRequestAsync(method, @params, connection).GetAwaiter().GetResult();
    }

    private async Task<JsonNode?> SubmitOnceAsync(string method, JsonObject args, CancellationToken connection)
    {
        try { return await SendRequestAsync(method, args, connection).ConfigureAwait(false); }
        catch (Exception ex) when (_reconnect != null && ex is WebSocketException or OperationCanceledException)
        {
            // Query only. Even a cache miss or a new Gateway must never execute the request again.
            args["receiptOnly"] = true;
            for (var i = 0; i < 100; i++)
            {
                await Task.Delay(50, _lifetime.Token).ConfigureAwait(false);
                if (!_ready || _cts.Token == connection) continue;
                return await SendRequestAsync(method, args, _cts.Token).ConfigureAwait(false);
            }
            throw new IOException("Gateway disconnected; request outcome unknown.");
        }
    }

    public int TurnCount(string sessionId)
    {
        lock (_state) return _counts.TryGetValue(sessionId, out var count) ? count :
            _snapshot.TrySessionOrNull(sessionId)?.Turns.Length ?? 0;
    }

    public void SelectHistory(string sessionId)
    {
        if (!_paged || sessionId == _selected) return;
        SubscribeAsync(_cts.Token, sessionId).GetAwaiter().GetResult();
    }

    public string[] SearchHistory(string query) => !_paged || string.IsNullOrWhiteSpace(query) ? [] :
        SendRequest(AhpMethods.HistorySearch, new { query })?["matches"]?.Deserialize<string[]>(AhpJson.Options) ?? [];

    public MentionFileList MentionFiles(string threadId, string directory = "", CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_ready) throw new InvalidOperationException("Gateway disconnected. Wait for a fresh snapshot.");
        var response = SendRequestAsync(AhpMethods.FileMentions, new { threadId, directory }, _cts.Token, cancellationToken)
            .GetAwaiter().GetResult();
        return response?["paths"] is JsonArray
            ? response.Deserialize<MentionFileList>(AhpJson.Options)!
            : throw new InvalidOperationException("Workspace files unavailable.");
    }

    public string? MentionExcerpt(string threadId) =>
        SendRequest(AhpMethods.ConversationExcerpt, new { threadId })?["excerpt"]?.GetValue<string>();

    private HostState HistoryPage(string sessionId, string before)
    {
        var result = SendRequest(AhpMethods.History, new { threadId = sessionId, before });
        if (result?["snapshot"]?.Deserialize<Codec.SessionDto>(AhpJson.Options) is not { } dto)
            throw new InvalidOperationException("History cursor expired.");
        return AhpSnapshot.Read(dto);
    }

    // Read independently of the subscribed page, even for an unselected rail row.
    public FSharpList<AhpTurn> ReadTurns(string sessionId)
    {
        if (!_paged) return FindSession(sessionId)?.Turns ?? throw new InvalidOperationException("Thread not found.");
        var turns = FSharpList<AhpTurn>.Empty;
        var before = "";
        while (true)
        {
            var page = HistoryPage(sessionId, before);
            var batch = page.TrySessionOrNull(sessionId)?.Turns ?? throw new InvalidOperationException("Thread not found.");
            turns = ListModule.Append(batch, turns);
            if (!page.UsageOutsidePage.ContainsKey(sessionId)) return turns;
            if (batch.IsEmpty || batch.Head.Id == before) throw new InvalidOperationException("History cursor expired.");
            before = batch.Head.Id;
        }
    }

    public void LoadEarlier(string sessionId)
    {
        if (!_paged || sessionId != _selected || Snapshot.TrySessionOrNull(sessionId)?.Turns.FirstOrDefault() is not { } first) return;
        var page = HistoryPage(sessionId, first.Id);
        lock (_state)
        {
            if (_selected != sessionId) return;
            _snapshot = Codec.prependPage(_snapshot, page, first.Id);
        }
        SnapshotChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task SubscribeAsync(CancellationToken cancellationToken, string? selected = null)
    {
        await _subscribe.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var target = selected ?? _selected;
            if (_paged) lock (_state) _subscribed = false;
            var result = await SendRequestAsync(AhpMethods.Subscribe,
                _paged ? new { paged = true, threadId = target } : new { }, cancellationToken).ConfigureAwait(false);
            ApplySubscribe(result, cancellationToken, target);
        }
        finally { _subscribe.Release(); }
    }

    private async Task<JsonNode?> SendRequestAsync(string method, object? @params, CancellationToken cancellationToken,
        CancellationToken stopWaiting = default)
    {
        var id = Interlocked.Increment(ref _nextId);
        var payload = AhpJson.Request(id, method, @params);
        if (Encoding.UTF8.GetByteCount(payload) > AhpWebSocketServer.Connection.MaxMessageBytes)
            return JsonSerializer.SerializeToNode(OkResult.Fail("AHP request exceeds 4 MiB after JSON encoding.", "request_too_large"), AhpJson.Options);
        var tcs = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            await SendRawAsync(payload, cancellationToken).ConfigureAwait(false);
            using var registration = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            return await tcs.Task.WaitAsync(stopWaiting).ConfigureAwait(false);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task SendRawAsync(string payload, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(payload);
        await _send.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _webSocket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _send.Release();
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        var chunk = new byte[8192];
        try
        {
            while (!cancellationToken.IsCancellationRequested && _webSocket.State == WebSocketState.Open)
            {
                var buffer = new ArrayBufferWriter<byte>();
                WebSocketReceiveResult result;
                do
                {
                    result = await _webSocket.ReceiveAsync(chunk, cancellationToken).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        return;
                    }

                    buffer.Write(chunk.AsSpan(0, result.Count));
                }
                while (!result.EndOfMessage);

                HandleMessage(Encoding.UTF8.GetString(buffer.WrittenSpan));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (WebSocketException)
        {
        }
        finally
        {
            _ready = false;
            _cts.Cancel();
            foreach (var (id, _) in _prompts)
                if (_prompts.TryRemove(id, out var source)) source.Bind(id, null);
            foreach (var pending in _pending.Values) pending.TrySetCanceled();
            ConnectionLost?.Invoke(this, EventArgs.Empty);
        }
    }

    private void HandleMessage(string text)
    {
        var message = JsonNode.Parse(text);
        if (message is null)
        {
            return;
        }

        var method = message["method"]?.GetValue<string>();
        if (method == "action")
        {
            HandleAction(message["params"]);
            return;
        }
        if (method == AhpMethods.PromptReceipt)
        {
            if (Guid.TryParse(message["params"]?["request"]?.GetValue<string>(), out var request) &&
                _prompts.TryRemove(request, out var source))
                source.Bind(request, message["params"]?["turnId"]?.GetValue<string>());
            return;
        }
        if (method == AhpMethods.ResyncRequired)
        {
            RequestResubscribe();
            return;
        }

        var idNode = message["id"];
        if (idNode is JsonValue idValue && idValue.TryGetValue<long>(out var id) && _pending.TryGetValue(id, out var tcs))
        {
            if (message["error"] is JsonObject error)
                tcs.TrySetResult(JsonSerializer.SerializeToNode(OkResult.Fail(error["message"]?.ToString() ?? "AHP protocol error.",
                    error["code"]?.ToString() ?? "protocol_error"), AhpJson.Options));
            else tcs.TrySetResult(message["result"]);
        }
    }

    private void HandleAction(JsonNode? @params)
    {
        if (@params is null)
        {
            return;
        }

        var seq = @params["seq"]?.GetValue<long>() ?? -1;
        AhpAction? applied = null;
        var rowUpdated = false;
        var resubscribe = false;
        lock (_state)
        {
            if (seq > _highestSeen)
            {
                _highestSeen = seq;
            }

            if (!_subscribed || seq < 0 || seq <= _lastSeq)
            {
                return;
            }

            if (seq != _lastSeq + 1)
            {
                resubscribe = true;
            }
            else if (_paged && @params["row"] is { } node)
            {
                var row = node.Deserialize<Codec.ThreadDto>(AhpJson.Options)!;
                _snapshot = Codec.replaceDirectoryRow(_snapshot, row);
                _counts[row.Id] = @params["count"]!.GetValue<int>();
                _lastSeq = seq;
                rowUpdated = true;
            }
            else
            {
                try
                {
                    var (action, ts) = AhpSnapshot.ReadActionStamped(@params["action"]);
                    var optTs = ts is { } stamp ? FSharpOption<long>.Some(stamp) : FSharpOption<long>.None;
                    var reduced = Reducer.reduceAt(optTs, _snapshot, action);
                    if (reduced.IsError)
                    {
                        resubscribe = true;
                    }
                    else
                    {
                        if (_paged && action is AhpAction.TurnStarted or AhpAction.TurnStartedWithIntent or AhpAction.TurnStartedFromInput)
                            _counts[_selected] = _counts.GetValueOrDefault(_selected) + 1;
                        _snapshot = reduced.ResultValue;
                        _lastSeq = seq;
                        applied = action;
                    }
                }
                catch
                {
                    resubscribe = true;
                }
            }
        }

        if (resubscribe)
        {
            RequestResubscribe();
            return;
        }

        if (rowUpdated) SnapshotChanged?.Invoke(this, EventArgs.Empty);
        if (applied is not null)
        {
            ActionApplied?.Invoke(this, applied);
            SnapshotChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ApplySubscribe(JsonNode? result, CancellationToken connection, string selected)
    {
        if (result is null)
        {
            return;
        }

        var dto = result["snapshot"].Deserialize<Codec.SessionDto>(AhpJson.Options) ?? Codec.emptySessionDto;
        var seq = result["seq"]?.GetValue<long>() ?? 0;
        var gap = false;
        lock (_state)
        {
            connection.ThrowIfCancellationRequested();
            _selected = selected;
            _counts = result["counts"]?.Deserialize<Dictionary<string, int>>(AhpJson.Options) ?? [];
            _snapshot = AhpSnapshot.Read(dto);
            _lastSeq = seq;
            _subscribed = true;
            _ready = true;
            _resubscribeInFlight = false;
            gap = _highestSeen > _lastSeq;
        }

        SnapshotChanged?.Invoke(this, EventArgs.Empty);
        if (gap)
        {
            RequestResubscribe();
        }
    }

    private void RequestResubscribe()
    {
        lock (_state)
        {
            if (_resubscribeInFlight || _disposed)
            {
                return;
            }

            _resubscribeInFlight = true;
        }

        var token = _cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await SubscribeAsync(token).ConfigureAwait(false);
            }
            catch
            {
                lock (_state)
                {
                    _resubscribeInFlight = false;
                }
            }
        });
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetime.Cancel();
        if (_reconnect != null)
        {
            _webSocket.Abort();
            try { await _reconnect.ConfigureAwait(false); } catch (OperationCanceledException) { }
        }
        _cts.Cancel();
        try
        {
            if (_webSocket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                await _webSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None)
                    .ConfigureAwait(false);
            }
        }
        catch
        {
        }

        _webSocket.Dispose();
        if (_receive is not null)
        {
            try
            {
                await _receive.ConfigureAwait(false);
            }
            catch
            {
            }
        }

        foreach (var pending in _pending.Values)
        {
            pending.TrySetCanceled();
        }

        _send.Dispose();
        _cts.Dispose();
        _lifetime.Dispose();
    }
}
