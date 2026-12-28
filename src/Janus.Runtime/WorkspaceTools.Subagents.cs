using System.ComponentModel;
using System.Text.Json;

namespace Janus.Runtime;

public sealed record SubagentSpawnItem(
    [property: Description("Subagent role: 'researcher' or 'explorer' (read-only research), 'verifier' (verification/testing), or 'worker' (implementation within parent permissions).")]
    string Role,
    [property: Description("Focused, self-contained instructions for this subagent.")]
    string Prompt,
    [property: Description("Optional Task Board task ID (e.g. 't1') to link progress and output summaries.")]
    string? TaskId = null,
    [property: Description("Optional workMode cap ('ask', 'plan', or 'code'). Never escalates above parent permissions.")]
    string? WorkMode = null,
    [property: Description("Optional modelTier ('fast' or null to inherit parent model).")]
    string? ModelTier = null,
    [property: Description("Optional workspace-relative files or folders this subagent is allowed to modify. Ignored for read-only roles.")]
    string[]? WritablePaths = null);

public sealed partial class WorkspaceTools
{
    private static readonly JsonSerializerOptions SubagentJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    [Description("Spawn a controlled subagent with an isolated context window to run a focused subtask in parallel. Roles: 'researcher' or 'explorer' (read-only research), 'verifier' (verification/testing), 'worker' (implementation within parent permissions and optional writablePaths).")]
    public async Task<string> SpawnSubagentAsync(
        string role,
        string prompt,
        string? taskId = null,
        string? workMode = null,
        string? modelTier = null,
        string[]? writablePaths = null)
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

        var normalizedRole = NormalizeSubagentRole(role);
        var cleanPaths = CleanWritablePaths(writablePaths);
        var itemId = "subagent:" + Guid.NewGuid().ToString("N");
        var argsJson = JsonSerializer.Serialize(
            new { role = normalizedRole, taskId, workMode, modelTier, writablePaths = cleanPaths, prompt = Truncate(prompt, 400) },
            SubagentJson);
        try
        {
            var status = await _request.Subagents.SpawnAsync(
                new SubagentSpec(normalizedRole, prompt, taskId, workMode, modelTier, cleanPaths),
                _cancellationToken).ConfigureAwait(false);
            await LinkSubagentsToTaskBoardAsync([status]).ConfigureAwait(false);
            var summary = $"Spawned {status.Role} ({status.SubagentId}, {status.State})"
                + (string.IsNullOrWhiteSpace(status.TaskId) ? "" : $" for task {status.TaskId}");
            await EmitToolCallAsync(new ToolCallEvent(
                _request.SessionId, _request.TurnId, itemId, "subagent", "SpawnSubagent", argsJson,
                CommandExecutionStatus.Completed, summary)).ConfigureAwait(false);
            return JsonSerializer.Serialize(status, SubagentJson);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _toolOutcome = ToolOutcome.Failed;
            await EmitToolCallAsync(new ToolCallEvent(
                _request.SessionId, _request.TurnId, itemId, "subagent", "SpawnSubagent", argsJson,
                CommandExecutionStatus.Failed, ex.Message)).ConfigureAwait(false);
            return "Error spawning subagent: " + ex.Message;
        }
    }

    [Description("Fan out multiple subagents concurrently in one call (e.g. a read-only researcher + a verifier, or workers scoped to disjoint writablePaths). Respects bounded concurrency automatically (excess items queue FIFO). Set wait=true to also wait and return the structured batch summary.")]
    public async Task<string> SpawnSubagentsAsync(
        SubagentSpawnItem[] tasks,
        bool wait = false,
        int? timeoutMs = null)
    {
        if (_request.Subagents is null)
        {
            _toolOutcome = ToolOutcome.Skipped;
            return "Subagent orchestration is unavailable in this environment.";
        }

        if (tasks is null || tasks.Length == 0)
        {
            _toolOutcome = ToolOutcome.Failed;
            return "Provide at least one task in tasks to spawn subagents.";
        }

        var specs = new List<SubagentSpec>(tasks.Length);
        for (var i = 0; i < tasks.Length; i++)
        {
            var item = tasks[i];
            if (item is null || string.IsNullOrWhiteSpace(item.Prompt))
            {
                _toolOutcome = ToolOutcome.Failed;
                return $"Subagent task at index {i} has an empty prompt.";
            }

            specs.Add(new SubagentSpec(
                NormalizeSubagentRole(item.Role),
                item.Prompt,
                item.TaskId,
                item.WorkMode,
                item.ModelTier,
                CleanWritablePaths(item.WritablePaths)));
        }

        var warnings = DetectWritablePathOverlaps(_request.Workspace, specs);
        var itemId = "subagent:" + Guid.NewGuid().ToString("N");
        var argsJson = JsonSerializer.Serialize(new
        {
            count = specs.Count,
            wait,
            timeoutMs,
            tasks = specs.Select(s => new { role = s.Role, taskId = s.TaskId, workMode = s.WorkMode, writablePaths = s.WritablePaths, prompt = Truncate(s.Prompt, 180) })
        }, SubagentJson);

        try
        {
            var spawned = await _request.Subagents.SpawnBatchAsync(specs, _cancellationToken).ConfigureAwait(false);
            await LinkSubagentsToTaskBoardAsync(spawned).ConfigureAwait(false);

            SubagentBatchSummary? batch = null;
            if (wait && spawned.Count > 0)
            {
                var ids = spawned.Select(s => s.SubagentId).ToArray();
                batch = await _request.Subagents.WaitBatchAsync(ids, timeoutMs, waitForAll: true, _cancellationToken).ConfigureAwait(false);
                await RecordSubagentOutcomesToTaskBoardAsync(batch.Results).ConfigureAwait(false);
            }

            var runningCount = spawned.Count(s => s.State == "running");
            var queuedCount = spawned.Count(s => s.State is "queued" or "pending");
            var summary = batch is not null
                ? $"Fan-out {spawned.Count} subagents -> {batch.Counts.Completed}/{batch.Counts.Total} completed"
                : $"Fan-out {spawned.Count} subagents ({runningCount} running, {queuedCount} queued, maxConcurrency={_request.Subagents.MaxConcurrency})";
            var anyFailed = batch is not null && (batch.Counts.Failed > 0 || batch.Counts.Aborted > 0);
            await EmitToolCallAsync(new ToolCallEvent(
                _request.SessionId, _request.TurnId, itemId, "subagent", "SpawnSubagents", argsJson,
                anyFailed ? CommandExecutionStatus.Failed : CommandExecutionStatus.Completed, summary)).ConfigureAwait(false);

            return JsonSerializer.Serialize(new
            {
                maxConcurrency = _request.Subagents.MaxConcurrency,
                runningCount,
                queuedCount,
                warnings = warnings.Count > 0 ? warnings : null,
                spawned,
                batch
            }, SubagentJson);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _toolOutcome = ToolOutcome.Failed;
            await EmitToolCallAsync(new ToolCallEvent(
                _request.SessionId, _request.TurnId, itemId, "subagent", "SpawnSubagents", argsJson,
                CommandExecutionStatus.Failed, ex.Message)).ConfigureAwait(false);
            return "Error spawning subagents: " + ex.Message;
        }
    }

    [Description("Wait for spawned subagents to finish and retrieve a structured batch summary. Omit subagentIds to wait for all subagents spawned in this turn. waitMode accepts 'all' (default) or 'any'.")]
    public async Task<string> WaitSubagentsAsync(
        string[]? subagentIds = null,
        int? timeoutMs = null,
        string? waitMode = null)
    {
        if (_request.Subagents is null)
        {
            _toolOutcome = ToolOutcome.Skipped;
            return "Subagent orchestration is unavailable in this environment.";
        }

        var waitForAll = !string.Equals(waitMode?.Trim(), "any", StringComparison.OrdinalIgnoreCase);
        var itemId = "subagent:" + Guid.NewGuid().ToString("N");
        var argsJson = JsonSerializer.Serialize(new { subagentIds, timeoutMs, waitMode = waitForAll ? "all" : "any" }, SubagentJson);
        try
        {
            var batch = await _request.Subagents.WaitBatchAsync(subagentIds, timeoutMs, waitForAll, _cancellationToken).ConfigureAwait(false);
            await RecordSubagentOutcomesToTaskBoardAsync(batch.Results).ConfigureAwait(false);
            var detail = string.Join("; ", batch.Results.Select(s => $"{s.Role}({s.SubagentId}): {s.State}"));
            var summary = batch.Results.Count == 0
                ? "No subagents to wait for."
                : $"{batch.Counts.Completed}/{batch.Counts.Total} completed"
                  + (batch.TimedOut ? " (timed out)" : string.Empty)
                  + " · " + detail;
            var anyFailed = batch.Counts.Failed > 0 || batch.Counts.Aborted > 0;
            await EmitToolCallAsync(new ToolCallEvent(
                _request.SessionId, _request.TurnId, itemId, "subagent", "WaitSubagents", argsJson,
                anyFailed ? CommandExecutionStatus.Failed : CommandExecutionStatus.Completed, summary)).ConfigureAwait(false);
            return JsonSerializer.Serialize(batch, SubagentJson);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _toolOutcome = ToolOutcome.Failed;
            await EmitToolCallAsync(new ToolCallEvent(
                _request.SessionId, _request.TurnId, itemId, "subagent", "WaitSubagents", argsJson,
                CommandExecutionStatus.Failed, ex.Message)).ConfigureAwait(false);
            return "Error waiting for subagents: " + ex.Message;
        }
    }

    [Description("List all subagents spawned during the current turn along with their live status, step count, and latest summary.")]
    public async Task<string> ListSubagentsAsync()
    {
        if (_request.Subagents is null)
        {
            _toolOutcome = ToolOutcome.Skipped;
            return "Subagent orchestration is unavailable in this environment.";
        }

        var list = await _request.Subagents.ListAsync(_cancellationToken).ConfigureAwait(false);
        var batch = SubagentBatchSummary.FromStatuses(list, timedOut: false, _request.Subagents.MaxConcurrency);
        return JsonSerializer.Serialize(batch, SubagentJson);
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
            await EmitToolCallAsync(new ToolCallEvent(
                _request.SessionId, _request.TurnId, itemId, "subagent", "MessageSubagent", argsJson,
                CommandExecutionStatus.Completed, $"Steered {status.Role} ({status.SubagentId})")).ConfigureAwait(false);
            return JsonSerializer.Serialize(status, SubagentJson);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _toolOutcome = ToolOutcome.Failed;
            await EmitToolCallAsync(new ToolCallEvent(
                _request.SessionId, _request.TurnId, itemId, "subagent", "MessageSubagent", argsJson,
                CommandExecutionStatus.Failed, ex.Message)).ConfigureAwait(false);
            return "Error messaging subagent: " + ex.Message;
        }
    }

    [Description("Cancel a running or queued subagent and terminate any active child processes.")]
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
            await EmitToolCallAsync(new ToolCallEvent(
                _request.SessionId, _request.TurnId, itemId, "subagent", "CancelSubagent", argsJson,
                CommandExecutionStatus.Completed, $"Cancelled {subagentId.Trim()}")).ConfigureAwait(false);
            return JsonSerializer.Serialize(new { subagentId = subagentId.Trim(), status = "cancelled" }, SubagentJson);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _toolOutcome = ToolOutcome.Failed;
            await EmitToolCallAsync(new ToolCallEvent(
                _request.SessionId, _request.TurnId, itemId, "subagent", "CancelSubagent", argsJson,
                CommandExecutionStatus.Failed, ex.Message)).ConfigureAwait(false);
            return "Error cancelling subagent: " + ex.Message;
        }
    }

    private static string NormalizeSubagentRole(string? role) =>
        string.IsNullOrWhiteSpace(role) ? "explorer" : role.Trim().ToLowerInvariant();

    private static string[]? CleanWritablePaths(string[]? paths)
    {
        if (paths is null || paths.Length == 0)
        {
            return null;
        }

        var clean = paths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim())
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray();
        return clean.Length == 0 ? null : clean;
    }

    private static List<string> DetectWritablePathOverlaps(string workspace, IReadOnlyList<SubagentSpec> specs)
    {
        var warnings = new List<string>();
        if (string.IsNullOrWhiteSpace(workspace) || specs.Count < 2)
        {
            return warnings;
        }

        var scoped = new List<(string Label, IReadOnlyList<string> Paths)>();
        for (var i = 0; i < specs.Count; i++)
        {
            var spec = specs[i];
            if (spec.Role is "explorer" or "researcher" || string.Equals(spec.WorkMode, "ask", StringComparison.OrdinalIgnoreCase) || string.Equals(spec.WorkMode, "plan", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (spec.WritablePaths is not { Count: > 0 })
            {
                continue;
            }

            try
            {
                var canonical = WorkspacePath.NormalizeAllowedPaths(workspace, spec.WritablePaths);
                if (canonical.Count > 0)
                {
                    var label = string.IsNullOrWhiteSpace(spec.TaskId) ? $"{spec.Role}#{i + 1}" : $"{spec.Role}({spec.TaskId})";
                    scoped.Add((label, canonical));
                }
            }
            catch
            {
                // Invalid paths will be rejected by SpawnBatchAsync with an explicit error.
            }
        }

        for (var i = 0; i < scoped.Count; i++)
        {
            for (var j = i + 1; j < scoped.Count; j++)
            {
                var overlaps = false;
                foreach (var a in scoped[i].Paths)
                {
                    foreach (var b in scoped[j].Paths)
                    {
                        if (WorkspacePath.PathsOverlap(a, b))
                        {
                            overlaps = true;
                            break;
                        }
                    }

                    if (overlaps) break;
                }

                if (overlaps)
                {
                    warnings.Add($"Writable paths overlap between {scoped[i].Label} and {scoped[j].Label}; concurrent writes to the same file are serialized by WorkspacePathLock.");
                }
            }
        }

        return warnings;
    }
}
