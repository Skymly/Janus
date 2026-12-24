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

    internal bool ReconciledLegacy { get; private set; }

    private static bool DifferentVisual(CheckResult prior, CheckResult next) =>
        prior.Visual is { } v
            ? next.Visual is not { } candidate || v.Source != candidate.Source ||
                v.Target != candidate.Target || v.Purpose != candidate.Purpose || prior.Probe != next.Probe
            : next.Visual != null && prior.Probe != next.Probe; // old previews only recorded the probe

    private static bool DifferentCheck(CheckResult prior, CheckResult next) =>
        DifferentVisual(prior,next) ||
        (prior.Stamp?.Workspace ?? prior.WorkspaceId) is { } workspace &&
            workspace != (next.Stamp?.Workspace ?? next.WorkspaceId) ||
        prior.Probe != null && prior.Probe != next.Probe && (next.Basis == null || prior.Basis == next.Basis);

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
        var corrected = next.Basis != null && prior.Basis != next.Basis;
        if (next.Stamp is not { } stamp)
            return prior.Stamp == null && prior.InputIssue == null &&
                   (corrected || old.ValidThrough < next.Version && old.Drift == null)
                ? null : Block("缺少稳定的复测快照");

        if ((prior.Stamp?.Workspace ?? prior.WorkspaceId) is { } workspace && workspace != stamp.Workspace)
            return Block("工作区身份不同");
        if (prior.Problem is InputProblem.Access or InputProblem.Private or InputProblem.Unsafe)
            return Block("原输入不可安全读取，需核查原依赖");
        if (corrected) return null;
        if (prior.Probe != null && prior.Probe != next.Probe)
            return Block(prior.Id.StartsWith("vision-",StringComparison.Ordinal)
                ? "请沿用原图路径和检查目的复测"
                : "请使用原检查命令和断言复测；仅在修正错误基准时指定新 baseline");
        if (prior.Stamp is { } previous)
        {
            if (previous.Scope == stamp.Scope)
                return previous.Content != stamp.Content ? null : Block("输入内容未改变，请勿重复运行");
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

    internal string BlockedPasses(CheckResult result)
    {
        foreach (var name in result.Passed)
            if (_cases.TryGetValue(FindCase(result,name),out var e) && e.State != "通过")
            {
                if (e.Blocked != null) return $" · {name}：{e.Blocked}";
                if (e.State == "失败") return $" · {name}：同名检查仍有其他失败，见验证记录。";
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
            if (!_cases.TryGetValue(new(run.Id,run.Scope,name),out var old) || old.Drift != null) return null;
            if (old.State == "通过" && old.Result == run) continue;
            var prior = old.Result;
            if (old.State != "失败" || old.Blocked == null || prior is not { Complete:true, Stamp:not null, Probe:not null }
                || prior.Stamp.Workspace != run.Stamp.Workspace || prior.Stamp.Scope != run.Stamp.Scope ||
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

    internal string? TakeVerificationReminder()
    {
        List<string> cases = [];
        foreach (var (key,e) in _cases)
        {
            if (!Pending(e)) continue;
            var content = e.CurrentContent ?? e.Result.Stamp?.Content;
            var edit = e.ValidThrough < Version && e.CurrentContent == null ? LastEdit(e.Result) : 0;
            if (_reminded.Add((key.Id,key.Scope,key.Case,content,edit)) && cases.Count < 8)
                cases.Add($"{key.Id}/{key.Scope}/{key.Case}");
        }
        return cases.Count == 0 ? null : string.Join(", ",cases);
    }
}
