using System.Text.Json;

namespace Janus.Runtime;

public sealed partial class WorkspaceTools
{
    private readonly TurnRequest _request;
    private readonly ApprovalGate _approvals;
    private readonly Func<RuntimeEvent, Task> _emit;
    private readonly CancellationToken _cancellationToken;
    private readonly IReadOnlyList<IMcpClient> _mcp;
    private readonly WorkspaceToolLimits _limits;
    private readonly IApprovalJudge? _judge;

    public WorkspaceTools(
        TurnRequest request,
        ApprovalGate approvals,
        Func<RuntimeEvent, Task> emit,
        CancellationToken cancellationToken,
        IReadOnlyList<IMcpClient>? mcp = null,
        WorkspaceToolLimits? limits = null,
        IApprovalJudge? judge = null)
    {
        _request = request;
        _approvals = approvals;
        _emit = emit;
        _cancellationToken = cancellationToken;
        _mcp = mcp ?? [];
        _limits = limits ?? WorkspaceToolLimits.FromEnvironment();
        _judge = judge ?? request.ApprovalJudge;
        InitializeTaskBoard(request.InitialTasks, request.InitialTaskTitle);
    }

    public Task<string> CallMcpAsync(string server, string name, string text) =>
        CallMcpAsync(server, name, JsonSerializer.SerializeToElement(new { text }));

    public Task<string> CallMcpAsync(string server, string name, JsonElement arguments) =>
        CallMcpAsync(server, name, arguments, null);

    internal Task<string> CallMcpAsync(McpBinding binding, JsonElement arguments) =>
        CallMcpAsync(binding.Server, binding.Name, arguments, binding);

    private async Task<string> CallMcpAsync(string server, string name, JsonElement arguments, McpBinding? binding) =>
        (await InvokeMcpAsync(server, name, arguments, binding, structured: false)).Text;

    internal async Task<McpToolResult> CallMcpToolAsync(McpBinding binding, JsonElement arguments, Func<string, string> redact) =>
        (await InvokeMcpAsync(binding.Server, binding.Name, arguments, binding, structured: true, redact)).Result!;

    private async Task<(string Text, McpToolResult? Result)> InvokeMcpAsync(
        string server, string name, JsonElement arguments, McpBinding? binding, bool structured, Func<string, string>? redact = null)
    {
        var client = binding?.Client ?? _mcp.LastOrDefault(client => client.ServerName == server);
        string Redact(string value)
        {
            var safe = client?.Redact(value) ?? value;
            return redact is null ? safe : redact(safe);
        }
        var projection = McpCallProjection.Create(arguments, Redact);
        var safeServer = Redact(server);
        var safeName = Redact(name);
        var text = projection.Arguments;
        var approvalId = Guid.NewGuid().ToString("N");
        var itemId = approvalId + ":mcp";
        var ctx = new ApprovalContext(
            ApprovalKind.McpTool,
            "MCP " + safeServer + "/" + safeName,
            _request.Workspace,
            Server: safeServer,
            ToolName: safeName,
            Arguments: text);
        var (allowed, denial) = await ApproveAsync(ctx, approvalId);
        if (!allowed)
        {
            _toolOutcome = ToolOutcome.Declined;
            await _emit(new ToolCallEvent(
                _request.ThreadId, _request.TurnId, itemId, safeServer, safeName, text, CommandExecutionStatus.Declined, projection.Output(denial ?? string.Empty)));
            var message = denial ?? "User declined the MCP tool.";
            return (message, McpToolResult.Text(message, isError: true));
        }

        try
        {
            var result = structured ? await binding!.Client.CallToolAsync(name, arguments, _cancellationToken) : null;
            var output = result?.Output ?? await (binding is null
                ? McpCatalog.CallAsync(_mcp, server, name, arguments, _cancellationToken)
                : binding.Client.CallAsync(name, arguments, _cancellationToken));
            if (structured) _cancellationToken.ThrowIfCancellationRequested();
            var projected = result is null ? null : projection.Result(result);
            var failed = result?.IsError == true;
            if (failed) _toolOutcome = ToolOutcome.Failed;
            await _emit(new ToolCallEvent(
                _request.ThreadId, _request.TurnId, itemId, safeServer, safeName, text,
                failed ? CommandExecutionStatus.Failed : CommandExecutionStatus.Completed, projection.Output(output)));
            return (output, projected);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !_cancellationToken.IsCancellationRequested)
        {
            _toolOutcome = ToolOutcome.Failed;
            await _emit(new ToolCallEvent(
                _request.ThreadId, _request.TurnId, itemId, safeServer, safeName, text, CommandExecutionStatus.Failed, projection.Output(ex.Message)));
            var message = projection.ErrorForModel(ex.Message);
            return (McpFunction.Error(message), McpToolResult.Text(message, isError: true));
        }
    }

    public async Task<string> UpdatePlanAsync(string title, string steps)
    {
        var parsed = ParsePlanSteps(steps);
        var resolvedTitle = string.IsNullOrWhiteSpace(title) ? "Plan" : title.Trim();
        lock (_taskBoardLock)
        {
            _taskBoardTitle = resolvedTitle;
            _taskBoard.Clear();
            _taskBoard.AddRange(parsed);
        }

        await EmitTaskBoardAsync(resolvedTitle, parsed).ConfigureAwait(false);
        return "Plan updated.";
    }

    public string ReadFile(string path)
    {
        var full = WorkspacePath.Resolve(_request.Workspace, path);
        if (Directory.Exists(full))
        {
            _toolOutcome = ToolOutcome.Skipped;
            return "(is a directory: " + path + ")";
        }

        if (!File.Exists(full))
        {
            _toolOutcome = ToolOutcome.Skipped;
            return "(missing file: " + path + ")";
        }

        var limit = _limits.ReadFileChars;
        using var reader = new StreamReader(full);
        var buffer = new char[limit];
        var read = reader.Read(buffer, 0, limit);
        var text = new string(buffer, 0, read);
        if (!reader.EndOfStream)
        {
            return text + "\n(truncated: exceeded " + limit + " characters)";
        }

        return text;
    }

    public async Task<string> WriteFileAsync(string path, string contents)
    {
        if (_request.Mode.Name == "coding" && _request.WorkMode is { AllowWriteFile: false })
        {
            _toolOutcome = ToolOutcome.Skipped;
            return "File writes are unavailable in this work mode.";
        }
        var full = WorkspacePath.Resolve(_request.Workspace, path);
        var rules = await ApplyPathRulesAsync(path);
        if (rules.Added)
        {
            _toolOutcome = ToolOutcome.Skipped;
            return "Path Rules were loaded. Review them before retrying WriteFile; no file was written.\n" + rules.Text;
        }
        using (await WorkspacePathLock.AcquireAsync(full, _cancellationToken).ConfigureAwait(false))
        {
            var before = File.Exists(full) ? await File.ReadAllTextAsync(full, _cancellationToken) : null;
            var diff = UnifiedDiff.Build(path, before, contents);
            var patch = string.IsNullOrEmpty(diff.Patch) ? contents : diff.Patch;
            var approvalId = Guid.NewGuid().ToString("N");
            var ctx = new ApprovalContext(
                ApprovalKind.WriteFile,
                before is null ? $"Write {path} (+{diff.Added})" : UnifiedDiff.SummaryLine("Write", path, diff),
                _request.Workspace,
                Path: path);
            var (allowed, denial) = await ApproveAsync(ctx, approvalId);
            if (!allowed)
            {
                _toolOutcome = ToolOutcome.Declined;
                await _emit(new FileChangeEvent(
                    _request.ThreadId, _request.TurnId, approvalId + ":file", path, patch, FileChangeStatus.Declined));
                return denial ?? "User declined the write.";
            }

            var directory = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await File.WriteAllTextAsync(full, contents);
            await _emit(new FileChangeEvent(
                _request.ThreadId, _request.TurnId, approvalId + ":file", path, patch, FileChangeStatus.Applied));
            return "Wrote " + path;
        }
    }

    public async Task<string> RunCommandAsync(string command, int? timeoutMs = null)
    {
        var approvalId = Guid.NewGuid().ToString("N");
        var itemId = approvalId + ":cmd";
        var ctx = new ApprovalContext(
            ApprovalKind.RunCommand,
            command,
            _request.Workspace,
            Command: command);
        var (allowed, denial) = await ApproveAsync(ctx, approvalId);
        if (!allowed)
        {
            _toolOutcome = ToolOutcome.Declined;
            await _emit(new CommandExecutionEvent(
                _request.ThreadId, _request.TurnId, itemId, command, CommandExecutionStatus.Declined, denial ?? string.Empty));
            return denial ?? "User declined the command.";
        }

        var start = CreateShellStartInfo(command);
        using var process = System.Diagnostics.Process.Start(start);
        if (process is null)
        {
            _toolOutcome = ToolOutcome.Failed;
            return "Failed to start command.";
        }

        await _emit(new CommandExecutionEvent(
            _request.ThreadId, _request.TurnId, itemId, command, CommandExecutionStatus.Running, string.Empty));

        var effectiveTimeoutMs = timeoutMs is int requested && requested > 0
            ? Math.Clamp(requested, 100, _limits.MaxCommandTimeoutMs)
            : _limits.CommandTimeoutMs;

        var bufferLock = new object();
        var buffer = new System.Text.StringBuilder();
        var lastEmitTick = Environment.TickCount64;
        var lastEmittedLen = 0;

        async Task PumpStreamAsync(StreamReader reader)
        {
            var chunk = new char[1024];
            try
            {
                while (true)
                {
                    var read = await reader.ReadAsync(chunk, 0, chunk.Length).ConfigureAwait(false);
                    if (read == 0) break;
                    string? toEmit = null;
                    lock (bufferLock)
                    {
                        if (buffer.Length < _limits.CommandOutputChars + 256)
                        {
                            buffer.Append(chunk, 0, read);
                        }

                        var now = Environment.TickCount64;
                        if (buffer.Length > lastEmittedLen && now - lastEmitTick >= 250)
                        {
                            lastEmitTick = now;
                            lastEmittedLen = buffer.Length;
                            toEmit = Truncate(buffer.ToString(), _limits.CommandOutputChars);
                        }
                    }

                    if (toEmit is not null && !_cancellationToken.IsCancellationRequested)
                    {
                        try
                        {
                            await _emit(new CommandExecutionEvent(
                                _request.ThreadId, _request.TurnId, itemId, command, CommandExecutionStatus.Running, toEmit)).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                        }
                    }
                }
            }
            catch
            {
            }
        }

        var stdoutTask = PumpStreamAsync(process.StandardOutput);
        var stderrTask = PumpStreamAsync(process.StandardError);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_cancellationToken);
        timeoutCts.CancelAfter(effectiveTimeoutMs);
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!_cancellationToken.IsCancellationRequested)
        {
            _toolOutcome = ToolOutcome.Failed;
            TryKill(process);
            await WaitBrieflyAsync(stdoutTask, stderrTask).ConfigureAwait(false);
            string snapshot;
            lock (bufferLock) snapshot = buffer.ToString();
            var timedOut = Truncate(snapshot, _limits.CommandOutputChars);
            var message = "Command timed out after " + effectiveTimeoutMs + "ms."
                + (timedOut.Length == 0 ? string.Empty : Environment.NewLine + timedOut);
            await _emit(new CommandExecutionEvent(
                _request.ThreadId, _request.TurnId, itemId, command, CommandExecutionStatus.Failed, message));
            return message;
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }

        await WaitBrieflyAsync(stdoutTask, stderrTask).ConfigureAwait(false);
        string finalRaw;
        lock (bufferLock) finalRaw = buffer.ToString();
        var output = Truncate(finalRaw, _limits.CommandOutputChars);
        var status = process.ExitCode == 0 ? CommandExecutionStatus.Completed : CommandExecutionStatus.Failed;
        if (status == CommandExecutionStatus.Failed) _toolOutcome = ToolOutcome.Failed;
        await _emit(new CommandExecutionEvent(
            _request.ThreadId, _request.TurnId, itemId, command, status, output));
        return output.Length == 0 ? status.ToString() : output;
    }

    private static async Task WaitBrieflyAsync(Task a, Task b)
    {
        try
        {
            await Task.WhenAll(a, b).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private async Task<(bool Allowed, string? DenialMessage)> ApproveAsync(ApprovalContext ctx, string approvalId)
    {
        if (_approvals.IsGranted(_request.ThreadId, ctx.Kind))
        {
            return (true, null);
        }

        if (_request.ApprovalPolicy == ApprovalPolicyKind.Bypass)
        {
            return (true, null);
        }

        var promptSummary = ctx.Summary;
        if (_request.ApprovalPolicy == ApprovalPolicyKind.Auto)
        {
            var evaluation = ApprovalRules.EvaluateAuto(ctx);
            if (evaluation.Verdict == ApprovalVerdictKind.Allow)
            {
                await _emit(new ApprovalEvaluatedEvent(
                    _request.ThreadId,
                    _request.TurnId,
                    approvalId + ":approval",
                    approvalId,
                    ctx.Kind,
                    $"{ctx.Summary} ({evaluation.Reason})",
                    ApprovalOutcomeStatus.AutoApproved));
                return (true, null);
            }

            promptSummary = $"{ctx.Summary}\n[自动审批] {evaluation.Reason}";
        }
        else if (_request.ApprovalPolicy == ApprovalPolicyKind.Assist && ctx.Kind != ApprovalKind.RunHook)
        {
            if (_judge is null)
            {
                promptSummary = $"{ctx.Summary}\n[辅助审批] No auxiliary approval model configured.";
            }
            else
            {
                var evaluation = await _judge.EvaluateAsync(ctx, _cancellationToken);
                if (evaluation.Verdict == ApprovalVerdictKind.Allow)
                {
                    await _emit(new ApprovalEvaluatedEvent(
                        _request.ThreadId,
                        _request.TurnId,
                        approvalId + ":approval",
                        approvalId,
                        ctx.Kind,
                        $"{ctx.Summary} ({evaluation.Reason})",
                        ApprovalOutcomeStatus.AssistApproved));
                    return (true, null);
                }

                if (evaluation.Verdict == ApprovalVerdictKind.Deny)
                {
                    await _emit(new ApprovalEvaluatedEvent(
                        _request.ThreadId,
                        _request.TurnId,
                        approvalId + ":approval",
                        approvalId,
                        ctx.Kind,
                        $"{ctx.Summary} ({evaluation.Reason})",
                        ApprovalOutcomeStatus.Declined));
                    return (false, "Approval judge declined: " + evaluation.Reason);
                }

                promptSummary = $"{ctx.Summary}\n[辅助审批] {evaluation.Reason}";
            }
        }

        await _emit(new ApprovalRequestedEvent(
            _request.ThreadId,
            _request.TurnId,
            approvalId,
            approvalId,
            ctx.Kind,
            promptSummary));

        var decision = await _approvals.WaitAsync(_request.ThreadId, ctx.Kind, approvalId, _cancellationToken);
        await _emit(new ApprovalResolvedEvent(_request.ThreadId, _request.TurnId, approvalId, decision));
        return (decision != ApprovalDecision.Decline, null);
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
        "blocked" => PlanStepStatus.Blocked,
        "failed" => PlanStepStatus.Failed,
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

    internal static void TryKill(System.Diagnostics.Process process)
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
