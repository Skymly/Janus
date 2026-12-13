using System.ComponentModel;
using System.Text;
using System.Text.Json;

namespace Janus.Runtime;

public sealed partial class WorkspaceTools
{
    private readonly object _taskBoardLock = new();
    private string _taskBoardTitle = "任务";
    private readonly List<PlanStepState> _taskBoard = [];
    private bool _usedStructuredTaskTools;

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
            _usedStructuredTaskTools = true;
        }
    }

    internal string ActiveTaskBoardText
    {
        get
        {
            lock (_taskBoardLock)
            {
                if (_taskBoard.Count == 0)
                {
                    return string.Empty;
                }

                var sb = new StringBuilder();
                sb.Append("Current Task Board — ").Append(_taskBoardTitle)
                  .AppendLine(" (authoritative progress; keep statuses accurate as you work):");
                foreach (var step in _taskBoard)
                {
                    sb.Append("- [").Append(FormatTaskStatus(step.Status)).Append("] ")
                      .Append(step.Id).Append(": ").Append(step.Label);
                    if (step.BlockedBy is { Count: > 0 } deps)
                    {
                        sb.Append(" (blockedBy: ").Append(string.Join(", ", deps)).Append(')');
                    }

                    if (!string.IsNullOrWhiteSpace(step.Owner))
                    {
                        sb.Append(" (owner: ").Append(step.Owner).Append(')');
                    }

                    if (!string.IsNullOrWhiteSpace(step.Note))
                    {
                        sb.Append(" — ").Append(step.Note);
                    }

                    sb.AppendLine();
                }

                return sb.ToString().TrimEnd();
            }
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
        string? title = null)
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
            if (!string.IsNullOrWhiteSpace(title))
            {
                _taskBoardTitle = title.Trim();
            }

            var resolvedId = string.IsNullOrWhiteSpace(id) ? NextTaskIdLocked() : id.Trim();
            var cleanDeps = NormalizeDependencies(blockedBy);
            var cleanOwner = CleanOptional(owner);
            var cleanNote = CleanOptional(note);
            created = new PlanStepState(resolvedId, label.Trim(), PlanStepStatus.Pending, cleanDeps, cleanOwner, cleanNote);

            var existingIndex = _taskBoard.FindIndex(t => string.Equals(t.Id, resolvedId, StringComparison.OrdinalIgnoreCase));
            if (existingIndex >= 0)
            {
                _taskBoard[existingIndex] = created;
            }
            else
            {
                _taskBoard.Add(created);
            }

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
            total = snapshot.Length
        });
    }

    [Description("Update an existing task on the live Task Board. Status accepts: pending, in_progress, completed, blocked, failed.")]
    public async Task<string> TaskUpdateAsync(
        string id,
        string? status = null,
        string? label = null,
        string? note = null,
        string[]? blockedBy = null,
        string? owner = null)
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
            var index = _taskBoard.FindIndex(t => string.Equals(t.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                _toolOutcome = ToolOutcome.Failed;
                return $"Task '{id}' not found on the Task Board.";
            }

            var existing = _taskBoard[index];
            updated = existing with
            {
                Status = parsedStatus ?? existing.Status,
                Label = string.IsNullOrWhiteSpace(label) ? existing.Label : label.Trim(),
                Note = note is null ? existing.Note : CleanOptional(note),
                BlockedBy = blockedBy is null ? existing.BlockedBy : NormalizeDependencies(blockedBy),
                Owner = owner is null ? existing.Owner : CleanOptional(owner)
            };
            _taskBoard[index] = updated;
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
            note = updated.Note
        });
    }

    [Description("List all tasks currently tracked on the live Task Board.")]
    public Task<string> TaskListAsync()
    {
        lock (_taskBoardLock)
        {
            if (_taskBoard.Count == 0)
            {
                return Task.FromResult("(task board is empty)");
            }

            return Task.FromResult(ActiveTaskBoardText);
        }
    }

    private Task EmitTaskBoardAsync(string title, IReadOnlyList<PlanStepState> steps) =>
        _emit(new PlanUpdatedEvent(
            _request.ThreadId,
            _request.TurnId,
            _request.TurnId + ":plan",
            string.IsNullOrWhiteSpace(title) ? "任务" : title,
            steps));

    private string NextTaskIdLocked()
    {
        var next = _taskBoard.Count + 1;
        while (_taskBoard.Any(t => string.Equals(t.Id, "t" + next, StringComparison.OrdinalIgnoreCase)))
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

    private static string FormatTaskStatus(PlanStepStatus status) => status switch
    {
        PlanStepStatus.InProgress => "in_progress",
        PlanStepStatus.Completed => "completed",
        PlanStepStatus.Blocked => "blocked",
        PlanStepStatus.Failed => "failed",
        _ => "pending"
    };
}
