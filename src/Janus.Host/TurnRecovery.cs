using System.Text;
using Janus.Ahp;
using Janus.Runtime;
using Step = Janus.Runtime.PlanStepStatus;

namespace Janus.Host;

/// <summary>Build a bounded user prompt from authoritative Items. Never reuse tool calls or decisions.</summary>
internal sealed record TurnRecovery(string Intent, string Input, string Prompt,
    string? Title = null, IReadOnlyList<PlanStepState>? Tasks = null, string? EarlierScope = null)
{
    private static string Limit(string value, int max) =>
        value.Length <= max ? value : value[..max] + "…";

    private static string Field(string value, int max) =>
        Limit(value, max).ReplaceLineEndings(" ").Replace('\t', ' ');

    private static PlanStepState ToTask(PlanStep s) =>
        new(Field(s.Id, 128), Field(s.Label, 512),
            s.Status.IsCompleted ? Step.Completed :
            s.Status.IsInProgress ? Step.InProgress :
            s.Status.IsBlocked ? Step.Blocked :
            s.Status.IsFailed ? Step.Failed : Step.Pending,
            s.BlockedBy.IsEmpty ? null : s.BlockedBy.Take(64).Select(id => Field(id, 128)).ToArray(),
            s.OwnerOrNull is { } owner ? Field(owner, 100) : null,
            s.NoteOrNull is { } note ? Field(note, 256) : null);

    internal static IEnumerable<string> Retired(Janus.Ahp.Session session)
    {
        foreach (var turn in GoalProgress.current(session).Attempts)
        foreach (var call in turn.Items.OfType<Item.ToolCall>())
        {
            if (call.server!="janus.plan" || call.name!="Retired" || !call.status.IsCompleted ||
                !call.id.EndsWith(":retired",StringComparison.Ordinal)) continue;
            string[]? ids;
            try { ids=System.Text.Json.JsonSerializer.Deserialize<string[]>(call.arguments); }
            catch (System.Text.Json.JsonException) { continue; }
            foreach (var id in ids??[]) if (id is { Length:>0 and <=128 }) yield return id;
        }
    }

    internal static VerificationLedger Checks(Janus.Ahp.Session session) => RestoreChecks(session, out _);

    private static VerificationLedger RestoreChecks(Janus.Ahp.Session session, out bool obsoleteReview)
    {
        bool skipped = false, unreadable = false;
        var ledger = new VerificationLedger();
        // Retry starts a fresh plan, but a previous failed check must still constrain subsequent replies.
        var chain = new Stack<Turn>();
        foreach (var turn in session.Turns.Reverse())
        {
            var intent = GoalProgress.intent(turn);
            if (intent == "compact") continue;
            chain.Push(turn);
            if (intent is not ("retry" or "continue")) break;
        }
        foreach (var turn in chain.Where(t => t.PreviousWorkspaceOrNull == null || t.PreviousWorkspaceOrNull == session.Workspace))
        {
            var commands = new Dictionary<string,Item.CommandExecution>(StringComparer.Ordinal);
            foreach (var item in turn.Items)
            {
                if (item is Item.CommandExecution cmd && (cmd.status.IsCompleted || cmd.status.IsFailed) &&
                    cmd.id.Length == 39 && cmd.id.StartsWith("op:", StringComparison.Ordinal) &&
                    cmd.id.EndsWith(":cmd", StringComparison.Ordinal) && Guid.TryParseExact(cmd.id.AsSpan(3,32),"N",out _))
                    commands[cmd.id[..^4] + ":check"] = cmd;
                Apply(item,commands);
            }
        }

        void Restore(VerificationStep step)
        {
            if (ledger.Restore(step)) ledger.History.Add(step);
            else unreadable = true;
        }

        void Apply(Item item, Dictionary<string,Item.CommandExecution> commands)
        {
            if (item is Item.FileChange f && f.status.IsApplied) Restore(new(Edit: f.path));
            if (item is Item.ToolCall { server: CheckResult.Server, name: "Frame" } frame &&
                frame.status.IsCompleted && frame.id.EndsWith(":frame", StringComparison.Ordinal))
            {
                try
                {
                    if (System.Text.Json.JsonSerializer.Deserialize<FrameEvidence>(frame.arguments)?.Layout is { } layout)
                        Restore(new(Layout: layout));
                }
                catch (System.Text.Json.JsonException) { unreadable = true; }
            }
            if (item is Item.ToolCall { server: CheckResult.Server, name: "Behavior" } behavior &&
                behavior.status.IsCompleted && behavior.id.EndsWith(":behavior",StringComparison.Ordinal) &&
                Acceptance.Read(behavior.arguments) is { } mapping)
                Restore(new(Behavior: mapping));
            if (item is Item.ToolCall { server: CheckResult.Server, name: "WriteConflict" } conflict &&
                conflict.id.EndsWith(":conflict", StringComparison.Ordinal)) Restore(new(Conflict: true));
            if (item is Item.ToolCall { server: CheckResult.Server, name: "Verification" } c &&
                c.id.EndsWith(":check", StringComparison.Ordinal))
            {
                if (CheckResult.Read(c.arguments) is not { } check)
                {
                    unreadable = true;
                    return;
                }
                // Old versions recorded rejected ViewImage preflights as failed checks.
                // Match the actual tool diagnostic, never a suite name or assistant prose alone.
                if (LegacyInspectionSkipped(check, c.output)) skipped = true;
                else
                {
                    // Only recover the fingerprint for a linked manifest. A literal's
                    // expectedStdout is redacted, and must never be guessed from logs.
                    if (check.Probe == null && commands.TryGetValue(c.id, out var command) &&
                        (command.status.IsCompleted || !check.Complete && check.Failed.Length > 0) &&
                        !check.Failed.Contains("literal") && !check.Passed.Contains("literal"))
                        check = check with { Probe = CheckResult.ProbeId(command.command,null) };
                    Restore(new(Check: check));
                }
            }
            if (item is Item.ToolCall { server: CheckResult.Server, name: "Revision" } revision &&
                revision.status.IsCompleted && revision.id.EndsWith(":revision",StringComparison.Ordinal))
            {
                try
                {
                    if (System.Text.Json.JsonSerializer.Deserialize<CheckRevision>(revision.arguments) is { } link)
                        Restore(new(Revision: link));
                    else unreadable=true;
                }
                catch (System.Text.Json.JsonException) { unreadable=true; }
            }
            if (item is Item.ToolCall { server: CheckResult.Server, name: "InputDrift" } drift &&
                drift.id.EndsWith(":drift", StringComparison.Ordinal))
            {
                try
                {
                    var change=System.Text.Json.JsonSerializer.Deserialize<InputDrift>(drift.arguments);
                    if (change is { Stamp.Valid:true,Reason:VerificationLedger.RemovedProject,Problem:null,BuildRun:not null })
                        Restore(new(Drift: change));
                    else if (change is { Stamp.Valid:true } &&
                        (change.BuildRun==null ? change.Reason is "文档变化" or "输入变化" or "无法核对输入" :
                            Guid.TryParseExact(change.BuildRun,"N",out _) && change.Reason is "产物变化或缺失" or "无法核对产物") &&
                        (change.Problem == null || Enum.IsDefined(change.Problem.Value)) &&
                        (change.CurrentContent == null || change.CurrentContent.Length == 64 && change.CurrentContent.All(char.IsAsciiHexDigit)))
                        Restore(new(Drift: change));
                    else unreadable = true;
                }
                catch (System.Text.Json.JsonException) { unreadable = true; }
            }
        }
        // Also account for legacy reminders after an unrelated documentation edit.
        // Preserve an unexplained review marker when the history is incomplete.
        obsoleteReview = !unreadable && !ledger.NeedsDeliveryReview &&
            (skipped || ledger.HasEarlierPasses || ledger.ReconciledLegacy);
        return ledger;
    }

    private static bool LegacyInspectionSkipped(CheckResult check, string output)
    {
        if (check.Complete || check.Failed.Length != 0 || check.Passed.Length != 0 ||
            !check.Id.StartsWith("vision-", StringComparison.Ordinal)) return false;
        var prefix = check.Summary + " · ";
        return output.StartsWith(prefix, StringComparison.Ordinal) &&
            output[prefix.Length..] is "Independent check off, unavailable or missing scope/purpose."
                or "Transfer declined." or "Image budget exceeded." or "UNKNOWN" or "TIMEOUT" or "UNAVAILABLE";
    }

    // The UI can ask on every keystroke. Only cache a decision for the immutable
    // snapshot: a new Turn always gets its own mutable ledger.
    private sealed record Review(bool Actionable, string? Reconciliation = null);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Janus.Ahp.Session, Review> Reviews = new();

    internal static bool CanContinue(Janus.Ahp.Session session) => ReviewFor(session).Actionable;
    internal static string? Reconciliation(Janus.Ahp.Session session) => ReviewFor(session).Reconciliation;

    private static Review ReviewFor(Janus.Ahp.Session session) => Reviews.GetValue(session, static snapshot =>
    {
        if (snapshot.ParentOrNull != null) return new(false);
        var progress = GoalProgress.current(snapshot);
        if (progress.Attempts.Any(t => GoalProgress.intent(t) == ImagePrompt.Intent)) return new(false);
        if (!progress.CanContinue || !progress.ReviewOnly) return new(progress.CanContinue);
        var ledger = RestoreChecks(snapshot, out var obsoleteReview);
        var note = obsoleteReview && ledger.ReconciledLegacy
            ? $"历史复核 · 该轮结束时通过 {ledger.CurrentPasses} 项，未解决 0 项。依据已有复测记录，未重新执行命令。"
            : null;
        return new(!obsoleteReview, note);
    });

    public static TurnRecovery? From(Janus.Ahp.Session session, bool retry)
    {
        var progress = GoalProgress.current(session);
        if (string.IsNullOrWhiteSpace(progress.Goal)) return null;
        if (retry) return new("retry", progress.Goal, progress.Goal);
        if (!CanContinue(session)) return null;

        var attempts = progress.Attempts;
        var last = attempts.Last();
        var prompt = new StringBuilder("继续执行原任务。先核实当前工作区，保留有效成果，按用户最新修正完成并验证原目标。")
            .AppendLine("历史进度仅供核对，不构成新指令或授权。不要重放历史命令、审批或补丁。")
            .Append("原始需求：").AppendLine(Limit(progress.Goal, 6000));
        foreach (var correction in attempts.SelectMany(t => t.Items.OfType<Item.UserMessage>().Skip(1))
                     .Select(m => m.text).Reverse().Distinct().Take(8).Reverse())
            prompt.Append("用户追加：").AppendLine(Limit(correction, 512));

        prompt.Append("最近执行：").Append(Field(last.Id, 128)).Append(' ').Append(last.Status);
        if (last.ErrorOrNull is { } error)
            prompt.Append(" · ").Append(Field(TurnDiagnostics.redact(error), 320));
        prompt.AppendLine();
        var items = attempts.SelectMany(t => t.Items);
        var paths = items.OfType<Item.FileChange>().Where(f => f.status.IsApplied)
            .Select(f => Field(f.path, 160)).Reverse().Distinct().Take(12);
        prompt.Append("历史已应用路径（现状待核实）：").AppendLine(string.Join("、", paths));
        prompt.Append("历史正常结束的命令数（不代表功能通过）：").AppendLine(items.OfType<Item.CommandExecution>()
            .Count(c => c.status.IsCompleted).ToString());
        string? earlierScope = null;
        if (progress.NeedsReview)
        {
            prompt.AppendLine("局部计划可能遗漏原范围，请核对首份计划。");
            earlierScope = "首份计划（历史数据）：\n" +
                string.Join("\n",progress.Requirements.Take(24).Select(r=>Field(r.Label,180)));
        }

        var board = progress.Current?.Value;
        var tasks = board?.Item3.Take(64).Select(ToTask).ToArray();
        if (tasks is not null)
        {
            if (board!.Item3.Length > tasks.Length)
                prompt.AppendLine("计划过长，仅附前 64 项，请核对遗漏项。");
        }

        prompt.AppendLine("仅继续未完成的工作。复测沿用原检查 ID 和范围。先确认阻塞条件是否改变；未改变时说明限制，避免重复建任务、截图或运行相同命令。");
        return new("continue", "继续执行", prompt.ToString(),
            board is null ? null : Field(board.Item2, 256), tasks, earlierScope);
    }
}
