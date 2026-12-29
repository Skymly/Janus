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
            p.Value.Result is { Run:not null,Visual:null }).Take(8).ToArray();
        if (pending.Length==0) return "";
        var prior=pending[0].Value.Result;
        return $" · 历史待核对 {string.Join(", ",pending.Select(p=>p.Key.Case+"@"+p.Value.Result.Run))} · "+
            (RevisionBarrier(prior,next) ?? ChangeKind(prior,next)) +
            (next.Complete && next.Passed.Length>0 ? $" · 修订等价时 ConfirmCheckRevision retest={next.Run}" : "");
    }

    internal CheckResult? Retest(CheckRevision link) =>
        _latest.TryGetValue((link.CheckId,link.Scope),out var next) && next.Run==link.Retest ? next : null;

    internal bool RequiresReview(CheckRevision link) =>
        Retest(link)?.Artifact is { } current &&
        _cases.TryGetValue(new(link.CheckId,link.Scope,link.OldCase),out var old) &&
        old.Result.Artifact?.Output!=current.Output;

    internal bool ConfirmRevision(CheckRevision link,bool validateOnly=false)
    {
        lock (_used)
        {
            var key = _cases.Keys.FirstOrDefault(k => k.Id == link.CheckId && k.Scope == link.Scope &&
                k.Case == link.OldCase && _cases[k].Result.Run == link.Failure);
            var replacement=key with { Case=link.NewCase };
            if (string.IsNullOrWhiteSpace(link.Reason) || link.Reason.Length>240 || link.Reason.Any(char.IsControl) ||
                !CheckResult.Valid(link.NewCase) || !CheckResult.Valid(link.OldCase) ||
                !_cases.TryGetValue(key,out var old) || old.State!="失败" ||
                old.Result is not { Native:null,Build:null,Visual:null,Stamp:not null,Run:not null,Probe:not null } prior ||
                prior.Run!=link.Failure || link.Retest==link.Failure ||
                Retest(link) is not { Native:null,Build:null,Complete:true,Visual:null,Stamp:not null,Probe:not null,Run:not null } next ||
                FindCase(next, link.NewCase) != replacement ||
                next.Version!=Version || prior.Stamp.Workspace!=next.Stamp.Workspace || prior.Stamp.Scope!=next.Stamp.Scope ||
                next.MissingInputs || prior.Artifact!=null && (next.Artifact?.Path!=prior.Artifact.Path ||
                    prior.Observed?.Except(next.Passed.Concat(next.Failed).Append(link.OldCase)).Any()==true) ||
                !validateOnly && !link.Reviewed && RequiresReview(link) ||
                next.Probe==prior.Probe && prior.Stamp.Content==next.Stamp.Content ||
                !next.Passed.Contains(link.NewCase) || next.Failed.Contains(link.OldCase) ||
                key!=replacement && (!_cases.TryGetValue(replacement,out var valid) || valid.Result.Run!=next.Run ||
                    Pending(valid) || Earlier(valid) || next.Passed.Contains(link.OldCase) || prior.Passed.Contains(link.NewCase)) ||
                key!=replacement && _assigned.TryGetValue(replacement,out var former) && former!=key ||
                _used.Contains((prior.Run,link.OldCase)) || _used.Contains((next.Run,link.NewCase))) return false;
            if (validateOnly) return true;
            _used.Add((prior.Run,link.OldCase));
            _used.Add((next.Run,link.NewCase));
            if (key==replacement) RecordPass(key,next,false);
            else
            {
                _assigned[replacement]=key;
                _cases.Remove(key);
            }
            RememberResolution($"{link.CheckId}/{link.Scope}/{link.OldCase} → {link.NewCase} · {ChangeKind(prior,next)} · 测试修订已确认，非产品修复证明");
            return true;
        }
    }
}

public sealed partial class WorkspaceTools
{
    internal async Task<string> ConfirmCheckRevisionAsync(string checkId,string scope,string failure,string oldCase,
        string retest,string newCase,string reason)
    {
        var link=new CheckRevision(checkId,scope,failure,oldCase,retest,newCase,reason);
        // A recompiled assertion is opaque. A new hash and a model-written
        // reason cannot prove it is as strong as the previous test.
        if (Checks.RequiresReview(link) && Checks.Retest(link) is { } candidate && Checks.ConfirmRevision(link,validateOnly:true))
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
        if (Checks.Retest(link) is not { Stamp:not null } run ||
            run.Artifact is { } used && await new VerificationInputs(_request.Workspace,_cancellationToken).CaptureAsync([used.Path])!=used.Output ||
            await new VerificationInputs(_request.Workspace,_cancellationToken).CaptureAsync(run.Inputs)!=run.Stamp ||
            !Checks.ConfirmRevision(link))
        {
            _toolOutcome=ToolOutcome.Unverified;
            return "未确认。核对同目标、原依赖、未使用的失败引用和最新完整复测中的对应 PASS。";
        }
        await EmitToolCallAsync(new ToolCallEvent(_request.SessionId,_request.TurnId,OperationId+":revision",
            CheckResult.Server,"Revision",JsonSerializer.Serialize(link),CommandExecutionStatus.Completed,
            $"测试修订已确认 · {oldCase} → {newCase} · 不新增断言"),settles:false);
        return Checks.FinalSummary;
    }
}
