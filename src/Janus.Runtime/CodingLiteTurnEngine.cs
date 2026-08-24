using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.AI;

namespace Janus.Runtime;

public sealed class CodingLiteTurnEngine : ITurnEngine
{
    private readonly IChatClient _client;
    private readonly IMode _mode;

    public CodingLiteTurnEngine(IChatClient client, IMode? mode = null)
    {
        _mode = mode ?? new CodingLiteMode();
        _client = client.AsBuilder().UseFunctionInvocation().Build();
    }

    public async IAsyncEnumerable<RuntimeEvent> RunAsync(
        TurnRequest request,
        ApprovalGate approvals,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        yield return new TurnStartedEvent(request.ThreadId, request.TurnId, request.UserText);

        var channel = Channel.CreateUnbounded<RuntimeEvent>();
        var ctx = new ToolContext(request, approvals, ev => channel.Writer.WriteAsync(ev, cancellationToken).AsTask());

        var producer = Task.Run(() => ProduceAsync(request, ctx, channel.Writer, cancellationToken), cancellationToken);

        await foreach (var ev in channel.Reader.ReadAllAsync(cancellationToken))
        {
            yield return ev;
        }

        await producer;
    }

    private async Task ProduceAsync(
        TurnRequest request,
        ToolContext ctx,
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
                    AIFunctionFactory.Create(ctx.RunCommandAsync)
                ]
            };

            var messages = new List<ChatMessage> { new(ChatRole.User, request.UserText) };
            var agentText = new StringBuilder();
            var agentItemId = request.TurnId + ":agent";

            await foreach (var update in _client.GetStreamingResponseAsync(messages, options, cancellationToken))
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
                new TurnFailedEvent(request.ThreadId, request.TurnId, "Turn cancelled."),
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

    private sealed class ToolContext
    {
        private readonly TurnRequest _request;
        private readonly ApprovalGate _approvals;
        private readonly Func<RuntimeEvent, Task> _emit;

        public ToolContext(TurnRequest request, ApprovalGate approvals, Func<RuntimeEvent, Task> emit)
        {
            _request = request;
            _approvals = approvals;
            _emit = emit;
        }

        public string ReadFile(string path)
        {
            var full = WorkspacePath.Resolve(_request.Workspace, path);
            return File.Exists(full) ? File.ReadAllText(full) : $"(missing file: {path})";
        }

        public async Task<string> WriteFileAsync(string path, string contents)
        {
            var approvalId = Guid.NewGuid().ToString("N");
            await _emit(new ApprovalRequestedEvent(
                _request.ThreadId,
                _request.TurnId,
                approvalId,
                approvalId,
                ApprovalKind.WriteFile,
                $"Write {path}"));

            var accepted = await _approvals.WaitAsync(approvalId, CancellationToken.None);
            await _emit(new ApprovalResolvedEvent(_request.ThreadId, _request.TurnId, approvalId, accepted));
            if (!accepted)
            {
                await _emit(new FileChangeEvent(
                    _request.ThreadId, _request.TurnId, approvalId + ":file", path, contents, "Declined"));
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
                _request.ThreadId, _request.TurnId, approvalId + ":file", path, contents, "Applied"));
            return "Wrote " + path;
        }

        public async Task<string> RunCommandAsync(string command)
        {
            var approvalId = Guid.NewGuid().ToString("N");
            await _emit(new ApprovalRequestedEvent(
                _request.ThreadId,
                _request.TurnId,
                approvalId,
                approvalId,
                ApprovalKind.RunCommand,
                command));

            var accepted = await _approvals.WaitAsync(approvalId, CancellationToken.None);
            await _emit(new ApprovalResolvedEvent(_request.ThreadId, _request.TurnId, approvalId, accepted));
            if (!accepted)
            {
                await _emit(new CommandExecutionEvent(
                    _request.ThreadId, _request.TurnId, approvalId + ":cmd", command, "Declined", string.Empty));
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

            var output = await process.StandardOutput.ReadToEndAsync() + await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            var status = process.ExitCode == 0 ? "Completed" : "Failed";
            await _emit(new CommandExecutionEvent(
                _request.ThreadId, _request.TurnId, approvalId + ":cmd", command, status, output));
            return output.Length == 0 ? status : output;
        }
    }
}
