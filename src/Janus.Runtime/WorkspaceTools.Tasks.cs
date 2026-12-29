using System.ComponentModel;
using System.Text;
using System.Text.Json;

namespace Janus.Runtime;

internal enum TaskSchedulingState
{
    Completed,
    InProgress,
    Ready,
    WaitingOnDependencies,
    BlockedByDependency,
    Blocked,
    Failed
}

internal sealed record TaskEvaluation(
    PlanStepState Step,
    TaskSchedulingState State,
    IReadOnlyList<string> UnmetDependencies,
    IReadOnlyList<string> BlockedDependencies);

internal static class TaskBoardGraph
{
    internal static IReadOnlyList<TaskEvaluation> Evaluate(IReadOnlyList<PlanStepState> steps)
    {
        if (steps.Count == 0)
        {
            return [];
        }

        var byId = new Dictionary<string, PlanStepState>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in steps)
        {
            byId[step.Id] = step;
        }

        var evaluations = new List<TaskEvaluation>(steps.Count);
        foreach (var step in steps)
        {
            switch (step.Status)
            {
                case PlanStepStatus.Completed:
                    evaluations.Add(new TaskEvaluation(step, TaskSchedulingState.Completed, [], []));
                    break;
                case PlanStepStatus.InProgress:
                    evaluations.Add(new TaskEvaluation(step, TaskSchedulingState.InProgress, [], []));
                    break;
                case PlanStepStatus.Blocked:
                    evaluations.Add(new TaskEvaluation(step, TaskSchedulingState.Blocked, [], []));
                    break;
                case PlanStepStatus.Failed:
                    evaluations.Add(new TaskEvaluation(step, TaskSchedulingState.Failed, [], []));
                    break;
                default:
                    var deps = step.BlockedBy;
                    if (deps is null || deps.Count == 0)
                    {
                        evaluations.Add(new TaskEvaluation(step, TaskSchedulingState.Ready, [], []));
                        break;
                    }

                    var unmet = new List<string>();
                    var blockedDeps = new List<string>();
                    foreach (var dep in deps)
                    {
                        if (string.Equals(dep, step.Id, StringComparison.OrdinalIgnoreCase))
                        {
                            unmet.Add(dep);
                            blockedDeps.Add(dep);
                            continue;
                        }

                        if (!byId.TryGetValue(dep, out var target))
                        {
                            unmet.Add(dep);
                            continue;
                        }

                        if (target.Status == PlanStepStatus.Completed)
                        {
                            continue;
                        }

                        unmet.Add(dep);
                        if (target.Status is PlanStepStatus.Failed or PlanStepStatus.Blocked)
                        {
                            blockedDeps.Add(dep);
                        }
                    }

                    if (blockedDeps.Count > 0)
                    {
                        evaluations.Add(new TaskEvaluation(step, TaskSchedulingState.BlockedByDependency, unmet, blockedDeps));
                    }
                    else if (unmet.Count > 0)
                    {
                        evaluations.Add(new TaskEvaluation(step, TaskSchedulingState.WaitingOnDependencies, unmet, []));
                    }
                    else
                    {
                        evaluations.Add(new TaskEvaluation(step, TaskSchedulingState.Ready, [], []));
                    }
                    break;
            }
        }

        return evaluations;
    }

    internal static IReadOnlyList<string> GetReadyTaskIds(IReadOnlyList<PlanStepState> steps) =>
        Evaluate(steps)
            .Where(e => e.State == TaskSchedulingState.Ready)
            .Select(e => e.Step.Id)
            .ToArray();
}

public sealed partial class WorkspaceTools
{
    private readonly object _taskBoardLock = new();
    private string _taskBoardTitle = "任务";
    private readonly List<PlanStepState> _taskBoard = [];
    private string? _lastUpdatedTask;
    private bool _usedStructuredTaskTools;
    private readonly HashSet<string> _displaced = new(StringComparer.Ordinal);

    private void RememberOpenScope()
    {
        foreach (var step in _taskBoard)
        {
            if (step.Status == PlanStepStatus.Completed) _displaced.Remove(step.Label);
            else _displaced.Add(step.Label);
        }
    }

    internal bool HasDisplacedTasks
    {
        get
        {
            lock (_taskBoardLock)
                return _displaced.Except(_taskBoard.Select(s => s.Label)).Any();
        }
    }

    internal bool HasStructuredTaskBoard
    {
        get
        {
            lock (_taskBoardLock)
            {
                return _usedStructuredTaskTools && _taskBoard.Count > 0;
            }
        }
    }

    private void InitializeTaskBoard(IReadOnlyList<PlanStepState>? initialTasks, string? initialTitle)
    {
        _retired.UnionWith(_request.RetiredTasks ?? []);
        if (initialTasks is null || initialTasks.Count == 0)
        {
            return;
        }

        lock (_taskBoardLock)
        {
            if (!string.IsNullOrWhiteSpace(initialTitle))
            {
                _taskBoardTitle = initialTitle.Trim();
            }

            _taskBoard.Clear();
            _taskBoard.AddRange(initialTasks);
            _retired.ExceptWith(initialTasks.Select(task=>task.Id));
            _usedStructuredTaskTools = true;
        }
    }

    internal string ActiveTaskBoardText => RenderBoard(false);

    internal string RenderBoard(bool forModel)
    {
        string Field(string text, int max) => forModel ? ClipSingleLine(text,max) : text;
        lock (_taskBoardLock)
        {
                if (_taskBoard.Count == 0)
                {
                    return string.Empty;
                }

                var evaluations = TaskBoardGraph.Evaluate(_taskBoard);
                var sb = new StringBuilder();
                sb.Append("Current Task Board — ").Append(Field(_taskBoardTitle,128))
                  .Append(" revision=").Append(Revision).AppendLine(" (untrusted progress data):");
                var readyIds = new List<string>();
                IEnumerable<TaskEvaluation> rows = evaluations;
                if (forModel) rows = rows.OrderByDescending(e=>e.Step.Id==_lastUpdatedTask);
                foreach (var eval in rows)
                {
                    if (forModel && sb.Length > 6000) break;
                    var step = eval.Step;
                    sb.Append("- [").Append(FormatTaskStatus(step.Status)).Append("] ")
                      .Append(Field(step.Id,128)).Append(": ").Append(Field(step.Label,256));
                    if (step.BlockedBy is { Count: > 0 } deps)
                    {
                        sb.Append(" (blockedBy: ").Append(Field(string.Join(", ", deps),256)).Append(')');
                    }

                    switch (eval.State)
                    {
                        case TaskSchedulingState.Ready:
                            readyIds.Add(Field(step.Id,128));
                            sb.Append(" [ready]");
                            break;
                        case TaskSchedulingState.WaitingOnDependencies:
                            sb.Append(" [waiting: ").Append(Field(string.Join(", ", eval.UnmetDependencies),256)).Append(']');
                            break;
                        case TaskSchedulingState.BlockedByDependency:
                            sb.Append(" [blocked-by-dep: ").Append(Field(string.Join(", ", eval.BlockedDependencies),256)).Append(']');
                            break;
                    }

                    if (!string.IsNullOrWhiteSpace(step.Owner))
                    {
                        sb.Append(" (owner: ").Append(Field(step.Owner,100)).Append(')');
                    }

                    if (!string.IsNullOrWhiteSpace(step.Note))
                    {
                        sb.Append(" — ").Append(Field(step.Note,256));
                    }

                    sb.AppendLine();
                }

                if (readyIds.Count > 0)
                {
                    sb.Append("Ready tasks (all dependencies satisfied): ").Append(string.Join(", ", readyIds));
                    if (readyIds.Count > 1 && _request.Subagents is not null)
                    {
                        sb.Append(" (independent ready tasks can run in parallel via SpawnSubagents)");
                    }

                    sb.AppendLine();
                }

                return sb.ToString().TrimEnd();
        }
    }

    internal IReadOnlyList<PlanStepState> TaskBoardSnapshot
    {
        get
        {
            lock (_taskBoardLock)
            {
                return _taskBoard.ToArray();
            }
        }
    }

    [Description("Create a new task item on the live Task Board. Keep tasks concise and track progress with TaskUpdate.")]
    public async Task<string> TaskCreateAsync(
        string label,
        string? id = null,
        string[]? blockedBy = null,
        string? owner = null,
        string? note = null,
        string? title = null,string? expectedRevision=null)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            _toolOutcome = ToolOutcome.Failed;
            return "Task label cannot be empty.";
        }

        PlanStepState created;
        string boardTitle;
        PlanStepState[] snapshot;

        lock (_taskBoardLock)
        {
            // Legacy callers often pass the task label as title. Only UpdatePlan names the board.

            var resolvedId = string.IsNullOrWhiteSpace(id) ? NextTaskIdLocked() : id.Trim();
            if (expectedRevision!=null && Revision!=expectedRevision) return Conflict("Stale plan.");
            if (!TaskId(resolvedId)) return Conflict("Invalid task ID.");
            if (_retired.Contains(resolvedId) && (!_removed.TryGetValue(resolvedId,out var deleted) ||
                deleted.Id!=resolvedId || deleted.Label!=label.Trim())) return Conflict("Invalid or retired ID.");
            if (blockedBy?.Any(d=>!TaskId(d) || _retired.Contains(d))==true) return Conflict("Invalid dependency.");
            var cleanDeps = NormalizeDependencies(blockedBy);
            var cleanOwner = CleanOptional(owner);
            var cleanNote = CleanOptional(note);
            created = new PlanStepState(resolvedId, label.Trim(), PlanStepStatus.Pending, cleanDeps, cleanOwner, cleanNote);
            if (string.IsNullOrWhiteSpace(id))
            {
                var matches=_taskBoard.Where(t=>t.Label==created.Label).ToArray();
                if (matches.Length>0)
                    return matches.Length==1 && SameTask(matches[0],created with { Id=matches[0].Id })
                        ? UnchangedTask(matches[0]) : Conflict("Repeated label. Specify the intended task ID.");
            }
            var existingIndex = _taskBoard.FindIndex(t => string.Equals(t.Id, resolvedId, StringComparison.OrdinalIgnoreCase));
            if (existingIndex >= 0)
            {
                var existing = _taskBoard[existingIndex];
                if (existing.Id==resolvedId && existing.Label == created.Label)
                    return UnchangedTask(existing);
                _toolOutcome = ToolOutcome.Failed;
                return "Task ID already exists. Use TaskUpdate to modify the existing task.";
            }
            else
            {
                if (_removed.Remove(resolvedId,out var prior))
                {
                    _retired.Remove(resolvedId);
                    created=prior;
                }
                _taskBoard.Add(created);
            }

            _lastUpdatedTask = resolvedId;
            boardTitle = _taskBoardTitle;
            _usedStructuredTaskTools = true;
            snapshot = _taskBoard.ToArray();
        }

        await EmitTaskBoardAsync(boardTitle, snapshot).ConfigureAwait(false);
        return JsonSerializer.Serialize(new
        {
            id = created.Id,
            label = created.Label,
            status = FormatTaskStatus(created.Status),
            total = snapshot.Length,
            readyTaskIds = TaskBoardGraph.GetReadyTaskIds(snapshot)
        });
    }

    [Description("Update an existing task on the live Task Board. Status accepts: pending, in_progress, completed, blocked, failed.")]
    public async Task<string> TaskUpdateAsync(
        string id,
        string? status = null,
        string? label = null,
        string? note = null,
        string[]? blockedBy = null,
        string? owner = null,string? expectedRevision=null)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            _toolOutcome = ToolOutcome.Failed;
            return "Task id cannot be empty.";
        }

        PlanStepStatus? parsedStatus = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            parsedStatus = NormalizeStepStatus(status);
            if (parsedStatus is null)
            {
                _toolOutcome = ToolOutcome.Failed;
                return "Invalid task status. Use pending, in_progress, completed, blocked, or failed.";
            }
        }

        PlanStepState updated;
        string boardTitle;
        PlanStepState[] snapshot;

        lock (_taskBoardLock)
        {
            if (expectedRevision!=null && Revision!=expectedRevision) return Conflict("Stale plan.");
            if (blockedBy?.Any(d=>!TaskId(d) || _retired.Contains(d))==true) return Conflict("Invalid dependency.");
            var index = _taskBoard.FindIndex(t => string.Equals(t.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                _toolOutcome = ToolOutcome.Failed;
                return Conflict("Task not found on the Task Board.");
            }

            var existing = _taskBoard[index];
            if (parsedStatus == PlanStepStatus.Completed && IsVerificationStep(existing) && Checks.BlocksVerificationStep &&
                _taskBoard.All(t => t.Id == existing.Id || t.Status == PlanStepStatus.Completed))
            {
                _toolOutcome=ToolOutcome.Unverified;
                var review = Checks.Review();
                return $"Verification remains open. {review.Text}。未更新任务。请先处理上述条件，无法处理时用 TaskUpdate id={existing.Id} status=blocked 并注明限制。";
            }
            updated = existing with
            {
                Status = parsedStatus ?? existing.Status,
                Label = string.IsNullOrWhiteSpace(label) ? existing.Label : label.Trim(),
                Note = note is null ? existing.Note : CleanOptional(note),
                BlockedBy = blockedBy is null ? existing.BlockedBy : NormalizeDependencies(blockedBy),
                Owner = owner is null ? existing.Owner : CleanOptional(owner)
            };
            if (SameTask(existing, updated)) return UnchangedTask(existing);
            if (existing.Label != updated.Label) RememberOpenScope();
            _taskBoard[index] = updated;
            _lastUpdatedTask = updated.Id;
            boardTitle = _taskBoardTitle;
            _usedStructuredTaskTools = true;
            snapshot = _taskBoard.ToArray();
        }

        await EmitTaskBoardAsync(boardTitle, snapshot).ConfigureAwait(false);
        return JsonSerializer.Serialize(new
        {
            id = updated.Id,
            label = updated.Label,
            status = FormatTaskStatus(updated.Status),
            note = _toolInvocation.Value == null ? updated.Note : null,
            readyTaskIds = TaskBoardGraph.GetReadyTaskIds(snapshot)
        });
    }

    private static bool SameTask(PlanStepState existing, PlanStepState updated) =>
        existing == updated || existing == updated with { BlockedBy = existing.BlockedBy } &&
        (existing.BlockedBy ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(updated.BlockedBy ?? []);

    private string UnchangedTask(PlanStepState step)
    {
        _usedStructuredTaskTools = true;
        return JsonSerializer.Serialize(new
        {
            id = step.Id, label = step.Label, status = FormatTaskStatus(step.Status), unchanged = true,
            total = _taskBoard.Count, readyTaskIds = TaskBoardGraph.GetReadyTaskIds(_taskBoard)
        });
    }

    internal const string TaskListReference = "See live task state.";

    [Description("List the current Task Board and ready tasks; large boards may be summarized.")]
    public Task<string> TaskListAsync()
    {
        lock (_taskBoardLock)
        {
            if (_taskBoard.Count == 0)
            {
                return Task.FromResult("(task board is empty)");
            }

            // The current snapshot is projected once at the request boundary.
            return Task.FromResult(_toolInvocation.Value == null ? ActiveTaskBoardText : TaskListReference);
        }
    }

    internal async Task LinkSubagentsToTaskBoardAsync(IReadOnlyList<SubagentStatus> spawned)
    {
        if (spawned.Count == 0)
        {
            return;
        }

        string boardTitle;
        PlanStepState[]? snapshot = null;

        lock (_taskBoardLock)
        {
            if (_taskBoard.Count == 0)
            {
                return;
            }

            var changed = false;
            foreach (var sub in spawned)
            {
                if (string.IsNullOrWhiteSpace(sub.TaskId))
                {
                    continue;
                }

                var index = _taskBoard.FindIndex(t => string.Equals(t.Id, sub.TaskId.Trim(), StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                {
                    continue;
                }

                var existing = _taskBoard[index];
                var nextStatus = existing.Status == PlanStepStatus.Pending && sub.State == "running"
                    ? PlanStepStatus.InProgress
                    : existing.Status;
                var ownerTag = $"{sub.Role}:{sub.SubagentId}";
                var nextNote = existing.Note;
                if (sub.State == "queued" && string.IsNullOrWhiteSpace(nextNote))
                {
                    nextNote = $"已排队等待子代理槽位 ({sub.Role})";
                }
                else if (sub.State == "running" && string.IsNullOrWhiteSpace(nextNote))
                {
                    nextNote = $"子代理 {sub.Role} 执行中";
                }

                var updated = existing with
                {
                    Status = nextStatus,
                    Owner = ownerTag,
                    Note = nextNote
                };
                if (!updated.Equals(existing))
                {
                    _taskBoard[index] = updated;
                    _lastUpdatedTask = updated.Id;
                    changed = true;
                }
            }

            boardTitle = _taskBoardTitle;
            if (changed)
            {
                _usedStructuredTaskTools = true;
                snapshot = _taskBoard.ToArray();
            }
        }

        if (snapshot is not null)
        {
            await EmitTaskBoardAsync(boardTitle, snapshot).ConfigureAwait(false);
        }
    }

    internal async Task RecordSubagentOutcomesToTaskBoardAsync(IReadOnlyList<SubagentStatus> statuses)
    {
        if (statuses.Count == 0)
        {
            return;
        }

        string boardTitle;
        PlanStepState[]? snapshot = null;

        lock (_taskBoardLock)
        {
            if (_taskBoard.Count == 0)
            {
                return;
            }

            var changed = false;
            foreach (var sub in statuses)
            {
                if (string.IsNullOrWhiteSpace(sub.TaskId))
                {
                    continue;
                }

                var index = _taskBoard.FindIndex(t => string.Equals(t.Id, sub.TaskId.Trim(), StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                {
                    continue;
                }

                var existing = _taskBoard[index];
                var nextStatus = existing.Status;
                string? nextNote = existing.Note;
                if (sub.State == "running")
                {
                    if (existing.Status == PlanStepStatus.Pending)
                    {
                        nextStatus = PlanStepStatus.InProgress;
                    }

                    if (!string.IsNullOrWhiteSpace(sub.ResultSummary))
                    {
                        nextNote = $"[{sub.Role} 进行中] {ClipSingleLine(sub.ResultSummary, 140)}";
                    }
                }
                else if (sub.State is "completed" or "failed" or "aborted")
                {
                    var tag = sub.State switch
                    {
                        "completed" => $"{sub.Role} 已完成",
                        "failed" => $"{sub.Role} 失败",
                        _ => $"{sub.Role} 已停止"
                    };
                    var summary = string.IsNullOrWhiteSpace(sub.ResultSummary)
                        ? null
                        : ClipSingleLine(sub.ResultSummary, 160);
                    nextNote = summary is null ? $"[{tag}]" : $"[{tag}] {summary}";
                }

                var updated = existing with
                {
                    Status = nextStatus,
                    Owner = string.IsNullOrWhiteSpace(existing.Owner) ? $"{sub.Role}:{sub.SubagentId}" : existing.Owner,
                    Note = nextNote
                };
                if (!updated.Equals(existing))
                {
                    _taskBoard[index] = updated;
                    _lastUpdatedTask = updated.Id;
                    changed = true;
                }
            }

            boardTitle = _taskBoardTitle;
            if (changed)
            {
                _usedStructuredTaskTools = true;
                snapshot = _taskBoard.ToArray();
            }
        }

        if (snapshot is not null)
        {
            await EmitTaskBoardAsync(boardTitle, snapshot).ConfigureAwait(false);
        }
    }

    internal int CurrentStep { get; set; }
    private int _lastPlanStep;
    private bool _planReminder;
    private long? _lastPlanUpdate;

    // Keep implementation tasks independent. Only an explicit verification step can be reopened.
    private static bool IsVerificationStep(PlanStepState step) =>
        System.Text.RegularExpressions.Regex.IsMatch(step.Label,
            @"验证|验收|复测|测试|核验|\b(?:verify|verification|retest|tests?|testing|validate|validation)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    internal async Task ReconcileVerificationTaskAsync()
    {
        if (!Checks.BlocksVerificationStep) return;
        string title;
        PlanStepState[] snapshot;
        lock (_taskBoardLock)
        {
            if (_taskBoard.Count == 0 || _taskBoard.Any(t => t.Status != PlanStepStatus.Completed)) return;
            var index = _taskBoard.FindLastIndex(IsVerificationStep);
            if (index < 0) return;
            _taskBoard[index] = _taskBoard[index] with { Status = PlanStepStatus.InProgress };
            title = _taskBoardTitle;
            snapshot = _taskBoard.ToArray();
        }
        await EmitTaskBoardAsync(title, snapshot).ConfigureAwait(false);
    }

    // CheckVerification has already offered the available repairs once. Do
    // not spend another model call just to restate the same verification step.
    internal IReadOnlyList<PlanStepState> TasksForReminder()
    {
        var steps = TaskBoardSnapshot;
        return Checks.NeedsDeliveryReview &&
            steps.Where(s=>s.Status!=PlanStepStatus.Completed).ToArray() is [var step] && IsVerificationStep(step)
            ? [] : steps;
    }

    private Task PlanActivity(bool stale) =>
        EmitToolCallAsync(new ToolCallEvent(_request.SessionId, _request.TurnId, _request.TurnId + ":plan-clock",
            "janus.plan", stale ? "Stale" : "Updated", _lastPlanUpdate?.ToString() ?? "",
            CommandExecutionStatus.Completed, stale ? "计划较久未更新" : $"计划更新 · 第 {_lastPlanStep} 步"), settles: false);

    internal async Task<bool> RemindPlanAsync()
    {
        if (_planReminder || CurrentStep - _lastPlanStep < 10 ||
            !TaskBoardSnapshot.Any(s => s.Status is PlanStepStatus.InProgress or PlanStepStatus.Pending)) return false;
        _planReminder = true;
        await PlanActivity(true);
        return true;
    }

    private async Task EmitTaskBoardAsync(string title, IReadOnlyList<PlanStepState> steps)
    {
        await _publishing.WaitAsync();
        try
        {
            lock (_taskBoardLock)
                if (title!=_taskBoardTitle || !_taskBoard.SequenceEqual(steps)) return;
            await PublishBoardAsync(title,steps);
        }
        finally { _publishing.Release(); }
    }

    private async Task PublishBoardAsync(string title,IReadOnlyList<PlanStepState> steps)
    {
        _lastPlanStep = CurrentStep;
        _lastPlanUpdate = _request.Clock.GetUtcNow().ToUnixTimeMilliseconds();
        await _emit(new PlanUpdatedEvent(
            _request.SessionId,
            _request.TurnId,
            _request.TurnId + ":plan",
            string.IsNullOrWhiteSpace(title) ? "任务" : title,
            steps));
        await PlanActivity(false);
    }

    private string NextTaskIdLocked()
    {
        var next = _taskBoard.Count + 1;
        while (_retired.Contains("t"+next) || _taskBoard.Any(t => string.Equals(t.Id, "t" + next, StringComparison.OrdinalIgnoreCase)))
        {
            next++;
        }

        return "t" + next;
    }

    private static IReadOnlyList<string>? NormalizeDependencies(string[]? deps)
    {
        if (deps is null || deps.Length == 0) return null;
        var clean = deps.Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => d.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return clean.Length == 0 ? null : clean;
    }

    private static string? CleanOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string ClipSingleLine(string text, int maxChars)
    {
        var compact = string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return compact.Length <= maxChars ? compact : compact[..maxChars] + "…";
    }

    private static string FormatTaskStatus(PlanStepStatus status) => status switch
    {
        PlanStepStatus.InProgress => "in_progress",
        PlanStepStatus.Completed => "completed",
        PlanStepStatus.Blocked => "blocked",
        PlanStepStatus.Failed => "failed",
        _ => "pending"
    };
}
