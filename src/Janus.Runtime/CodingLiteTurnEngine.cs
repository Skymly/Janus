using System.ClientModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.AI;

namespace Janus.Runtime;

public sealed class CodingLiteTurnEngine : ITurnEngine, IAsyncDisposable
{
    private const int MaxConcurrentReadTools = 6;
    private const int MaxTransientStreamRetries = 2;

    private static readonly HashSet<string> ConcurrencySafeReadTools = new(StringComparer.Ordinal)
    {
        "ReadFile",
        "ListDir",
        "Glob",
        "Grep",
        "TaskList",
        "ListSubagents",
        "LoadSkill",
        "ReadSkillResource",
        "ReadMemory",
        "SearchMemory",
        "SearchWiki",
        "ReadWiki",
        "GetDiagnostics",
        "LoadPathRules"
    };

    internal Func<ProcessStartInfo, Process?> StartProcess { get; init; } = Process.Start;
    private readonly IChatClient _client;
    private readonly OpenAIStreamingClient? _openAI;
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
        _client = OpenAIStreamingClient.Guard(client);
        _openAI = _client as OpenAIStreamingClient ?? _client.GetService(typeof(OpenAIStreamingClient)) as OpenAIStreamingClient;
        _mcp = mcp;
        _compact = compact ?? CompactSettings.FromEnvironment();
        _harness = harness ?? HarnessRuntimeSettings.FromEnvironment();
        _tools = tools ?? WorkspaceToolLimits.FromEnvironment();
    }

    internal string? BoundRoute { private get; init; }
    internal bool RemoteResponses { private get; init; }
    public bool SupportsImageInput(ModelSettings model, string wireModel) =>
        _openAI == null || _openAI.Matches(model, wireModel);

    public async IAsyncEnumerable<RuntimeEvent> RunAsync(
        TurnRequest request,
        ApprovalGate approvals,
        SteerMailbox mailbox,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        yield return new TurnStartedEvent(request.SessionId, request.TurnId, request.UserText);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (_harness.MaxTurnMs > 0) deadline.CancelAfter(_harness.MaxTurnMs);
        var channel = Channel.CreateUnbounded<RuntimeEvent>();
        var mcp = CombineMcp(request);
        var judge = request.ApprovalJudge
            ?? (request.ApprovalPolicy == ApprovalPolicyKind.Assist
                ? new ChatClientApprovalJudge(_client, createClient: request.CreateApprovalClient)
                : null);
        var ctx = new WorkspaceTools(
            request,
            approvals,
            // Preserve committed edits and invalidated checks across a racing cancellation.
            ev => channel.Writer.WriteAsync(ev, ev is CustomizationEvent or HookRunEvent or CommandExecutionEvent
                or ToolCallEvent { Server: CheckResult.Server }
                or FileChangeEvent { Status: FileChangeStatus.Applied } ? CancellationToken.None : deadline.Token).AsTask(),
            deadline.Token,
            mcp,
            _tools,
            judge: judge) { StartProcess = StartProcess };

        var producer = Task.Run(() => ProduceAsync(request, ctx, mailbox, channel.Writer, deadline.Token));

        RuntimeEvent? terminal = null;
        await foreach (var ev in channel.Reader.ReadAllAsync())
        {
            if (ev is TurnAbortedEvent or TurnCompletedEvent or TurnFailedEvent) terminal = ev;
            else
            {
                yield return ev;
                // The consumer resumes the iterator only after persistence (or
                // the Gateway's acknowledgement for a process execution).
                if (ev is ToolClaimedEvent claim) claim.Projected?.TrySetResult();
            }
        }

        await producer;
        if (terminal is TurnAbortedEvent && deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            yield return new TurnFailedEvent(request.SessionId, request.TurnId, $"Turn time budget reached ({_harness.MaxTurnMs} ms).");
        else if (terminal != null) yield return terminal;
    }

    private async Task ProduceAsync(
        TurnRequest request,
        WorkspaceTools ctx,
        SteerMailbox mailbox,
        ChannelWriter<RuntimeEvent> writer,
        CancellationToken cancellationToken)
    {
        // Publish before continuing work, but settle the final response only
        // after cleanup. Timing can advance without another billable frame.
        TurnUsageEvent? latestUsage = null;
        void PublishUsage()
        {
            if (latestUsage == null) return;
            var snapshot = ctx.Timer.Snapshot(latestUsage);
            if (snapshot == latestUsage) return;
            writer.TryWrite(snapshot);
            latestUsage = snapshot;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var capabilities = request.ModelCapabilities
                ?? (request.Model is not null ? ModelCapabilityRegistry.Resolve(request.Model.ProviderId, request.Model.Model) : null);
            var effectiveOptions = capabilities is not null
                ? ModelCapabilityRegistry.ResolveEffective(request.ModelOptions, capabilities)
                : null;
            ctx.ImageModelId = effectiveOptions?.FastModelId;
            ctx.ImageInput = ctx.ImageModelId is { Length: > 0 } variant && variant != request.Model?.Model
                ? request.ImageInputVariant == variant
                : capabilities?.ImageInput == true;
            if (request.Model is { } model && !SupportsImageInput(model, ctx.ImageModelId ?? model.Model))
                ctx.ImageInput = false;
            if (request.ImagePrompt is { } prompt && !await ctx.ApprovePromptAsync(prompt).ConfigureAwait(false))
            {
                await writer.WriteAsync(new TurnFailedEvent(request.SessionId, request.TurnId,
                    "图片传输未获同意或当前模型不支持图片，本次输入未发送。"), cancellationToken);
                return;
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (!await ctx.RunLifecycleHookAsync(HookStage.BeforeTurnStart).ConfigureAwait(false))
            {
                await writer.WriteAsync(new TurnFailedEvent(request.SessionId, request.TurnId, "Turn blocked by a BeforeTurnStart Hook."),
                    cancellationToken).ConfigureAwait(false);
                return;
            }
            var workMode = request.Mode.Name.Equals("coding", StringComparison.OrdinalIgnoreCase)
                ? (request.WorkMode ?? WorkModes.Default)
                : null;
            ctx.FeedbackEnabled = workMode is not { AllowRunCommand:false } and not { AllowWriteFile:false };
            var wiki = new WikiReader(WikiCatalog.Current);
            var diagnostics = new DiagnosticReader(request);
            var tools = new List<AITool>
            {
                AIFunctionFactory.Create(ctx.ReadFileAsync, "ReadFile", "Text and Rules. Use 1-based inclusive lines or 0-based UTF-16 startChar. Binary returns metadata."),
                AIFunctionFactory.Create(ctx.ListDirAsync, "ListDir", "List workspace directory."),
                AIFunctionFactory.Create(ctx.GlobAsync, "Glob", "Find files by glob (*, **, ?)."),
                AIFunctionFactory.Create(ctx.GrepAsync, "Grep", "Search text or regex."),
                AIFunctionFactory.Create(ctx.GetImageInfoAsync, "GetImageInfo", "Image metadata only."),
                AIFunctionFactory.Create(ctx.ViewImageAsync, "ViewImage", ctx.ViewImageHelp),
                AIFunctionFactory.Create(ctx.ValidateSvgAsync, "ValidateSvg", "Validate static SVG and references."),
                AIFunctionFactory.Create(ctx.RenderSvgAsync, "RenderSvg", "Render static SVG offline."),
                AIFunctionFactory.Create(ctx.PreviewArtifactAsync, "PreviewArtifact", "Preview workspace artifact."),
                AIFunctionFactory.Create(wiki.SearchWiki, "SearchWiki", "Find offline official Janus help by symptom, topic or error code. Limit 1-10."),
                AIFunctionFactory.Create(wiki.ReadWiki, "ReadWiki", "Read a packaged Janus Wiki ID or exact section heading, never a file path or URL."),
                AIFunctionFactory.Create(diagnostics.GetDiagnostics, "GetDiagnostics",
                    "Read-only: product, gateway, current-session, current-turn, current-worker, provider, mcp, recent-errors.")
            };
            if (workMode is null || workMode.AllowWriteFile)
            {
                tools.Add(AIFunctionFactory.Create(ctx.WriteFileAsync, "WriteFile", "Create or replace workspace file."));
                tools.Add(AIFunctionFactory.Create(ctx.EditFileAsync, "EditFile", "Replace exact oldText."));
                tools.Add(AIFunctionFactory.Create(ctx.MultiEditFileAsync, "MultiEditFile", "Atomic sequential replacements in one file."));
            }

            if (workMode is null || workMode.AllowRunCommand)
            {
                tools.Add(new BehaviorFunction(ctx));
                tools.Add(AIFunctionFactory.Create(ctx.ConfirmCheckRevisionAsync,"ConfirmCheckRevision",
                    "Only after a complete equivalent retest. failure=original failed run ID, retest=latest distinct run ID with PASS for newCase, same checkId/scope/inputs/target/observe. oldCase and newCase may match. Explain equivalence in reason. Never use vN as a run ID or reuse a replacement."));
                tools.Add(AIFunctionFactory.Create(ctx.ProbeEnvironment, "ProbeEnvironment", "Check 1-12 executable names on PATH, without execution, paths or versions."));
                tools.Add(AIFunctionFactory.Create(ctx.RunCommandToolAsync, "RunCommand", CommandEnvironment.ShellHelp + " Checks as RunProcess."));
                tools.Add(AIFunctionFactory.Create(ctx.ReadCommandOutput, "ReadCommandOutput", "Read captured stdout/stderr by outputId and 0-based startChar. Last 8 large results in this Turn only."));
                if (workMode is not { AllowWriteFile: false } && request.AllowedWritePaths is not { Count: > 0 })
                {
                    tools.Add(AIFunctionFactory.Create(ctx.WriteTurnFileAsync, "WriteTurnFile",
                        "Create a Turn script in JANUS_TURN_TEMP (64 files, 64 KiB each). Identical retries are safe. " +
                        "To revise your own unchanged script, reuse its name with overwrite=true."));
                    tools.Add(AIFunctionFactory.Create(ctx.ReadTurnFileAsync, "ReadTurnFile", "Read unchanged Turn script."));
                    tools.Add(AIFunctionFactory.Create(ctx.RunTurnFileAsync, "RunTurnFile", "Run Turn script as RunScript."));
                    tools.Add(AIFunctionFactory.Create(ctx.RunAvaloniaToolAsync, "RunAvaloniaCheck", WorkspaceTools.AvaloniaHelp));
                    tools.Add(AIFunctionFactory.Create(ctx.CaptureAvaloniaAsync, "CaptureAvalonia", ctx.FrameHelp));
                    tools.Add(AIFunctionFactory.Create(ctx.ConfirmCheckBaselineAsync, "ConfirmCheckBaseline",
                        "Only for a corrected Avalonia click position. Use the exact runId and baseline offered by the last check. Revalidates inputs without rerunning the command."));
                }
                tools.Add(AIFunctionFactory.Create(ctx.RunScriptAsync, "RunScript", ctx.EnvironmentInfo.ScriptHelp));
                tools.Add(AIFunctionFactory.Create(ctx.VerifyNativeWindowAsync,"VerifyNativeWindow",
                    "Windows only: launch a confirmed buildRun, query an owned visible window and request close. Force cleanup on timeout. Case window; not a UI workflow."));
                tools.Add(AIFunctionFactory.Create(ctx.RunProcessAsync, "RunProcess",
                    "Direct argv, no shell. build=true excludes expectedChecks, expectedStdout, baseline and progress." + BuildEvidence.Help + CheckResult.Help + CheckResult.ProgressHelp));
                tools.Add(AIFunctionFactory.Create(ctx.BrowserScreenshotAsync, "BrowserScreenshot", "Loopback page, no credentials/query/fragment. Optional new PNG saveAs."));
                tools.Add(AIFunctionFactory.Create(ctx.StartBackgroundCommandAsync, "StartBackgroundCommand", "Start background command. Returns jobId."));
                tools.Add(AIFunctionFactory.Create(ctx.ReadBackgroundCommandAsync, "ReadBackgroundCommand", "Read job output and status."));
                tools.Add(AIFunctionFactory.Create(ctx.StopBackgroundCommandAsync, "StopBackgroundCommand", "Stop job and descendants."));
            }

            if (workMode is null || workMode.AllowUpdatePlan)
            {
                tools.Add(AIFunctionFactory.Create(ctx.UpdatePlanAsync, "UpdatePlan", "Omit steps to rename only; pass expectedRevision to guard stale edits. Replace the entire Task Board with a list of steps (supports Markdown '- [x]'/'- [ ]' or 'id | label | status'). Prefer TaskCreate/TaskUpdate when tasks already exist."));
                tools.Add(AIFunctionFactory.Create(ctx.TaskCreateAsync, "TaskCreate", "Add task. Only UpdatePlan renames board."));
                tools.Add(AIFunctionFactory.Create(ctx.TaskUpdateAsync, "TaskUpdate", "Only changed task fields by id. Never refresh unchanged status or repeat check results as notes."));
                tools.Add(AIFunctionFactory.Create(ctx.TaskListAsync, "TaskList", "List tasks."));
            }

            var subagentsEnabled = request.Subagents is not null
                && request.SubagentDepth < _harness.MaxSubagentDepth
                && (workMode is null || workMode.AllowUpdatePlan);
            if (subagentsEnabled)
            {
                tools.Add(AIFunctionFactory.Create(ctx.SpawnSubagentAsync, "SpawnSubagent", "Spawn a controlled subagent (researcher/explorer/worker/verifier) with an isolated context window and optional writablePaths."));
                tools.Add(AIFunctionFactory.Create(ctx.SpawnSubagentsAsync, "SpawnSubagents", "Fan out multiple subagents concurrently with bounded concurrency and optional wait/join summary."));
                tools.Add(AIFunctionFactory.Create(ctx.WaitSubagentsAsync, "WaitSubagents", "Wait for spawned subagents to finish and retrieve a structured batch result summary."));
                tools.Add(AIFunctionFactory.Create(ctx.ListSubagentsAsync, "ListSubagents", "List all subagents spawned in this turn with live status and summary."));
                tools.Add(AIFunctionFactory.Create(ctx.MessageSubagentAsync, "MessageSubagent", "Send a steer message to an active subagent."));
                tools.Add(AIFunctionFactory.Create(ctx.CancelSubagentAsync, "CancelSubagent", "Cancel a running or queued subagent."));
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

            await ctx.RecheckAsync();
            var retainedSteers = request.ContextRetention.Steers.ToList();
            TurnContextRetention CurrentRetention()
            {
                return request.ContextRetention with
                {
                    UnresolvedSteers = retainedSteers.ToArray(),
                    StructuredState = null
                };
            }

            var priorDialogue = ctx.HasHook(HookStage.BeforeCompact) ? new List<ChatMessage>() : null;
            var contextRequest = request with { ContextRetention = CurrentRetention() };
            var (messages, compaction) = ModelContext.Build(contextRequest, null, _compact, priorDialogue);
            if (compaction is null && ModelContext.ShouldAttemptModelSummary(contextRequest, _compact))
            {
                try
                {
                    using var dedicated = request.CreateCompactionClient?.Invoke();
                    var summarized = await (dedicated ?? _client).GetResponseAsync(
                        ModelContext.SummarizeRequest(contextRequest),
                        new ChatOptions { Tools = [] },
                        cancellationToken).ConfigureAwait(false);
                    var summary = summarized.Text;
                    if (!string.IsNullOrWhiteSpace(summary))
                    {
                        (messages, compaction) = ModelContext.Build(contextRequest, summary, _compact, priorDialogue);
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
            var chatOptions = new ChatOptions
            {
                Instructions = TurnInstructions.Build(request.Mode, BoundRoute ?? TurnInstructions.DescribeRoute(request.Model), workMode, request.Rules,
                    ctx.SafeCustomizations, ctx.ActiveCustomizationText, subagentsEnabled),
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

            var agentSegmentIndex = 0;
            var anyAgentEmitted = false;
            var reasoningSegmentIndex = 0;
            var iterationBudgetWarned = false;
            var finalWrapUpOnly = false;
            var functions = tools.OfType<AIFunction>().ToDictionary(tool => tool.Name, StringComparer.Ordinal);
            var iteration = 0;
            var contextWindow = _harness.ContextWindowTokens ?? effectiveOptions?.ContextWindowTokens;
            var maxOutput = _harness.MaxOutputTokens ?? effectiveOptions?.MaxOutputTokens;
            var inputBudget = contextWindow is > 0 && maxOutput is > 0 && contextWindow > maxOutput ? contextWindow.Value - maxOutput.Value : 0;
            // Compress descriptions, not schemas, permission checks or the actual invocation table.
            var requestTools = inputBudget>0 && LoopCompaction.EstimateOptions(new ChatOptions { Tools=tools })>inputBudget/2
                ? tools.Select(tool=>tool is AIFunction f && f.Description.Length>BriefTool.Limit + 3 && f is not McpFunction
                    ? (AITool)new BriefTool(f) : tool).ToList() : tools;
            var turnPrompt = messages[^1];
            var progressPrefix = RemoteResponses || _openAI is KiloResponsesClient ? new LiveTurnState.Prefix(inputBudget) : null;
            var prefixTracker = new PromptPrefixTracker();
            var dialogue = priorDialogue is null ? null : new HashSet<ChatMessage>(priorDialogue, ReferenceEqualityComparer.Instance);
            var stallDetector = new StallDetector(_harness.StallThreshold, _harness.NoProgressIterations);
            HashSet<(string Tool,string Issue)> lastCorrections=[];
            Dictionary<string,string> deliveredReads=[];
            int lastVersion = 0, verificationPasses = 0;
            bool growthWarned = false;
            bool explorationWarned = false;
            var completionNudges = 0;
            long totalInputTokens = 0;
            long totalOutputTokens = 0;
            long totalCachedInputTokens = 0;
            long lastContextTokens = 0;
            long peakGrowth = 0;
            int growthStep = 0;
            TurnUsageEvent Usage(int steps) => new(request.SessionId, request.TurnId, totalInputTokens, totalOutputTokens,
                totalCachedInputTokens, lastContextTokens, 0, steps)
            {
                Provider = TurnInstructions.Label(request.Model?.ProviderId, request.Model?.ApiKey) ?? "",
                Model = TurnInstructions.Label(effectiveOptions?.FastModelId ?? request.Model?.Model, request.Model?.ApiKey) ?? "",
                Thinking = TurnInstructions.Label(effectiveOptions?.ThinkingLevel, request.Model?.ApiKey) ?? "",
                Window = contextWindow ?? 0,
                GrowthStep = growthStep,
                Growth = peakGrowth
            };

            long RecordUsage(UsageDetails? usage)
            {
                var stepInput = usage?.InputTokenCount ?? 0;
                var growth = lastContextTokens == 0 ? 0 : stepInput - lastContextTokens;
                if (growth > peakGrowth) (peakGrowth, growthStep) = (growth, iteration);
                totalInputTokens += stepInput;
                totalOutputTokens += usage?.OutputTokenCount ?? 0;
                totalCachedInputTokens += ExtractCachedInputTokens(usage);
                if (stepInput > 0) lastContextTokens = stepInput;
                latestUsage = Usage(iteration);
                return growth;
            }

            const int retainedBatches = 2;
            var completionReminders = new HashSet<string>(StringComparer.Ordinal);
            var progressMessages = new ProgressMessages();
            string fallbackDelivery = "";
            while (iteration < maxIterations)
            {
                iteration++;
                ctx.CurrentStep = iteration;
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var text in mailbox.Drain())
                {
                    stallDetector.ResetPause();
                    lastCorrections.Clear();
                    deliveredReads.Clear();
                    progressMessages.Reset();
                    fallbackDelivery = "";
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        ctx.Checks.OnSteer();
                        retainedSteers.Add(text);
                    }
                    verificationPasses = 0;
                    if (request.Customizations.Access is not null && SkillCommand.TryRead(text, out var skill) && skill is not null)
                        await ctx.LoadSkillAsync(skill).ConfigureAwait(false);
                    messages.Add(new ChatMessage(ChatRole.User, text));
                }

                // Loaded knowledge survives compaction. Live progress goes into the outgoing copy only.
                chatOptions.Instructions = TurnInstructions.Build(request.Mode, BoundRoute ?? TurnInstructions.DescribeRoute(request.Model), workMode, request.Rules,
                    ctx.SafeCustomizations, ctx.ActiveCustomizationText, subagentsEnabled);
                chatOptions.Tools = finalWrapUpOnly ? [] : requestTools;
                if (_harness.MaxTurnOutputTokens > 0)
                {
                    var remainingOutput = _harness.MaxTurnOutputTokens - totalOutputTokens;
                    if (remainingOutput <= 0)
                    {
                        await writer.WriteAsync(new TurnFailedEvent(request.SessionId, request.TurnId,
                            $"Turn output budget reached ({totalOutputTokens} tokens)."), cancellationToken);
                        return;
                    }
                    chatOptions.MaxOutputTokens = (int)Math.Min(remainingOutput, maxOutput is > 0 ? maxOutput.Value : int.MaxValue);
                }
                var state = LiveTurnState.Render(ctx, request.ContextRetention.StructuredState);
                var fixedTokens = inputBudget > 0 ? LoopCompaction.EstimateOptions(chatOptions) +
                    (state.Length == 0 ? 0 : 20 + System.Text.Encoding.UTF8.GetByteCount(state) / 4) : 0;
                var estimatedMessages = inputBudget > 0 ? LoopCompaction.EstimateMessages(messages) : 0;
                var retention = CurrentRetention();

                if (LoopCompaction.ShouldTriggerCompaction(estimatedMessages, fixedTokens, lastContextTokens, inputBudget))
                {
                    var compactedViaHandoff = false;
                    if (request.CreateCompactionClient is not null
                        && LoopCompaction.BuildHandoffPlan(messages, turnPrompt, retainedBatches, dialogue, retention) is { } handoff)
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
                                    deliveredReads.Clear();
                                    lastContextTokens = 0;
                                    compactedViaHandoff = true;
                                    await writer.WriteAsync(
                                        new CompactionEvent(request.SessionId, request.TurnId, request.TurnId + ":compaction-loop", summary, request.TurnId),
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
                        && LoopCompaction.PlanTrim(messages, turnPrompt, inputBudget - fixedTokens, dialogue, retention) is { } trim)
                    {
                        if (dialogue is not null)
                        {
                            await ctx.BeforeCompactAsync("loop", trim.RemovedDialogue).ConfigureAwait(false);
                            dialogue.ExceptWith(trim.RemovedDialogue);
                        }
                        messages = trim.Kept;
                        deliveredReads.Clear();
                        lastContextTokens = 0;
                        await writer.WriteAsync(
                            new CompactionEvent(request.SessionId, request.TurnId, request.TurnId + ":compaction-loop", trim.Summary, request.TurnId),
                            cancellationToken).ConfigureAwait(false);
                    }
                }

                var outgoing = progressPrefix?.Project(messages,turnPrompt,state,_tools,
                    inputBudget > 0 ? inputBudget - fixedTokens - estimatedMessages : long.MaxValue)
                    ?? LiveTurnState.Project(messages,turnPrompt,state,_tools);
                bool agentSeen = false, reasoningSeen = false;
                // Buffer constrained replies until the whole response is available. Never stream a
                // partial claim or publish intermediate drafts from the completion reminders.
                var guarded = ctx.GuardDelivery;
                var agentItemId = agentSegmentIndex == 0
                    ? request.TurnId + ":agent"
                    : request.TurnId + ":agent:" + agentSegmentIndex;
                var reasoningItemId = reasoningSegmentIndex == 0
                    ? request.TurnId + ":reasoning"
                    : request.TurnId + ":reasoning:" + reasoningSegmentIndex;

                var updates = new List<ChatResponseUpdate>();
                ModelAttemptEvent? completed=null;
                long attemptStart=0;
                long Offset()=>(long)request.Clock.GetElapsedTime(attemptStart).TotalMilliseconds;
                long? approvalStart=null,approvalEnd=null;
                void Annotate(ModelAttemptEvent snapshot)
                {
                    completed=snapshot;
                    writer.TryWrite(new AttemptDetailEvent(snapshot));
                }
                var streamAttempt = 0;
                ChatResponse response;
                int callCount;
                Dictionary<string,string> corrections;
                while (true)
                {
                    updates.Clear();
                    var prefix = prefixTracker.Observe(outgoing, chatOptions);
                    using var counter = new AttemptCounter();
                    var started = request.Clock.GetTimestamp();
                    long Elapsed() => (long)request.Clock.GetElapsedTime(started).TotalMilliseconds;
                    attemptStart=started;
                    long? stopped=null,sent=null,published=null,executable=null,firstCall=null;
                    counter.Elapsed=Elapsed;
                    counter.OnSend=()=>sent??=Elapsed();
                    LayerMeter? body = null, frames = null;
                    var sdk = new LayerMeter();
                    var consumed = new LayerMeter();
                    var text = new LayerMeter();
                    var arguments = new LayerMeter();
                    var activity = request.Clock.GetUtcNow().ToUnixTimeMilliseconds();
                    UsageDetails? usage = null;
                    void Trace(string phase, string? reason = null, int? delay = null)
                    {
                        var cached = ExtractCachedInputTokens(usage);
                        var snapshot=new ModelAttemptEvent(request.SessionId, request.TurnId, iteration, streamAttempt + 1,
                            phase, activity, counter.Count, reason, delay, usage?.InputTokenCount, usage?.OutputTokenCount,
                            cached > 0 ? cached : usage?.CachedInputTokenCount, stopped ?? Elapsed(), consumed.Value.FirstMs, (int)consumed.Value.Count)
                        {
                            Prefix = prefix, Frames = (int?)frames?.Value.Count, Body = body?.Value, Sse = frames?.Value,
                            Sdk = _openAI == null ? null : sdk.Value, Consumed = consumed.Value, Text = text.Value, TextBuffered = guarded,
                            SentMs=sent,PublishedMs=published,ExecutableMs=executable,
                            ArgumentsMs=executable==null ? null : counter.FirstCompleteArguments ?? firstCall,
                            ArgumentDeltas=_openAI==null ? null : arguments.Value,
                            SnapshotUtcMs = request.Clock.GetUtcNow().ToUnixTimeMilliseconds()
                        };
                        if (phase is "Completed" or "Recovered") completed=snapshot;
                        writer.TryWrite(snapshot);
                    }
                    (long Time,string Phase,bool Text,bool Arguments)? lastActivity=null;
                    void ReportActivity(bool publish)
                    {
                        activity = request.Clock.GetUtcNow().ToUnixTimeMilliseconds();
                        if (!publish) return;
                        var phase=frames?.Value.Count is > 0 || sdk.Value.Count > 0 || consumed.Value.Count > 0 ? "Streaming" : "Waiting";
                        // A single read may deliver frames, SDK updates and consumption at the same instant.
                        var key=(Elapsed(),phase,text.Value.Count>0,arguments.Value.Count>0);
                        if (lastActivity==key) return;
                        lastActivity=key;
                        Trace(phase);
                    }
                    // A first attempt may fail before reporting any usage.
                    latestUsage ??= Usage(0);
                    Trace("Waiting");
                    counter.OnRead = count =>
                    {
                        body ??= new();
                        frames ??= new();
                        if (count == 0) Trace("Waiting");
                        else ReportActivity(body.Add(Elapsed(),count));
                    };
                    counter.OnFrame = () => ReportActivity((frames ??= new()).Add(Elapsed()));
                    counter.OnSdk = () => ReportActivity(sdk.Add(Elapsed()));
                    counter.OnArgumentDelta = () => ReportActivity(arguments.Add(Elapsed()));
                    agentSeen = reasoningSeen = false;
                    try
                    {
                        using var modelSpan = JanusTelemetry.Start("Model.Request");
                        using var modelTime = ctx.Timer.Model();
                        using var stream = new StreamText(writer, request.SessionId, request.TurnId, agentItemId, reasoningItemId);
                        await foreach (var update in _client.GetStreamingResponseAsync(outgoing, chatOptions, cancellationToken).ConfigureAwait(false))
                        {
                            foreach (var report in update.Contents.OfType<UsageContent>())
                                ObserveUsage(usage ??= new UsageDetails(), report.Details);
                            cancellationToken.ThrowIfCancellationRequested();
                            var elapsed = Elapsed();
                            if (update.Contents.OfType<FunctionCallContent>().Any(call=>call.Exception==null))
                                firstCall??=elapsed;
                            var publish = consumed.Add(elapsed);
                            if (!string.IsNullOrEmpty(update.Text)) publish |= text.Add(elapsed);
                            ReportActivity(publish);
                            updates.Add(update);
                            foreach (var reasoning in update.Contents.OfType<TextReasoningContent>())
                            {
                                if (!string.IsNullOrEmpty(reasoning.Text))
                                {
                                    reasoningSeen = true;
                                    stream.Append(reasoning.Text, thought: true);
                                }
                            }

                            if (string.IsNullOrEmpty(update.Text))
                            {
                                continue;
                            }

                            agentSeen = true;
                            if (!guarded)
                            {
                                stream.Append(update.Text, thought: false);
                                published??=Elapsed();
                            }
                        }

                        cancellationToken.ThrowIfCancellationRequested();
                        response = updates.ToChatResponse();
                        if (_openAI != null && usage != null) response.Usage = usage;
                        usage = response.Usage ?? usage;
                        callCount = ModelResponseGuard.CheckDispatch(response, functions, ctx.Checks, out corrections);
                        if (callCount>0 && corrections.Count==0) executable=Elapsed();
                        Trace(streamAttempt == 0 ? "Completed" : "Recovered");
                        anyAgentEmitted |= agentSeen && !guarded;
                        break;
                    }
                    catch (Exception ex)
                    {
                        stopped = Elapsed(); // exclude retry backoff from model time
                        // Dispose flushed the last snapshot. Retract only this attempt before reusing its IDs.
                        if (agentSeen && !guarded) writer.TryWrite(new AgentMessageEvent(request.SessionId, request.TurnId, agentItemId, ""));
                        if (reasoningSeen) writer.TryWrite(new ReasoningEvent(request.SessionId, request.TurnId, reasoningItemId, ""));
                        updates.Clear();
                        // A failed attempt can still have a billable usage frame.
                        if (usage != null) RecordUsage(usage);
                        if (cancellationToken.IsCancellationRequested)
                        {
                            Trace("Cancelled");
                            cancellationToken.ThrowIfCancellationRequested();
                        }
                        var reason = ex switch
                        {
                            HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } or ClientResultException { Status: 429 } => "HTTP_429",
                            HttpRequestException { StatusCode: { } code } => $"HTTP_{(int)code}",
                            ClientResultException { Status: > 0 } result => $"HTTP_{result.Status}",
                            HttpIOException io => io.HttpRequestError.ToString(),
                            TimeoutException => "模型响应超时",
                            _ => ex.GetType().Name
                        };
                        if (!IsTransientStreamException(ex, cancellationToken))
                        {
                            Trace("Failed", reason);
                            var detail = ex switch
                            {
                                IncompleteResponseException => ex.Message,
                                KiloRejectionException rejection => rejection.Message,
                                ClientResultException result => PilotTransport.SafeHttpFailure(result.Status, result.Message),
                                HttpRequestException { StatusCode: { } status } => $"模型请求失败（HTTP {(int)status}）。",
                                _ => $"模型响应未完整结束（{reason}）。"
                            };
                            await writer.WriteAsync(new TurnFailedEvent(request.SessionId, request.TurnId, detail), CancellationToken.None);
                            return;
                        }
                        if (_harness.MaxTurnOutputTokens > 0)
                        {
                            var remaining = _harness.MaxTurnOutputTokens - totalOutputTokens;
                            if (remaining <= 0)
                            {
                                Trace("Failed", reason);
                                await writer.WriteAsync(new TurnFailedEvent(request.SessionId, request.TurnId,
                                    $"Turn output budget reached ({totalOutputTokens} tokens). Response interrupted."), cancellationToken);
                                return;
                            }
                            chatOptions.MaxOutputTokens = (int)Math.Min(remaining, chatOptions.MaxOutputTokens ?? int.MaxValue);
                        }
                        if (streamAttempt >= MaxTransientStreamRetries)
                        {
                            Trace("Exhausted", reason);
                            await writer.WriteAsync(new TurnFailedEvent(request.SessionId, request.TurnId,
                                $"步骤 {iteration} 响应中断，重试耗尽（{reason}）。可继续或重试。"), cancellationToken);
                            return;
                        }
                        var delay = streamAttempt == 0 ? 600 : 1500;
                        if (usage != null) PublishUsage();
                        Trace("Retry", reason, delay);
                        try { await Task.Delay(delay, cancellationToken).ConfigureAwait(false); }
                        catch (OperationCanceledException) { Trace("Cancelled", reason, delay); throw; }
                        Trace("Interrupted", reason, delay);
                        streamAttempt++;
                    }
                }

                if (agentSeen)
                {
                    agentSegmentIndex++;
                }

                if (reasoningSeen)
                {
                    reasoningSegmentIndex++;
                }

                var growth = RecordUsage(response.Usage);
                cancellationToken.ThrowIfCancellationRequested();

                if (_harness.MaxTurnOutputTokens > 0 && totalOutputTokens >= _harness.MaxTurnOutputTokens && callCount > 0)
                {
                    await writer.WriteAsync(new TurnFailedEvent(request.SessionId, request.TurnId,
                        $"Turn output budget reached ({totalOutputTokens} tokens). Pending tools were not run."), cancellationToken);
                    return;
                }
                if (callCount == 0)
                {
                    await ctx.RecheckAsync(forCompletion:true);
                    await ctx.ReconcileVerificationTaskAsync();
                    var allowWriteMode = workMode is null || workMode.AllowWriteFile;
                    var verification = CompletionGate.CheckVerification(ctx.Checks, completionNudges, _harness.MaxCompletionNudges);
                    var completionNudge = verification ?? CompletionGate.CheckOpenTasks(
                            ctx.TasksForReminder(),
                            allowWriteMode,
                            ctx.HasStructuredTaskBoard,
                            completionNudges,
                            _harness.MaxCompletionNudges,
                            ctx.HasDisplacedTasks);
                    if (completionNudge is not null && iteration < maxIterations &&
                        (verification != null || completionReminders.Add(completionNudge)))
                    {
                        PublishUsage();
                        completionNudges++;
                        // Rechecks often return only a verdict. Keep the filtered handoff
                        // through tool batches; a new user steer starts a fresh one.
                        if (guarded && VerificationReply.Delivery(response.Text, ctx.HandoffNeedsReview) is { Length: > 0 } draft)
                            fallbackDelivery = VerificationReply.KeepHandoff(draft,fallbackDelivery);
                        foreach (var message in response.Messages)
                        {
                            messages.Add(message);
                        }

                        messages.Add(new ChatMessage(ChatRole.User, completionNudge.Split('\n')[0]));
                        continue;
                    }

                    if (!mailbox.TryFinish())
                    {
                        // A steer arrived during the last inference. Keep the draft
                        // as context and let the next iteration consume the correction.
                        if (iteration == maxIterations) break;
                        messages.AddRange(response.Messages);
                        PublishUsage();
                        continue;
                    }
                    await ctx.FinishJobsAsync();
                    await ctx.RunLifecycleHookAsync(HookStage.AfterTurnComplete).ConfigureAwait(false);
                    if (ctx.HasBackgroundLaunch || ctx.HasHook(HookStage.AfterTurnComplete)) await ctx.RecheckAsync();
                    await ctx.ReconcileDiskAsync();
                    await ctx.ReconcileVerificationTaskAsync();
                    await ctx.EmitFeedbackAsync();
                    if (ctx.Checks.NeedsDeliveryReview)
                    {
                        var review = ctx.Checks.Review();
                        await writer.WriteAsync(new ToolCallEvent(request.SessionId, request.TurnId, request.TurnId + ":review",
                            CheckResult.Server, "ReviewNeeded", review.Codes,
                            review.Failed ? CommandExecutionStatus.Failed : CommandExecutionStatus.Completed,
                            review.Text), cancellationToken);
                    }
                    if (guarded)
                    {
                        var evidence = VerificationReply.Evidence(ctx);
                        await writer.WriteAsync(new ToolCallEvent(request.SessionId, request.TurnId, request.TurnId + ":evidence",
                            CheckResult.Server,"Evidence",ctx.Checks.DeliveryState,CommandExecutionStatus.Completed,evidence),cancellationToken);
                        await writer.WriteAsync(new AgentMessageEvent(request.SessionId, request.TurnId, agentItemId,
                            VerificationReply.Compose(response.Text, evidence, fallbackDelivery, ctx.CanKeepDocumentReply,
                                review: ctx.HandoffNeedsReview)), cancellationToken);
                        anyAgentEmitted = true;
                    }

                    if (!anyAgentEmitted)
                    {
                        await writer.WriteAsync(
                            new AgentMessageEvent(request.SessionId, request.TurnId, request.TurnId + ":agent", "Turn finished."),
                            cancellationToken).ConfigureAwait(false);
                    }

                    if (completed!=null)
                        Annotate(completed with { PublishedMs=completed.PublishedMs ?? (guarded ? Offset() : null),FinishMs=Offset() });
                    await writer.WriteAsync(new TurnCompletedEvent(request.SessionId, request.TurnId), cancellationToken).ConfigureAwait(false);
                    return;
                }

                if (iteration == maxIterations)
                {
                    break;
                }

                PublishUsage();
                if (guarded && agentSeen &&
                    progressMessages.Filter(VerificationReply.Delivery(response.Text, ctx.HandoffNeedsReview), ctx.Checks.ProgressVersion) is { Length: > 0 } progress)
                {
                    await writer.WriteAsync(new AgentMessageEvent(request.SessionId, request.TurnId, agentItemId, progress), cancellationToken);
                    if (completed!=null) Annotate(completed with { PublishedMs=Offset() });
                    anyAgentEmitted = true;
                }

                // Keep a pure tool batch atomic in small windows. Dialogue-bearing responses still go
                // through normal compaction so BeforeCompact observes discarded assistant dialogue.
                var limits = _tools;
                if (inputBudget > 0 && response.Messages.All(m => string.IsNullOrEmpty(m.Text)))
                {
                    // In small windows leave space for both protected batches and the handoff.
                    var batches = request.CreateCompactionClient == null ? 1 : retainedBatches;
                    var room = (inputBudget - fixedTokens - LoopCompaction.EstimateMessages([turnPrompt]) - 96) / batches
                        - LoopCompaction.EstimateMessages(response.Messages) - callCount * 8L;
                    if (room > 0 && room * 4 < limits.BatchBytes) limits = limits with { BatchBytes = (int)(room * 4) };
                }
                var budget = new ToolResultBudget(limits, callCount, ctx.Reports,
                    () => LiveTurnState.ReservedBytes(ctx,request.ContextRetention.StructuredState),deliveredReads);
                // Multiple calls in one response cannot have seen one another's feedback.
                var previousCorrections=lastCorrections;
                if (corrections.Count>0)
                {
                    ctx.InvalidToolCalls+=corrections.Count;
                    lastCorrections=[];
                }
                else lastCorrections.Clear();
                foreach (var message in response.Messages)
                {
                    messages.Add(message);
                    if (dialogue is not null && message.Role == ChatRole.Assistant && !string.IsNullOrEmpty(message.Text)) dialogue.Add(message);
                    var calls = message.Contents.OfType<FunctionCallContent>().ToArray();
                    if (calls.Length == 0) continue;
                    if (corrections.Count > 0)
                    {
                        foreach (var call in calls)
                        {
                            var invalid = corrections.TryGetValue(call.CallId,out var error);
                            var result = error ?? "Not executed: correct invalid arguments and resubmit the batch.";
                            if (invalid)
                            {
                                if (previousCorrections.Contains((call.Name,error!)))
                                    result+=" Repeated error. Start from the minimal example instead of resending the same options.";
                                lastCorrections.Add((call.Name,error!));
                            }
                            await writer.WriteAsync(new ToolCallEvent(request.SessionId,request.TurnId,WorkspaceTools.NewOperation()+":tool",
                                invalid ? ToolResultBudget.Server : "janus.batch",call.Name,"",
                                invalid ? CommandExecutionStatus.Failed : CommandExecutionStatus.Declined,result),cancellationToken);
                            messages.Add(new ChatMessage(ChatRole.Tool,[new FunctionResultContent(call.CallId,budget.Take(call,result).Value)]));
                        }
                        continue;
                    }
                    if (callCount == 1 && stallDetector.Paused(calls,request.Clock))
                    {
                        const string paused = "Not executed: consecutive identical attempts made no progress. Inspect the earlier result, narrow the scope or address the blocker.";
                        var call = calls[0];
                        await writer.WriteAsync(new ToolCallEvent(request.SessionId, request.TurnId, WorkspaceTools.NewOperation()+":tool",
                            ToolResultBudget.Server,call.Name,"",CommandExecutionStatus.Declined,paused),cancellationToken);
                        messages.Add(new ChatMessage(ChatRole.Tool,[new FunctionResultContent(call.CallId,budget.Take(call,paused).Value)]));
                        continue;
                    }
                    var dispatched=Offset();
                    ctx.Timer.ApprovalBoundary=start=>{ if (start) approvalStart??=Offset(); else approvalEnd=Offset(); };
                    ToolBatchResult batch;
                    try
                    {
                        batch=await InvokeToolBatchAsync(request,ctx,functions,calls,budget,writer,cancellationToken, requireReceipt:true).ConfigureAwait(false);
                    }
                    finally
                    {
                        ctx.Timer.ApprovalBoundary=null;
                        if (completed!=null) Annotate(completed with { DispatchMs=completed.DispatchMs ?? dispatched,
                            ApprovalStartMs=completed.ApprovalStartMs ?? approvalStart, ApprovalEndMs=approvalEnd, ToolEndMs=Offset() });
                    }
                    var stallNudge = stallDetector.RecordIteration(calls, batch.Raw, batch.Statuses, request.Clock);
                    for (var idx = 0; idx < calls.Length; idx++)
                    {
                        messages.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent(calls[idx].CallId, batch.Visible[idx])]));
                    }

                    if (stallNudge is not null)
                    {
                        messages.Add(new ChatMessage(ChatRole.User, stallNudge));
                    }
                }

                if (ctx.RecheckAfterBatch) await ctx.RecheckAsync();
                await ctx.ReconcileVerificationTaskAsync();
                ctx.AppendImages(messages);
                if (await ctx.RemindPlanAsync())
                    messages.Add(new ChatMessage(ChatRole.User,
                        "[Plan Check] Only update a task if its state has changed. Otherwise continue work without acknowledging the board."));
                // Use model time, not wall time: a slow command or a pending approval isn't expensive exploration.
                if (!explorationWarned && iteration >= 2 && _harness.NoProgressIterations > 0 &&
                    request.Mode.Name == "coding" && ctx.FeedbackEnabled && ctx.DeliverableVersion == 0 &&
                    !ctx.Checks.HasCases && (latestUsage?.ModelMs >= 120_000 || totalOutputTokens >= 16_384))
                {
                    explorationWarned = true;
                    messages.Add(new ChatMessage(ChatRole.User,
                        "[Early feedback] Exploration has used substantial model time or output. Reuse the observations so far; " +
                        "batch independent lookups and prefer the smallest testable step. For analysis only, summarize findings. Do not expand the requested scope."));
                }
                if (ctx.DeliverableVersion != lastVersion)
                {
                    lastVersion = ctx.DeliverableVersion;
                    verificationPasses = 0;
                }
                else if (lastVersion > 0 && _harness.VerificationIterations > 0 &&
                    ++verificationPasses == _harness.VerificationIterations)
                {
                    messages.Add(new ChatMessage(ChatRole.User,
                        $"[Verification] {verificationPasses} steps since deliverable revision {lastVersion}. Review changes made by commands and any outstanding requirements. Avoid repeating ASCII or pixel sampling without new evidence. Finish with limits or address the next concrete defect. Turn scratch files expire automatically."));
                }
                if (!growthWarned && _harness.ContextGrowthTokens > 0 && growth >= _harness.ContextGrowthTokens)
                {
                    growthWarned = true;
                    messages.Add(new ChatMessage(ChatRole.User, $"[Context] Input grew by {growth} tokens in one request. Use narrow ranges and avoid repeating large reads."));
                }

                if (maxIterations >= 12)
                {
                    var remaining = maxIterations - iteration;
                    var warnAt = Math.Min(8, maxIterations / 5);
                    if (!iterationBudgetWarned && remaining <= warnAt && remaining > 1)
                    {
                        iterationBudgetWarned = true;
                        messages.Add(new ChatMessage(
                            ChatRole.User,
                            $"You have {remaining} iteration(s) remaining in this Turn's budget ({iteration}/{maxIterations} used). " +
                            "Batch remaining edits cleanly with MultiEditFile, verify critical behavior, update the Task Board statuses accurately, and prepare a concise summary before the Turn ends."));
                    }
                    else if (!finalWrapUpOnly && remaining == 1)
                    {
                        finalWrapUpOnly = true;
                        messages.Add(new ChatMessage(
                            ChatRole.User,
                            $"This is the final wrap-up iteration of this Turn ({iteration}/{maxIterations} used; tools are now disabled). " +
                            "Provide a clear, structured summary of what is completed, verified test/build results, and exact remaining next steps so the user can continue seamlessly."));
                    }
                }
            }

            await writer.WriteAsync(
                new TurnFailedEvent(request.SessionId, request.TurnId, $"Turn exceeded max iterations ({maxIterations})."),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await writer.WriteAsync(
                new TurnAbortedEvent(request.SessionId, request.TurnId),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await writer.WriteAsync(
                new TurnFailedEvent(request.SessionId, request.TurnId, ex.Message),
                CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            try { await ctx.FinishJobsAsync().ConfigureAwait(false); }
            finally
            {
                ctx.Dispose();
                PublishUsage();
                writer.TryComplete();
            }
        }
    }

    internal static bool IsTransientStreamException(Exception ex, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        var current = ex;
        while (current is not null)
        {
            switch (current)
            {
                case HttpIOException:
                case IOException:
                case SocketException:
                case TimeoutException:
                    return true;
                case HttpRequestException httpEx:
                    return httpEx.StatusCode is null
                        or HttpStatusCode.RequestTimeout
                        or HttpStatusCode.TooManyRequests
                        or HttpStatusCode.InternalServerError
                        or HttpStatusCode.BadGateway
                        or HttpStatusCode.ServiceUnavailable
                        or HttpStatusCode.GatewayTimeout;
                case ClientResultException clientEx:
                    return clientEx.Status is 0 or 408 or 429 or 500 or 502 or 503 or 504;
                case OperationCanceledException when !cancellationToken.IsCancellationRequested:
                    return true;
            }

            current = current.InnerException;
        }

        return false;
    }

    internal static async Task<ToolBatchResult> InvokeToolBatchAsync(
        TurnRequest request,
        WorkspaceTools ctx,
        IReadOnlyDictionary<string, AIFunction> functions,
        FunctionCallContent[] calls,
        ToolResultBudget budget,
        ChannelWriter<RuntimeEvent> writer,
        CancellationToken cancellationToken, bool requireReceipt = false)
    {
        // The MCP invocation publishes its own credential-aware projection. Earlier
        // claims and exceptional exits are durable too and must never record raw input.
        string TraceArguments(FunctionCallContent call) =>
            IsMcp(functions, call) ? "[redacted]" : SerializeArguments(call.Name, call.Arguments);

        using var batchTime = ctx.Timer.ToolBatch();
        var results = new object?[calls.Length];
        var visible = new object?[calls.Length];
        var timings = new long[calls.Length];
        var settled = new bool[calls.Length];
        var statuses = new CommandExecutionStatus[calls.Length];
        var itemIds = new string[calls.Length];
        for (var i = 0; i < calls.Length; i++)
        {
            itemIds[i] = WorkspaceTools.NewOperation() + ":tool";
            if (IsInvalidMcpCall(functions, calls[i]))
            {
                continue;
            }

            var receipt = requireReceipt && !ConcurrencySafeReadTools.Contains(calls[i].Name)
                ? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) : null;
            await writer.WriteAsync(
                new ToolClaimedEvent(
                    request.SessionId,
                    request.TurnId,
                    itemIds[i],
                    IsMcp(functions, calls[i]) ? "mcp" : "janus.tools",
                    calls[i].Name,
                    TraceArguments(calls[i])) { Projected = receipt },
                cancellationToken).ConfigureAwait(false);
            if (receipt != null) await receipt.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        async Task Invoke(int slot)
        {
            using var tool = JanusTelemetry.Start("Tool.Execute");
            var started = Stopwatch.GetTimestamp();
            try
            {
                if (IsInvalidMcpCall(functions, calls[slot]))
                {
                    results[slot] = McpFunction.Error("Invalid MCP tool arguments.");
                    settled[slot] = true;
                    statuses[slot] = CommandExecutionStatus.Failed;
                    timings[slot] = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    return;
                }

                var invocation = await ctx.InvokeToolAsync(functions, calls[slot], itemIds[slot]).ConfigureAwait(false);
                results[slot] = invocation.Value;
                settled[slot] = invocation.Settled;
                statuses[slot] = invocation.Status;
                timings[slot] = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            }
            catch (OperationCanceledException)
            {
                await writer.WriteAsync(
                    new ToolCallEvent(
                        request.SessionId,
                        request.TurnId,
                        itemIds[slot],
                        "janus.tools",
                        calls[slot].Name,
                        TraceArguments(calls[slot]),
                        CommandExecutionStatus.Aborted,
                        "Tool invocation aborted."),
                    CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }
        // Settle finished calls even when a later call cancels the batch. Keep
        // the raw outcomes for loop detection and project in provider order.
        async Task Settle(int first, int end)
        {
            for (var i = first; i < end; i++)
            {
                if (statuses[i] == CommandExecutionStatus.Running) continue;
                var call = calls[i];
                var projected = budget.Take(call, results[i]);
                visible[i] = projected.Value;
                if (settled[i]) continue;
                var ev = projected.Trace
                    ? projected.Event(request, call, timings[i], itemIds[i], statuses[i])
                    : new ToolCallEvent(request.SessionId, request.TurnId, itemIds[i],
                        IsMcp(functions, call) ? "mcp" : ToolResultBudget.Server,
                        call.Name, TraceArguments(call), statuses[i], LimitToolOutput(projected.Value));
                await writer.WriteAsync(ev, CancellationToken.None).ConfigureAwait(false);
            }
        }

        var cursor = 0;
        while (cursor < calls.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batchStart = cursor;
            if (CanRunConcurrently(ctx, calls[cursor]))
                while (cursor < calls.Length && CanRunConcurrently(ctx, calls[cursor])) cursor++;
            else cursor++;

            var batchCount = cursor - batchStart;
            if (batchCount == 1)
            {
                await Invoke(batchStart).ConfigureAwait(false);
                await Settle(batchStart,cursor).ConfigureAwait(false);
                continue;
            }

            using var gate = new SemaphoreSlim(MaxConcurrentReadTools, MaxConcurrentReadTools);
            var tasks = new Task[batchCount];
            for (var i = 0; i < batchCount; i++)
            {
                var slot = batchStart + i;
                tasks[i] = Task.Run(async () =>
                {
                    await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        await Invoke(slot).ConfigureAwait(false);
                    }
                    finally
                    {
                        gate.Release();
                    }
                }, cancellationToken);
            }

            try { await Task.WhenAll(tasks).ConfigureAwait(false); }
            finally { await Settle(batchStart,cursor).ConfigureAwait(false); }
        }

        return new ToolBatchResult(results, visible, statuses);
    }

    internal sealed record ToolBatchResult(object?[] Raw, object?[] Visible, CommandExecutionStatus[] Statuses);

    private static bool IsMcp(
        IReadOnlyDictionary<string, AIFunction> functions,
        FunctionCallContent call) =>
        functions.TryGetValue(call.Name, out var function) && function is McpFunction;

    private static bool IsInvalidMcpCall(
        IReadOnlyDictionary<string, AIFunction> functions,
        FunctionCallContent call)
    {
        if (!IsMcp(functions, call))
        {
            return false;
        }

        if (call.Exception is not null)
        {
            return true;
        }

        if (!functions.TryGetValue(call.Name, out var function))
        {
            return false;
        }

        try
        {
            JsonSerializer.SerializeToElement(
                call.Arguments ?? new Dictionary<string, object?>(),
                function.JsonSerializerOptions);
            return false;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return true;
        }
    }

    private static string SerializeArguments(string toolName, IDictionary<string, object?>? arguments)
    {
        try
        {
            var safe = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var (key, value) in arguments ?? new Dictionary<string, object?>())
            {
                safe[key] = key.ToLowerInvariant() switch
                {
                    "path" or "name" or "pattern" or "startline" or "endline" or "startchar"
                        or "maxdepth" or "maxentries" or "checkid" or "scope" or "expectedchecks"
                        or "visualcheck" => value,
                    _ => "[redacted]"
                };
            }

            return System.Text.Json.JsonSerializer.Serialize(safe);
        }
        catch { return "{}"; }
    }

    private static string LimitToolOutput(object? result)
    {
        var text = result?.ToString() ?? "";
        return text.Length <= 8_000 ? text : text[..8_000] + "\n[…tool output omitted…]";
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

    private void ObserveUsage(UsageDetails usage, UsageDetails report)
    {
        if (_openAI == null)
        {
            usage.Add(report);
            return;
        }

        // Chat Completions counters are cumulative within one attempt. A
        // choices:[] tail can repeat or omit counts from the terminal choice.
        static long? Maximum(long? prior, long? next) =>
            next.HasValue ? Math.Max(prior ?? 0, next.Value) : prior;
        usage.InputTokenCount = Maximum(usage.InputTokenCount, report.InputTokenCount);
        usage.OutputTokenCount = Maximum(usage.OutputTokenCount, report.OutputTokenCount);
        usage.TotalTokenCount = Maximum(usage.TotalTokenCount, report.TotalTokenCount);
        var cached = ExtractCachedInputTokens(report);
        usage.CachedInputTokenCount = Maximum(usage.CachedInputTokenCount, cached > 0 ? cached : report.CachedInputTokenCount);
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

internal sealed class BriefTool(AIFunction function) : AIFunction
{
    internal const int Limit = 64;
    public override string Name => function.Name;
    public override string Description => function.Description[..Limit]+"…";
    public override System.Text.Json.JsonElement JsonSchema => function.JsonSchema;
    protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments,CancellationToken cancellationToken) =>
        function.InvokeAsync(arguments,cancellationToken);
}
