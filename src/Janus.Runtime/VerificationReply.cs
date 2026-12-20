using System.Text;
using System.Text.RegularExpressions;

namespace Janus.Runtime;

/// <summary>Keep the handoff and present Janus's evidence in the same copyable reply.</summary>
internal static class VerificationReply
{
    // This is a presentation filter for common assertions, not a source of evidence.
    // Test each sentence after streaming has finished, including claims split across chunks.
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex Verdict = new(
        @"(?:测试|验收|验证|检查|全部|全都|均|都|已|\d+\s*项).{0,8}(?:通过|成功)|通过\s*\d+\s*项|通过[。！\s]*$|确认无误|无异常|没有问题|一切正常|" +
        @"看图|(?:看过|已看|看了|查过|检查|核对|观察|已查看|查看了|审阅).{0,6}(?:截图|图片|画面)|(?:视觉|界面|布局|画面|截图).{0,12}(?:正常|正确|无误|符合|完美|已验证|已确认)|" +
        @"(?:^|[^\w./\\-])(?:pass(?:ed|es|ing)?|verified|confirmed|all green|no (?:issues|failures)|looks? (?:good|correct)|(?:saw|seen|viewed|inspected|reviewed|checked).{0,24}(?:image|screenshot|preview))\b|✅", Options);
    private static readonly Regex Limitation = new(
        @"(?:未能?|无法|没有)(?:通过|看图|验证|查看|看到)|\b(?:not|never|haven't|hasn't|couldn't) (?:verified|confirmed|seen|viewed|checked|passed)\b", Options);
    private static readonly Regex Handoff = new(@"!?\[[^\]\r\n]*\]\([^\r\n)]+\)|`[^`\r\n]+`|(?:运行|启动|run|start)\s*[:：]\s*[^。\r\n]+", Options);

    internal static string Delivery(string text)
    {
        var kept = new StringBuilder();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (i + 1 < text.Length && text[i] is not ('\n' or '。' or '！' or '？' or '；' or '，') &&
                !(text[i] is '.' or '!' or '?' or ';' && char.IsWhiteSpace(text[i + 1]))) continue;
            var part = text.AsSpan(start, i + 1 - start);
            if (!Verdict.IsMatch(part) || Limitation.IsMatch(part) && !Verdict.IsMatch(Limitation.Replace(part.ToString(), "")))
                kept.Append(part);
            else
            {
                foreach (Match m in Handoff.Matches(part.ToString()))
                {
                    // A run command and a verdict can share a line without
                    // punctuation. Don't put the verdict back with the command.
                    var value = m.Value;
                    if (value[0] is not ('[' or '!' or '`') && Verdict.Match(value) is { Success:true } claim)
                        value = value[..claim.Index].TrimEnd();
                    if (value.Length > 0) kept.AppendLine(value);
                }
                if (text[i] == '\n') kept.Append('\n');
            }
            start = i + 1;
        }
        return kept.ToString().Trim();
    }

    internal static string Evidence(WorkspaceTools tools)
    {
        var checks = tools.Checks;
        List<string> lines = [];
        if (checks.HasCases)
            lines.Add(checks.FinalSummary);
        else
            lines.Add((tools.HasProcess ? "仅有命令输出或执行记录，" : "") + "未声明检查，功能未核实。");
        if (tools.Reports.ExecutionSummary is { } execution) lines.Add(execution);
        if (tools.HasBackgroundLaunch) lines.Add("后台进程已启动；存活、自然退出或主动停止均不能证明交互成功。");
        if (tools.HasShell) lines.Add("命令或脚本仅记录外层退出码，管道上游未核实。");
        if (!checks.HasCases && checks.Open) lines.Add(checks.FinalSummary);
        if (tools.LocalPreviewNotice is { } preview) lines.Add(preview);
        if (tools.PreviewUnavailable) lines.Add("有预览或截图请求未完成，对应的视觉效果尚未核实。");
        if (checks.HasCases || checks.HasBehaviors || checks.HasDelivery || tools.HasBackgroundLaunch)
            lines.Add(checks.Coverage);
        lines.Add("计划与执行进度独立统计。只核对已声明的断言，无法证明断言设计或需求覆盖完整。");
        return string.Join("\n\n",lines);
    }

    internal static string Compose(string text, string evidence, string fallbackDelivery, bool canKeepDocumentReply = false)
    {
        var delivery = KeepHandoff(Delivery(text),fallbackDelivery);
        // Keep the command facts in the trace even when an ordinary document
        // update needs no extra verdict or correction in the copyable reply.
        if (canKeepDocumentReply && delivery.Length > 0 && delivery == text.Trim()) return text;
        return "**Janus 验证状态**\n\n" + evidence +
            (delivery.Length == 0 ? "" : "\n\n---\n\n**模型交付说明（验收以上方记录为准）**\n\n" + delivery);
    }

    internal static string KeepHandoff(string latest, string previous)
    {
        if (latest.Length == 0) return previous;
        if (previous.Length == 0 || previous == latest) return latest;
        if (!Handoff.IsMatch(latest) && Handoff.IsMatch(previous)) return previous + "\n\n" + latest;

        // A response to a reminder can repeat just one link. Keep missing
        // instructions and limitations from the same, already filtered draft.
        var kept = new StringBuilder();
        foreach (var line in previous.EnumerateLines())
        {
            if (line.IsWhiteSpace() || latest.AsSpan().Contains(line, StringComparison.Ordinal)) continue;
            var text = line.ToString();
            if (Limitation.IsMatch(line) || Handoff.Matches(text).Any(m => !latest.Contains(m.Value, StringComparison.Ordinal)))
                kept.AppendLine(text);
        }
        return kept.Length == 0 ? latest : latest + "\n\n" + kept.ToString().TrimEnd();
    }
}
