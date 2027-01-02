using System.Text.Json;
using System.Text.Json.Nodes;
using Janus.Ahp;

using Janus.Runtime;

namespace Janus.Host;

internal static class AhpMethods
{
    public const string Initialize = "initialize";
    public const string Diagnostics = "gateway/diagnostics";
    public const string Monitor = "gateway/monitor";
    public const string RepairPropose = "gateway/repair-propose";
    public const string RepairDecide = "gateway/repair-decide";
    public const string Subscribe = "session/subscribe";
    public const string History = "thread/history";
    public const string HistorySearch = "session/search-history";
    public const string FileMentions = "thread/mention-files";
    public const string ConversationExcerpt = "thread/mention-excerpt";
    public const string ResyncRequired = "session/resync-required";
    public const string SessionCreate = "thread/create";
    public const string WorkspaceReview = "thread/workspace-review";
    public const string FrameRead = "turn/read-frame";
    public const string TurnRecover = "turn/recover";
    public const string TurnStart = "turn/start";
    public const string TurnPrompt = "turn/prompt";
    public const string PromptReceipt = "turn/prompt-receipt";
    public const string TurnQueue = "turn/queue";
    public const string TurnQueueClear = "turn/queue-clear";
    public const string TurnQueueDrop = "turn/queue-drop";
    public const string TurnSteer = "turn/steer";
    public const string TurnInterrupt = "turn/interrupt";
    public const string TurnStop = "turn/stop";
    public const string ApprovalResolve = "approval/resolve";
    public const string SessionFork = "thread/fork";
    public const string SessionRollback = "thread/rollback";
    public const string SessionSetTitle = "thread/set-title";
    public const string SessionSetModel = "thread/set-model";
    public const string SessionSwitchMode = "thread/switch-mode";
    public const string SessionSetWorkMode = "thread/set-work-mode";
    public const string SessionSetApprovalPolicy = "thread/set-approval-policy";
    public const string ModelList = "model/list";
    public const string ModelSetRoute = "model/set-route";
    public const string SessionSetModelOptions = "thread/set-model-options";
    public const string SessionSetPinned = "thread/set-pinned";
    public const string SessionSetArchived = "thread/set-archived";
    public const string SessionSetWorkspace = "thread/set-workspace";
    public const string SessionDelete = "thread/delete";
    public const string SessionClose = "thread/close";
    public const string SessionCompact = "thread/compact";
    public const string SessionMcpAttach = "thread/mcp-attach";
    public const string SessionMcpReconcile = "thread/mcp-reconcile";
    public const string SessionMcpDescribe = "thread/mcp-describe";
    public const string SessionMcpDiscover = "thread/mcp-discover";
    public const string McpDefinitionDescribe = "customizations/mcp-describe";
    public const string McpDefinitionSetTrust = "customizations/mcp-set-trust";
    public const string McpDefinitionSetEnabled = "customizations/mcp-set-enabled";
    public const string McpSetOverride = "customizations/mcp-set-override";
    public const string CustomizationsReload = "customizations/reload";
    public const string CustomizationsKnowledge = "customizations/knowledge";
    public const string CustomizationsPlugins = "customizations/plugins";
    public const string PluginInstall = "customizations/plugin-install";
    public const string PluginSetEnabled = "customizations/plugin-set-enabled";
    public const string HookDescribe = "customizations/hook-describe";
    public const string HookSetTrust = "customizations/hook-set-trust";
    public const string HookSetOverride = "customizations/hook-set-override";
    public const string HookCredentialSave = "customizations/hook-credential-save";
    public const string HookCredentialForget = "customizations/hook-credential-forget";
    public const string CustomizationsDirectory = "customizations/directory";
    public const string McpCredentialSave = "customizations/mcp-credential-save";
    public const string McpCredentialForget = "customizations/mcp-credential-forget";
    public const string SessionMcpSetTrust = "thread/mcp-set-trust";
    public const string SessionMcpClear = "thread/mcp-clear";
    public const string SessionMcpDetach = "thread/mcp-detach";
    public const string SessionGrantForget = "thread/grant-forget";

    public static readonly string[] HostMethodNames =
    [
        SessionCreate,
        WorkspaceReview,
        FrameRead,
        TurnRecover,
        TurnStart,
        TurnPrompt,
        TurnQueue,
        TurnQueueClear,
        TurnQueueDrop,
        TurnSteer,
        TurnInterrupt,
        TurnStop,
        ApprovalResolve,
        SessionFork,
        SessionRollback,
        SessionSetTitle,
        SessionSetModel,
        SessionSwitchMode,
        SessionSetWorkMode,
        SessionSetApprovalPolicy,
        ModelList,
        ModelSetRoute,
        SessionSetModelOptions,
        SessionSetPinned,
        SessionSetArchived,
        SessionSetWorkspace,
        SessionDelete,
        SessionClose,
        SessionCompact,
        SessionMcpAttach,
        SessionMcpReconcile,
        SessionMcpDescribe,
        SessionMcpDiscover,
        McpDefinitionDescribe,
        McpDefinitionSetTrust,
        McpDefinitionSetEnabled,
        McpSetOverride,
        CustomizationsReload,
        CustomizationsKnowledge,
        CustomizationsPlugins,
        PluginInstall,
        PluginSetEnabled,
        HookDescribe,
        HookSetTrust,
        HookSetOverride,
        HookCredentialSave,
        HookCredentialForget,
        CustomizationsDirectory,
        McpCredentialSave,
        McpCredentialForget,
        SessionMcpSetTrust,
        SessionMcpClear,
        SessionMcpDetach,
        SessionGrantForget
    ];

    private static OkResult SubmitPrompt(IAhpPromptClient host, JsonNode? args, PromptSource? source)
    {
        if (source == null || args is not JsonObject || !Guid.TryParse(ReadString(args, "request"), out var request))
            return OkResult.Fail("Missing prompt sender or request.");
        ImagePrompt? images = null;
        if (args["parts"] != null)
        {
            if (args["text"] != null || args["parts"] is not JsonArray { Count: > 0 and <= ImagePrompt.PartLimit } parts)
                return OkResult.Fail("Invalid image prompt.");
            try { images = new ImagePrompt(parts.Deserialize<ImagePrompt.Part[]>(AhpJson.Options)!); }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or FormatException)
            {
                return OkResult.Fail("Invalid or oversized image prompt.");
            }
        }
        var text = images?.Description ?? ReadString(args, "text");
        if (string.IsNullOrWhiteSpace(text)) return OkResult.Fail("Missing prompt.");
        return host.TrySubmitPrompt(ReadString(args, "threadId"), text, images, request, source, out var error)
            ? OkResult.Success() : OkResult.Fail(error);
    }

    public static object Dispatch(IAhpClient host, string method, JsonNode? @params, PromptSource? source = null) =>
        method switch
        {
            SessionCreate => Create(host, @params),
            Monitor => new { ok = true, agents = host.ObserveAgents() },
            HistorySearch => new { matches = MatchingSessions(host.Snapshot, ReadString(@params, "query")) },
            FileMentions => host.MentionFiles(ReadString(@params, "threadId"), ReadString(@params, "directory"),
                source?.Closed ?? CancellationToken.None),
            ConversationExcerpt => new { excerpt = host.MentionExcerpt(ReadString(@params, "threadId")) },
            RepairPropose when host is JanusHost gateway && source != null => new { ok = true,
                proposal = gateway.ProposeRepair(ReadString(@params, "threadId"), ReadString(@params, "action"),
                    ReadString(@params, "target"), source) },
            RepairDecide when host is JanusHost owner && source != null && Guid.TryParse(ReadString(@params, "id"), out var repair)
                && TryReadBoolean(@params, "approve", out var approve) =>
                new { ok = true, decision = owner.DecideRepair(repair, approve, source) },
            Diagnostics => new { ok = true, snapshot = host.GetDiagnostics(ReadString(@params, "threadId"), ReadString(@params, "area")) },
            FrameRead => new { ok = true, png = host.ReadFrame(ReadString(@params,"threadId"),
                ReadString(@params,"turnId"),ReadString(@params,"artifactId")) },

            WorkspaceReview => new { ok = true, review = host.ReviewWorkspace(ReadString(@params, "threadId"),
                TryReadBoolean(@params, "existingOnly", out var countsOnly) && countsOnly) },
            TurnRecover when TryReadBoolean(@params, "retry", out var retry) =>
                host.TryRecoverTurn(ReadString(@params, "threadId"), ReadString(@params, "expectedTurnId"), retry, out var recoveryError)
                ? OkResult.Success()
                : OkResult.Fail(recoveryError),
            TurnStart => host.TryStartTurn(ReadString(@params, "threadId"), ReadString(@params, "text"), out var startError)
                ? OkResult.Success()
                : OkResult.Fail(startError),
            TurnPrompt when host is IAhpPromptClient prompts => SubmitPrompt(prompts, @params, source),
            TurnQueue => host.QueueTurn(ReadString(@params, "threadId"), ReadString(@params, "text"), out var queueError,
                    ReadOptionalString(@params, "inputId"))
                ? OkResult.Success()
                : OkResult.Fail(queueError),
            TurnQueueClear => host.ClearQueue(ReadString(@params, "threadId"), out var clearQueueError)
                ? OkResult.Success()
                : OkResult.Fail(clearQueueError),
            TurnQueueDrop => host.DropQueue(ReadString(@params, "threadId"), out var dropQueueError)
                ? OkResult.Success()
                : OkResult.Fail(dropQueueError),
            TurnSteer => host.Steer(ReadString(@params, "threadId"), ReadString(@params, "text"), out var steerError,
                    ReadOptionalString(@params, "inputId"))
                ? OkResult.Success()
                : OkResult.Fail(steerError),
            TurnInterrupt => host.Interrupt(ReadString(@params, "threadId"), out var interruptError)
                ? OkResult.Success()
                : OkResult.Fail(interruptError),
            TurnStop => host.StopTurn(ReadString(@params, "threadId"), out var stopError)
                ? OkResult.Success()
                : OkResult.Fail(stopError),
            ApprovalResolve => new OkResult
            {
                Ok = source == null || host is not IAhpPromptClient peer
                    ? host.ResolveApproval(ReadString(@params, "threadId"), ReadString(@params, "approvalId"), ReadDecision(@params))
                    : peer.ResolvePromptApproval(ReadString(@params, "threadId"), ReadString(@params, "approvalId"), ReadDecision(@params), source)
            },
            SessionFork => Fork(host, @params),
            SessionRollback => host.RollbackSession(ReadString(@params, "threadId"), ReadCount(@params), out var rollbackError)
                ? OkResult.Success()
                : OkResult.Fail(rollbackError),
            SessionSetTitle => host.SetSessionTitle(ReadString(@params, "threadId"), ReadString(@params, "title"), out var titleError)
                ? OkResult.Success()
                : OkResult.Fail(titleError),
            SessionSetModel or ModelSetRoute => SetModel(host, method, @params),
            SessionSwitchMode => SwitchMode(host, @params),
            SessionSetWorkMode => SetWorkMode(host, @params),
            SessionSetApprovalPolicy => SetApprovalPolicy(host, @params),
            ModelList => ListModels(host),
            SessionSetModelOptions => SetModelOptions(host, @params),
            SessionSetPinned when TryReadBoolean(@params, "pinned", out var pinned) =>
                host.SetSessionPinned(ReadString(@params, "threadId"), pinned, out var pinError)
                    ? OkResult.Success()
                    : OkResult.Fail(pinError),
            SessionSetArchived when TryReadBoolean(@params, "archived", out var archived) =>
                host.SetSessionArchived(ReadString(@params, "threadId"), archived, out var archiveError)
                    ? OkResult.Success()
                    : OkResult.Fail(archiveError),
            SessionSetPinned => OkResult.Fail("pinned must be a boolean."),
            SessionSetArchived => OkResult.Fail("archived must be a boolean."),
            SessionSetWorkspace => host.SetSessionWorkspace(
                    ReadString(@params, "threadId"),
                    ReadString(@params, "workspace"),
                    out var workspaceError)
                ? OkResult.Success()
                : OkResult.Fail(workspaceError),
            SessionDelete => host.DeleteSession(ReadString(@params, "threadId"), out var deleteError)
                ? OkResult.Success()
                : OkResult.Fail(deleteError),
            SessionClose => host.CloseSession(ReadString(@params, "threadId"), out var closeError)
                ? OkResult.Success()
                : OkResult.Fail(closeError),
            SessionCompact => host.CompactSession(ReadString(@params, "threadId"), out var compactError)
                ? OkResult.Success()
                : OkResult.Fail(compactError),
            SessionMcpAttach => host.AttachSessionMcp(
                    ReadString(@params, "threadId"),
                    ReadString(@params, "name"),
                    ReadString(@params, "command"),
                    ReadString(@params, "arguments"),
                    out var mcpError)
                ? OkResult.Success()
                : OkResult.Fail(mcpError),
            SessionMcpReconcile => ReconcileMcp(host, @params),
            SessionMcpDescribe => DescribeMcp(host, @params),
            SessionMcpDiscover => host.TryDiscoverSessionMcp(ReadString(@params, "threadId"), out var discovery, out var discoveryError)
                ? new { Ok = true, Discovery = discovery }
                : OkResult.Fail(discoveryError),
            CustomizationsKnowledge => host.TryDiscoverKnowledge(ReadString(@params, "threadId"), out var knowledge, out var knowledgeError)
                ? new { Ok = true, Discovery = knowledge }
                : OkResult.Fail(knowledgeError),
            CustomizationsPlugins => host.TryDiscoverPlugins(ReadString(@params, "threadId"), out var plugins, out var pluginError)
                ? new { Ok = true, Discovery = plugins }
                : OkResult.Fail(pluginError),
            PluginInstall when TryReadPluginScope(@params, out var installScope) =>
                host.InstallPlugin(ReadString(@params, "threadId"), installScope, ReadString(@params, "sourceDirectory"), out var installError)
                    ? OkResult.Success() : OkResult.Fail(installError),
            PluginInstall => OkResult.Fail("scope must be Global or Workspace."),
            PluginSetEnabled when TryReadPluginScope(@params, out var pluginScope) && TryReadBoolean(@params, "enabled", out var pluginEnabled) =>
                host.SetPluginEnabled(ReadString(@params, "threadId"), pluginScope, ReadString(@params, "id"), ReadString(@params, "revision"), pluginEnabled, out var enabledError)
                    ? OkResult.Success() : OkResult.Fail(enabledError),
            PluginSetEnabled => OkResult.Fail("Expected scope Global or Workspace and boolean enabled."),
            HookDescribe => DescribeHook(host, @params),
            HookSetTrust when TryReadBoolean(@params, "trusted", out var hookTrusted) =>
                host.SetHookTrust(ReadString(@params, "threadId"), ReadString(@params, "definitionId"),
                    ReadString(@params, "configHash"), hookTrusted, out var hookTrustError)
                    ? OkResult.Success() : OkResult.Fail(hookTrustError),
            HookSetTrust => OkResult.Fail("trusted must be a boolean."),
            HookSetOverride => SetHookOverride(host, @params),
            McpCredentialSave or McpCredentialForget or HookCredentialSave or HookCredentialForget => ChangeCredential(host, method, @params),
            McpDefinitionDescribe => DescribeDefinition(host, @params),
            McpDefinitionSetTrust when TryReadBoolean(@params, "trusted", out var definitionTrusted) =>
                host.SetMcpDefinitionTrust(ReadString(@params, "threadId"), ReadString(@params, "definitionId"),
                    ReadString(@params, "configHash"), definitionTrusted, out var definitionTrustError)
                    ? OkResult.Success() : OkResult.Fail(definitionTrustError),
            McpDefinitionSetTrust => OkResult.Fail("trusted must be a boolean."),
            McpDefinitionSetEnabled when TryReadBoolean(@params, "enabled", out var enabled) =>
                host.SetMcpDefinitionEnabled(ReadString(@params, "threadId"), ReadString(@params, "definitionId"),
                    ReadString(@params, "configHash"), enabled, out var enabledError)
                    ? OkResult.Success() : OkResult.Fail(enabledError),
            McpDefinitionSetEnabled => OkResult.Fail("enabled must be a boolean."),
            McpSetOverride => SetMcpOverride(host, @params),
            CustomizationsDirectory when TryReadBoolean(@params, "workspace", out var workspaceDirectory) =>
                host.TryGetCustomizationsDirectory(ReadString(@params, "threadId"), workspaceDirectory, out var directory, out var directoryError)
                    ? new { Ok = true, Path = directory } : OkResult.Fail(directoryError),
            CustomizationsDirectory => OkResult.Fail("workspace must be a boolean."),
            CustomizationsReload => host.ReloadCustomizations(ReadString(@params, "threadId"), out var reloadError)
                ? OkResult.Success() : OkResult.Fail(reloadError),
            SessionMcpSetTrust when TryReadBoolean(@params, "trusted", out var trusted) =>
                host.SetSessionMcpTrust(ReadString(@params, "threadId"), ReadString(@params, "name"),
                    ReadString(@params, "definitionId"), trusted, out var trustError)
                    ? OkResult.Success()
                    : OkResult.Fail(trustError),
            SessionMcpSetTrust => OkResult.Fail("trusted must be a boolean."),
            SessionMcpClear => host.ClearSessionMcp(ReadString(@params, "threadId"), out var clearError)
                ? OkResult.Success()
                : OkResult.Fail(clearError),
            SessionMcpDetach => host.DetachSessionMcp(
                    ReadString(@params, "threadId"),
                    ReadString(@params, "name"),
                    out var detachError)
                ? OkResult.Success()
                : OkResult.Fail(detachError),
            SessionGrantForget => host.ForgetGrantKind(ReadString(@params, "threadId"), ReadString(@params, "kind"), out var forgetError)
                ? OkResult.Success()
                : OkResult.Fail(forgetError),
            _ => OkResult.Fail("Unknown method: " + method, "method_not_found")
        };

    private static OkResult ReconcileMcp(IAhpClient host, JsonNode? parameters)
    {
        if (parameters is not JsonObject args ||
            args["threadId"] is not JsonValue rawSessionId || !rawSessionId.TryGetValue<string>(out var threadId) ||
            string.IsNullOrWhiteSpace(threadId) || args["declarations"] is not JsonArray rows)
        {
            return OkResult.Fail("Invalid MCP declarations.");
        }

        foreach (var row in rows)
        {
            if (row is not JsonObject declaration ||
                declaration["name"] is not JsonValue rawName || !rawName.TryGetValue<string>(out var name) || string.IsNullOrWhiteSpace(name) ||
                declaration["command"] is not JsonValue rawCommand || !rawCommand.TryGetValue<string>(out var command) || string.IsNullOrWhiteSpace(command) ||
                declaration["arguments"] is not JsonValue rawArguments || !rawArguments.TryGetValue<string>(out var arguments) || arguments is null)
            {
                return OkResult.Fail("Invalid MCP declarations.");
            }
        }

        try
        {
            var declarations = rows.Deserialize<SessionMcpDeclaration[]>(AhpJson.Options);
            if (declarations is null) return OkResult.Fail("Invalid MCP declarations.");
            return host.ReconcileSessionMcp(threadId, declarations, out var error)
                ? OkResult.Success()
                : OkResult.Fail(error);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return OkResult.Fail("Invalid MCP declarations.");
        }
    }

    private static object DescribeMcp(IAhpClient host, JsonNode? args)
    {
        var ok = host.TryDescribeSessionMcp(ReadString(args, "threadId"), ReadString(args, "name"),
            ReadString(args, "definitionId"), out var preview, out var error);
        return new { Ok = ok, Preview = preview, Error = error };
    }

    private static object DescribeDefinition(IAhpClient host, JsonNode? args)
    {
        var ok = host.TryDescribeMcpDefinition(ReadString(args, "threadId"), ReadString(args, "definitionId"),
            ReadString(args, "configHash"), out var preview, out var error);
        return new { Ok = ok, Preview = preview, Error = error };
    }

    private static object DescribeHook(IAhpClient host, JsonNode? args)
    {
        var ok = host.TryDescribeHook(ReadString(args, "threadId"), ReadString(args, "definitionId"),
            ReadString(args, "configHash"), out var preview, out var error);
        return new { Ok = ok, Preview = preview, Error = error };
    }

    private static OkResult ChangeCredential(IAhpClient host, string method, JsonNode? args)
    {
        var hook = method is HookCredentialSave or HookCredentialForget;
        var save = method is McpCredentialSave or HookCredentialSave;
        var invalid = hook ? "Invalid Hook credential request." : "Invalid MCP credential request.";
        foreach (var name in new[] { "threadId", "definitionId", "configHash", "variable" })
            if (args?[name] is not JsonValue value || !value.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text))
                return OkResult.Fail(invalid);
        var secret = "";
        if (save &&
            (args?["secret"] is not JsonValue rawSecret || !rawSecret.TryGetValue(out secret) || secret is null))
            return OkResult.Fail(invalid);
        string? error;
        var threadId = ReadString(args, "threadId");
        var id = ReadString(args, "definitionId");
        var configHash = ReadString(args, "configHash");
        var variable = ReadString(args, "variable");
        var ok = hook ? host.ChangeHookCredential(threadId, id, configHash, variable, save ? secret : null, out error)
            : save ? host.SaveMcpCredential(threadId, id, configHash, variable, secret, out error)
            : host.ForgetMcpCredential(threadId, id, configHash, variable, out error);
        return ok ? OkResult.Success() : OkResult.Fail(error);
    }

    private static OkResult SetHookOverride(IAhpClient host, JsonNode? args)
    {
        var value = ReadString(args, "value");
        if (value is not ("Inherit" or "Disable" or "Enable")) return OkResult.Fail("Invalid Hook override.");
        return host.SetHookOverride(ReadString(args, "threadId"), ReadString(args, "name"), Enum.Parse<HookOverride>(value), out var error)
            ? OkResult.Success() : OkResult.Fail(error);
    }

    private static OkResult SetMcpOverride(IAhpClient host, JsonNode? args)
    {
        var value = ReadString(args, "value");
        if (value is not ("Inherit" or "Disable" or "Enable")) return OkResult.Fail("Invalid MCP override.");
        return host.SetMcpOverride(ReadString(args, "threadId"), ReadString(args, "name"), Enum.Parse<McpOverride>(value), out var error)
            ? OkResult.Success() : OkResult.Fail(error);
    }

    private static OkResult SetModel(IAhpClient host, string method, JsonNode? @params)
    {
        if (@params is not JsonObject args || !args.TryGetPropertyValue("modelId", out var rawModel))
        {
            return OkResult.Fail("modelId must be a string or null.");
        }

        string? modelId = null;
        if (rawModel is not null && (rawModel is not JsonValue value || !value.TryGetValue(out modelId)))
        {
            return OkResult.Fail("modelId must be a string or null.");
        }

        string? error;
        bool ok;
        if (method == ModelSetRoute)
        {
            if (args["role"] is not JsonValue role || !role.TryGetValue<string>(out var roleName))
            {
                return OkResult.Fail("role must be a string.");
            }
            ok = host.SetModelRoute(roleName, modelId, out error);
        }
        else
        {
            ok = host.SetSessionModel(ReadString(args, "threadId"), modelId, out error);
        }
        return ok ? OkResult.Success() : OkResult.Fail(error);
    }

    private static ThreadIdResult SwitchMode(IAhpClient host, JsonNode? args)
    {
        var id = host.SwitchSessionMode(ReadString(args, "threadId"), ReadString(args, "choice"),
            ReadString(args, "workspace"), ReadString(args, "title"), out var error);
        return new ThreadIdResult { ThreadId = id, Ok = id is not null, Error = error };
    }

    private static OkResult SetWorkMode(IAhpClient host, JsonNode? @params)
    {
        if (@params is not JsonObject args || !args.TryGetPropertyValue("workMode", out var rawWorkMode))
        {
            return OkResult.Fail("workMode must be a string or null.");
        }

        string? workMode = null;
        if (rawWorkMode is not null && (rawWorkMode is not JsonValue value || !value.TryGetValue(out workMode)))
        {
            return OkResult.Fail("workMode must be a string or null.");
        }

        return host.SetSessionWorkMode(ReadString(args, "threadId"), workMode, out var error)
            ? OkResult.Success()
            : OkResult.Fail(error);
    }

    private static OkResult SetApprovalPolicy(IAhpClient host, JsonNode? @params)
    {
        if (@params is not JsonObject args || !args.TryGetPropertyValue("approvalPolicy", out var rawPolicy))
        {
            return OkResult.Fail("approvalPolicy must be a string or null.");
        }

        string? approvalPolicy = null;
        if (rawPolicy is not null && (rawPolicy is not JsonValue value || !value.TryGetValue(out approvalPolicy)))
        {
            return OkResult.Fail("approvalPolicy must be a string or null.");
        }

        return host.SetSessionApprovalPolicy(ReadString(args, "threadId"), approvalPolicy, out var error)
            ? OkResult.Success()
            : OkResult.Fail(error);
    }

    private static object ListModels(IAhpClient host)
    {
        if (!host.TryGetModelCatalog(out var catalog, out var catalogError))
        {
            return OkResult.Fail(catalogError);
        }

        return new { Ok = true, catalog.Models, catalog.Descriptors, catalog.Routes, catalog.CatalogPath };
    }

    private static OkResult SetModelOptions(IAhpClient host, JsonNode? @params)
    {
        if (@params is not JsonObject args)
        {
            return OkResult.Fail("Invalid model options payload.");
        }

        string? thinkingLevel = null;
        if (args.TryGetPropertyValue("thinkingLevel", out var rawThinking) && rawThinking is not null)
        {
            if (rawThinking is not JsonValue tv || !tv.TryGetValue(out thinkingLevel))
            {
                return OkResult.Fail("thinkingLevel must be a string or null.");
            }
        }

        int? contextWindowTokens = null;
        if (args.TryGetPropertyValue("contextWindowTokens", out var rawContext) && rawContext is not null)
        {
            if (rawContext is not JsonValue cv || !cv.TryGetValue(out int tokens))
            {
                return OkResult.Fail("contextWindowTokens must be an integer or null.");
            }

            contextWindowTokens = tokens;
        }

        bool? fastMode = null;
        if (args.TryGetPropertyValue("fastMode", out var rawFast) && rawFast is not null)
        {
            if (rawFast is not JsonValue fv || !fv.TryGetValue(out bool fast))
            {
                return OkResult.Fail("fastMode must be a boolean or null.");
            }

            fastMode = fast;
        }

        return host.SetSessionModelOptions(ReadString(args, "threadId"), thinkingLevel, contextWindowTokens, fastMode, out var error)
            ? OkResult.Success()
            : OkResult.Fail(error);
    }

    private static ThreadIdResult Create(IAhpClient host, JsonNode? @params)
    {
        var created = host.TryCreateSession(
            ReadString(@params, "title"),
            ReadString(@params, "workspace"),
            ReadString(@params, "mode"),
            out var threadId,
            out var error);
        return new ThreadIdResult { ThreadId = threadId, Ok = created, Error = error };
    }
    private static ThreadIdResult Fork(IAhpClient host, JsonNode? @params)
    {
        var forked = host.ForkSession(ReadString(@params, "threadId"), ReadString(@params, "turnId"), out var forkError);
        return new ThreadIdResult { ThreadId = forked, Ok = forked is not null, Error = forkError };
    }

    internal static string? MentionExcerpt(Session? session)
    {
        if (session is not { Archived: false, ParentOrNull: null }) return null;
        var turn = session.Turns.LastOrDefault(t => t.Status.IsCompleted);
        if (turn is null) return "";
        static string Quote(string text)
        {
            var part = CustomizationText.Limit(text, 256, out var clipped);
            return part.ReplaceLineEndings(" ") + (clipped ? "…" : "");
        }
        var prompt = turn.Items.OfType<Item.UserMessage>().LastOrDefault();
        var reply = turn.Items.OfType<Item.AgentMessage>().LastOrDefault();
        return string.Join("\n", new[] {
            prompt is null ? null : "> 用户：" + Quote(prompt.text),
            reply is null ? null : "> 回复：" + Quote(reply.text)
        }.Where(line => line != null));
    }

    private static string[] MatchingSessions(Janus.Ahp.HostState state, string query)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 512) return [];
        return state.Sessions.Where(s => s.ParentOrNull == null && s.Turns.Any(turn =>
            turn.Items.OfType<Janus.Ahp.Item.UserMessage>().Any(m => m.text.Contains(query, StringComparison.OrdinalIgnoreCase))))
            .Select(s => s.Id).ToArray();
    }

    private static string ReadString(JsonNode? @params, string name) =>
        @params?[name]?.GetValue<string>() ?? "";

    private static string? ReadOptionalString(JsonNode? @params, string name)
    {
        if (@params?[name] is not JsonValue value || !value.TryGetValue<string>(out var text))
        {
            return null;
        }

        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private static bool TryReadBoolean(JsonNode? @params, string name, out bool value)
    {
        value = false;
        return @params is JsonObject args && args[name] is JsonValue field && field.TryGetValue(out value);
    }

    private static bool TryReadPluginScope(JsonNode? @params, out KnowledgeScope scope)
    {
        scope = KnowledgeScope.Global;
        if (@params is not JsonObject args || args["scope"] is not JsonValue field || !field.TryGetValue<string>(out var value)) return false;
        if (value == "Workspace") scope = KnowledgeScope.Workspace;
        return value is "Global" or "Workspace";
    }

    private static int ReadCount(JsonNode? @params)
    {
        if (@params?["count"] is JsonValue count && count.TryGetValue<int>(out var value))
        {
            return value;
        }

        if (@params?["n"] is JsonValue n && n.TryGetValue<int>(out var nValue))
        {
            return nValue;
        }

        return 0;
    }

    private static Janus.Runtime.ApprovalDecision ReadDecision(JsonNode? @params)
    {
        var decision = @params?["decision"]?.GetValue<string>();
        return decision switch
        {
            "Decline" => Janus.Runtime.ApprovalDecision.Decline,
            "AcceptForTurn" => Janus.Runtime.ApprovalDecision.AcceptForTurn,
            "AcceptForSession" => Janus.Runtime.ApprovalDecision.AcceptForSession,
            "Accept" => Janus.Runtime.ApprovalDecision.Accept,
            _ => Janus.Runtime.ApprovalDecision.Decline
        };
    }
}
