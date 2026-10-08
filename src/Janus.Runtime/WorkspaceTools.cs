namespace Janus.Runtime;

public sealed class WorkspaceTools
{
    private readonly TurnRequest _request;
    private readonly ApprovalGate _approvals;
    private readonly Func<RuntimeEvent, Task> _emit;
    private readonly CancellationToken _cancellationToken;
    private readonly IReadOnlyList<IMcpClient> _mcp;
    private readonly WorkspaceToolLimits _limits;
    private readonly Func<Task>? _beforeNextSample;

    public WorkspaceTools(
        TurnRequest request,
        ApprovalGate approvals,
        Func<RuntimeEvent, Task> emit,
        CancellationToken cancellationToken,
        IReadOnlyList<IMcpClient>? mcp = null,
        WorkspaceToolLimits? limits = null,
        Func<Task>? beforeNextSample = null)
    {
        _request = request;
        _approvals = approvals;
        _emit = emit;
        _cancellationToken = cancellationToken;
        _mcp = mcp ?? [];
        _limits = limits ?? WorkspaceToolLimits.FromEnvironment();
        _beforeNextSample = beforeNextSample;
    }

    public async Task<string> CallMcpAsync(string server, string name, string text)
    {
        var approvalId = Guid.NewGuid().ToString("N");
        var itemId = approvalId + ":mcp";
        if (!await ApproveAsync(ApprovalKind.McpTool, approvalId, "MCP " + server + "/" + name))
        {
            await _emit(new ToolCallEvent(
                _request.ThreadId, _request.TurnId, itemId, server, name, text, CommandExecutionStatus.Declined, string.Empty));
            await FlushSteerAsync();
            return "User declined the MCP tool.";
        }

        try
        {
            var output = await McpCatalog.CallAsync(_mcp, server, name, text, _cancellationToken);
            await _emit(new ToolCallEvent(
                _request.ThreadId, _request.TurnId, itemId, server, name, text, CommandExecutionStatus.Completed, output));
            await FlushSteerAsync();
            return output;
        }
        catch (Exception ex)
        {
            await _emit(new ToolCallEvent(
                _request.ThreadId, _request.TurnId, itemId, server, name, text, CommandExecutionStatus.Failed, ex.Message));
            await FlushSteerAsync();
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
        await FlushSteerAsync();
        return "Plan updated.";
    }

    public string ReadFile(string path)
    {
        var full = WorkspacePath.Resolve(_request.Workspace, path);
        if (Directory.Exists(full))
        {
            FlushSteer();
            return "(is a directory: " + path + ")";
        }

        if (!File.Exists(full))
        {
            FlushSteer();
            return "(missing file: " + path + ")";
        }

        var limit = _limits.ReadFileChars;
        using var reader = new StreamReader(full);
        var buffer = new char[limit];
        var read = reader.Read(buffer, 0, limit);
        var text = new string(buffer, 0, read);
        if (!reader.EndOfStream)
        {
            FlushSteer();
            return text + "\n(truncated: exceeded " + limit + " characters)";
        }

        FlushSteer();
        return text;
    }

    public async Task<string> WriteFileAsync(string path, string contents)
    {
        var approvalId = Guid.NewGuid().ToString("N");
        if (!await ApproveAsync(ApprovalKind.WriteFile, approvalId, $"Write {path}"))
        {
            await _emit(new FileChangeEvent(
                _request.ThreadId, _request.TurnId, approvalId + ":file", path, contents, FileChangeStatus.Declined));
            await FlushSteerAsync();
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
        await FlushSteerAsync();
        return "Wrote " + path;
    }

    public async Task<string> RunCommandAsync(string command)
    {
        var approvalId = Guid.NewGuid().ToString("N");
        if (!await ApproveAsync(ApprovalKind.RunCommand, approvalId, command))
        {
            await _emit(new CommandExecutionEvent(
                _request.ThreadId, _request.TurnId, approvalId + ":cmd", command, CommandExecutionStatus.Declined, string.Empty));
            await FlushSteerAsync();
            return "User declined the command.";
        }

        var start = new System.Diagnostics.ProcessStartInfo
        {
            WorkingDirectory = _request.Workspace,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        if (OperatingSystem.IsWindows())
        {
            // cmd.exe parses Arguments itself. ArgumentList quoting breaks commands that contain quotes.
            start.FileName = "cmd.exe";
            start.Arguments = "/c " + command;
        }
        else
        {
            start.FileName = "/bin/sh";
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(command);
        }

        using var process = System.Diagnostics.Process.Start(start);
        if (process is null)
        {
            await FlushSteerAsync();
            return "Failed to start command.";
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_cancellationToken);
        timeoutCts.CancelAfter(_limits.CommandTimeoutMs);
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!_cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            var timedOut = Truncate(await ReadCompletedAsync(stdoutTask) + await ReadCompletedAsync(stderrTask), _limits.CommandOutputChars);
            var message = "Command timed out after " + _limits.CommandTimeoutMs + "ms."
                + (timedOut.Length == 0 ? string.Empty : Environment.NewLine + timedOut);
            await _emit(new CommandExecutionEvent(
                _request.ThreadId, _request.TurnId, approvalId + ":cmd", command, CommandExecutionStatus.Failed, message));
            await FlushSteerAsync();
            return message;
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }

        var output = Truncate(
            await stdoutTask.ConfigureAwait(false) + await stderrTask.ConfigureAwait(false),
            _limits.CommandOutputChars);
        var status = process.ExitCode == 0 ? CommandExecutionStatus.Completed : CommandExecutionStatus.Failed;
        await _emit(new CommandExecutionEvent(
            _request.ThreadId, _request.TurnId, approvalId + ":cmd", command, status, output));
        await FlushSteerAsync();
        return output.Length == 0 ? status.ToString() : output;
    }


    private Task FlushSteerAsync() => _beforeNextSample is null ? Task.CompletedTask : _beforeNextSample();

    private void FlushSteer()
    {
        if (_beforeNextSample is null)
        {
            return;
        }

        _beforeNextSample().GetAwaiter().GetResult();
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

    private static string Truncate(string text, int limit)
    {
        if (text.Length <= limit)
        {
            return text;
        }

        return text[..limit] + "\n(truncated)";
    }

    private static async Task<string> ReadCompletedAsync(Task<string> task)
    {
        try
        {
            return await task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch
        {
            return string.Empty;
        }
    }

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
