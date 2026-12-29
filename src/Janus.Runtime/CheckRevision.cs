using System.Text.Json;

namespace Janus.Runtime;

internal sealed record CheckRevision(string CheckId,string Scope,string Failure,string OldCase,
    string Retest,string NewCase,string Reason,bool Reviewed=false);

internal sealed partial class VerificationLedger
{
    private readonly Dictionary<(string,string),CheckResult> _latest = [];
    private readonly HashSet<(string Run,string Name)> _used = [];
    // Repeating a successful invocation changes its run ID. It does not
    // create a second independent replacement for another failed case.
    private readonly Dictionary<CaseKey,CaseKey> _assigned = [];
    private readonly List<string> _resolutions = [];
    private void RememberResolution(string message) => _resolutions.Add(message);

    // Roles describe declared boundaries, never file-name guesses. Compare actual bytes
    // of the same disjoint roots, including fixtures and configuration.
    private static string ChangeKind(CheckResult a,CheckResult b)
    {
        if (a.Stamp?.Scope!=b.Stamp?.Scope) return "依赖范围变化";
        if (a.Roles==null || b.Roles==null || a.Digests==null || b.Digests==null) return "输入未分离，无法归因";
        var changed=new HashSet<string>();
        for (int i=0;i<a.Roles.Length;i++)
        {
            int j=Array.IndexOf(b.Inputs!,a.Inputs![i]);
            if (j<0 || a.Roles[i]!=b.Roles[j]) return "依赖角色变化";
            if (a.Digests[i]!=b.Digests[j]) changed.Add(a.Roles[i]);
        }
        if (a.Probe!=b.Probe) changed.Add("test");
        if (changed.Contains("mixed")) return "混合输入变化，无法归因";
        if (changed.Overlaps(["fixture","config"])) return "夹具或配置变化";
        if (changed.Contains("test")) return changed.Contains("product") ? "实现与测试同时变化" : "仅测试修订";
        return changed.Contains("product") ? "仅声明的实现输入变化" : "内容未变";
    }

    private static string? RevisionBarrier(CheckResult prior,CheckResult next)
    {
        if (prior.Stamp==null || next.Stamp==null || prior.Visual!=null) return null;
        if (next.MissingInputs) return "已声明的输入缺失，恢复原依赖再测";
        if (prior.Inputs is { Length:>1 } paths && next.Inputs!=null &&
            paths.Any(p=>!CheckResult.Covers(next.Inputs,p)))
            return "缺失依赖 "+string.Join(", ",paths.Where(p=>!CheckResult.Covers(next.Inputs,p)))+"，恢复原范围再测";
        if (prior.Artifact!=null && next.Artifact?.Path!=prior.Artifact.Path)
            return "未确认同一目标的新产物，请重新构建并核对执行路径";
        if (prior.Artifact!=null && prior.Roles==null && next.Roles==null && prior.Stamp.Content!=next.Stamp.Content)
            return "输入未分离，需核对测试是否等价，不能推断为产品修复";
        if (prior.Roles==null && next.Roles==null) return null;
        var kind=ChangeKind(prior,next);
        return kind is "仅声明的实现输入变化" or "内容未变" ? null : kind+"，历史待核对";
    }

    internal string RevisionHint(CheckResult next)
    {
        if (next.Native!=null || next.Build!=null || next.Run==null || next.Stamp==null || next.Visual!=null) return "";
        var pending=_cases.Where(p=>p.Value.State=="失败" && p.Key.Id==next.Id && p.Key.Scope==next.Scope &&
            p.Value.Result is { Run:not null,Visual:null } prior && prior.Run!=next.Run).Take(8).ToArray();
        if (pending.Length==0) return "";
        var prior=pending[0].Value.Result;
        var summary = $" · 历史待核对 {string.Join(", ",pending.Select(p=>p.Key.Case+"@"+p.Value.Result.Run))} · "+
            (RevisionBarrier(prior,next) ?? ChangeKind(prior,next));
        if (!next.Complete || next.Passed.Length==0) return summary;
        foreach (var (key,e) in pending)
        {
            var link=new CheckRevision(next.Id,next.Scope,e.Result.Run!,key.Case,next.Run,key.Case,"equivalence");
            if (ConfirmRevision(link,validateOnly:true))
                return summary+$" · 仅在测试等价时 ConfirmCheckRevision checkId={next.Id} scope={next.Scope} "+
                    $"failure={link.Failure} oldCase={key.Case} retest={next.Run} newCase={key.Case}，reason 说明等价依据";
            if (!next.Passed.Contains(key.Case))
            {
                var eligible=next.Passed.Where(name=>ConfirmRevision(link with { NewCase=name },validateOnly:true)).ToArray();
                if (eligible.Length!=0)
                    return summary+$" · 仅在测试等价时 ConfirmCheckRevision checkId={next.Id} scope={next.Scope} "+
                        $"failure={link.Failure} oldCase={key.Case} retest={next.Run}，核对 newCase 候选 {ListNames(eligible)}，reason 说明等价依据";
            }
            if (next.Passed.Contains(key.Case) && FindCase(next,key.Case)!=key)
                return summary+$" · 同名断言观察项不同，请保留 target={key.Target} observe={key.Observe} 复测，不能互相替代。";
        }
        return summary;
    }

    internal CheckResult? Retest(CheckRevision link) =>
        _latest.TryGetValue((link.CheckId,link.Scope),out var next) && next.Run==link.Retest ? next : null;

    internal bool RequiresReview(CheckRevision link) =>
        Retest(link)?.Artifact is { } current &&
        _cases.TryGetValue(new(link.CheckId,link.Scope,link.OldCase),out var old) &&
        old.Result.Artifact?.Output!=current.Output;

    internal bool ConfirmRevision(CheckRevision link,bool validateOnly=false) =>
        ApplyRevision(link,validateOnly)==null;

    // The tool, candidate hints and replay share the same acceptance rules.
    internal string? ApplyRevision(CheckRevision link,bool validateOnly)
    {
        lock (_used)
        {
            var key = _cases.Keys.FirstOrDefault(k => k.Id == link.CheckId && k.Scope == link.Scope &&
                k.Case == link.OldCase && _cases[k].Result.Run == link.Failure);
            var replacement=key with { Case=link.NewCase };
            if (string.IsNullOrWhiteSpace(link.Reason) || link.Reason.Length>240 || link.Reason.Any(char.IsControl))
                return "reason 需用 1–240 字单行说明测试等价性。";
            if (!CheckResult.Valid(link.NewCase) || !CheckResult.Valid(link.OldCase))
                return "oldCase 和 newCase 需要有效断言名。";
            if (_used.Contains((link.Failure,link.OldCase)) || _used.Contains((link.Retest,link.NewCase)))
                return "该失败或替代断言已使用，请核对现有修订记录，勿重复确认。";
            if (!_cases.TryGetValue(key,out var old) || old.State!="失败" || old.Result.Run!=link.Failure)
            {
                var known=_cases.Where(p=>p.Key.Id==link.CheckId && p.Key.Scope==link.Scope &&
                    p.Key.Case==link.OldCase && p.Value.State=="失败" && p.Value.Result.Run!=null)
                    .Select(p=>"failure="+p.Value.Result.Run+" "+p.Key.Label).Take(3).ToArray();
                return known.Length==0 ? "此 checkId、scope 和 oldCase 没有可引用的失败，请核对原检查。" :
                    "failure 需填原失败运行 ID。可用 "+string.Join("、",known);
            }
            if (old.Result is not { Native:null,Build:null,Visual:null,Stamp:not null,Run:not null,Probe:not null } prior)
                return "仅支持具有稳定输入快照的测试修订，构建、原生启动和视觉检查需原样复测。";
            if (!_latest.TryGetValue((link.CheckId,link.Scope),out var next) ||
                next is not { Native:null,Build:null,Complete:true,Visual:null,Stamp:not null,Probe:not null,Run:not null } ||
                next.Run==prior.Run || next.Version!=Version)
                return "需要当前版本的完整复测。保持原 checkId、scope、checkPaths 及观察项，用修订后的测试取得 PASS。";
            if (link.Retest!=next.Run) return $"retest 需填最新复测运行 ID，当前 retest={next.Run}。";
            if (prior.Stamp.Workspace!=next.Stamp.Workspace || prior.Stamp.Scope!=next.Stamp.Scope || next.MissingInputs)
                return "依赖缺失或范围变化，请在原工作区恢复原 checkPaths 后完整复测。";
            if (prior.Artifact!=null && (next.Artifact?.Path!=prior.Artifact.Path ||
                prior.Observed?.Except(next.Passed.Concat(next.Failed).Append(link.OldCase)).Any()==true))
                return "请对原构建产物路径和完整断言集复测，保留其他断言。";
            if (!validateOnly && !link.Reviewed && RequiresReview(link)) return "需要用户确认构建产物中的测试修订等价。";
            if (next.Probe==prior.Probe && prior.Stamp.Content==next.Stamp.Content)
                return "测试及输入均未改变，请先核对原失败原因，勿重复确认。";
            if (next.Failed.Contains(link.OldCase)) return "原断言仍失败，请先诊断并复测。";
            if (!next.Passed.Contains(link.NewCase))
                return "newCase 必须在最新复测中通过。已通过 "+ListNames(next.Passed);
            if (FindCase(next,link.NewCase)!=replacement)
                return key.Target==null ? "检查类型发生变化，请使用原测试方式复测。" :
                    $"观察项不一致，请用原 target={key.Target} observe={key.Observe} 复测，其他属性请另行声明。";
            if (key!=replacement && (!_cases.TryGetValue(replacement,out var valid) || valid.Result.Run!=next.Run ||
                Pending(valid) || Earlier(valid) || next.Passed.Contains(link.OldCase) || prior.Passed.Contains(link.NewCase)))
                return "替代断言需为当前新增且唯一对应的 PASS，同名修订请令 newCase 等于 oldCase。";
            if (key!=replacement && _assigned.TryGetValue(replacement,out var former) && former!=key)
                return "替代断言已用于另一项失败，请提供独立的等价复测。";
            if (validateOnly) return null;
            _used.Add((prior.Run,link.OldCase));
            _used.Add((next.Run,link.NewCase));
            if (key==replacement) RecordPass(key,next,false);
            else
            {
                _assigned[replacement]=key;
                _cases.Remove(key);
            }
            RememberResolution($"{link.CheckId}/{link.Scope}/{link.OldCase} → {link.NewCase} · {ChangeKind(prior,next)} · 测试修订已确认，非产品修复证明");
            return null;
        }
    }
}

public sealed partial class WorkspaceTools
{
    internal async Task<string> ConfirmCheckRevisionAsync(string checkId,string scope,string failure,string oldCase,
        string retest,string newCase,string reason)
    {
        var link=new CheckRevision(checkId,scope,failure,oldCase,retest,newCase,reason);
        string Reject(string issue)
        {
            _toolOutcome=ToolOutcome.Unverified;
            return "未确认。"+issue;
        }
        if (Checks.ApplyRevision(link,validateOnly:true) is { } issue) return Reject(issue);
        // A recompiled assertion is opaque. A new hash and a model-written
        // reason cannot prove it is as strong as the previous test.
        if (Checks.RequiresReview(link) && Checks.Retest(link) is { } candidate)
        {
            var review=await ApproveAsync(new(ApprovalKind.ConfirmRevision,
                $"确认测试修订等价且未弱化？{checkId}/{scope}：{oldCase} → {newCase}。输入：{candidate.Paths}。模型说明：{reason}。不确定时请拒绝，保留失败。",
                _request.Workspace),Guid.NewGuid().ToString("N"),explicitConsent:true);
            if (!review.Allowed)
            {
                _toolOutcome=ToolOutcome.Declined;
                return "用户未确认测试等价性，保留历史失败。请报告限制，不要重复申请。";
            }
            link=link with { Reviewed=true };
        }
        if (Checks.Retest(link) is not { Stamp:not null } run) return Reject("复测引用已过期，请核对最新运行 ID。");
        if (run.Artifact is { } used && await new VerificationInputs(_request.Workspace,_cancellationToken).CaptureAsync([used.Path])!=used.Output)
            return Reject("产物已变化或无法读取，请重建并复测原产物。");
        if (await new VerificationInputs(_request.Workspace,_cancellationToken).CaptureAsync(run.Inputs)!=run.Stamp)
            return Reject("复测后输入已变化或无法读取，请核对原依赖并复测。");
        if (Checks.ApplyRevision(link,validateOnly:false) is { } conflict) return Reject(conflict);
        await EmitToolCallAsync(new ToolCallEvent(_request.SessionId,_request.TurnId,OperationId+":revision",
            CheckResult.Server,"Revision",JsonSerializer.Serialize(link),CommandExecutionStatus.Completed,
            $"测试修订已确认 · {oldCase} → {newCase} · 不新增断言"),settles:false);
        return Checks.FinalSummary;
    }
}
