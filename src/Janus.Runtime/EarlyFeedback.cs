using System.Text.Json;

namespace Janus.Runtime;

// Observations only. Do not enumerate, parse user projects, invoke a tool or
// infer success from file names. The normal policy and tool dispatch still apply.
public sealed partial class WorkspaceTools
{
    internal bool FeedbackEnabled { get; set; }
    private readonly Lock _feedbackLock = new();
    private readonly HashSet<string> _projects = new(OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private sealed record Mark(int Step,long ElapsedMs)
    {
        public override string ToString() => $"#{Step} +{ElapsedMs} ms";
    }
    private Mark Now() => new(CurrentStep,Timer.ElapsedMs);
    private Mark? _found, _change, _diagnostic, _built, _verified;
    private string? _source;
    private (string Path,Mark When)? _recentEdit;
    private CheckResult? _lastProbe;
    private bool _dotnetMissing;
    internal string ProbeEnvironment(string[] names)
    {
        var result=EnvironmentInfo.Probe(names);
        if (names.Contains("dotnet"))
            lock (_feedbackLock) _dotnetMissing=result.Split('\n').Contains("dotnet: not found");
        return result;
    }

    private void ObservePath(string path,bool edited=false)
    {
        if (!FeedbackEnabled) return;
        path=path.Replace(Path.DirectorySeparatorChar,'/');
        if (!CheckResult.ValidInputs([path]) || VerificationInputs.PrivatePath(path)) return;
        lock (_feedbackLock)
        {
            var kind=Path.GetExtension(path);
            if (kind is ".csproj" or ".fsproj" && _projects.Count<32)
            {
                _projects.Add(path);
                _found??=Now();
            }
            if (!edited) return;
            _recentEdit=(path,Now());
            // Do not let an earlier module's green build suppress a new target.
            // Leave blocked and failing invocations in view until addressed.
            if (kind is ".cs" or ".fs" && _lastProbe is { Complete:true, Failed.Length:0, Inputs:not null } ok &&
                !ok.AffectedBy(path)) _lastProbe=null;
            _lastProbe??=Checks.PriorCheckFor(path);
            if (_lastProbe?.Inputs!=null && _lastProbe.AffectedBy(path))
            {
                _found??=Now();
                _change=Now();
            }
            if (kind is ".cs" or ".fs")
            {
                _source=path;
                _change=Now();
            }
        }
    }

    private void ObserveFeedback(CheckResult check)
    {
        if (!FeedbackEnabled || check.Visual!=null || check.Native!=null || check.Actions!=null) return;
        if (check.Inputs==null)
        {
            if (check.Execution=="Hook 拦截，未执行") lock (_feedbackLock) _lastProbe=check;
            return;
        }
        lock (_feedbackLock)
        {
            _found??=Now();
            if (_change==null && _recentEdit is { } edit && check.AffectedBy(edit.Path)) _change=edit.When;
            if (check.Failed.Length>0 || check.Execution is "编译失败" or "构建失败" or "非零退出") _diagnostic??=Now();
            if (check.Complete && check.Failed.Length==0 && check.Passed.Length>0 && check.Unobserved==null &&
                check.Excluded is not { Length:>0 } && Checks.BlockedPasses(check).Length==0)
            {
                if (check.Build!=null) _built??=Now();
                else _verified??=Now();
            }
            _lastProbe=check;
        }
    }

    internal string NextCheck
    {
        get
        {
            if (Checks.NeedsDeliveryReview && (Checks.HasCases || HasLocalPreviews) &&
                !(FeedbackEnabled && _change!=null && _lastProbe is { } recent && Checks.EditedSince(recent)))
            {
                var review=Checks.Review();
                return review.Text+
                    (Checks.BlocksVerificationStep ? "。先处理上述检查，条件不变时勿重复提交完成。" :
                        " 可结束功能任务并交付，保留外观限制，勿重复复测或申请。");
            }
            if (!FeedbackEnabled || _change==null) return "";
            const string rules="以用户顺序与授权为准，缺生成步骤或外部依赖先说明。阶段检查不替代最终全量验证。";
            if (_lastProbe is { } probe)
            {
                if (probe.Execution is "未获授权" or "未启动" or "Hook 拦截，未执行") return "已跳过检查，保留权限或启动限制，勿绕过。";
                if (Checks.EditedSince(probe))
                    return $"相关输入已改 {_change}，优先复测最小检查 {probe.Id}/{probe.Scope}。"+rules;
                if (probe.Failed.Length>0 || !probe.Complete)
                    return $"优先诊断 {probe.Id}/{probe.Scope}，按需 ReadCommandOutput 分页，先解决首个错误，勿盲目重跑。"+rules;
                if (probe.Build!=null && Checks.Build(probe.Run)!=null)
                    return $"已有构建 {probe.Run}，输入未变无需重建，可优先最小入口自检。"+rules;
                if (Checks.NeedsReview) return "仍有待核对项，先按验证记录核对原检查范围。"+rules;
                if (probe.Build==null && !Checks.EditedSince(probe))
                    return $"已有 {probe.Id}/{probe.Scope} 结果，未改变相关输入时避免无目的重复。"+rules;
            }
            if (_source==null) return "";
            var ext=Path.GetExtension(_source)+"proj";
            var targets=_projects.Where(p=>Path.GetExtension(p)==ext &&
                (Path.GetDirectoryName(p) is not { Length:>0 } dir ||
                 CheckResult.Covers([dir.Replace('\\','/')],_source)))
                .OrderByDescending(p=>Path.GetDirectoryName(p)?.Length).ToArray();
            if (targets.Length==0) return "";
            if (_dotnetMissing) return "已跳过构建建议，环境探测未找到 dotnet。";
            if (targets.Length>1 && Path.GetDirectoryName(targets[0])==Path.GetDirectoryName(targets[1]))
                return "发现多个同目录项目，先确认源文件所属目标，避免重复构建。";
            return $"候选目标 {targets[0]} · 最近编辑 {_change}。若已就绪，先 RunProcess build=true，声明 checkId、scope 和完整 checkPaths，再扩大范围。"+rules;
        }
    }

    internal async Task EmitFeedbackAsync()
    {
        if (!FeedbackEnabled || _change==null || _found==null) return;
        var end=Now();
        string?[] labels=[$"目标探测 {_found}",$"最近编辑 {_change}",
            _diagnostic==null ? null : $"首次诊断 {_diagnostic}",
            _built==null ? null : $"首次构建成功 {_built}",
            _verified==null ? null : $"首次运行验证 {_verified}",$"收尾 {end}"];
        var data=JsonSerializer.Serialize(new { Found=_found,Change=_change,Diagnostic=_diagnostic,
            Built=_built,Verified=_verified,Finish=end });
        await EmitToolCallAsync(new ToolCallEvent(_request.SessionId,_request.TurnId,_request.TurnId+":feedback",
            CheckResult.Server,"Feedback",data,CommandExecutionStatus.Completed,
            string.Join(" · ",labels.Where(x=>x!=null))),settles:false);
    }
}
