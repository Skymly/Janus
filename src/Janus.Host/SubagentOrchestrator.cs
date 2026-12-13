using System.Diagnostics;
using Janus.Ahp;
using Janus.Runtime;
using Microsoft.FSharp.Core;
using AhpThread = Janus.Ahp.Thread;

namespace Janus.Host;

internal sealed class HostSubagentOrchestrator(
    TurnDirector director,
    SemaphoreSlim hostGate,
    string parentThreadId,
    string parentTurnId,
    int parentDepth) : ISubagentOrchestrator
{
    public async Task<SubagentStatus> SpawnAsync(SubagentSpec spec, CancellationToken cancellationToken)
    {
        await hostGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!director.TrySpawnSubagent(parentThreadId, parentTurnId, parentDepth, spec, out var status, out var error) || status is null)
            {
                throw new InvalidOperationException(error ?? "Unable to spawn subagent.");
            }

            return status;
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
        List<Task> waitTasks;
        await hostGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            waitTasks = director.GetSubagentCompletionTasks(parentThreadId, parentTurnId, subagentIds);
        }
        finally
        {
            hostGate.Release();
        }

        if (waitTasks.Count > 0)
        {
            var all = Task.WhenAll(waitTasks);
            if (timeoutMs is int ms && ms > 0)
            {
                using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                delayCts.CancelAfter(ms);
                try
                {
                    await all.WaitAsync(delayCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    // Return current snapshot statuses on timeout so parent can inspect or cancel.
                }
            }
            else
            {
                await all.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        await hostGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return director.ReadSubagentStatuses(parentThreadId, parentTurnId, subagentIds);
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

    internal static WorkModeDescriptor ResolveChildWorkMode(AhpThread parent, SubagentSpec spec, out string resolvedMode)
    {
        var parentIsCoWork = string.Equals(parent.Mode, "cowork", StringComparison.OrdinalIgnoreCase);
        var parentRank = parentIsCoWork
            ? 2
            : WorkModeRank(WorkModes.Resolve(parent.WorkModeOrNull));

        var role = NormalizeRole(spec.Role);
        var roleRank = role switch
        {
            "explorer" => 0,
            _ => 2
        };

        var requestedRank = !string.IsNullOrWhiteSpace(spec.WorkMode) && WorkModes.TryResolve(spec.WorkMode, out var explicitMode) && explicitMode is not null
            ? WorkModeRank(explicitMode)
            : roleRank;

        var effectiveRank = Math.Min(parentRank, Math.Min(roleRank, requestedRank));
        if (effectiveRank <= 0)
        {
            // Force coding + Ask so explorer/read-only subagents can never write or run commands, even under CoWork.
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

    internal static string BuildChildPrompt(SubagentSpec spec)
    {
        var role = NormalizeRole(spec.Role);
        var prefix = role switch
        {
            "explorer" => "[Subagent Role: Explorer (read-only)] Inspect the workspace thoroughly and return a concise, factual report with exact file paths and findings. Do not attempt to modify files.\n\n",
            "verifier" => "[Subagent Role: Verifier] Verify the requested changes, inspect code/tests or run allowed verification commands, and report concrete pass/fail evidence.\n\n",
            _ => "[Subagent Role: Worker] Complete the assigned subtask cleanly within the workspace and summarize what you changed and verified.\n\n"
        };
        return prefix + spec.Prompt.Trim();
    }

    internal static string NormalizeRole(string? role) =>
        string.IsNullOrWhiteSpace(role) ? "explorer" : role.Trim().ToLowerInvariant();

    internal static SubagentStatus ProjectStatus(AhpThread? thread, string fallbackId, string fallbackRole, string? fallbackTaskId, Stopwatch? watch)
    {
        if (thread is null)
        {
            return new SubagentStatus(fallbackId, fallbackRole, fallbackTaskId, "unknown", null, 0, watch?.ElapsedMilliseconds ?? 0);
        }

        var parentRef = thread.ParentOrNull;
        var role = parentRef?.Role ?? fallbackRole;
        var taskId = parentRef?.TaskIdOrNull ?? fallbackTaskId;
        var latestTurn = thread.Turns.Length > 0 ? thread.Turns[^1] : null;
        var state = latestTurn is null
            ? "pending"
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
        }

        var steps = latestTurn?.UsageOrNull?.Iterations ?? 0;
        var elapsed = latestTurn?.UsageOrNull?.ElapsedMs ?? watch?.ElapsedMilliseconds ?? 0;
        return new SubagentStatus(thread.Id, role, taskId, state, summary, steps, elapsed);
    }

    private static int WorkModeRank(WorkModeDescriptor mode) =>
        mode.Id.ToLowerInvariant() switch
        {
            "ask" => 0,
            "plan" => 1,
            _ => 2
        };
}
