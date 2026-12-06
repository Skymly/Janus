using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.AI;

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
        var judge = request.ApprovalJudge
            ?? (request.ApprovalPolicy == ApprovalPolicyKind.Assist
                ? new ChatClientApprovalJudge(_client, createClient: request.CreateApprovalClient)
                : null);
        var ctx = new WorkspaceTools(
            request,
            approvals,
            ev => channel.Writer.WriteAsync(ev, ev is CustomizationEvent ? CancellationToken.None : cancellationToken).AsTask(),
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
            var workMode = request.Mode.Name.Equals("coding", StringComparison.OrdinalIgnoreCase)
                ? (request.WorkMode ?? WorkModes.Default)
                : null;
            var tools = new List<AITool>
            {
                AIFunctionFactory.Create(ctx.ReadFileAsync, "ReadFile", "Read a workspace file and load any matching path Rules.")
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

            var (messages, compaction) = ModelContext.Build(request, compact: _compact);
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
                        (messages, compaction) = ModelContext.Build(request, summary, _compact);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Keep full prefix; do not compact.
                }
            }

            if (compaction is not null)
            {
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
                    ctx.SafeCustomizations, ctx.ActiveCustomizationText),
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

                // Loaded knowledge belongs to this Turn even when earlier tool messages are compacted.
                chatOptions.Instructions = TurnInstructions.Build(request.Mode, BoundRoute ?? TurnInstructions.DescribeRoute(request.Model), workMode, request.Rules,
                    ctx.SafeCustomizations, ctx.ActiveCustomizationText);
                var fixedTokens = inputBudget > 0 ? LoopCompaction.EstimateOptions(chatOptions) : 0;

                if (inputBudget > 0 && LoopCompaction.Trim(messages, turnPrompt, inputBudget - fixedTokens) is { } summary)
                {
                    await writer.WriteAsync(
                        new CompactionEvent(request.ThreadId, request.TurnId, request.TurnId + ":compaction-loop", summary, request.TurnId),
                        cancellationToken).ConfigureAwait(false);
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
                if (!response.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().Any())
                {
                    if (agentText.Length == 0)
                    {
                        await writer.WriteAsync(
                            new AgentMessageEvent(request.ThreadId, request.TurnId, agentItemId, "Turn finished."),
                            cancellationToken).ConfigureAwait(false);
                    }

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
                    foreach (var call in message.Contents.OfType<FunctionCallContent>())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var result = await InvokeToolAsync(functions, call, cancellationToken).ConfigureAwait(false);
                        cancellationToken.ThrowIfCancellationRequested();
                        messages.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent(call.CallId, result)]));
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

    private static async ValueTask<object?> InvokeToolAsync(
        IReadOnlyDictionary<string, AIFunction> functions,
        FunctionCallContent call,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!functions.TryGetValue(call.Name, out var function))
            {
                return $"Error calling {call.Name}: Unknown function.";
            }

            if (call.Exception is not null)
            {
                if (function is McpFunction)
                {
                    return McpFunction.Error("Invalid MCP tool arguments.");
                }
                throw call.Exception;
            }

            var arguments = call.Arguments is null ? new AIFunctionArguments() : new AIFunctionArguments(call.Arguments);
            return await function.InvokeAsync(arguments, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return $"Error calling {call.Name}: {ex.Message}";
        }
    }
}
