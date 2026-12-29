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
        @"全部解决|全部完成且|all (?:issues )?resolved|\d+\s*/\s*\d+[*`\s]*(?:项|个)?\s*(?:均|全部|已)?通过|全绿|零失败|(?:测试|自测|验收|验证|检查|全部|全都|均|都|已|\d+\s*项).{0,8}(?:通过|成功)|通过\s*\d+\s*项|通过[。！\s]*$|确认无误|无异常|没有问题|一切正常|" +
        @"看图|(?:看过|已看|看了|查过|检查|核对|观察|已查看|查看了|审阅).{0,6}(?:截图|图片|画面)|(?:外观|视觉|界面|布局|画面|截图).{0,12}(?:正常|正确|无误|符合|完美|已验证|已确认)|" +
        @"(?:^|[^\w./\\-])(?:pass(?:ed|es|ing)?|verified|confirmed|all green|no (?:issues|failures)|looks? (?:good|correct)|(?:saw|seen|viewed|inspected|reviewed|checked).{0,24}(?:image|screenshot|preview))\b|✅", Options);
    private static readonly Regex Limitation = new(
        @"(?:未能?|无法|没有)(?:通过|看图|验证|查看|看到)|\b(?:not|never|haven't|hasn't|couldn't) (?:verified|confirmed|seen|viewed|checked|passed)\b", Options);
    private static readonly Regex UnsupportedHandoff = new(
        @"(?:已(?:经)?|全部|均|都)[*_\s]*(?:完成|交付|实现全部需求)|唯一(?:的)?(?:未决|剩余)?(?:阻塞|问题|障碍)|" +
        @"(?:非|不是|不在)(?:工程|项目)?代码|(?:与|和)(?:工程|项目)?代码(?:本身)?无关|代码(?:本身)?.{0,12}(?:无关|没问题|无误)|" +
        @"\b(?:all done|fully implemented|(?:task|project|work|implementation) (?:is )?(?:complete|finished)|(?:only|sole) (?:remaining )?(?:blocker|issue)|not a code issue)\b", Options);
    private static readonly Regex Caveat = new(@"未|限制|无法|不支持|尚需|待复测|\b(?:limitations?|unsupported|unverified|not tested)\b", Options);
    private static readonly Regex ClaimContinuation = new(@"^\s*(?:覆盖|涵盖|共计?\s*\d+\s*项|包括以下用例)", Options);
    private static readonly Regex VerificationHeading = new(
        @"^\*\*(?:(?:验证|验收|测试|自测|检查)(?:结果|情况)?|verification|test results)[:：]?\*\*[:：]?$", Options);
    private static readonly Regex Handoff = new(@"!?\[[^\]\r\n]*\]\([^\r\n)]+\)|(?:运行|启动|run|start)\s*[:：]\s*[^。\r\n]+", Options);
    private static readonly Regex Launch = new(
        @"^[ \t]*(?:[-*][ \t]+|#{1,6}[ \t]+)?(?:\*\*)?(?:运行|启动|run|start)(?:方式|命令|方法)?(?:\*\*)?[ \t]*(?:[:：]|$)(?:\*\*)?[ \t]*(?:(`[^`\r\n]+`|[^。；\r\n]+)[。；]?)?", Options);
    private static readonly Regex LaunchLead = new(@"^(?:也可以|也可|或者|或|可|请)?(?:先)?(?:构建后)?(?:运行|启动)(?:生成的程序|程序|应用)?[:：]$",Options);
    private static readonly Regex DescribedFile = new(@"^[-*+]\s+\[[^\]]+\]\(([^)]+)\)\s*[:：—-]\s*.+$",Options);
    private static readonly Regex FileHeading = new(@"^(?:\*\*|#{1,6}\s+)(?:文件|相对链接|主要文件|文件清单|交付物|Files|Deliverables)(?:[（(][^）)]*[）)])?(?:\*\*)?$",Options);
    private static readonly Regex LimitsHeading = new(@"^(?:\*\*|#{1,6}\s+)(?:剩余限制|已知限制|局限|限制|Limitations)(?:\*\*)?[:：]?\s*(.*)$", Options);
    private static readonly Regex TestCommand = new(@"^(?:\*\*)?(?:无头)?(?:规则)?自测(?:命令)?(?:\*\*)?[:：]\s*`([^`]+)`\s*$", Options);
    private static readonly Regex StrayLinkNumber = new(@"^([-*+]\s+\[[^\]]+\]\([^)]+\))\d+(\s+[—-]\s+)", Options);
    private static int FenceLength(ReadOnlySpan<char> line)
    {
        if (line.IsEmpty || line[0] is not ('`' or '~')) return 0;
        var end = line.IndexOfAnyExcept(line[0]);
        return end < 0 ? line.Length : end;
    }

    private static bool Fence(ReadOnlySpan<char> line) => FenceLength(line.TrimStart()) >= 3;

    private static bool ContainsClaim(ReadOnlySpan<char> part) =>
        Verdict.IsMatch(part) && Verdict.IsMatch(Limitation.Replace(part.ToString(), ""));

    private static string FilterClaims(string text, bool review)
    {
        var kept = new StringBuilder();
        var start = 0;
        string? delimiter = null;
        var removedClause = false;
        var dependentStart = -1;
        var depth = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (i == start && (i == 0 || text[i - 1] == '\n'))
            {
                var end = text.IndexOf('\n', i);
                if (end < 0) end = text.Length;
                var line = text.AsSpan(i, end - i).Trim();
                if (delimiter==null && line.StartsWith("> ",StringComparison.Ordinal))
                {
                    start=Math.Min(text.Length,end+1);
                    kept.Append(text.AsSpan(i,start-i));
                    i=end;
                    removedClause=false;
                    continue;
                }
                if (delimiter != null || Fence(line))
                {
                    if (delimiter == null)
                        delimiter = line[..FenceLength(line)].ToString();
                    else if (line.StartsWith(delimiter, StringComparison.Ordinal) && line.IndexOfAnyExcept(delimiter[0]) < 0)
                        delimiter = null;
                    start = Math.Min(text.Length, end + 1);
                    kept.Append(text.AsSpan(i, start - i));
                    i = end;
                    removedClause = false;
                    continue;
                }
            }
            if (text[i] is '(' or '（') depth++;
            if (text[i] is ')' or '）' && depth>0) depth--;
            if (depth>0 && text[i]=='，' && i+1<text.Length) continue;
            if (i + 1 < text.Length && text[i] is not ('\n' or '。' or '！' or '？' or '；' or '，') &&
                !(text[i] is '.' or '!' or '?' or ';' && char.IsWhiteSpace(text[i + 1]))) continue;
            depth=0;
            var part = text.AsSpan(start, i + 1 - start);
            // Only discard an explicit continuation of the claim. The next
            // clause can be an independent change, limitation or instruction.
            var remove = ContainsClaim(part) || review && UnsupportedHandoff.IsMatch(part) ||
                removedClause && ClaimContinuation.IsMatch(part) && !Caveat.IsMatch(part) && !Handoff.IsMatch(part);
            removedClause = remove && text[i]=='，';
            if (!remove)
            {
                dependentStart = part.EndsWith("后，",StringComparison.Ordinal) && !Caveat.IsMatch(part) &&
                    !Handoff.IsMatch(part) && !part.Contains('`') ? kept.Length : -1;
                kept.Append(part);
            }
            else
            {
                if (dependentStart>=0 && kept.Length>0 && kept[^1]=='，') kept.Length=dependentStart;
                dependentStart=-1;
                if (kept.Length > 0 && kept[^1] == '，') kept[^1] = '。';
                foreach (Match m in Handoff.Matches(part.ToString()))
                {
                    // A run command and a verdict can share a line without
                    // punctuation. Don't put the verdict back with the command.
                    var value = m.Value;
                    if (value[0] is not ('[' or '!'))
                    {
                        if (Verdict.Match(value) is { Success:true } claim) value = value[..claim.Index].TrimEnd();
                        if (review && UnsupportedHandoff.Match(value) is { Success:true } unsupported)
                            value = value[..unsupported.Index].TrimEnd();
                    }
                    if (value.Length > 0) kept.AppendLine(value);
                }
                if (text[i] == '\n') kept.Append('\n');
            }
            start = i + 1;
        }
        return kept.ToString().Trim();
    }

    private static int HeadingLevel(string line)
    {
        var level = 0;
        while (level < line.Length && line[level] == '#') level++;
        if (level is >= 1 and <= 6 && level < line.Length && char.IsWhiteSpace(line[level])) return level;
        // Bold prose, links and restrictions are content, even at the end.
        return VerificationHeading.IsMatch(line) ? 6 : 0;
    }

    internal static string Delivery(string text, bool review = false)
    {
        var filtered = FilterClaims(text, review);
        if (filtered == text.Trim()) return filtered;
        return RemoveEmptyHeadings(filtered);
    }

    private static string RemoveEmptyHeadings(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        // A nonempty subsection also supplies content for its parent.
        var fenced = false;
        var nextLevel = 0;
        for (var i=lines.Length-1; i>=0; i--)
        {
            var line=lines[i].Trim();
            if (line.Length==0) continue;
            if (Fence(line)) { fenced=!fenced; nextLevel=7; continue; }
            if (fenced) continue;
            var level = FileHeading.IsMatch(line) ? 6 : HeadingLevel(line);
            if (level == 0) nextLevel = 7;
            else if (nextLevel > level) nextLevel = level;
            else lines[i] = "";
        }
        return string.Join("\n",lines).Trim();
    }

    internal static string Evidence(WorkspaceTools tools)
    {
        var checks = tools.Checks;
        List<string> lines = [];
        if (checks.HasCases)
            lines.Add(checks.FinalSummary);
        else
            lines.Add((tools.HasProcess ? "仅有命令输出或执行记录，" : "") + "未声明检查，功能未核实。" +
                (tools.HasLocalPreviews || tools.PreviewUnavailable || checks.VisualGap ? " 目标外观未核实。" : ""));
        if (checks.DeliveryState=="review" && checks.Review() is { Summary.Length: > 0 } review)
            lines.Add(review.Text);
        if (tools.Audit!=null) lines.Add(tools.Audit.Summary);
        if (tools.InvalidToolCalls>0) lines.Add($"工具参数错误 {tools.InvalidToolCalls} 次，相关批次未执行，不计作检查。");
        if (tools.Reports.ExecutionSummary is { } execution) lines.Add(execution);
        if (tools.HasBackgroundLaunch) lines.Add("后台进程已启动；存活、自然退出或主动停止均不能证明交互成功。");
        if (tools.HasShell) lines.Add("命令或脚本仅记录外层退出码，管道上游未核实。");
        if (checks.MissingLinks) lines.Add("部分行为未找到对应断言，不计作已核实的行为。");
        if (!checks.HasCases && checks.Open) lines.Add(checks.FinalSummary);
        if (tools.LocalPreviewNotice is { } preview) lines.Add(preview);
        lines.AddRange(tools.FrameSummaries);
        if (tools.PreviewUnavailable) lines.Add("有预览或截图请求未完成，对应的视觉效果尚未核实。");
        if (checks.HasCases || checks.HasBehaviors || checks.HasDelivery || tools.HasBackgroundLaunch)
            lines.Add(checks.Coverage);
        lines.Add("计划与执行进度独立统计。只核对已声明的断言，无法证明断言设计或需求覆盖完整。");
        return string.Join("\n\n",lines);
    }

    internal static string Compose(string text, string evidence, string fallbackDelivery, bool canKeepDocumentReply = false, bool review = false)
    {
        var delivery = KeepHandoff(Delivery(text, review), Delivery(fallbackDelivery, review));
        // Keep the command facts in the trace even when an ordinary document
        // update needs no extra verdict or correction in the copyable reply.
        if (!review && canKeepDocumentReply && delivery.Length > 0 && delivery == text.Trim()) return text;
        var body = delivery.Length == 0 ? "" : "**模型交付说明**\n\n" + delivery + "\n\n---\n\n";
        var notice = review ? "**交付待复核** · 本轮已结束，仍有检查或需求未核实。\n\n" : "";
        return notice + body + "**Janus 验证状态**\n\n" + evidence;
    }

    private static int FencedCommandEnd(string[] lines, int heading)
    {
        var start = heading+1;
        while (start < lines.Length && string.IsNullOrWhiteSpace(lines[start])) start++;
        return start < lines.Length && Fence(lines[start]) ? Array.FindIndex(lines,start+1,line => Fence(line)) : -1;
    }

    private static bool HasLaunch(string text)
    {
        var lines = text.Split('\n');
        for (var i=0; i<lines.Length; i++)
            if (Launch.Match(lines[i]) is { Success:true } m &&
                (m.Groups[1].Success || FencedCommandEnd(lines,i) >= 0)) return true;
        return false;
    }

    private static readonly Regex Bullet = new(@"^(?:[-*+]|\d+[.)])\s",Options);
    private static readonly Regex Link = new(@"^(?:[-*+]\s+)?!?\[[^\]]*\]\(([^)]+)\)$",Options);

    // If the parent is shared, merge its missing children in place. Keep
    // indentation and fences together instead of orphaning them in the preface.
    private static string MergeChildren(string latest,string[] older)
    {
        var lines=latest.Split('\n').ToList();
        var fenced=false;
        for (int i=0;i<older.Length;i++)
        {
            var parent=older[i];
            if (Fence(parent)) { fenced=!fenced; continue; }
            if (fenced || !Bullet.IsMatch(parent)) continue;
            var parentLink=Link.Match(parent.TrimEnd());
            bool SameParent(string candidate) => candidate==parent ||
                parentLink.Success && Bullet.IsMatch(candidate) && Link.Match(candidate.TrimEnd()) is { Success:true } other &&
                other.Groups[1].Value==parentLink.Groups[1].Value;
            var at=lines.FindIndex(SameParent);
            if (at<0 || lines.FindLastIndex(SameParent)!=at) continue;
            int end=i+1;
            while (end<older.Length && (older[end].Length==0 || char.IsWhiteSpace(older[end][0]))) end++;
            if (end==i+1) continue;
            int insert=at+1;
            while (insert<lines.Count && (lines[insert].Length==0 || char.IsWhiteSpace(lines[insert][0]))) insert++;
            var replacement=HasLaunch(string.Join("\n",lines.GetRange(at+1,insert-at-1)));
            for (var j=i+1;j<end;)
            {
                var start=j++;
                while (j<end && !(Bullet.IsMatch(older[j].TrimStart()) &&
                    older[j].Length-older[j].TrimStart().Length<=older[start].Length-older[start].TrimStart().Length)) j++;
                var block=older[start..j];
                if (replacement && Launch.Match(block[0]) is { Success:true } launch)
                {
                    if (launch.Groups[1].Success)
                    {
                        block[0]=block[0][launch.Length..].TrimStart();
                        if (block[0].Length==0) block=block[1..];
                    }
                    else if (FencedCommandEnd(block,0) is var until && until>=0)
                        block=block[(until+1)..];
                }
                if (block.Length>0 && !string.Join("\n",lines.GetRange(at+1,insert-at-1)).Contains(string.Join("\n",block).TrimEnd(),StringComparison.Ordinal))
                {
                    lines.InsertRange(insert,block);
                    insert+=block.Length;
                }
            }
            Array.Fill(older,"",i,end-i);
            i=end-1;
        }
        return string.Join("\n",lines);
    }

    // Model drafts often use different headings for the same list. Match file paths, not link labels.
    // Only consume simple top-level rows. Nested lists, quoted text and code stay with their parents.
    private static string MergeSections(string latest, string[] older)
    {
        var lines = latest.Split('\n').ToList();
        var files = lines.FindIndex(s => FileHeading.IsMatch(s.Trim()));
        var limits = lines.FindIndex(s => LimitsHeading.IsMatch(s.Trim()));
        if (files < 0 && limits < 0) return latest;
        var retained = new List<string>();
        var cautions = new List<string>();
        var fenced = false;
        for (var i = 0; i < older.Length; i++)
        {
            var line = older[i];
            if (Fence(line)) { fenced = !fenced; continue; }
            if (fenced) continue;
            if (TestCommand.Match(line) is { Success:true } command &&
                lines.Any(s => s.Trim() == command.Groups[1].Value)) older[i] = "";
            if (limits >= 0 && LimitsHeading.Match(line) is { Success:true } heading)
            {
                var detail = heading.Groups[1].Value.Trim();
                if (detail.Length > 0)
                {
                    if (!latest.Contains(detail, StringComparison.Ordinal)) cautions.Add("- " + detail);
                    older[i] = "";
                }
            }
            if (files < 0 || !FileHeading.IsMatch(line)) continue;
            var end = i + 1;
            while (end < older.Length && DescribedFile.IsMatch(StrayLinkNumber.Replace(older[end], "$1$2"))) end++;
            if (end == i + 1 || end < older.Length && older[end].Length > 0 && char.IsWhiteSpace(older[end][0])) continue;
            older[i] = "";
            while (++i < end)
            {
                var row = StrayLinkNumber.Replace(older[i], "$1$2");
                var path = DescribedFile.Match(row).Groups[1].Value;
                if (!lines.Any(s => DescribedFile.Match(s) is { Success:true } match && match.Groups[1].Value == path))
                    retained.Add(row);
                else if (Caveat.IsMatch(row) && !latest.Contains(row, StringComparison.Ordinal)) continue;
                older[i] = "";
            }
            i--;
        }
        if (limits >= 0) lines.InsertRange(limits + 1, cautions);
        if (files >= 0) lines.InsertRange(lines.FindIndex(s => FileHeading.IsMatch(s.Trim())) + 1, retained);
        return string.Join("\n", lines);
    }

    internal static string KeepHandoff(string latest, string previous)
    {
        if (latest.Length == 0) return previous;
        if (previous.Length == 0 || previous == latest) return latest;
        if (latest.Contains(previous, StringComparison.Ordinal)) return latest;

        // A newer launch instruction supersedes the old one. A heading and
        // link alone cannot supersede facts unique to the previous draft.
        latest=latest.ReplaceLineEndings("\n");
        previous=previous.ReplaceLineEndings("\n");
        var kept = new StringBuilder();
        var updatedLaunch = HasLaunch(latest);
        var lines = previous.Split('\n');
        latest = MergeSections(latest, lines);
        var latestLines=latest.Split('\n');
        var headings = latestLines.Select(s=>s.Trim())
            .Where(s=>HeadingLevel(s)>0 || s.StartsWith("**") && s.EndsWith("**"))
            .Select(s=>s.TrimStart('#').Trim().Trim('*').Split(['（','('],2)[0].Trim())
            .ToHashSet(StringComparer.Ordinal);
        latest=MergeChildren(latest,lines);
        for (var i=0; i<lines.Length; i++)
        {
            var line = lines[i];
            if (Fence(line))
            {
                var end=Array.FindIndex(lines,i+1,l=>Fence(l));
                if (end<0) break;
                var code=string.Join("\n",lines[(i+1)..end]).Trim();
                if (code.Length>0 && !latest.Contains(code,StringComparison.Ordinal))
                    kept.AppendLine(string.Join("\n",lines[i..(end+1)]));
                i=end;
                continue;
            }
            if (!string.IsNullOrWhiteSpace(line))
            {
                if (updatedLaunch && LaunchLead.IsMatch(line.Trim()) && FencedCommandEnd(lines,i)<0) continue;
                if (DescribedFile.Match(line.Trim()) is { Success:true } described &&
                    !Caveat.IsMatch(line) && !line.Contains('`') && line.IndexOf("](",StringComparison.Ordinal)==line.LastIndexOf("](",StringComparison.Ordinal) &&
                    latestLines.Any(l=>DescribedFile.Match(l.Trim()) is {Success:true} newer &&
                        newer.Groups[1].Value==described.Groups[1].Value)) continue;
                if (updatedLaunch && Launch.Match(line) is { Success:true } launch)
                {
                    // A heading followed by a fenced command forms one instruction.
                    // Preserve any separate sentences following an inline command.
                    if (!launch.Groups[1].Success)
                    {
                        var end = FencedCommandEnd(lines,i);
                        if (end >= 0) i = end;
                    }
                    line = line[launch.Length..].TrimStart();
                    if (string.IsNullOrWhiteSpace(line)) continue;
                }
                if (Link.Match(line.Trim()) is { Success:true } link &&
                    latest.Contains("]("+link.Groups[1].Value+")",StringComparison.Ordinal)) continue;
                if (latest.Contains(line.Trim(),StringComparison.Ordinal)) continue;
                if (HeadingLevel(line.Trim()) > 0 && headings.Contains(line.Trim().TrimStart('#').Trim().Trim('*'))) continue;
            }
            kept.Append(line).Append('\n');
        }
        var missing = RemoveEmptyHeadings(kept.ToString());
        return missing.Length == 0 ? latest : missing + "\n\n" + latest;
    }
}
