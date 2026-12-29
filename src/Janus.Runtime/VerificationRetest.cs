namespace Janus.Runtime;

internal sealed partial class VerificationLedger
{
    // Only applied changes reach Edited, both live and on recovery. Versions are local
    // to the recovered goal, not wall time or the number of command invocations.
    private readonly Dictionary<string,int> _edits = new(OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private int LastEdit(CheckResult result) => _edits
        .Where(e => result.AffectedBy(e.Key) && !CheckResult.Documentation(e.Key))
        .Select(e => e.Value).DefaultIfEmpty().Max();

    internal CheckResult? PriorCheckFor(string path) => _cases.Values.Select(x=>x.Result)
        .FirstOrDefault(x=>x.Inputs!=null && x.Native==null && x.Visual==null && x.Actions==null && x.AffectedBy(path));

    internal bool EditedSince(CheckResult result) => LastEdit(result)>result.Version;

    internal bool ReconciledLegacy { get; private set; }

    private static bool DifferentVisual(CheckResult prior, CheckResult next) =>
        prior.Visual is { } v
            ? next.Visual is not { } candidate || v.Source != candidate.Source ||
                v.Target != candidate.Target || v.Purpose != candidate.Purpose || prior.Probe != next.Probe
            : next.Visual != null && prior.Probe != next.Probe; // old previews only recorded the probe

    // Several faulty test revisions can run without a workspace edit. A bare
    // vN no longer identifies which test is being corrected after the first.
    private static string CorrectionReference(CheckResult prior) => prior.Basis == null
        ? $"v{prior.Version}"
        : $"v{prior.Version}-{CheckResult.ProbeId(prior.Probe ?? "",prior.Basis)[..12]}";

    private static bool Corrects(CheckResult prior, CheckResult next)
    {
        if (prior.Native!=null || prior.Build!=null || next.Native!=null || next.Build!=null) return false;
        if (next.Basis==null || next.Basis==prior.Basis || prior.Visual!=null || next.Visual!=null) return false;
        if (prior.Probe!=null && (prior.Probe==next.Probe || next.Probe==null || prior.Stamp==null ||
            next.Stamp?.Workspace!=prior.Stamp.Workspace || next.Stamp.Scope!=prior.Stamp.Scope)) return false;
        // Legacy clients also use named baselines. A version reference must
        // match exactly and a second correction needs the offered probe ID.
        return next.Basis==CorrectionReference(prior) ||
            (!next.Basis.StartsWith('v') && (prior.Basis==null || prior.Probe==null));
    }

    private static bool DifferentCheck(CheckResult prior, CheckResult next) =>
        DifferentVisual(prior,next) ||
        (prior.Stamp?.Workspace ?? prior.WorkspaceId) is { } workspace &&
            workspace != (next.Stamp?.Workspace ?? next.WorkspaceId) ||
        prior.Probe != null && prior.Probe != next.Probe && !Corrects(prior,next);

    // Older logs did not distinguish an oversized tree from a denied read.
    // One run can only establish a comparison point. Require the same linked
    // manifest again after another measured change in the replacement inputs.
    private bool LegacyCandidate(CheckResult prior, CheckResult next) =>
        prior is { Stamp:null, Problem:null, WorkspaceId:null, Inputs:not null,
            InputIssue:CheckResult.Unmeasured, Probe:not null } &&
        next.Inputs != null && next.Stamp != null && prior.Probe == next.Probe && LastEdit(next) > prior.Version;

    private void AnchorLegacyFailures(CheckResult run)
    {
        // A failing suite may exit nonzero and lose its positive verdicts.
        // The stable input stamp is still useful when a sibling failure
        // ties this invocation to the original manifest. Never infer a pass.
        foreach (var (key,e) in _cases)
            if (key.Id == run.Id && key.Scope == run.Scope && e.State == "失败" && e.Candidate == null &&
                LegacyCandidate(e.Result,run) && e.Result.Failed.Intersect(run.Failed).Any())
                _cases[key] = e with { Candidate = run };
    }

    private string? CorrectionBlocker(Evidence old, CheckResult next)
    {
        var prior = old.Result;
        string Block(string why) => $"本次通过未消除旧失败：{why}；原 v{prior.Version} checkPaths: {prior.Paths}，本次: {next.Paths}。";
        if (DifferentVisual(prior,next)) return Block("请沿用原图路径和检查目的复测，独立视觉不能由命令断言替代");
        if (RevisionBarrier(prior,next) is { } revision) return Block(revision);
        var corrected = Corrects(prior,next);
        if (next.Stamp is not { } stamp)
            return prior.Stamp == null && prior.InputIssue == null &&
                   (corrected || old.ValidThrough < next.Version && old.Drift == null)
                ? null : Block("缺少稳定的复测快照");

        if ((prior.Stamp?.Workspace ?? prior.WorkspaceId) is { } workspace && workspace != stamp.Workspace)
            return Block("工作区身份不同");
        if (prior.Problem is InputProblem.Access or InputProblem.Private or InputProblem.Unsafe)
            return Block("原输入不可安全读取，需核查原依赖");
        if (prior.Probe!=null && prior.Probe!=next.Probe && next.Basis!=null &&
            (prior.Stamp==null || prior.Stamp.Scope!=stamp.Scope))
            return Block("修正测试需要可核对的原输入和相同依赖范围");
        if (prior.Probe != null && prior.Probe != next.Probe)
            return corrected ? null : Block(prior.Id.StartsWith("vision-",StringComparison.Ordinal)
                ? "请沿用原图路径和检查目的复测"
                : (next.Basis != null && next.Basis == prior.Basis ? "基准已使用；" :
                   next.Basis != null ? "基准不匹配；" : "") +
                  $"产品修复请使用原检查命令和断言复测；仅修正测试时使用 baseline={CorrectionReference(prior)}");
        if (prior.Stamp is { } previous)
        {
            if (previous.Scope == stamp.Scope)
                return previous.Content != stamp.Content ? null : Block("输入内容未改变，基准不能替代修复，请勿重复运行");
            if (prior.Probe == null) return Block("依赖范围变化且缺少原检查命令标识");
            // Do not infer a fix from hashes of different scopes. Compare the
            // original inputs, sampled on both sides of the new invocation.
            return next.Compared?.Any(s => s.Workspace == previous.Workspace &&
                s.Scope == previous.Scope && s.Content != previous.Content) == true
                ? null : Block("依赖范围变化，未确认原输入有修改");
        }

        if (prior.InputIssue == null)
            return old.ValidThrough < next.Version && old.Drift == null ? null : Block("未观察到原范围的修改");
        if (LegacyCandidate(prior,next))
        {
            if (old.Candidate is { Stamp: { } anchor } candidate &&
                anchor.Workspace == stamp.Workspace && anchor.Scope == stamp.Scope &&
                anchor.Content != stamp.Content && LastEdit(next) > candidate.Version) return null;
            return Block("旧记录无采样原因，已保留复测快照；同一输入反复通过无效，请报告限制");
        }
        if (prior.WorkspaceId != stamp.Workspace || prior.InputIssue != CheckResult.Unmeasured ||
            !CheckResult.OverBudget(prior.Problem))
            return Block("旧输入不安全、身份不明或检查期间变化");
        if (prior.Probe == null) return Block("缺少原检查命令标识");
        // For an oversized dependency we cannot compare hashes. Require an
        // actual repair covered by the replacement scope, not just a new path.
        return next.Inputs != null && LastEdit(next) > prior.Version
            ? null : Block("原快照超限，本次范围未覆盖失败后的源码或测试修改");
    }

    internal async Task<InputStamp[]> CompareScopesAsync(VerificationInputs pass, string id, string scope,
        InputStamp current)
    {
        var previous = _cases.Where(p => p.Key.Id == id && p.Key.Scope == scope &&
                p.Value.State == "失败" && p.Value.Result.Stamp is { } s &&
                s.Workspace == current.Workspace && s.Scope != current.Scope)
            .Select(p=>p.Value.Result).DistinctBy(r=>r.Stamp!.Scope).Take(16);
        List<InputStamp> samples = [];
        foreach (var prior in previous)
            if (await pass.CaptureAsync(prior.Inputs) is { } sample) samples.Add(sample);
        return samples.ToArray();
    }

    // Only identify the same manifest, not two tests with similar names.
    // Distinct scopes stay independent unless bound to the same executable.
    private CheckResult? OtherIdentity(CheckResult run)
    {
        if (run is not { Observed.Length:>0, Stamp:not null, Probe:not null, Actions:null } ||
            !run.Complete && run.Failed.Length==0) return null;
        foreach (var prior in _cases.Values.Select(e=>e.Result))
            if ((prior.Id!=run.Id || prior.Scope!=run.Scope) &&
                (prior.Scope==run.Scope || run.Artifact!=null && prior.Artifact?.Path==run.Artifact.Path) &&
                prior.Probe==run.Probe && prior.Stamp?.Workspace==run.Stamp.Workspace &&
                prior.Stamp.Scope==run.Stamp.Scope && prior.Observed?.Length==run.Observed.Length &&
                !run.Observed.Except(prior.Observed).Any()) return prior;
        return null;
    }

    internal string BlockedPasses(CheckResult result)
    {
        if (OtherIdentity(result) is { } original)
            return $" · 已有相同目标 {original.Id}/{original.Scope}，沿用原 checkId 和 scope 复测；更名不新增通过或消除失败。";
        foreach (var name in result.Passed)
            if (_cases.TryGetValue(FindCase(result,name),out var e) && e.State != "通过")
            {
                if (e.Blocked != null) return $" · {name}：{e.Blocked}";
                if (e.State == "失败") return $" · {name}：同名检查仍有其他失败，见验证记录。";
            }
        return "";
    }

    internal string RetestHint(CheckResult result)
    {
        if (result.Artifact!=null) return result.Failed.Length==0 ? "" :
            " · 保留原检查身份，修改源码后先重建。测试修订需完整复测并核对等价性，不能用 baseline 替代。";
        if (result.Native!=null || result.Build!=null || result.Visual != null || result.Id.StartsWith("vision-",StringComparison.Ordinal)) return "";
        foreach (var name in result.Failed.Concat(result.Passed))
            if (_cases.TryGetValue(FindCase(result,name),out var old) && old.State=="失败" &&
                old.Result is { Probe:not null, Stamp:not null, Visual:null } prior &&
                prior.Stamp.Workspace == result.Stamp?.Workspace)
            {
                if (prior.Probe == result.Probe && old.Blocked != null) return "";
                return $" · 产品修复：保留原命令和断言；仅修正错误测试：baseline={CorrectionReference(prior)}";
            }
        return "";
    }

    // A pointer-only correction is narrower than a fresh run with baseline.
    internal string? CorrectionBasis(CheckResult run)
    {
        if (run is not { Complete:true, Basis:null, Stamp:not null, PointerProbe:not null, Probe:not null, Failed.Length:0 }
            || run.Excluded is { Length: > 0 } || run.Unobserved != null || run.Version != Version ||
            run.Id.StartsWith("vision-",StringComparison.Ordinal)) return null;
        CheckResult? original = null;
        foreach (var name in run.Passed)
        {
            if (!_cases.TryGetValue(FindCase(run,name),out var old) || old.Drift != null) return null;
            if (old.State == "通过" && old.Result == run) continue;
            var prior = old.Result;
            if (old.State != "失败" || old.Blocked == null || prior is not { Complete:true, Stamp:not null, Probe:not null }
                || prior.Stamp != run.Stamp ||
                prior.PointerProbe != run.PointerProbe || prior.Probe == run.Probe ||
                prior.Basis != null || prior.Excluded is { Length: > 0 } || prior.Unobserved != null ||
                original != null && original != prior) return null;
            original = prior;
        }
        return original != null && original.Passed.Concat(original.Failed).ToHashSet().SetEquals(run.Passed)
            ? $"v{original.Version}" : null;
    }

    // One reminder per unresolved case and input revision. A changed count,
    // plan note, different ordering or success elsewhere does not reset this.
    private readonly HashSet<(string Id,string Scope,string Case,string? Content,int Edit)> _reminded = [];

    internal async Task RefreshPendingAsync(VerificationInputs pass)
    {
        // An edit followed by a revert is the same input. Use the same bounded
        // scan as final reconciliation, including for already-stale evidence.
        foreach (var (key,e) in _cases)
        {
            if (e.ValidThrough >= Version || e.Result.Stamp is not { } stamp) continue;
            var sample = await pass.SampleAsync(e.Result.Inputs);
            if (sample.Stamp is { } current && current.Workspace == stamp.Workspace)
                _cases[key] = e with { CurrentContent = current.Content, DriftProblem = null };
            else if (sample.Problem != null)
                _cases[key] = e with { CurrentContent = null, DriftProblem = sample.Problem };
        }
    }

    internal string? TakeVerificationReminder(bool includeAction=false)
    {
        if (LayoutReminder() is { } layout) return layout;
        // A declaration alone already reports its missing link in-band. Reserve an extra
        // model step for an actual delivery or a gap in measured checks.
        if (!HasDelivery && !HasCases) return null;
        List<string> cases = [];
        foreach (var (key,e) in _cases)
        {
            // The engine already reconciles suspended checks after draining
            // its jobs. Only an unresolved check needs a model reminder.
            if (!Unresolved(e) || e.Blocked!=null && e.ValidThrough>=Version ||
                e.Result.Execution is "未获授权" or "Hook 拦截，未执行") continue;
            if (e.Result.Visual!=null && (VisionUnavailable!=null || VisionDeclined ||
                _deferred.ContainsKey((key.Id,key.Scope)))) continue;
            var content = e.CurrentContent ?? e.Result.Stamp?.Content;
            var edit = e.ValidThrough < Version && e.CurrentContent == null ? LastEdit(e.Result) : 0;
            if (cases.Count == 8) break;
            if (_reminded.Add((key.Id,key.Scope,key.Label,content,edit)))
                cases.Add($"{key.Id}/{key.Scope}/{key.Label}" + (includeAction && cases.Count==0 ? " · "+NextAction(e) : ""));
        }
        foreach (var row in _behaviors.Values.Where(row => row.Kind=="visual"
                     ? PendingVision(row) && CanInspect(row) && !row.Names.Any(n=>TryEvidence(row,n,out var e) && Pending(e))
                     : MissingLink(row) || ScriptOnly(row)))
        {
            if (cases.Count >= 8) break;
            if (!_reminded.Add((row.Id,"behavior",row.Target ?? row.Kind,row.Observe,0))) continue;
            cases.Add(row.Kind == "visual" ? CaptureHint(row) : row.Kind == "interaction"
                ? $"{row.Id} needs controlled RunAvaloniaCheck actions" +
                  (row.Target == null ? " and an effect or settled binding" : $" on {row.Target} observing {row.Observe}")
                : $"{row.Id} missing {row.CheckId}/{row.Scope}/{ListNames(row.Names)}");
        }
        return cases.Count == 0 ? null : string.Join(", ",cases);
    }
}
