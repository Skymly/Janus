using Janus.Ahp;
using Janus.Runtime;
using AhpThread = Janus.Ahp.Thread;

namespace Janus.Host;

internal static class ThreadHistory
{
    // Preserve the transcript on disk. Only carry bounded evidence across the provider boundary.
    public static IReadOnlyList<HistoryItem> FromCompleted(AhpThread thread)
    {
        var history = new List<HistoryItem>();
        foreach (var turn in thread.Turns.Where(t => t.Status.IsCompleted))
        {
            var files = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            var checks = new Dictionary<string, string>(files.Comparer);
            var commands = new Dictionary<string, int>();
            var tools = new Dictionary<string, int>();
            Item.Plan? plan = null;
            foreach (var item in turn.Items)
            {
                switch (item)
                {
                    case Item.UserMessage user: history.Add(HistoryItem.User(turn.Id, user.text)); break;
                    case Item.AgentMessage agent: history.Add(HistoryItem.Agent(turn.Id, agent.text)); break;
                    case Item.Compaction compact:
                        // A trim notification has no replacement content. A summary
                        // covers earlier Turns, never the current user's request.
                        if (compact.compactedThroughTurnId == turn.Id && LoopCompaction.IsTrimNotice(compact.summary))
                            break;
                        var through = compact.compactedThroughTurnId;
                        var last = through == turn.Id
                            ? history.FindLastIndex(entry => entry.TurnId != turn.Id)
                            : history.FindLastIndex(entry => entry.TurnId == through);
                        if (last >= 0) history.RemoveRange(0, last + 1);
                        // Replace the prior boundary, including when two summaries
                        // cover the same prefix or a second one arrives in this Turn.
                        if (history.FirstOrDefault() is CompactionHistory) history.RemoveAt(0);
                        history.Insert(0, HistoryItem.Compaction(turn.Id, compact.summary, through));
                        break;
                    case Item.FileChange change when change.status.IsApplied:
                        files[change.path] = change.path;
                        checks.Remove(change.path.Replace('\\', '/'));
                        break;
                    case Item.CommandExecution command:
                        Count(commands, command.status.ToString());
                        break;
                    case Item.ToolCall { server: "janus.stream" or "janus.temp" or "janus.checks" or "janus.plan" }:
                        break;
                    case Item.ToolCall call when call.server == "janus.tools" &&
                        call.name is "RenderSvg" or "ValidateSvg" or "GetImageInfo" or "ViewImage" or "PreviewArtifact" or "BrowserScreenshot":
                        // Derive evidence from known statuses. Never copy arbitrary tool output or image data.
                        var path = call.arguments.Replace('\\', '/');
                        var scope = !call.status.IsCompleted ? "unverified" :
                            call.output.Contains("PNG attached.", StringComparison.Ordinal) ? "pixels supplied" : "metadata only";
                        checks[path] = $"{call.name} {TurnDiagnostics.redact(path)}: {call.status} ({scope})";
                        break;
                    case Item.ToolCall call when call.server != HookRunEvent.ItemServer && call.server != "customizations":
                        Count(tools, TurnDiagnostics.redact(call.name) + " " + call.status);
                        break;
                    case Item.Plan board: plan = board; break;
                }
            }

            if (files.Count > 0)
            {
                var paths = files.Values.Select(p => p.Replace('\\', '/')).ToArray();
                var main = paths.Where(p => !Path.GetFileName(p).StartsWith('.')).TakeLast(16).ToArray();
                // Keep project dotfiles, omit transient verification scripts when a deliverable was recorded.
                var hidden = paths.Where(p => Path.GetFileName(p).StartsWith('.') &&
                    (main.Length == 0 || Path.GetExtension(p).ToLowerInvariant() is not (".py" or ".sh" or ".ps1" or ".cmd" or ".tmp" or ".png"))).TakeLast(4);
                var workspace = turn.PreviousWorkspaceOrNull ?? thread.Workspace;
                history.Add(HistoryItem.FileChange(turn.Id, $"Applied in {workspace} (verify current state): " +
                    string.Join(", ", main.Concat(hidden))));
            }
            if (commands.Count > 0) history.Add(HistoryItem.Command(turn.Id, Counts(commands) + " (process status only)"));
            if (checks.Count + tools.Count > 0)
                history.Add(HistoryItem.ToolCall(turn.Id, string.Join("; ", checks.Values.TakeLast(6).Append(Counts(tools))
                    .Where(value => value.Length > 0))));
            if (plan is not null)
            {
                var open = plan.steps.Where(step => !step.Status.IsCompleted).Take(12).Select(s => $"{s.Status}: {s.Label}");
                history.Add(HistoryItem.Plan(turn.Id, plan.title + " " + string.Join(" | ", open)));
            }
        }
        return history;
    }

    private static void Count(Dictionary<string, int> totals, string name) => totals[name] = totals.GetValueOrDefault(name) + 1;
    private static string Counts(Dictionary<string, int> totals) => string.Join(", ", totals.TakeLast(16).Select(p => $"{p.Key} × {p.Value}"));
}
