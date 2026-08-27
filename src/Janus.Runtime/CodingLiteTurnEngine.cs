using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.AI;

namespace Janus.Runtime;

public sealed class CodingLiteTurnEngine : ITurnEngine
{
    private readonly IChatClient _client;
    private readonly IMode _mode;
    private readonly IMcpClient? _mcp;

    public CodingLiteTurnEngine(IChatClient client, IMode? mode = null, IMcpClient? mcp = null)
    {
        _mode = mode ?? new CodingLiteMode();
        _client = client;
        _mcp = mcp;
    }

    public async IAsyncEnumerable<RuntimeEvent> RunAsync(
        TurnRequest request,
        ApprovalGate approvals,
        SteerMailbox mailbox,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        yield return new TurnStartedEvent(request.ThreadId, request.TurnId, request.UserText);

        var channel = Channel.CreateUnbounded<RuntimeEvent>();
        var ctx = new ToolContext(
            request,
            approvals,
            ev => channel.Writer.WriteAsync(ev, cancellationToken).AsTask(),
            cancellationToken,
            _mcp);

        var producer = Task.Run(() => ProduceAsync(request, ctx, mailbox, channel.Writer, cancellationToken), cancellationToken);

        await foreach (var ev in channel.Reader.ReadAllAsync(cancellationToken))
        {
            yield return ev;
        }

        await producer;
    }

    private async Task ProduceAsync(
        TurnRequest request,
        ToolContext ctx,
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
            if (_mcp is not null)
            {
                foreach (var tool in await _mcp.ListToolsAsync(cancellationToken).ConfigureAwait(false))
                {
                    var captured = tool;
                    options.Tools!.Add(AIFunctionFactory.Create(
                        (string text) => ctx.CallMcpAsync(captured.Name, text),
                        new AIFunctionFactoryOptions { Name = "mcp_" + captured.Name, Description = captured.Description }));
                }
            }

            var invoker = new SteerInjectingChatClient(_client, mailbox)
                .AsBuilder()
                .UseFunctionInvocation()
                .Build();

            var (messages, compaction) = ModelContext.Build(request);
            if (compaction is null && ModelContext.ShouldAttemptModelSummary(request))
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
                        (messages, compaction) = ModelContext.Build(request, summary);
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

    private sealed class ToolContext
    {
        private readonly TurnRequest _request;
        private readonly ApprovalGate _approvals;
        private readonly Func<RuntimeEvent, Task> _emit;
        private readonly CancellationToken _cancellationToken;
        private readonly IMcpClient? _mcp;

        public ToolContext(
            TurnRequest request,
            ApprovalGate approvals,
            Func<RuntimeEvent, Task> emit,
            CancellationToken cancellationToken,
            IMcpClient? mcp)
        {
            _request = request;
            _approvals = approvals;
            _emit = emit;
            _cancellationToken = cancellationToken;
            _mcp = mcp;
        }

        public async Task<string> CallMcpAsync(string name, string text)
        {
            var approvalId = Guid.NewGuid().ToString("N");
            var itemId = approvalId + ":mcp";
            if (!await ApproveAsync(ApprovalKind.McpTool, approvalId, "MCP " + name))
            {
                await _emit(new ToolCallEvent(
                    _request.ThreadId, _request.TurnId, itemId, "env", name, text, CommandExecutionStatus.Declined, string.Empty));
                return "User declined the MCP tool.";
            }

            try
            {
                var output = _mcp is null
                    ? throw new InvalidOperationException("MCP is not configured.")
                    : await _mcp.CallAsync(name, text, _cancellationToken);
                await _emit(new ToolCallEvent(
                    _request.ThreadId, _request.TurnId, itemId, "env", name, text, CommandExecutionStatus.Completed, output));
                return output;
            }
            catch (Exception ex)
            {
                await _emit(new ToolCallEvent(
                    _request.ThreadId, _request.TurnId, itemId, "env", name, text, CommandExecutionStatus.Failed, ex.Message));
                return ex.Message;
            }
        }

        public async Task<string> UpdatePlanAsync(string title, string steps)
        {
            var parsed = ParsePlanSteps(steps);
            await _emit(new PlanUpdatedEvent(
                _request.ThreadId,
                _request.TurnId,
                _request.TurnId + ":plan",
                string.IsNullOrWhiteSpace(title) ? "Plan" : title,
                parsed));
            return "Plan updated.";
        }

        public string ReadFile(string path)
        {
            var full = WorkspacePath.Resolve(_request.Workspace, path);
            return File.Exists(full) ? File.ReadAllText(full) : $"(missing file: {path})";
        }

        public async Task<string> WriteFileAsync(string path, string contents)
        {
            var approvalId = Guid.NewGuid().ToString("N");
            if (!await ApproveAsync(ApprovalKind.WriteFile, approvalId, $"Write {path}"))
            {
                await _emit(new FileChangeEvent(
                    _request.ThreadId, _request.TurnId, approvalId + ":file", path, contents, FileChangeStatus.Declined));
                return "User declined the write.";
            }

            var full = WorkspacePath.Resolve(_request.Workspace, path);
            var directory = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await File.WriteAllTextAsync(full, contents);
            await _emit(new FileChangeEvent(
                _request.ThreadId, _request.TurnId, approvalId + ":file", path, contents, FileChangeStatus.Applied));
            return "Wrote " + path;
        }

        public async Task<string> RunCommandAsync(string command)
        {
            var approvalId = Guid.NewGuid().ToString("N");
            if (!await ApproveAsync(ApprovalKind.RunCommand, approvalId, command))
            {
                await _emit(new CommandExecutionEvent(
                    _request.ThreadId, _request.TurnId, approvalId + ":cmd", command, CommandExecutionStatus.Declined, string.Empty));
                return "User declined the command.";
            }

            var start = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = "/c " + command,
                WorkingDirectory = _request.Workspace,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = System.Diagnostics.Process.Start(start);
            if (process is null)
            {
                return "Failed to start command.";
            }

            try
            {
                using var registration = _cancellationToken.Register(() => TryKill(process));
                var output = await process.StandardOutput.ReadToEndAsync(_cancellationToken)
                    + await process.StandardError.ReadToEndAsync(_cancellationToken);
                await process.WaitForExitAsync(_cancellationToken);
                var status = process.ExitCode == 0 ? CommandExecutionStatus.Completed : CommandExecutionStatus.Failed;
                await _emit(new CommandExecutionEvent(
                    _request.ThreadId, _request.TurnId, approvalId + ":cmd", command, status, output));
                return output.Length == 0 ? status.ToString() : output;
            }
            catch (OperationCanceledException)
            {
                TryKill(process);
                throw;
            }
        }

        private async Task<bool> ApproveAsync(ApprovalKind kind, string approvalId, string summary)
        {
            if (_approvals.IsGranted(_request.ThreadId, kind))
            {
                return true;
            }

            await _emit(new ApprovalRequestedEvent(
                _request.ThreadId,
                _request.TurnId,
                approvalId,
                approvalId,
                kind,
                summary));

            var decision = await _approvals.WaitAsync(_request.ThreadId, kind, approvalId, _cancellationToken);
            await _emit(new ApprovalResolvedEvent(_request.ThreadId, _request.TurnId, approvalId, decision));
            return decision != ApprovalDecision.Decline;
        }


        private static IReadOnlyList<PlanStepState> ParsePlanSteps(string steps)
        {
            var parsed = new List<PlanStepState>();
            if (string.IsNullOrWhiteSpace(steps))
            {
                return parsed;
            }

            foreach (var raw in steps.Split(new[] { '\r', '\n', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = raw.Split(new[] { '|', '\t', ':' }, 3, StringSplitOptions.TrimEntries);
                if (parts.Length == 1)
                {
                    parsed.Add(new PlanStepState("s" + (parsed.Count + 1), parts[0], PlanStepStatus.Pending));
                    continue;
                }

                if (parts.Length == 2)
                {
                    var status = NormalizeStepStatus(parts[0]);
                    if (status is not null)
                    {
                        parsed.Add(new PlanStepState("s" + (parsed.Count + 1), parts[1], status.Value));
                    }
                    else
                    {
                        parsed.Add(new PlanStepState(parts[0], parts[1], PlanStepStatus.Pending));
                    }

                    continue;
                }

                parsed.Add(new PlanStepState(parts[0], parts[1], NormalizeStepStatus(parts[2]) ?? PlanStepStatus.Pending));
            }

            return parsed;
        }

        private static PlanStepStatus? NormalizeStepStatus(string value) => value.Replace("_", "", StringComparison.Ordinal).ToLowerInvariant() switch
        {
            "pending" => PlanStepStatus.Pending,
            "inprogress" => PlanStepStatus.InProgress,
            "completed" => PlanStepStatus.Completed,
            "complete" => PlanStepStatus.Completed,
            _ => null
        };
        private static void TryKill(System.Diagnostics.Process process)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
            }
            catch (System.ComponentModel.Win32Exception)
            {
            }
        }
    }
}

