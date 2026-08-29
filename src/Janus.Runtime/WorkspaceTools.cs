namespace Janus.Runtime;

public sealed class WorkspaceTools
{
    private readonly TurnRequest _request;
    private readonly ApprovalGate _approvals;
    private readonly Func<RuntimeEvent, Task> _emit;
    private readonly CancellationToken _cancellationToken;
    private readonly IReadOnlyList<IMcpClient> _mcp;

    public WorkspaceTools(
        TurnRequest request,
        ApprovalGate approvals,
        Func<RuntimeEvent, Task> emit,
        CancellationToken cancellationToken,
        IReadOnlyList<IMcpClient>? mcp = null)
    {
        _request = request;
        _approvals = approvals;
        _emit = emit;
        _cancellationToken = cancellationToken;
        _mcp = mcp ?? [];
    }

    public async Task<string> CallMcpAsync(string server, string name, string text)
    {
        var approvalId = Guid.NewGuid().ToString("N");
        var itemId = approvalId + ":mcp";
        if (!await ApproveAsync(ApprovalKind.McpTool, approvalId, "MCP " + server + "/" + name))
        {
            await _emit(new ToolCallEvent(
                _request.ThreadId, _request.TurnId, itemId, server, name, text, CommandExecutionStatus.Declined, string.Empty));
            return "User declined the MCP tool.";
        }

        try
        {
            var client = _mcp.FirstOrDefault(item => item.ServerName == server)
                ?? throw new InvalidOperationException("MCP server not configured: " + server);
            var output = await client.CallAsync(name, text, _cancellationToken);
            await _emit(new ToolCallEvent(
                _request.ThreadId, _request.TurnId, itemId, server, name, text, CommandExecutionStatus.Completed, output));
            return output;
        }
        catch (Exception ex)
        {
            await _emit(new ToolCallEvent(
                _request.ThreadId, _request.TurnId, itemId, server, name, text, CommandExecutionStatus.Failed, ex.Message));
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
