using System.Text.RegularExpressions;

namespace Janus.Runtime;

// Applies only to buffered, intermediate tool narration. Keep the first intent
// in place; never overwrite a past Item or suppress a final response.
internal sealed class ProgressMessages
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex Intent = new(
        @"复测|复核|复跑|重跑|验证|自测|检查|收尾|汇总|交付|\b(?:(?:re)?check(?:ing)?|verify|verifying|rerun|wrap up|finalize)\b", Options);
    private static readonly Regex BoardAcknowledgement = new(
        @"^\s*任务板(?:状态)?(?:已确认(?:在案)?|已同步|已核对|正常)(?:[（(：:，,\s]*(?:t\d+(?:\s*[-–至]\s*t\d+)?|其余[一二三四五六七八九十\d]+项)\s*(?:进行中|已完成|待处理)[）)]?)*[。；;：:，,\s]*", Options);
    private static readonly Regex Filler = new(
        @"现在|正在|接下来|随后|再次|重新|继续|最后的?|一次|一遍|一轮|然后|之后|准备|开始|做完|进行|即可|就可|再|将|做|仅[用以]|[一二两三四五六七八九十]+项|[。：！\s.!:]+|\b(?:now|again|then|i'll|i will)\b", Options);
    private static readonly Regex Separator = new(@"[，、；,;]|并且?|以及|\band\b", Options);
    private static readonly Regex Startup = new(@"(?:复启|启动|重启)(?:窗口|程序)?冒烟", Options);
    private static readonly Regex NextAction = new(@"[，,；;]\s*(?:并且?|然后)?(?:确认|核对|检查|读取|查看|记录|测试|验证)", Options);
    private static readonly Regex Finding = new(
        @"成功|失败|错误|异常|问题|发现|修复|原因|阻塞|限制|缺少|未|不能|无法|需要|已|完成|通过|结果|改用|--|\d|[`/\\\[\]\n?？]|\b(?:succeeded|passed|failed|error|blocked|fixed|found|cannot|not)\b", Options);
    private readonly HashSet<string> _announced = new(StringComparer.OrdinalIgnoreCase);
    private int _revision;

    internal void Reset() => _announced.Clear();

    internal string? Filter(string text, int revision)
    {
        if (revision != _revision) { Reset(); _revision = revision; }
        text = BoardAcknowledgement.Replace(text, "", 1);
        if (text.Length == 0) return null;
        if (text.Length > 100 || !Intent.IsMatch(text)) return text;
        // A plan heading may itself mention unverified items. Split it before
        // classifying the message, but never shorten a diagnostic heading.
        var separator=text.IndexOfAny(['，',',','；',';','。']);
        if (separator>0 && separator+1<text.Length)
        {
            var prefix=text[..separator];
            var remainder=text[(separator+1)..].TrimStart();
            if (Intent.IsMatch(prefix) && !Finding.IsMatch(prefix) && Finding.IsMatch(remainder) &&
                !Remember(prefix)) return remainder;
        }
        if (NextAction.Match(text) is { Success:true } split)
        {
            var lead = text[..split.Index];
            var colon = lead.IndexOfAny(['：',':']);
            if (colon > 0 && Intent.IsMatch(lead.AsSpan(0,colon))) lead = lead[(colon+1)..];
            if (Intent.IsMatch(lead) && !Finding.IsMatch(lead))
            {
                var next = text[(split.Index+1)..].TrimStart();
                var fresh = Remember(lead);
                if (Finding.IsMatch(text)) return text;
                var added = Remember(next);
                if (fresh) return text;
                return added ? next : null;
            }
        }
        if (Finding.IsMatch(text))
        {
            // Do not put facts in the intent set. A mixed update can still
            // end in a complete, already announced plan.
            var end = text.LastIndexOfAny(['，',',','；',';','。']);
            if (end == text.Length-1) end = text.AsSpan(0,end).LastIndexOfAny("，,；;。");
            if (end <= 0) return text;
            var fact = text[..end].TrimEnd();
            var plan = text[(end+1)..].Trim();
            if (!Finding.IsMatch(fact) || !Intent.IsMatch(plan) || Finding.IsMatch(plan) || Remember(plan))
                return text;
            return fact + (text[end] is ',' or ';' ? "." : "。");
        }
        return Remember(text) ? text : null;
    }

    private bool Remember(string text)
    {
        // A later plan may name only a subset of an earlier list. Remember
        // each subject, so adding a different one still produces an update.
        var topics = Separator.Split(text)
            .Select(part => Startup.Replace(Filler.Replace(Intent.Replace(part,""),""),"启动冒烟").Replace("重建","构建"))
            .Where(part => part.Length != 0).DefaultIfEmpty("");
        var publish = false;
        foreach (var topic in topics) publish |= _announced.Add(topic);
        return publish;
    }
}
