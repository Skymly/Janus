using System.ComponentModel;
using System.Text.Json;

namespace Janus.Runtime;

public sealed partial class WorkspaceTools
{
    private static readonly JsonSerializerOptions SubagentJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    [Description("Spawn a controlled subagent with an isolated context window to run a focused subtask in parallel. Roles: 'explorer' (read-only research), 'worker' (implementation within parent permissions), 'verifier' (verification/testing).")]
    public async Task<string> SpawnSubagentAsync(
        string role,
        string prompt,
        string? taskId = null,
        string? workMode = null,
        string? modelTier = null)
    {
        if (_request.Subagents is null)
        {
            _toolOutcome = ToolOutcome.Skipped;
            return "Subagent orchestration is unavailable in this environment.";
        }

        if (string.IsNullOrWhiteSpace(prompt))
        {
            _toolOutcome = ToolOutcome.Failed;
            return "Subagent prompt cannot be empty.";
        }

        var normalizedRole = string.IsNullOrWhiteSpace(role) ? "explorer" : role.Trim().ToLowerInvariant();
        var itemId = "subagent:" + Guid.NewGuid().ToString("N");
        var argsJson = JsonSerializer.Serialize(new { role = normalizedRole, taskId, workMode, modelTier, prompt = Truncate(prompt, 400) }, SubagentJson);
        try
        {
            var status = await _request.Subagents.SpawnAsync(
                new SubagentSpec(normalizedRole, prompt, taskId, workMode, modelTier),
                _cancellationToken).ConfigureAwait(false);
            var summary = $"Spawned {status.Role} ({status.SubagentId})" + (string.IsNullOrWhiteSpace(status.TaskId) ? "" : $" for task {status.TaskId}");
            await _emit(new ToolCallEvent(
                _request.ThreadId, _request.TurnId, itemId, "subagent", "SpawnSubagent", argsJson,
                CommandExecutionStatus.Completed, summary)).ConfigureAwait(false);
            return JsonSerializer.Serialize(status, SubagentJson);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _toolOutcome = ToolOutcome.Failed;
            await _emit(new ToolCallEvent(
                _request.ThreadId, _request.TurnId, itemId, "subagent", "SpawnSubagent", argsJson,
                CommandExecutionStatus.Failed, ex.Message)).ConfigureAwait(false);
            return "Error spawning subagent: " + ex.Message;
        }
    }

    [Description("Wait for one or more spawned subagents to finish and retrieve their final result summaries.")]
    public async Task<string> WaitSubagentsAsync(string[] subagentIds, int? timeoutMs = null)
    {
        if (_request.Subagents is null)
        {
            _toolOutcome = ToolOutcome.Skipped;
            return "Subagent orchestration is unavailable in this environment.";
        }

        if (subagentIds is null || subagentIds.Length == 0)
        {
            _toolOutcome = ToolOutcome.Failed;
            return "Provide at least one subagentId to wait for.";
        }

        var itemId = "subagent:" + Guid.NewGuid().ToString("N");
        var argsJson = JsonSerializer.Serialize(new { subagentIds, timeoutMs }, SubagentJson);
        try
        {
            var statuses = await _request.Subagents.WaitAsync(subagentIds, timeoutMs, _cancellationToken).ConfigureAwait(false);
            var summary = string.Join("; ", statuses.Select(s => $"{s.Role}({s.SubagentId}): {s.State}"));
            var anyFailed = statuses.Any(s => s.State is "failed" or "aborted");
            await _emit(new ToolCallEvent(
                _request.ThreadId, _request.TurnId, itemId, "subagent", "WaitSubagents", argsJson,
                anyFailed ? CommandExecutionStatus.Failed : CommandExecutionStatus.Completed, summary)).ConfigureAwait(false);
            return JsonSerializer.Serialize(statuses, SubagentJson);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _toolOutcome = ToolOutcome.Failed;
            await _emit(new ToolCallEvent(
                _request.ThreadId, _request.TurnId, itemId, "subagent", "WaitSubagents", argsJson,
                CommandExecutionStatus.Failed, ex.Message)).ConfigureAwait(false);
            return "Error waiting for subagents: " + ex.Message;
        }
    }

    [Description("Send a steer message to an active subagent to refine or redirect its work.")]
    public async Task<string> MessageSubagentAsync(string subagentId, string message)
    {
        if (_request.Subagents is null)
        {
            _toolOutcome = ToolOutcome.Skipped;
            return "Subagent orchestration is unavailable in this environment.";
        }

        if (string.IsNullOrWhiteSpace(subagentId) || string.IsNullOrWhiteSpace(message))
        {
            _toolOutcome = ToolOutcome.Failed;
            return "subagentId and message are required.";
        }

        var itemId = "subagent:" + Guid.NewGuid().ToString("N");
        var argsJson = JsonSerializer.Serialize(new { subagentId, message = Truncate(message, 300) }, SubagentJson);
        try
        {
            var status = await _request.Subagents.SteerAsync(subagentId.Trim(), message, _cancellationToken).ConfigureAwait(false);
            await _emit(new ToolCallEvent(
                _request.ThreadId, _request.TurnId, itemId, "subagent", "MessageSubagent", argsJson,
                CommandExecutionStatus.Completed, $"Steered {status.Role} ({status.SubagentId})")).ConfigureAwait(false);
            return JsonSerializer.Serialize(status, SubagentJson);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _toolOutcome = ToolOutcome.Failed;
            await _emit(new ToolCallEvent(
                _request.ThreadId, _request.TurnId, itemId, "subagent", "MessageSubagent", argsJson,
                CommandExecutionStatus.Failed, ex.Message)).ConfigureAwait(false);
            return "Error messaging subagent: " + ex.Message;
        }
    }

    [Description("Cancel a running subagent and terminate any active child processes.")]
    public async Task<string> CancelSubagentAsync(string subagentId)
    {
        if (_request.Subagents is null)
        {
            _toolOutcome = ToolOutcome.Skipped;
            return "Subagent orchestration is unavailable in this environment.";
        }

        if (string.IsNullOrWhiteSpace(subagentId))
        {
            _toolOutcome = ToolOutcome.Failed;
            return "subagentId is required.";
        }

        var itemId = "subagent:" + Guid.NewGuid().ToString("N");
        var argsJson = JsonSerializer.Serialize(new { subagentId }, SubagentJson);
        try
        {
            await _request.Subagents.CancelAsync(subagentId.Trim(), _cancellationToken).ConfigureAwait(false);
            await _emit(new ToolCallEvent(
                _request.ThreadId, _request.TurnId, itemId, "subagent", "CancelSubagent", argsJson,
                CommandExecutionStatus.Completed, $"Cancelled {subagentId.Trim()}")).ConfigureAwait(false);
            return JsonSerializer.Serialize(new { subagentId = subagentId.Trim(), status = "cancelled" }, SubagentJson);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _toolOutcome = ToolOutcome.Failed;
            await _emit(new ToolCallEvent(
                _request.ThreadId, _request.TurnId, itemId, "subagent", "CancelSubagent", argsJson,
                CommandExecutionStatus.Failed, ex.Message)).ConfigureAwait(false);
            return "Error cancelling subagent: " + ex.Message;
        }
    }
}
