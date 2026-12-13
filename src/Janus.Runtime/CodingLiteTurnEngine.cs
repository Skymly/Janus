using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.AI;

namespace Janus.Runtime;

public sealed class CodingLiteTurnEngine : ITurnEngine, IAsyncDisposable
{
    private const int MaxConcurrentReadTools = 6;

    private static readonly HashSet<string> ConcurrencySafeReadTools = new(StringComparer.Ordinal)
    {
        "ReadFile",
        "ListDir",
        "Glob",
        "Grep",
        "TaskList",
        "LoadSkill",
        "ReadSkillResource",
        "ReadMemory",
        "SearchMemory",
        "LoadPathRules"
    };

    private readonly IChatClient _client;
    private readonly IMode _mode;
    private readonly IReadOnlyList<IMcpClient> _mcp;
    private readonly CompactSettings _compact;
    private readonly HarnessRuntimeSettings _harness;
    private readonly WorkspaceToolLimits _tools;
    private int _disposed;

    public CodingLiteTurnEngine(IChatClient client, IMode? mode = null, IMcpClient? mcp = null, CompactSettings? compact = null, HarnessRuntimeSettings? harness = null, WorkspaceToolLimits? tools = null)
        : this(client, mode, mcp is null ? Array.Empty<IMcpClient>() : [mcp], compact, harness, tools)
    {
    }

    public CodingLiteTurnEngine(IChatClient client, IMode? mode, IReadOnlyList<IMcpClient> mcp, CompactSettings? compact = null, HarnessRuntimeSettings? harness = null, WorkspaceToolLimits? tools = null)
    {
        _mode = mode ?? new CodingLiteMode();
        _client = client;
        _mcp = mcp;
        _compact = compact ?? CompactSettings.FromEnvironment();
        _harness = harness ?? HarnessRuntimeSettings.FromEnvironment();
        _tools = tools ?? WorkspaceToolLimits.FromEnvironment();
    }

    internal string? BoundRoute { private get; init; }

    public async IAsyncEnumerable<RuntimeEvent> RunAsync(
        TurnRequest request,
        ApprovalGate approvals,
        SteerMailbox mailbox,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        yield return new TurnStartedEvent(request.ThreadId, request.TurnId, request.UserText);

        var channel = Channel.CreateUnbounded<RuntimeEvent>();
        var mcp = CombineMcp(request);
        var judge = request.ApprovalJudge
            ?? (request.ApprovalPolicy == ApprovalPolicyKind.Assist
                ? new ChatClientApprovalJudge(_client, createClient: request.CreateApprovalClient)
                : null);
        var ctx = new WorkspaceTools(
            request,
            approvals,
            ev => channel.Writer.WriteAsync(ev, ev is CustomizationEvent or HookRunEvent ? CancellationToken.None : cancellationToken).AsTask(),
            cancellationToken,
            mcp,
            _tools,
            judge: judge);

        var producer = Task.Run(() => ProduceAsync(request, ctx, mailbox, channel.Writer, cancellationToken));

        await foreach (var ev in channel.Reader.ReadAllAsync())
        {
            yield return ev;
        }

        await producer;
    }

    private async Task ProduceAsync(
        TurnRequest request,
        WorkspaceTools ctx,
        SteerMailbox mailbox,
        ChannelWriter<RuntimeEvent> writer,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!await ctx.RunLifecycleHookAsync(HookStage.BeforeTurnStart).ConfigureAwait(false))
            {
                await writer.WriteAsync(new TurnFailedEvent(request.ThreadId, request.TurnId, "Turn blocked by a BeforeTurnStart Hook."),
                    cancellationToken).ConfigureAwait(false);
                return;
            }
            var workMode = request.Mode.Name.Equals("coding", StringComparison.OrdinalIgnoreCase)
                ? (request.WorkMode ?? WorkModes.Default)
                : null;
            var tools = new List<AITool>
            {
                AIFunctionFactory.Create(ctx.ReadFileAsync, "ReadFile", "Read a workspace file (optionally with 1-based inclusive startLine/endLine) and load any matching path Rules."),
                AIFunctionFactory.Create(ctx.ListDirAsync, "ListDir", "List files and subdirectories inside a workspace directory."),
                AIFunctionFactory.Create(ctx.GlobAsync, "Glob", "Find workspace files matching a glob pattern (*, **, ?)."),
                AIFunctionFactory.Create(ctx.GrepAsync, "Grep", "Search workspace text files for a substring or regular expression.")
            };
            if (workMode is null || workMode.AllowWriteFile)
            {
                tools.Add(AIFunctionFactory.Create(ctx.WriteFileAsync, "WriteFile", "Create or overwrite a workspace file with full contents."));
                tools.Add(AIFunctionFactory.Create(ctx.EditFileAsync, "EditFile", "Edit an existing workspace file by replacing exact oldText with newText."));
            }

            if (workMode is null || workMode.AllowRunCommand)
            {
                tools.Add(AIFunctionFactory.Create(ctx.RunCommandAsync, "RunCommand", "Run a shell command inside the workspace with streaming output and optional timeoutMs."));
                tools.Add(AIFunctionFactory.Create(ctx.StartBackgroundCommandAsync, "StartBackgroundCommand", "Start a long-running shell command in the background and return its jobId."));
                tools.Add(AIFunctionFactory.Create(ctx.ReadBackgroundCommandAsync, "ReadBackgroundCommand", "Read incremental output and status of a background command by jobId."));
                tools.Add(AIFunctionFactory.Create(ctx.StopBackgroundCommandAsync, "StopBackgroundCommand", "Stop a running background command and kill its process tree."));
            }

            if (workMode is null || workMode.AllowUpdatePlan)
            {
                tools.Add(AIFunctionFactory.Create(ctx.UpdatePlanAsync, "UpdatePlan", "Replace the current Task Board / plan with a formatted list of steps."));
                tools.Add(AIFunctionFactory.Create(ctx.TaskCreateAsync, "TaskCreate", "Create a structured task item on the live Task Board."));
                tools.Add(AIFunctionFactory.Create(ctx.TaskUpdateAsync, "TaskUpdate", "Update status, label, note, dependencies, or owner of a task on the live Task Board."));
                tools.Add(AIFunctionFactory.Create(ctx.TaskListAsync, "TaskList", "List all tasks currently on the live Task Board."));
            }

            if (request.Subagents is not null
                && request.SubagentDepth < _harness.MaxSubagentDepth
                && (workMode is null || workMode.AllowUpdatePlan))
            {
                tools.Add(AIFunctionFactory.Create(ctx.SpawnSubagentAsync, "SpawnSubagent", "Spawn a controlled subagent (explorer/worker/verifier) with an isolated context window."));
                tools.Add(AIFunctionFactory.Create(ctx.WaitSubagentsAsync, "WaitSubagents", "Wait for spawned subagents to finish and read their result summaries."));
                tools.Add(AIFunctionFactory.Create(ctx.MessageSubagentAsync, "MessageSubagent", "Send a steer message to an active subagent."));
                tools.Add(AIFunctionFactory.Create(ctx.CancelSubagentAsync, "CancelSubagent", "Cancel a running subagent."));
            }

            if (request.Customizations.Access is not null)
            {
                tools.Add(AIFunctionFactory.Create(ctx.LoadSkillAsync));
                tools.Add(AIFunctionFactory.Create(ctx.ReadSkillResourceAsync));
                tools.Add(AIFunctionFactory.Create(ctx.ReadMemoryAsync));
                tools.Add(AIFunctionFactory.Create(ctx.SearchMemoryAsync));
                tools.Add(AIFunctionFactory.Create(ctx.LoadPathRulesAsync));
                if (workMode is null || workMode.AllowWriteFile) tools.Add(AIFunctionFactory.Create(ctx.WriteMemoryAsync));
                if (request.Customizations.RequestedSkill is { } selected) await ctx.LoadSkillAsync(selected).ConfigureAwait(false);
            }

            if (workMode is null || workMode.AllowMcpTools)
            {
                foreach (var binding in await McpCatalog.BindAsync(CombineMcp(request), cancellationToken).ConfigureAwait(false))
                {
                    tools.Add(new McpFunction(binding, ctx));
                }
            }

            var priorDialogue = ctx.HasHook(HookStage.BeforeCompact) ? new List<ChatMessage>() : null;
            var (messages, compaction) = ModelContext.Build(request, null, _compact, priorDialogue);
            if (compaction is null && ModelContext.ShouldAttemptModelSummary(request, _compact))
            {
                try
                {
                    using var dedicated = request.CreateCompactionClient?.Invoke();
                    var summarized = await (dedicated ?? _client).GetResponseAsync(
                        ModelContext.SummarizeRequest(request),
                        new ChatOptions { Tools = [] },
                        cancellationToken).ConfigureAwait(false);
                    var summary = summarized.Text;
                    if (!string.IsNullOrWhiteSpace(summary))
                    {
                        (messages, compaction) = ModelContext.Build(request, summary, _compact, priorDialogue);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Keep full prefix; do not compact.
                }
            }

            if (compaction is not null)
            {
                if (priorDialogue is not null)
                {
                    await ctx.BeforeCompactAsync("history", priorDialogue).ConfigureAwait(false);
                    priorDialogue.Clear();
                }
                await writer.WriteAsync(compaction, cancellationToken).ConfigureAwait(false);
            }

            var maxIterations = _harness.MaxIterations;
            var capabilities = request.ModelCapabilities
                ?? (request.Model is not null ? ModelCapabilityRegistry.Resolve(request.Model.ProviderId, request.Model.Model) : null);
            var effectiveOptions = capabilities is not null
                ? ModelCapabilityRegistry.ResolveEffective(request.ModelOptions, capabilities)
                : null;
            var chatOptions = new ChatOptions
            {
                Instructions = TurnInstructions.Build(request.Mode, BoundRoute ?? TurnInstructions.DescribeRoute(request.Model), workMode, request.Rules,
                    ctx.SafeCustomizations, ctx.ActiveCustomizationText, ctx.ActiveTaskBoardText),
                Tools = tools
            };
            if (effectiveOptions is { ThinkingLevel: { Length: > 0 } level, ThinkingWire: ThinkingWireKind.ReasoningEffort })
            {
                chatOptions.Reasoning = new ReasoningOptions { Effort = MapReasoningEffort(level) };
                chatOptions.AdditionalProperties ??= [];
                chatOptions.AdditionalProperties["reasoning_effort"] = level;
            }

            if (effectiveOptions is { FastMode: true, FastWire: FastWireKind.ServiceTierPriority })
            {
                chatOptions.AdditionalProperties ??= [];
                chatOptions.AdditionalProperties["service_tier"] = "priority";
            }

            var agentText = new StringBuilder();
            var agentItemId = request.TurnId + ":agent";
            var reasoningText = new StringBuilder();
            var reasoningItemId = request.TurnId + ":reasoning";
            var functions = tools.OfType<AIFunction>().ToDictionary(tool => tool.Name, StringComparer.Ordinal);
            var iteration = 0;
            var contextWindow = _harness.ContextWindowTokens ?? effectiveOptions?.ContextWindowTokens;
            var maxOutput = _harness.MaxOutputTokens ?? effectiveOptions?.MaxOutputTokens;
            var inputBudget = contextWindow is > 0 && maxOutput is > 0 && contextWindow > maxOutput ? contextWindow.Value - maxOutput.Value : 0;
            var turnPrompt = messages[^1];
            var dialogue = priorDialogue is null ? null : new HashSet<ChatMessage>(priorDialogue, ReferenceEqualityComparer.Instance);
            var stopwatch = Stopwatch.StartNew();
            var stallDetector = new StallDetector(_harness.StallThreshold);
            var completionNudges = 0;
            long totalInputTokens = 0;
            long totalOutputTokens = 0;
            long totalCachedInputTokens = 0;
            long lastContextTokens = 0;
            while (iteration < maxIterations)
            {
                iteration++;
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var text in mailbox.Drain())
                {
                    if (request.Customizations.Access is not null && SkillCommand.TryRead(text, out var skill) && skill is not null)
                        await ctx.LoadSkillAsync(skill).ConfigureAwait(false);
                    messages.Add(new ChatMessage(ChatRole.User, text));
                }

                // Loaded knowledge and live Task Board belong to this Turn even when earlier tool messages are compacted.
                chatOptions.Instructions = TurnInstructions.Build(request.Mode, BoundRoute ?? TurnInstructions.DescribeRoute(request.Model), workMode, request.Rules,
                    ctx.SafeCustomizations, ctx.ActiveCustomizationText, ctx.ActiveTaskBoardText);
                var fixedTokens = inputBudget > 0 ? LoopCompaction.EstimateOptions(chatOptions) : 0;
                var estimatedMessages = inputBudget > 0 ? LoopCompaction.EstimateMessages(messages) : 0;

                if (LoopCompaction.ShouldTriggerCompaction(estimatedMessages, fixedTokens, lastContextTokens, inputBudget))
                {
                    var compactedViaHandoff = false;
                    if (request.CreateCompactionClient is not null
                        && LoopCompaction.BuildHandoffPlan(messages, turnPrompt, keepRecentToolBatches: 2, dialogue) is { } handoff)
                    {
                        try
                        {
                            using var dedicated = request.CreateCompactionClient.Invoke();
                            var summarized = await dedicated.GetResponseAsync(
                                handoff.SummaryRequest,
                                new ChatOptions { Tools = [] },
                                cancellationToken).ConfigureAwait(false);
                            var summary = summarized.Text?.Trim();
                            if (!string.IsNullOrWhiteSpace(summary))
                            {
                                var candidate = LoopCompaction.ApplyHandoffSummary(handoff, summary);
                                if (LoopCompaction.EstimateMessages(candidate) + fixedTokens <= inputBudget)
                                {
                                    if (dialogue is not null)
                                    {
                                        await ctx.BeforeCompactAsync("loop", handoff.RemovedDialogue).ConfigureAwait(false);
                                        dialogue.ExceptWith(handoff.RemovedDialogue);
                                    }

                                    messages = candidate;
                                    lastContextTokens = 0;
                                    compactedViaHandoff = true;
                                    await writer.WriteAsync(
                                        new CompactionEvent(request.ThreadId, request.TurnId, request.TurnId + ":compaction-loop", summary, request.TurnId),
                                        cancellationToken).ConfigureAwait(false);
                                }
                            }
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            // Fall back to deterministic atomic trim below.
                        }
                    }

                    if (!compactedViaHandoff
                        && LoopCompaction.PlanTrim(messages, turnPrompt, inputBudget - fixedTokens, dialogue) is { } trim)
                    {
                        if (dialogue is not null)
                        {
                            await ctx.BeforeCompactAsync("loop", trim.RemovedDialogue).ConfigureAwait(false);
                            dialogue.ExceptWith(trim.RemovedDialogue);
                        }
                        messages = trim.Kept;
                        lastContextTokens = 0;
                        await writer.WriteAsync(
                            new CompactionEvent(request.ThreadId, request.TurnId, request.TurnId + ":compaction-loop", trim.Summary, request.TurnId),
                            cancellationToken).ConfigureAwait(false);
                    }
                }

                var updates = new List<ChatResponseUpdate>();
                await foreach (var update in _client.GetStreamingResponseAsync(messages, chatOptions, cancellationToken).ConfigureAwait(false))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    updates.Add(update);
                    foreach (var reasoning in update.Contents.OfType<TextReasoningContent>())
                    {
                        if (!string.IsNullOrEmpty(reasoning.Text))
                        {
                            reasoningText.Append(reasoning.Text);
                            await writer.WriteAsync(
                                new ReasoningEvent(request.ThreadId, request.TurnId, reasoningItemId, reasoningText.ToString()),
                                cancellationToken).ConfigureAwait(false);
                        }
                    }

                    if (string.IsNullOrEmpty(update.Text))
                    {
                        continue;
                    }

                    agentText.Append(update.Text);
                    await writer.WriteAsync(
                        new AgentMessageEvent(request.ThreadId, request.TurnId, agentItemId, agentText.ToString()),
                        cancellationToken).ConfigureAwait(false);
                }

                cancellationToken.ThrowIfCancellationRequested();
                var response = updates.ToChatResponse();
                var stepInput = response.Usage?.InputTokenCount ?? 0;
                var stepOutput = response.Usage?.OutputTokenCount ?? 0;
                var stepCached = ExtractCachedInputTokens(response.Usage);
                totalInputTokens += stepInput;
                totalOutputTokens += stepOutput;
                totalCachedInputTokens += stepCached;
                if (stepInput > 0)
                {
                    lastContextTokens = stepInput;
                }

                await writer.WriteAsync(
                    new TurnUsageEvent(
                        request.ThreadId,
                        request.TurnId,
                        totalInputTokens,
                        totalOutputTokens,
                        totalCachedInputTokens,
                        lastContextTokens,
                        stopwatch.ElapsedMilliseconds,
                        iteration),
                    cancellationToken).ConfigureAwait(false);

                if (!response.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().Any())
                {
                    var allowWriteMode = workMode is null || workMode.AllowWriteFile;
                    var completionNudge = CompletionGate.CheckOpenTasks(
                        ctx.TaskBoardSnapshot,
                        allowWriteMode,
                        ctx.HasStructuredTaskBoard,
                        completionNudges,
                        _harness.MaxCompletionNudges);
                    if (completionNudge is not null && iteration < maxIterations)
                    {
                        completionNudges++;
                        foreach (var message in response.Messages)
                        {
                            messages.Add(message);
                        }

                        messages.Add(new ChatMessage(ChatRole.User, completionNudge));
                        continue;
                    }

                    if (agentText.Length == 0)
                    {
                        await writer.WriteAsync(
                            new AgentMessageEvent(request.ThreadId, request.TurnId, agentItemId, "Turn finished."),
                            cancellationToken).ConfigureAwait(false);
                    }

                    await ctx.RunLifecycleHookAsync(HookStage.AfterTurnComplete).ConfigureAwait(false);
                    await writer.WriteAsync(new TurnCompletedEvent(request.ThreadId, request.TurnId), cancellationToken).ConfigureAwait(false);
                    return;
                }

                if (iteration == maxIterations)
                {
                    break;
                }

                foreach (var message in response.Messages)
                {
                    messages.Add(message);
                    if (dialogue is not null && message.Role == ChatRole.Assistant && !string.IsNullOrEmpty(message.Text)) dialogue.Add(message);
                    var calls = message.Contents.OfType<FunctionCallContent>().ToArray();
                    if (calls.Length == 0) continue;
                    var results = await InvokeToolBatchAsync(ctx, functions, calls, cancellationToken).ConfigureAwait(false);
                    for (var idx = 0; idx < calls.Length; idx++)
                    {
                        messages.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent(calls[idx].CallId, results[idx])]));
                    }

                    if (stallDetector.RecordIteration(calls, results) is { } stallNudge)
                    {
                        messages.Add(new ChatMessage(ChatRole.User, stallNudge));
                    }
                }
            }

            await writer.WriteAsync(
                new TurnFailedEvent(request.ThreadId, request.TurnId, $"Turn exceeded max iterations ({maxIterations})."),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await writer.WriteAsync(
                new TurnAbortedEvent(request.ThreadId, request.TurnId),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await writer.WriteAsync(
                new TurnFailedEvent(request.ThreadId, request.TurnId, ex.Message),
                CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            ctx.Dispose();
            writer.TryComplete();
        }
    }

    private static async Task<object?[]> InvokeToolBatchAsync(
        WorkspaceTools ctx,
        IReadOnlyDictionary<string, AIFunction> functions,
        FunctionCallContent[] calls,
        CancellationToken cancellationToken)
    {
        var results = new object?[calls.Length];
        var cursor = 0;
        while (cursor < calls.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!CanRunConcurrently(ctx, calls[cursor]))
            {
                results[cursor] = await ctx.InvokeToolAsync(functions, calls[cursor]).ConfigureAwait(false);
                cursor++;
                continue;
            }

            var batchStart = cursor;
            while (cursor < calls.Length && CanRunConcurrently(ctx, calls[cursor]))
            {
                cursor++;
            }

            var batchCount = cursor - batchStart;
            if (batchCount == 1)
            {
                results[batchStart] = await ctx.InvokeToolAsync(functions, calls[batchStart]).ConfigureAwait(false);
                continue;
            }

            using var gate = new SemaphoreSlim(MaxConcurrentReadTools, MaxConcurrentReadTools);
            var tasks = new Task[batchCount];
            for (var i = 0; i < batchCount; i++)
            {
                var slot = batchStart + i;
                var call = calls[slot];
                tasks[i] = Task.Run(async () =>
                {
                    await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        results[slot] = await ctx.InvokeToolAsync(functions, call).ConfigureAwait(false);
                    }
                    finally
                    {
                        gate.Release();
                    }
                }, cancellationToken);
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        return results;
    }

    private static bool CanRunConcurrently(WorkspaceTools ctx, FunctionCallContent call) =>
        call.Exception is null
        && ConcurrencySafeReadTools.Contains(call.Name)
        && !ctx.HasHookForTool(HookStage.PreToolUse, call.Name)
        && !ctx.HasHookForTool(HookStage.PostToolUse, call.Name);

    private IReadOnlyList<IMcpClient> CombineMcp(TurnRequest request)
    {
        if (request.Extra.Count == 0)
        {
            return _mcp;
        }

        if (_mcp.Count == 0)
        {
            return request.Extra;
        }

        return _mcp.Concat(request.Extra).ToArray();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        foreach (var client in _mcp)
        {
            await client.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static long ExtractCachedInputTokens(UsageDetails? usage)
    {
        if (usage is null) return 0;
        if (usage.CachedInputTokenCount is > 0) return usage.CachedInputTokenCount.Value;
        if (usage.AdditionalCounts is null) return 0;
        foreach (var key in new[] { "CachedInputTokenCount", "CachedInputTokens", "InputTokenDetails.CachedTokenCount", "prompt_tokens_details.cached_tokens", "cached_tokens" })
        {
            if (usage.AdditionalCounts.TryGetValue(key, out var count) && count > 0)
            {
                return count;
            }
        }

        return 0;
    }

    private static ReasoningEffort MapReasoningEffort(string level) => level.Trim().ToLowerInvariant() switch
    {
        "none" or "off" => ReasoningEffort.None,
        "minimal" or "low" => ReasoningEffort.Low,
        "medium" => ReasoningEffort.Medium,
        "high" => ReasoningEffort.High,
        "xhigh" or "max" => ReasoningEffort.ExtraHigh,
        _ => ReasoningEffort.Medium
    };

}
