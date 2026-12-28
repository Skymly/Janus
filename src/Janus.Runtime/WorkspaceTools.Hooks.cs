using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.AI;

namespace Janus.Runtime;

public sealed partial class WorkspaceTools
{
    private const int MaxExtractedNotes = 4;
    private const int CompactionExcerptTokens = 2048;
    private static readonly JsonSerializerOptions HookJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };

    private enum ToolOutcome { Completed, Skipped, Declined, Failed, Unverified }
    private sealed class ToolInvocationState(string itemId)
    {
        internal string ItemId { get; } = itemId;
        internal bool Settled { get; set; }
        internal ToolOutcome Outcome { get; set; }
    }

    internal readonly record struct ToolInvocationResult(object? Value, bool Settled, CommandExecutionStatus Status);

    // A fresh ID per invocation links Items without trusting provider call IDs.
    internal static string NewOperation() => "op:" + Guid.NewGuid().ToString("N");
    private string OperationId => _toolInvocation.Value is { } current ? current.ItemId[..^5] : NewOperation();
    private readonly AsyncLocal<ToolInvocationState?> _toolInvocation = new();
    private ToolOutcome _toolOutcome
    {
        get => _toolInvocation.Value?.Outcome ?? ToolOutcome.Completed;
        set
        {
            if (_toolInvocation.Value is { } state) state.Outcome = value;
        }
    }

    private CommandExecutionStatus ToolStatus => _toolOutcome switch
    {
        ToolOutcome.Declined => CommandExecutionStatus.Declined,
        ToolOutcome.Failed => CommandExecutionStatus.Failed,
        ToolOutcome.Unverified => CommandExecutionStatus.Unknown,
        _ => CommandExecutionStatus.Completed
    };

    private sealed record HookPayload(string Stage, string? Tool = null, string? Path = null, string? Outcome = null,
        string? Compaction = null, IReadOnlyList<Excerpt>? Messages = null);
    private sealed record Excerpt(string Role, string Text);
    private sealed record MemoryCandidate(string Scope, string Name, string Contents);
    private sealed record MemoryOutput(MemoryCandidate[] Memories);

    private bool HooksAllowed => _request.Mode.Name == "cowork" ||
        _request.Mode.Name == "coding" && (_request.WorkMode ?? WorkModes.Default).AllowRunCommand;

    internal bool HasHook(HookStage stage) => HooksAllowed && _request.Customizations.Hooks.Any(hook => hook.Stage == stage);

    internal bool HasHookForTool(HookStage stage, string toolName) => HooksAllowed &&
        _request.Customizations.Hooks.Any(hook => hook.Stage == stage && (hook.Tool is null || hook.Tool == toolName));

    internal Task<bool> RunLifecycleHookAsync(HookStage stage) => RunHooksAsync(stage, new(stage.ToString()));

    internal Task BeforeCompactAsync(string kind, IEnumerable<ChatMessage> messages)
    {
        if (!HasHook(HookStage.BeforeCompact)) return Task.CompletedTask;

        var excerpts = new Stack<Excerpt>();
        var budget = CompactionExcerptTokens;
        foreach (var message in messages.Reverse())
        {
            if (excerpts.Count == 12 || budget <= 0) break;
            var text = message.Text;
            if (string.IsNullOrWhiteSpace(text) || !MayStoreCustomizationText(text)) continue;
            text = CustomizationText.Limit(text, Math.Min(budget, CompactionExcerptTokens / 2), out _);
            excerpts.Push(new(message.Role == ChatRole.User ? "user" : "assistant", text));
            budget -= CustomizationText.Tokens(text);
        }
        return RunHooksAsync(HookStage.BeforeCompact, new(HookStage.BeforeCompact.ToString(), Compaction: kind, Messages: excerpts.ToArray()));
    }

    internal async ValueTask<ToolInvocationResult> InvokeToolAsync(
        IReadOnlyDictionary<string, AIFunction> functions,
        FunctionCallContent call,
        string itemId)
    {
        if (!functions.TryGetValue(call.Name, out var function))
            return new($"Error calling {call.Name}: Unknown function.", false, CommandExecutionStatus.Failed);
        if (call.Exception is not null && function is McpFunction)
            // The response parser rejected the call before invocation. The
            // engine does not claim these calls, so there is no settlement
            // item to publish.
            return new(McpFunction.Error("Invalid MCP tool arguments."), true, CommandExecutionStatus.Failed);

        var priorInvocation = _toolInvocation.Value;
        var invocation = new ToolInvocationState(itemId);
        _toolInvocation.Value = invocation;
        try
        {
            var preview = call.Name is "ViewImage" or "GetImageInfo" or "ValidateSvg" or "RenderSvg"
                or "PreviewArtifact" or "BrowserScreenshot" or "CaptureAvalonia";
            var path = HasHook(HookStage.PreToolUse) || HasHook(HookStage.PostToolUse) ? HookPath(call) : null;
            if (call.Exception is null && !await RunHooksAsync(HookStage.PreToolUse, new(HookStage.PreToolUse.ToString(), call.Name, path)))
            {
                // The tool did not run. Preserve the reason without inventing a process or an exit code.
                if (call.Name is "RunCommand" or "RunProcess" or "VerifyNativeWindow" or "RunScript" or "RunTurnFile" or "RunAvaloniaCheck" or "CaptureAvalonia" or "StartBackgroundCommand")
                    Reports.BlockedByHook++;
                if (preview) PreviewUnavailable = true;
                if (call.Name is "RunCommand" or "RunProcess" or "RunScript" or "RunTurnFile" or "RunAvaloniaCheck" or "VerifyNativeWindow" &&
                    call.Arguments is { } args && args.TryGetValue("checkId",out var id) && args.TryGetValue("scope",out var scope) &&
                    CheckResult.Valid(id?.ToString()) && CheckResult.Valid(scope?.ToString()))
                {
                    // No launch, no command fingerprint and no inferred assertion.
                    // Retain just the declared suite so recovery won't suggest remapping its cases.
                    await RecordCheckAsync(OperationId,new CheckResult(id!.ToString()!,scope!.ToString()!,Checks.Version,[],[],false)
                        { Execution="Hook 拦截，未执行" });
                }
                return new("Tool call blocked by a PreToolUse Hook.", invocation.Settled, CommandExecutionStatus.Declined);
            }

            object? result;
            try
            {
                if (call.Exception is not null) throw call.Exception;
                var arguments = call.Arguments is null ? new AIFunctionArguments() : new AIFunctionArguments(call.Arguments);
                result = await function.InvokeAsync(arguments, _cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !_cancellationToken.IsCancellationRequested)
            {
                // Path and argument validation can fail before an artifact result exists.
                if (preview) PreviewUnavailable = true;
                invocation.Outcome = ToolOutcome.Failed;
                result = $"Error calling {call.Name}: {ex.Message}";
            }

            var status = ToolStatus;
            if (call.Exception is null)
                await RunHooksAsync(HookStage.PostToolUse, new(HookStage.PostToolUse.ToString(), call.Name, path, invocation.Outcome.ToString()));
            return new(result, invocation.Settled, status);
        }
        finally
        {
            _toolInvocation.Value = priorInvocation;
        }
    }

    private Task EmitToolCallAsync(ToolCallEvent ev, bool settles = true)
    {
        if (settles && _toolInvocation.Value is { } invocation)
        {
            invocation.Settled = true;
            ev = ev with { ItemId = invocation.ItemId };
        }

        return _emit(ev);
    }

    private Task EmitCustomizationAsync(CustomizationEvent ev)
    {
        if (_toolInvocation.Value is { } invocation)
        {
            invocation.Settled = true;
            ev = ev with { ItemId = invocation.ItemId };
        }

        return _emit(ev);
    }

    private async Task<bool> RunHooksAsync(HookStage stage, HookPayload payload)
    {
        if (!HasHook(stage)) return true;
        var remainingNotes = MaxExtractedNotes;
        var safeTool = SafeHookField(payload.Tool);
        var input = JsonSerializer.SerializeToUtf8Bytes(payload with { Tool = safeTool }, HookJson);
        foreach (var hook in _request.Customizations.Hooks)
        {
            if (hook.Stage != stage || hook.Tool is not null && hook.Tool != payload.Tool) continue;
            _cancellationToken.ThrowIfCancellationRequested();
            var itemId = HookRunEvent.ItemPrefix + Guid.NewGuid().ToString("N");
            var name = SafeHookField(hook.Name) ?? "Hook";
            Task Publish(HookOutcome outcome, int? exitCode = null) => _emit(new HookRunEvent(_request.SessionId, _request.TurnId,
                itemId, hook.DefinitionId, name, stage, safeTool, outcome, exitCode));

            if (!hook.IsTrusted())
            {
                await Publish(HookOutcome.Revoked);
                continue;
            }

            var approval = new ApprovalContext(ApprovalKind.RunHook, $"Run Hook '{name}' ({stage}, {hook.DefinitionId[..12]})", _request.Workspace);
            var (allowed, _) = await ApproveAsync(approval, itemId + ":approval", explicitConsent: hook.HighRisk && _request.ApprovalPolicy != ApprovalPolicyKind.Bypass);
            if (!allowed)
            {
                await Publish(HookOutcome.Declined);
                continue;
            }

            HookResult result;
            try
            {
                _cancellationToken.ThrowIfCancellationRequested();
                using var process = hook.InvokeRemote == null ? hook.Start(_cancellationToken) : null;
                if (process is null && hook.InvokeRemote == null) result = new(HookOutcome.Revoked);
                else
                {
                    await Publish(HookOutcome.Running);
                    var timeout = Math.Min(hook.TimeoutMs ?? HookProcess.DefaultTimeoutMs, _limits.CommandTimeoutMs);
                    var output = Math.Min(hook.OutputChars ?? _limits.CommandOutputChars, _limits.CommandOutputChars);
                    _externalToolRan=true;
                    result = hook.InvokeRemote is { } remote
                        ? await remote(input, timeout, output, _cancellationToken).ConfigureAwait(false)
                        : await HookProcess.RunAsync(process!, stage, input, timeout, output, _cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested)
            {
                await Publish(HookOutcome.Cancelled);
                throw;
            }
            catch (Exception ex) when (ex is IOException or Win32Exception or InvalidOperationException or ArgumentException or NotSupportedException)
            {
                result = new(HookOutcome.Failed);
            }

            await Publish(result.Outcome, result.ExitCode);
            if (result.Outcome == HookOutcome.Blocked) return false;
            if (result.Output is { } outputText && remainingNotes > 0 && _request.Customizations.Access is not null)
                remainingNotes -= await PersistHookMemoryAsync(hook.DefinitionId, outputText, remainingNotes);
        }
        return true;
    }

    private async Task<int> PersistHookMemoryAsync(string definitionId, string output, int remaining)
    {
        if (string.IsNullOrWhiteSpace(output)) return 0;
        MemoryCandidate[] candidates;
        try
        {
            candidates = JsonSerializer.Deserialize<MemoryOutput>(output, HookJson)?.Memories ?? throw new JsonException();
            if (candidates.Length > remaining || candidates.Any(candidate => candidate is null || candidate.Scope is null ||
                candidate.Name is null || string.IsNullOrWhiteSpace(candidate.Contents))) throw new JsonException();
        }
        catch (JsonException)
        {
            await Observe("ExtractMemory", new { definitionId }, CommandExecutionStatus.Failed, "Invalid BeforeCompact Memory output.");
            return 0;
        }

        foreach (var candidate in candidates)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            await WriteMemoryCoreAsync(candidate.Scope, candidate.Name, candidate.Contents, expectedVersion: null, sourceHook: definitionId);
        }
        return candidates.Length;
    }

    private string? HookPath(FunctionCallContent call)
    {
        if (call.Name is not ("ReadFile" or "WriteFile" or "EditFile" or "LoadPathRules" or "ValidateSvg" or "RenderSvg" or "GetImageInfo" or "ViewImage" or "PreviewArtifact") ||
            call.Arguments?.TryGetValue("path", out var value) != true) return null;
        var path = value switch { string text => text, JsonElement { ValueKind: JsonValueKind.String } json => json.GetString(), _ => null };
        if (path is null) return null;
        try
        {
            var full = WorkspacePath.Resolve(_request.Workspace, path);
            return SafeHookField(Path.GetRelativePath(WorkspacePath.CanonicalDirectory(_request.Workspace), full).Replace('\\', '/'));
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException or NotSupportedException) { return null; }
    }

    private string? SafeHookField(string? text) => text is { Length: <= 512 } && MayStoreCustomizationText(text) ? text : null;
}
