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
    private int _disposed;

    public CodingLiteTurnEngine(IChatClient client, IMode? mode = null, IMcpClient? mcp = null, CompactSettings? compact = null)
        : this(client, mode, mcp is null ? Array.Empty<IMcpClient>() : [mcp], compact)
    {
    }

    public CodingLiteTurnEngine(IChatClient client, IMode? mode, IReadOnlyList<IMcpClient> mcp, CompactSettings? compact = null)
    {
        _mode = mode ?? new CodingLiteMode();
        _client = client;
        _mcp = mcp;
        _compact = compact ?? CompactSettings.FromEnvironment();
    }

    public async IAsyncEnumerable<RuntimeEvent> RunAsync(
        TurnRequest request,
        ApprovalGate approvals,
        SteerMailbox mailbox,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        yield return new TurnStartedEvent(request.ThreadId, request.TurnId, request.UserText);

        var channel = Channel.CreateUnbounded<RuntimeEvent>();
        var mcp = CombineMcp(request);
        var ctx = new WorkspaceTools(
            request,
            approvals,
            ev => channel.Writer.WriteAsync(ev, cancellationToken).AsTask(),
            cancellationToken,
            mcp);

        var producer = Task.Run(() => ProduceAsync(request, ctx, mailbox, channel.Writer, cancellationToken), cancellationToken);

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
        CancellationToken cancellationToken)
    {
        try
        {
            var options = new ChatOptions
            {
                Instructions = _mode.Instructions,
                Tools =
                [
                    AIFunctionFactory.Create(ctx.ReadFile),
                    AIFunctionFactory.Create(ctx.WriteFileAsync),
                    AIFunctionFactory.Create(ctx.RunCommandAsync),
                    AIFunctionFactory.Create(ctx.UpdatePlanAsync)
                ]
            };
            foreach (var binding in await McpCatalog.BindAsync(CombineMcp(request), cancellationToken).ConfigureAwait(false))
            {
                var captured = binding;
                options.Tools!.Add(AIFunctionFactory.Create(
                    (string text) => ctx.CallMcpAsync(captured.Server, captured.Name, text),
                    new AIFunctionFactoryOptions
                    {
                        Name = captured.FunctionName,
                        Description = captured.Tool.Description
                    }));
            }

            var invoker = new SteerInjectingChatClient(_client, mailbox)
                .AsBuilder()
                .UseFunctionInvocation()
                .Build();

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
                await writer.WriteAsync(compaction, cancellationToken);
            }
            var agentText = new StringBuilder();
            var agentItemId = request.TurnId + ":agent";

            await foreach (var update in invoker.GetStreamingResponseAsync(messages, options, cancellationToken))
            {
                if (string.IsNullOrEmpty(update.Text))
                {
                    continue;
                }

                agentText.Append(update.Text);
                await writer.WriteAsync(
                    new AgentMessageEvent(request.ThreadId, request.TurnId, agentItemId, agentText.ToString()),
                    cancellationToken);
            }

            if (agentText.Length == 0)
            {
                await writer.WriteAsync(
                    new AgentMessageEvent(request.ThreadId, request.TurnId, agentItemId, "Turn finished."),
                    cancellationToken);
            }

            await writer.WriteAsync(new TurnCompletedEvent(request.ThreadId, request.TurnId), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            await writer.WriteAsync(
                new TurnAbortedEvent(request.ThreadId, request.TurnId),
                CancellationToken.None);
        }
        catch (Exception ex)
        {
            await writer.WriteAsync(
                new TurnFailedEvent(request.ThreadId, request.TurnId, ex.Message),
                CancellationToken.None);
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

    private sealed class SteerInjectingChatClient : DelegatingChatClient
    {
        private readonly SteerMailbox _mailbox;

        public SteerInjectingChatClient(IChatClient inner, SteerMailbox mailbox)
            : base(inner)
        {
            _mailbox = mailbox;
        }

        public override Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            base.GetResponseAsync(WithSteer(messages), options, cancellationToken);

        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (var update in base.GetStreamingResponseAsync(WithSteer(messages), options, cancellationToken))
            {
                yield return update;
            }
        }

        private IList<ChatMessage> WithSteer(IEnumerable<ChatMessage> messages)
        {
            IList<ChatMessage> list = messages as IList<ChatMessage> ?? messages.ToList();
            if (list.IsReadOnly)
            {
                list = list.ToList();
            }

            foreach (var text in _mailbox.Drain())
            {
                list.Add(new ChatMessage(ChatRole.User, text));
            }

            return list;
        }
    }
}
