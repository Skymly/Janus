using System.Diagnostics;
using Janus.Ahp;
using Janus.Runtime;
using AhpThread = Janus.Ahp.Thread;

namespace Janus.Host;

internal sealed class HostSubagentOrchestrator(
    TurnDirector director,
    SemaphoreSlim hostGate,
    string parentThreadId,
    string parentTurnId,
    int parentDepth) : ISubagentOrchestrator
{
    public int MaxConcurrency => director.MaxConcurrentSubagents;

    public async Task<SubagentStatus> SpawnAsync(SubagentSpec spec, CancellationToken cancellationToken)
    {
        await hostGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!director.TrySpawnSubagents(parentThreadId, parentTurnId, parentDepth, [spec], out var statuses, out var error)
                || statuses is null
                || statuses.Count == 0)
            {
                throw new InvalidOperationException(error ?? "Unable to spawn subagent.");
            }

            return statuses[0];
        }
        finally
        {
            hostGate.Release();
        }
    }

    public async Task<IReadOnlyList<SubagentStatus>> SpawnBatchAsync(IReadOnlyList<SubagentSpec> specs, CancellationToken cancellationToken)
    {
        await hostGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!director.TrySpawnSubagents(parentThreadId, parentTurnId, parentDepth, specs, out var statuses, out var error)
                || statuses is null)
            {
                throw new InvalidOperationException(error ?? "Unable to spawn subagents.");
            }

            return statuses;
        }
        finally
        {
            hostGate.Release();
        }
    }

    public async Task<IReadOnlyList<SubagentStatus>> WaitAsync(
        IReadOnlyList<string> subagentIds,
        int? timeoutMs,
        CancellationToken cancellationToken)
    {
        var batch = await WaitBatchAsync(subagentIds, timeoutMs, waitForAll: true, cancellationToken).ConfigureAwait(false);
        return batch.Results;
    }

    public async Task<SubagentBatchSummary> WaitBatchAsync(
        IReadOnlyList<string>? subagentIds,
        int? timeoutMs,
        bool waitForAll,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<string> targetIds;
        List<Task> waitTasks;
        bool anyAlreadyFinished;
        int maxConcurrency;

        await hostGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            maxConcurrency = director.MaxConcurrentSubagents;
            targetIds = subagentIds is { Count: > 0 }
                ? subagentIds
                : director.GetSubagentIds(parentThreadId, parentTurnId);
            waitTasks = director.GetSubagentCompletionTasks(parentThreadId, parentTurnId, targetIds, out anyAlreadyFinished);
        }
        finally
        {
            hostGate.Release();
        }

        var timedOut = false;
        if (waitTasks.Count > 0 && (waitForAll || !anyAlreadyFinished))
        {
            var waitTarget = waitForAll ? Task.WhenAll(waitTasks) : (Task)Task.WhenAny(waitTasks);
            if (timeoutMs is int ms && ms > 0)
            {
                using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                delayCts.CancelAfter(ms);
                try
                {
                    await waitTarget.WaitAsync(delayCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    timedOut = true;
                }
            }
            else
            {
                await waitTarget.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        await hostGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var statuses = targetIds.Count == 0
                ? Array.Empty<SubagentStatus>()
                : director.ReadSubagentStatuses(parentThreadId, parentTurnId, targetIds);
            return SubagentBatchSummary.FromStatuses(statuses, timedOut, maxConcurrency);
        }
        finally
        {
            hostGate.Release();
        }
    }

    public async Task<SubagentStatus> SteerAsync(string subagentId, string message, CancellationToken cancellationToken)
    {
        await hostGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!director.TrySteerSubagent(parentThreadId, parentTurnId, subagentId, message, out var status, out var error) || status is null)
            {
                throw new InvalidOperationException(error ?? "Unable to steer subagent.");
            }

            return status;
        }
        finally
        {
            hostGate.Release();
        }
    }

    public async Task CancelAsync(string subagentId, CancellationToken cancellationToken)
    {
        await hostGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!director.TryCancelSubagent(parentThreadId, parentTurnId, subagentId, out var error))
            {
                throw new InvalidOperationException(error ?? "Unable to cancel subagent.");
            }
        }
        finally
        {
            hostGate.Release();
        }
    }

    public async Task<IReadOnlyList<SubagentStatus>> ListAsync(CancellationToken cancellationToken)
    {
        await hostGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return director.ListSubagents(parentThreadId, parentTurnId);
        }
        finally
        {
            hostGate.Release();
        }
    }

    internal static bool IsReadOnlyRole(string role) =>
        role is "explorer" or "researcher";

    internal static WorkModeDescriptor ResolveChildWorkMode(AhpThread parent, SubagentSpec spec, out string resolvedMode)
    {
        var parentIsCoWork = string.Equals(parent.Mode, "cowork", StringComparison.OrdinalIgnoreCase);
        var parentRank = parentIsCoWork
            ? 2
            : WorkModeRank(WorkModes.Resolve(parent.WorkModeOrNull));

        var role = NormalizeRole(spec.Role);
        var roleRank = IsReadOnlyRole(role) ? 0 : 2;

        var requestedRank = !string.IsNullOrWhiteSpace(spec.WorkMode) && WorkModes.TryResolve(spec.WorkMode, out var explicitMode) && explicitMode is not null
            ? WorkModeRank(explicitMode)
            : roleRank;

        var effectiveRank = Math.Min(parentRank, Math.Min(roleRank, requestedRank));
        if (effectiveRank <= 0)
        {
            // Force coding + Ask so explorer/researcher/read-only subagents can never write or run commands, even under CoWork.
            resolvedMode = "coding";
            return WorkModes.Ask;
        }

        if (effectiveRank == 1)
        {
            resolvedMode = "coding";
            return WorkModes.Plan;
        }

        resolvedMode = parentIsCoWork ? "cowork" : "coding";
        return WorkModes.Code;
    }

    internal static string BuildChildPrompt(SubagentSpec spec, IReadOnlyList<string>? relativeWritablePaths = null)
    {
        var role = NormalizeRole(spec.Role);
        var prefix = role switch
        {
            "researcher" => "[Subagent Role: Researcher (read-only)] Investigate the workspace thoroughly and return a concise, factual report with exact file paths, symbols, and findings. Do not attempt to modify files.\n\n",
            "explorer" => "[Subagent Role: Explorer (read-only)] Inspect the workspace thoroughly and return a concise, factual report with exact file paths and findings. Do not attempt to modify files.\n\n",
            "verifier" => "[Subagent Role: Verifier] Verify the requested behavior, inspect code/tests or run allowed verification commands, and report concrete pass/fail evidence.\n\n",
            _ => "[Subagent Role: Worker] Complete the assigned subtask cleanly within the workspace and summarize what you changed and verified.\n\n"
        };

        var scopeNotice = !IsReadOnlyRole(role) && relativeWritablePaths is { Count: > 0 }
            ? $"[Allowed Write Paths] You may only create or modify files inside: {string.Join(", ", relativeWritablePaths)}. Do not edit files outside this scope.\n\n"
            : string.Empty;

        return prefix + scopeNotice + spec.Prompt.Trim();
    }

    internal static string NormalizeRole(string? role) =>
        string.IsNullOrWhiteSpace(role) ? "explorer" : role.Trim().ToLowerInvariant();

    internal static SubagentStatus ProjectStatus(
        AhpThread? thread,
        string fallbackId,
        string fallbackRole,
        string? fallbackTaskId,
        Stopwatch? watch,
        bool started = true,
        bool cancelledBeforeStart = false,
        int? queuePosition = null,
        IReadOnlyList<string>? relativeWritablePaths = null)
    {
        var paths = relativeWritablePaths is { Count: > 0 } ? relativeWritablePaths : null;
        if (cancelledBeforeStart)
        {
            return new SubagentStatus(fallbackId, fallbackRole, fallbackTaskId, "aborted", "Cancelled before start.", 0, 0, paths);
        }

        if (!started)
        {
            var note = queuePosition is int pos ? $"Queued (position {pos}) waiting for a concurrency slot." : "Queued waiting for a concurrency slot.";
            return new SubagentStatus(fallbackId, fallbackRole, fallbackTaskId, "queued", note, 0, 0, paths, queuePosition);
        }

        if (thread is null)
        {
            return new SubagentStatus(fallbackId, fallbackRole, fallbackTaskId, "unknown", null, 0, watch?.ElapsedMilliseconds ?? 0, paths);
        }

        var parentRef = thread.ParentOrNull;
        var role = parentRef?.Role ?? fallbackRole;
        var taskId = parentRef?.TaskIdOrNull ?? fallbackTaskId;
        var latestTurn = thread.Turns.Length > 0 ? thread.Turns[^1] : null;
        var state = latestTurn is null
            ? "queued"
            : latestTurn.Status.IsInProgress ? "running"
            : latestTurn.Status.IsCompleted ? "completed"
            : latestTurn.Status.IsFailed ? "failed"
            : "aborted";

        string? summary = null;
        if (latestTurn is not null)
        {
            for (var i = latestTurn.Items.Length - 1; i >= 0; i--)
            {
                if (latestTurn.Items[i] is Item.AgentMessage msg && !string.IsNullOrWhiteSpace(msg.text))
                {
                    summary = msg.text.Length > 2000 ? msg.text[..2000] + "..." : msg.text;
                    break;
                }
            }

            if (summary is null && !string.IsNullOrWhiteSpace(latestTurn.ErrorOrNull))
            {
                summary = latestTurn.ErrorOrNull;
            }

            if (summary is null && latestTurn.Status.IsInProgress)
            {
                summary = SummarizeLiveProgress(latestTurn);
            }
        }

        var steps = latestTurn?.UsageOrNull?.Iterations ?? 0;
        var elapsed = latestTurn?.UsageOrNull?.ElapsedMs ?? watch?.ElapsedMilliseconds ?? 0;
        return new SubagentStatus(thread.Id, role, taskId, state, summary, steps, elapsed, paths);
    }

    private static string? SummarizeLiveProgress(Turn turn)
    {
        for (var i = turn.Items.Length - 1; i >= 0; i--)
        {
            switch (turn.Items[i])
            {
                case Item.Approval approval when approval.status.IsPending:
                    return $"Waiting for approval: {approval.summary}";
                case Item.CommandExecution cmd:
                    return cmd.status.IsRunning ? $"Running command: {cmd.command}" : $"Ran command: {cmd.command}";
                case Item.FileChange file:
                    return $"Updated file: {file.path}";
                case Item.ToolCall tool:
                    return $"Called tool: {tool.server}/{tool.name}";
                case Item.Reasoning:
                    return "Analyzing...";
            }
        }

        return null;
    }

    private static int WorkModeRank(WorkModeDescriptor mode) =>
        mode.Id.ToLowerInvariant() switch
        {
            "ask" => 0,
            "plan" => 1,
            _ => 2
        };
}
