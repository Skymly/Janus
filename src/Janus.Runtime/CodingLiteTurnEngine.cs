using System.Text;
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

        var ctx = new ToolContext(request, approvals);
        var options = new ChatOptions
        {
            Instructions = _mode.Instructions,
            Tools =
            [
                AIFunctionFactory.Create(ctx.ReadFile),
                AIFunctionFactory.Create(ctx.WriteFile),
                AIFunctionFactory.Create(ctx.RunCommand)
            ]
        };

        var messages = new List<ChatMessage>
        {
            new(ChatRole.User, request.UserText)
        };

        var agentText = new StringBuilder();
        var agentItemId = request.TurnId + ":agent";

        await foreach (var update in _client.GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            foreach (var ev in ctx.DequeueEvents())
            {
                yield return ev;
            }

            if (!string.IsNullOrEmpty(update.Text))
            {
                agentText.Append(update.Text);
                yield return new AgentMessageEvent(request.ThreadId, request.TurnId, agentItemId, agentText.ToString());
            }
        }

        foreach (var ev in ctx.DequeueEvents())
        {
            yield return ev;
        }

        if (agentText.Length == 0)
        {
            yield return new AgentMessageEvent(
                request.ThreadId,
                request.TurnId,
                agentItemId,
                "Turn finished.");
        }

        yield return new TurnCompletedEvent(request.ThreadId, request.TurnId);
    }

    private sealed class ToolContext
    {
        private readonly TurnRequest _request;
        private readonly ApprovalGate _approvals;
        private readonly Queue<RuntimeEvent> _events = new();

        public ToolContext(TurnRequest request, ApprovalGate approvals)
        {
            _request = request;
            _approvals = approvals;
        }

        public IEnumerable<RuntimeEvent> DequeueEvents()
        {
            while (_events.Count > 0)
            {
                yield return _events.Dequeue();
            }
        }

        public string ReadFile(string path)
        {
            var full = WorkspacePath.Resolve(_request.Workspace, path);
            return File.Exists(full) ? File.ReadAllText(full) : $"(missing file: {path})";
        }

        public string WriteFile(string path, string contents)
        {
            var approvalId = Guid.NewGuid().ToString("N");
            _events.Enqueue(new ApprovalRequestedEvent(
                _request.ThreadId,
                _request.TurnId,
                approvalId,
                approvalId,
                ApprovalKind.WriteFile,
                $"Write {path}"));

            var accepted = _approvals.WaitAsync(approvalId, CancellationToken.None).GetAwaiter().GetResult();
            _events.Enqueue(new ApprovalResolvedEvent(_request.ThreadId, _request.TurnId, approvalId, accepted));
            if (!accepted)
            {
                _events.Enqueue(new FileChangeEvent(
                    _request.ThreadId, _request.TurnId, approvalId + ":file", path, contents, "Declined"));
                return "User declined the write.";
            }

            var full = WorkspacePath.Resolve(_request.Workspace, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, contents);
            _events.Enqueue(new FileChangeEvent(
                _request.ThreadId, _request.TurnId, approvalId + ":file", path, contents, "Applied"));
            return "Wrote " + path;
        }

        public string RunCommand(string command)
        {
            var approvalId = Guid.NewGuid().ToString("N");
            _events.Enqueue(new ApprovalRequestedEvent(
                _request.ThreadId,
                _request.TurnId,
                approvalId,
                approvalId,
                ApprovalKind.RunCommand,
                command));

            var accepted = _approvals.WaitAsync(approvalId, CancellationToken.None).GetAwaiter().GetResult();
            _events.Enqueue(new ApprovalResolvedEvent(_request.ThreadId, _request.TurnId, approvalId, accepted));
            if (!accepted)
            {
                _events.Enqueue(new CommandExecutionEvent(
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

            var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit();
            var status = process.ExitCode == 0 ? "Completed" : "Failed";
            _events.Enqueue(new CommandExecutionEvent(
                _request.ThreadId, _request.TurnId, approvalId + ":cmd", command, status, output));
            return output.Length == 0 ? status : output;
        }
    }
}
