using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Janus.Runtime;

internal sealed class StallDetector(int repeatFailureThreshold, int readOnlyStallThreshold = 6, int maxNudges = 3)
{
    private static readonly HashSet<string> ReadOnlyToolNames = new(StringComparer.Ordinal)
    {
        "ReadFile", "ReadCommandOutput", "ProbeEnvironment",
        "ValidateSvg", "ViewImage", "GetImageInfo", "RenderSvg", "PreviewArtifact",
        "ListDir",
        "Glob",
        "Grep",
        "TaskList",
        "ListSubagents",
        "LoadSkill",
        "ReadSkillResource",
        "ReadMemory",
        "SearchMemory",
        "LoadPathRules"
    };

    private string? _lastFailureSignature;
    private int _consecutiveSameFailure;
    private int _consecutiveReadOnlyIterations;
    private int _nudgesIssued;
    private string? _pausedCall;
    private string? _previousScan;
    private long _pausedAt;
    private readonly Dictionary<string,int> _diagnostics = [];

    internal void ResetPause()
    {
        _pausedCall = _previousScan = _lastFailureSignature = null;
        _consecutiveSameFailure = 0;
        _diagnostics.Clear();
        _consecutiveReadOnlyIterations=0;
    }

    // A pause applies only to the next identical single-tool requests.
    // Never drop part of a batch, cache an apparent success, or relaunch on a timer.
    internal bool Paused(FunctionCallContent[] calls, TimeProvider clock)
    {
        if (_pausedCall == null) return false;
        if (calls.Length == 1 && _pausedCall == Signature(calls[0]) &&
            clock.GetElapsedTime(_pausedAt) < TimeSpan.FromSeconds(15)) return true;
        ResetPause();
        return false;
    }

    internal string? RecordIteration(FunctionCallContent[] calls, object?[] results, CommandExecutionStatus[] statuses, TimeProvider clock)
    {
        // A dispatched batch (including an edit) ends any previous single-call pause.
        if (_pausedCall != null) ResetPause();
        if (repeatFailureThreshold <= 0 || calls.Length == 0 || _nudgesIssued >= maxNudges)
        {
            return null;
        }

        var scan = calls is [{ Name: "Glob" or "ListDir" or "Grep" or "ProbeEnvironment" }]
            ? Signature(calls[0]) + "|" + results[0] : null;
        if (scan != null && scan == _previousScan)
        {
            _pausedCall = Signature(calls[0]);
            _pausedAt = clock.GetTimestamp();
            _nudgesIssued++;
            _previousScan = null;
            return "[Loop Guard] Unchanged exploration result twice. Narrow the path or pattern, or use existing results.";
        }
        _previousScan = scan;
        var allReadOnly = true;
        var failedSignature = (string?)null;
        var failedTool = (string?)null;
        var recurring = false;
        HashSet<string>? observed = null;

        for (var i = 0; i < calls.Length; i++)
        {
            var call = calls[i];
            if (!ReadOnlyToolNames.Contains(call.Name))
            {
                allReadOnly = false;
            }

            var resultText = results[i]?.ToString() ?? string.Empty;
            if (call.Name is "RunCommand" or "RunProcess" or "RunScript" or "RunAvaloniaCheck" or "RunTurnFile")
            {
                // A different wrapper or target can hit the same blocker. Count at most once
                // per batch: parallel calls cannot have acted on one another's diagnostics.
                if (statuses[i] == CommandExecutionStatus.Failed &&
                    CommandReports.FailureKey(resultText) is { } error && (observed ??= []).Add(error))
                {
                    var count = _diagnostics.GetValueOrDefault(error) + 1;
                    _diagnostics[error] = count;
                    recurring |= count % repeatFailureThreshold == 0;
                }
            }
            if (statuses[i] is CommandExecutionStatus.Failed or CommandExecutionStatus.Declined or CommandExecutionStatus.Unknown)
            {
                failedTool = call.Name;
                failedSignature = CheckResult.ProbeId(Signature(call) + "|" + statuses[i],resultText);
            }
        }

        if (failedSignature is not null)
        {
            if (string.Equals(failedSignature, _lastFailureSignature, StringComparison.Ordinal))
            {
                _consecutiveSameFailure++;
            }
            else
            {
                _lastFailureSignature = failedSignature;
                _consecutiveSameFailure = 1;
            }

            if (_consecutiveSameFailure >= repeatFailureThreshold)
            {
                _nudgesIssued++;
                _consecutiveSameFailure = 0;
                _lastFailureSignature = null;
                if (calls is [{ Name: "RunCommand" or "RunProcess" or "VerifyNativeWindow" or "RunTurnFile" or "RunScript" or "RunAvaloniaCheck" or "CaptureAvalonia" }])
                {
                    _pausedCall = Signature(calls[0]);
                    _pausedAt = clock.GetTimestamp();
                }
                return recurring ? Reconsider : $"[Loop Guard] Tool '{failedTool}' failed {repeatFailureThreshold} times consecutively with the same error. " +
                       "Do not repeat the identical call. Inspect the root cause, adjust your approach, or mark the affected task as 'blocked' via TaskUpdate and explain clearly.";
            }
        }
        else
        {
            _lastFailureSignature = null;
            _consecutiveSameFailure = 0;
        }

        // The same diagnostic across intervening edits is a reason to
        // reconsider assumptions, not a reason to prevent a new execution.
        if (recurring)
        {
            _nudgesIssued++;
            return Reconsider;
        }
        if (allReadOnly)
        {
            _consecutiveReadOnlyIterations++;
            if (readOnlyStallThreshold > 0 && _consecutiveReadOnlyIterations >= readOnlyStallThreshold)
            {
                _nudgesIssued++;
                _consecutiveReadOnlyIterations = 0;
                return $"[Loop Guard] You have executed {readOnlyStallThreshold} consecutive read-only exploration iterations without making edits, running commands, or updating the Task Board. " +
                       "Synthesize what you have learned and move to the next concrete action (or update task statuses).";
            }
        }
        else
        {
            _consecutiveReadOnlyIterations = 0;
        }

        return null;
    }

    private const string Reconsider = "[Loop Guard] The same diagnostic keeps recurring. Stop retrying equivalent commands. " +
        "Use one minimal probe outside the failing target, changing one variable. Check the target, configuration, actual inputs and executed artifact against the first error. " +
        "If there is no new evidence, mark the task blocked and report the limitation. Do not assume unmentioned files compiled.";

    internal static string Signature(FunctionCallContent call)
    {
        var args = call.Arguments;
        if (args is null || args.Count == 0) return call.Name;
        try
        {
            var ordered = args.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToDictionary(kv => kv.Key, kv => kv.Value);
            return CheckResult.ProbeId(call.Name,JsonSerializer.Serialize(ordered));
        }
        catch
        {
            return Guid.NewGuid().ToString("N");
        }
    }

}

internal static class CompletionGate
{
    internal static string? CheckVerification(VerificationLedger checks, int attempts, int limit) =>
        attempts < limit && checks.TakeVerificationReminder() is { } cases
            ? $"[Verification Check] {cases}. Address the first actual diagnostic. Only fix the manifest if reported invalid (counts, stdout vs stderr). Preserve the original probe for product fixes. For a faulty test use the offered baseline. Retest after changes only; do not repeat side effects. If blocked, mark the task blocked, identify what remains untested and keep links and launch instructions. Do not claim completion or rule out code defects."
            : null;

    internal static string? CheckOpenTasks(
        IReadOnlyList<PlanStepState> tasks,
        bool allowWriteMode,
        bool structuredTasksActive,
        int nudgesUsed,
        int maxNudges,
        bool scopeChanged = false)
    {
        if (allowWriteMode && scopeChanged && nudgesUsed == 0 && maxNudges > 0)
        {
            return "[Scope Check] The local plan replaced unfinished work. Compare actual results with the original user request and subsequent corrections. Verify remaining deliverables or explicitly report gaps and blockers. Do not repeat side effects.";
        }

        if (!allowWriteMode || !structuredTasksActive || nudgesUsed >= maxNudges || tasks.Count == 0)
        {
            return null;
        }

        var open = new List<PlanStepState>();
        foreach (var eval in TaskBoardGraph.Evaluate(tasks))
        {
            if (eval.State is TaskSchedulingState.InProgress or TaskSchedulingState.Ready)
            {
                open.Add(eval.Step);
            }
        }

        if (open.Count == 0)
        {
            return null;
        }

        var sb = new StringBuilder();
        sb.AppendLine("[Task Board Check] The following tasks on your Task Board are still open:");
        foreach (var task in open.Take(8))
        {
            var status = task.Status == PlanStepStatus.InProgress ? "in_progress" : "pending";
            sb.Append("- [").Append(status).Append("] ").Append(task.Id).Append(": ").AppendLine(task.Label);
        }

        sb.Append("Continue working through the remaining tasks, or call TaskUpdate to mark each task completed/blocked/failed before providing your final summary.");
        return sb.ToString();
    }
}
