namespace Janus.Runtime;

// The plan records work. A missing route or declined upload still qualifies the
// handoff, but cannot turn completed functional checks into failed checks.
internal sealed partial class VerificationLedger
{
    internal string? VisionUnavailable { get; set; }
    internal bool VisionDisabled { get; set; }
    internal bool VisionDeclined { get; private set; }
    private bool CanInspect(Acceptance row) =>
        VisionUnavailable == null && !VisionDeclined && row.Reason == null &&
        !_deferred.ContainsKey((row.CheckId!,row.Scope!));

    internal bool BlocksVerificationStep => NeedsReview || LayoutGap ||
        _behaviors.Values.Any(row => row.Kind == "visual"
            ? PendingVision(row) && CanInspect(row) : MissingLink(row));

    private static string CaptureHint(Acceptance row)
    {
        if (row.Names is not [var name] || name.Length > 57)
            return $"{row.Id} 对每个目标分别使用 CaptureAvalonia 和单个 caseName（最长 57 字符）";
        return $"CaptureAvalonia visualCheck={name} scope={row.Scope} inspect=true，" +
            $"用 DeclareBehavior id={row.Id} 关联 checkId=vision-{name} caseName={name}";
    }

    internal readonly record struct ReviewReport(string Codes,string Summary,string Action,bool Failed)
    {
        internal string Text => Action.Length==0 ? Summary : Summary+" · "+Action;
    }

    private string NextAction(Evidence e) =>
        e.Result.Execution is "未获授权" or "Hook 拦截，未执行" ? "保留限制，勿重复申请" :
        e.Result.Execution=="未启动" ? "未能启动，请核对运行环境和依赖" :
        e.Result.Manifest is { } manifest ? manifest.Detail :
        e.Result.Visual!=null ? "核对外观，修改后对同一目标和问题复测" :
        e.ValidThrough<Version ? "相关输入有变，按原范围复测" :
        e.Blocked!=null ? "按原检查核对复测条件，勿重复同一请求" :
        e.State=="失败" ? "修复后按原断言复测" : "核对原检查及执行条件";

    internal ReviewReport Review()
    {
        var pending = _cases.Where(p=>Pending(p.Value)).ToArray();
        var functional = pending.Where(p=>p.Value.Result.Visual==null).OrderByDescending(p=>p.Value.State=="失败").ToArray();
        var failed = functional.Any(p=>p.Value.State=="失败");
        var inspected = pending.Where(p=>p.Value.Result.Visual!=null).ToArray();
        var visualFailed = inspected.Any(p=>p.Value.State=="失败");
        var visual = _behaviors.Values.Where(PendingVision).ToArray();
        var functionalRows = _behaviors.Values.Where(r=>r.Kind!="visual" && BehaviorGap(r)).ToArray();
        var missing = functionalRows.FirstOrDefault(MissingLink);
        List<string> codes=[], labels=[], actions=[];
        void Add(string code,string label) { codes.Add(code); labels.Add(label); }
        if (failed) Add("functional-failure","功能检查失败");
        if (functional.Any(p=>p.Value.State!="失败") || missing!=null || functionalRows.Any(r=>!r.Names.Any(n=>
                TryEvidence(r,n,out var e) && e.State=="失败")))
            Add("functional-pending","功能待核实");
        if (functional.Length>0)
        {
            var (key,e) = functional[0];
            actions.Add($"{key.Id}/{key.Scope}/{key.Label} · {NextAction(e)}");
        }
        if (missing!=null) actions.Add("缺少对应断言"+MappingHint(missing));
        else if (functional.Length==0 && functionalRows.FirstOrDefault() is { } row)
            actions.Add($"{row.Id} · {CoverageStatus(row)}");
        if (LayoutGap) { Add("layout","布局待复核"); actions.Add(LayoutSummary.Split('\n')[0]); }
        if (visualFailed)
        {
            Add("visual-failure","视觉检查失败");
            var (key,e)=inspected.First(p=>p.Value.State=="失败");
            actions.Add($"{key.Id}/{key.Scope}/{key.Case} · {NextAction(e)}");
        }
        var waiting=visual.Where(r=>!r.Names.Any(n=>TryEvidence(r,n,out var e) &&
            e.Result.Visual!=null && e.State=="失败")).ToArray();
        var pendingImage=waiting.Length!=0 || _deferred.Count!=0 || inspected.Any(p=>p.Value.State!="失败");
        if (pendingImage) Add("visual-pending","视觉待验收");
        if (functional.Any(p=>p.Value.Result.Execution=="未启动") ||
            (pendingImage || visualFailed) && VisionUnavailable!=null && !VisionDisabled ||
            _deferred.Values.Any(x=>x.Code is "TIMEOUT" or "UNAVAILABLE" or "OverBudget"))
            Add("environment","环境受限");
        if (pendingImage || visualFailed)
        {
            if (VisionUnavailable!=null) actions.Add(VisionUnavailable);
            else if (VisionDeclined) actions.Add("传图未获同意，本轮不再自动申请。");
            else
            {
                if (_deferred.Count!=0) actions.Add(_deferred.Values.First().Message);
                if (waiting.FirstOrDefault(CanInspect) is { } capture) actions.Add(CaptureHint(capture));
                else if (pendingImage && _deferred.Count==0) actions.Add("尚无当前版本的独立检查结论，请核对受检范围。");
            }
        }
        return new(string.Join(",",codes),string.Join(" · ",labels),string.Join("。",actions.Select(a=>a.TrimEnd('。'))),failed || visualFailed);
    }
}
