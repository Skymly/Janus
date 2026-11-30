using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Compaction;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace Janus.Runtime;

public sealed class CodingLiteTurnEngine : ITurnEngine, IAsyncDisposable
{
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
        var flush = new SteerFlush();
        var judge = request.ApprovalJudge
            ?? (request.ApprovalPolicy == ApprovalPolicyKind.Assist ? new ChatClientApprovalJudge(_client) : null);
        var ctx = new WorkspaceTools(
            request,
            approvals,
            ev => channel.Writer.WriteAsync(ev, cancellationToken).AsTask(),
            cancellationToken,
            mcp,
            _tools,
            flush.InvokeAsync,
            judge);

        var producer = Task.Run(() => ProduceAsync(request, ctx, mailbox, channel.Writer, flush, cancellationToken), cancellationToken);

        await foreach (var ev in channel.Reader.ReadAllAsync(cancellationToken))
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
        SteerFlush flush,
        CancellationToken cancellationToken)
    {
        try
        {
            var workMode = request.Mode.Name.Equals("coding", StringComparison.OrdinalIgnoreCase)
                ? (request.WorkMode ?? WorkModes.Default)
                : null;
            var tools = new List<AITool>
            {
                AIFunctionFactory.Create(ctx.ReadFile)
            };
            if (workMode is null || workMode.AllowWriteFile)
            {
                tools.Add(AIFunctionFactory.Create(ctx.WriteFileAsync));
            }

            if (workMode is null || workMode.AllowRunCommand)
            {
                tools.Add(AIFunctionFactory.Create(ctx.RunCommandAsync));
            }

            if (workMode is null || workMode.AllowUpdatePlan)
            {
                tools.Add(AIFunctionFactory.Create(ctx.UpdatePlanAsync));
            }

            if (workMode is null || workMode.AllowMcpTools)
            {
                foreach (var binding in await McpCatalog.BindAsync(CombineMcp(request), cancellationToken).ConfigureAwait(false))
                {
                    var captured = binding;
                    tools.Add(AIFunctionFactory.Create(
                        (string text) => ctx.CallMcpAsync(captured.Server, captured.Name, text),
                        new AIFunctionFactoryOptions
                        {
                            Name = captured.FunctionName,
                            Description = captured.Tool.Description
                        }));
                }
            }

            var (messages, compaction) = ModelContext.Build(request, compact: _compact);
            if (compaction is null && ModelContext.ShouldAttemptModelSummary(request, _compact))
            {
                try
                {
                    var summarized = await _client.GetResponseAsync(
                        ModelContext.SummarizeRequest(request),
                        new ChatOptions { Tools = [] },
                        cancellationToken).ConfigureAwait(false);
                    var summary = summarized.Text;
                    if (!string.IsNullOrWhiteSpace(summary))
                    {
                        (messages, compaction) = ModelContext.Build(request, summary, _compact);
                    }
                }
                catch (Exception)
                {
                    // Keep full prefix; do not compact.
                }
            }

            if (compaction is not null)
            {
                await writer.WriteAsync(compaction, cancellationToken).ConfigureAwait(false);
            }

            var maxIterations = _harness.MaxIterations;
            var probe = new ProbeChatClient(new NonDisposingChatClient(_client));
            var capabilities = request.ModelCapabilities
                ?? (request.Model is not null ? ModelCapabilityRegistry.Resolve(request.Model.ProviderId, request.Model.Model) : null);
            var effectiveOptions = capabilities is not null
                ? ModelCapabilityRegistry.ResolveEffective(request.ModelOptions, capabilities)
                : null;
            var chatOptions = new ChatOptions
            {
                Instructions = TurnInstructions.Build(request.Mode, BoundRoute ?? TurnInstructions.DescribeRoute(request.Model), workMode),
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

            var contextWindowTokens = _harness.ContextWindowTokens
                ?? (request.ModelOptions?.ContextWindowTokens is int && effectiveOptions is not null
                    ? effectiveOptions.ContextWindowTokens
                    : null);
            var maxOutputTokens = _harness.MaxOutputTokens
                ?? (request.ModelOptions?.ContextWindowTokens is int && effectiveOptions is not null
                    ? effectiveOptions.MaxOutputTokens
                    : null);
            var enableInLoopCompaction = _harness.EnableInLoopCompaction
                || (contextWindowTokens is int cw && cw > 0 && maxOutputTokens is int mo && mo > 0 && cw > mo);

            var harnessOptions = new HarnessAgentOptions
            {
                ChatOptions = chatOptions,
                MaximumIterationsPerRequest = maxIterations,
                DisableAgentModeProvider = true,
                DisableTodoProvider = true,
                DisableWebSearch = true,
                DisableFileMemory = true,
                DisableAgentSkillsProvider = true,
                DisableToolAutoApproval = true,
                DisableOpenTelemetry = true,
                DisableCompaction = !enableInLoopCompaction
            };
            if (enableInLoopCompaction)
            {
                harnessOptions.MaxContextWindowTokens = contextWindowTokens;
                harnessOptions.MaxOutputTokens = maxOutputTokens;
                harnessOptions.CompactionStrategy = new NotifyingCompactionStrategy(
                    contextWindowTokens!.Value,
                    maxOutputTokens!.Value,
                    async summary =>
                    {
                        await writer.WriteAsync(
                            new CompactionEvent(
                                request.ThreadId,
                                request.TurnId,
                                request.TurnId + ":compaction-loop",
                                summary,
                                request.TurnId),
                            cancellationToken).ConfigureAwait(false);
                    });
            }

            var agent = probe.AsHarnessAgent(harnessOptions);
            var session = await agent.CreateSessionAsync(cancellationToken).ConfigureAwait(false);
            var injector = RequireInjector(agent);
            flush.Bind(() => EnqueueSteerAsync(mailbox, injector, session, cancellationToken));
            await EnqueueSteerAsync(mailbox, injector, session, cancellationToken).ConfigureAwait(false);

            var agentText = new StringBuilder();
            var agentItemId = request.TurnId + ":agent";
            var reasoningText = new StringBuilder();
            var reasoningItemId = request.TurnId + ":reasoning";

            await foreach (var update in agent.RunStreamingAsync(messages, session, cancellationToken: cancellationToken).ConfigureAwait(false))
            {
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

            if (probe.SampleCount >= maxIterations && probe.LastHadFunctionCall)
            {
                await writer.WriteAsync(
                    new TurnFailedEvent(
                        request.ThreadId,
                        request.TurnId,
                        "Harness exceeded max iterations (" + maxIterations + ")."),
                    cancellationToken).ConfigureAwait(false);
                return;
            }

            if (agentText.Length == 0)
            {
                await writer.WriteAsync(
                    new AgentMessageEvent(request.ThreadId, request.TurnId, agentItemId, "Turn finished."),
                    cancellationToken).ConfigureAwait(false);
            }

            await writer.WriteAsync(new TurnCompletedEvent(request.ThreadId, request.TurnId), cancellationToken).ConfigureAwait(false);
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
            writer.TryComplete();
        }
    }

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

    private static ReasoningEffort MapReasoningEffort(string level) => level.Trim().ToLowerInvariant() switch
    {
        "none" or "off" => ReasoningEffort.None,
        "minimal" or "low" => ReasoningEffort.Low,
        "medium" => ReasoningEffort.Medium,
        "high" => ReasoningEffort.High,
        "xhigh" or "max" => ReasoningEffort.ExtraHigh,
        _ => ReasoningEffort.Medium
    };

    private sealed class SteerFlush
    {
        private Func<Task>? _target;

        public void Bind(Func<Task> target) => _target = target;

        public Task InvokeAsync() => _target is null ? Task.CompletedTask : _target();
    }

    private static MessageInjectingChatClient RequireInjector(AIAgent agent)
    {
        if (agent.GetService<MessageInjectingChatClient>() is { } direct)
        {
            return direct;
        }

        if (agent.GetService<IChatClient>() is { } pipeline
            && pipeline.GetService(typeof(MessageInjectingChatClient), null) is MessageInjectingChatClient nested)
        {
            return nested;
        }

        throw new InvalidOperationException("HarnessAgent did not expose MessageInjectingChatClient.");
    }

    private static async Task EnqueueSteerAsync(
        SteerMailbox mailbox,
        MessageInjectingChatClient injector,
        AgentSession session,
        CancellationToken cancellationToken)
    {
        var drained = mailbox.Drain();
        if (drained.Count == 0)
        {
            return;
        }

        await injector.EnqueueMessagesAsync(
            session,
            drained.Select(text => new ChatMessage(ChatRole.User, text)).ToList(),
            cancellationToken).ConfigureAwait(false);
    }

    private sealed class NonDisposingChatClient : DelegatingChatClient
    {
        public NonDisposingChatClient(IChatClient inner) : base(inner)
        {
        }

        protected override void Dispose(bool disposing)
        {
        }
    }

    private sealed class ProbeChatClient : DelegatingChatClient
    {
        public ProbeChatClient(IChatClient inner) : base(inner)
        {
        }

        public int SampleCount;
        public bool LastHadFunctionCall;

        public override async Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var response = await base.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
            SampleCount++;
            LastHadFunctionCall = response.Messages
                .SelectMany(message => message.Contents)
                .OfType<FunctionCallContent>()
                .Any();
            return response;
        }

        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            SampleCount++;
            LastHadFunctionCall = false;
            await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken).ConfigureAwait(false))
            {
                if (update.Contents.OfType<FunctionCallContent>().Any())
                {
                    LastHadFunctionCall = true;
                }

                yield return update;
            }
        }
    }

#pragma warning disable MAAI001
    private sealed class NotifyingCompactionStrategy : CompactionStrategy
    {
        private readonly CompactionStrategy _inner;
        private readonly Func<string, Task> _emit;
        private int _emitted;

        public NotifyingCompactionStrategy(int maxContextWindowTokens, int maxOutputTokens, Func<string, Task> emit)
            : base(CompactionTriggers.Always)
        {
            _inner = new ContextWindowCompactionStrategy(maxContextWindowTokens, maxOutputTokens);
            _emit = emit;
        }

        protected override async ValueTask<bool> CompactCoreAsync(
            CompactionMessageIndex index,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            var compacted = await _inner.CompactAsync(index, logger, cancellationToken).ConfigureAwait(false);
            if (!compacted || Interlocked.Exchange(ref _emitted, 1) != 0)
            {
                return compacted;
            }

            var summary = string.Join(
                "\n",
                index.Groups
                    .Where(group => group.Kind == CompactionGroupKind.Summary && !group.IsExcluded)
                    .SelectMany(group => group.Messages)
                    .Select(message => message.Text)
                    .Where(text => !string.IsNullOrWhiteSpace(text)));
            if (string.IsNullOrWhiteSpace(summary))
            {
                summary = "Compacted in-loop.";
            }

            await _emit(summary).ConfigureAwait(false);
            return true;
        }
    }
#pragma warning restore MAAI001
}
