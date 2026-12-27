using System.Text.Json;

namespace Janus.Runtime;

// Persist counts and locations, never a copy of arbitrary diagnostic output.
internal sealed record ManifestDiagnostic(int Expected, int Actual, int Valid, string Issue, int Line)
{
    internal bool IsValid => Expected is >= 1 and <= 128 && Valid >= 0 && Actual >= Valid &&
        Line >= 0 && Line <= Actual && Issue is "count" or "invalid" or "duplicate" or "extra-output";
    internal string Fix => Issue switch
    {
        "extra-output" => "Send summaries and build logs to stderr; stdout must contain only assertions.",
        "duplicate" => "Use unique case IDs; expectedChecks counts distinct assertions.",
        "invalid" => "Use PASS id or FAIL id, one per line; send logs to stderr. Check expectedChecks.",
        _ => "Check for missing or extra assertions before correcting expectedChecks; do not drop cases."
    };
    internal object Report => new { expected=Expected, actual=Actual, valid=Valid, issue=Issue, line=Line, fix=Fix };
    internal string Detail => $"清单预期 {Expected} 项，stdout 实际 {Actual} 行，有效 {Valid} 项" +
        (Line == 0 ? "" : $"，第 {Line} 个非空行") + (Issue switch
        {
            "extra-output" => "为额外输出；摘要和构建日志请写入 stderr",
            "duplicate" => "名称重复；每项须使用唯一名称",
            "invalid" => "格式无效；仅允许 PASS/FAIL + 用例名，诊断写入 stderr",
            _ => "；核对缺失或新增的断言和 expectedChecks"
        });
}

internal sealed record VisualEvidence(string Source,string Digest,string Purpose,string? Target)
{
    internal bool Valid => Digest is { Length:64 } && Digest.All(char.IsAsciiHexDigit) &&
        !string.IsNullOrWhiteSpace(Purpose) && Purpose.Length<=240 && !Purpose.Any(char.IsControl) &&
        (Source=="preview" && Target==null || Source=="avalonia" && Target is { Length:>0 and <=80 } &&
            Target.StartsWith("Avalonia:",StringComparison.Ordinal) && !Target.Any(char.IsControl));
}

// Only declared, complete check manifests carry a verdict. Never parse arbitrary logs.
internal sealed record CheckResult(string Id, string Scope, int Version, string[] Passed, string[] Failed,
    bool Complete, string? Basis = null, string[]? Excluded = null, string[]? Inputs = null,
    InputStamp? Stamp = null, string? InputIssue = null, InputProblem? Problem = null,
    string? WorkspaceId = null, string? Probe = null, InputStamp[]? Compared = null)
{
    // Only the current Turn can offer a correction. Replay uses the recorded decision.
    internal string? PointerProbe { get; init; }
    public string[]? Points { get; init; }
    public string[]? Settled { get; init; }
    public string[]? Unobserved { get; init; }
    public VisualEvidence? Visual { get; init; }
    public ManifestDiagnostic? Manifest { get; init; }
    public const string Server = "janus.checks";
    internal const string Unmeasured = "输入无法安全核对，请缩小 checkPaths";
    private const string Inconsistent = "执行前后采样状态不一致";
    internal const string IdFormat = "1-64 letters/digits/._- only; no spaces or slashes";
    internal const string InputsHelp = " Optional checkPaths: all dependencies (1-16 relative files/dirs, / separator, no globs; 32 MiB, 4096 entries). Prefer sources + test files to whole build trees.";
    public const string Help = " Optional literal expectedStdout OR checkId + scope + expectedChecks (1-128 unique stdout lines: PASS id / FAIL id). Corrected baseline ID required for NA (unverified). Stable IDs incl. scope: " + IdFormat + "." + InputsHelp;
    public static bool Valid(string? id) => id is { Length: > 0 and <= 64 }
        && id.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_');

    internal static bool ValidInputs(string[]? paths) => paths == null ||
        paths is { Length: > 0 and <= 16 } && paths.All(path => path is { Length: > 0 and <= 256 } &&
            !path.Any(char.IsControl) && path.IndexOfAny(['\\', ':', '*', '?']) < 0 &&
            path.Split('/').All(part => part is not ("" or "." or "..") && part.Trim() == part));

    internal static bool Documentation(string path) =>
        path.Equals("README.md", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("docs/", StringComparison.OrdinalIgnoreCase) && path.EndsWith(".md", StringComparison.OrdinalIgnoreCase);

    internal bool AffectedBy(string path)
    {
        // Legacy checks have no dependency list. Keep only conventional documentation
        // edits advisory, and show those results separately from current passes.
        if (Inputs == null)
            return !Documentation(path);
        return Covers(Inputs, path);
    }

    internal static bool Covers(string[] inputs, string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return inputs.Any(input => path.Equals(input, comparison) || path.StartsWith(input + "/", comparison));
    }

    public static CheckResult? Parse(string? id, string? scope, int? count, string? basis, int version,
        bool? assertion, string output, bool complete, bool desktop = false)
    {
        if (id is null && count is null && assertion is null && scope is null && basis is null) return null;
        if (id != null && !Valid(id) || scope != null && !Valid(scope) || basis != null && !Valid(basis)) return null;
        var result = new CheckResult(id ?? "stdout", scope ?? "default", version, [], [], false, basis);
        if (assertion is bool matched && count is null)
            return result with { Passed = matched && complete ? ["literal"] : [],
                Failed = !matched && complete ? ["literal"] : [], Complete = complete };
        if (count is not (>= 1 and <= 128) || id == null || scope == null || assertion is not null) return null;
        var lines = output.Split(['\r','\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var names = new HashSet<string>(StringComparer.Ordinal);
        List<string> passed = [], failed = [], excluded = [];
        List<string> points = [], settled = [], unknown = [];
        ManifestDiagnostic? diagnostic = null;
        for (var i=0; i<lines.Length; i++)
        {
            var pair = lines[i].Split(' ',3);
            var status = pair[0];
            var tagged = desktop && status is "POINT:PASS" or "POINT:FAIL" or "STATE:PASS" or "STATE:FAIL";
            if (pair.Length != 2 || !Valid(pair[1]) ||
                !(tagged || status is "PASS" or "FAIL" || status=="NA" && Valid(basis) || desktop && status=="UNKNOWN"))
            {
                diagnostic ??= new(count.Value,lines.Length,0,i >= count.Value ? "extra-output" : "invalid",i+1);
                continue;
            }
            var duplicate = !names.Add(pair[1]);
            if (duplicate) diagnostic ??= new(count.Value,lines.Length,0,"duplicate",i+1);
            if (tagged)
            {
                (status[0]=='P' ? points : settled).Add(pair[1]);
                status = status[6..];
            }
            // Never grant partial success. Preserve explicit failures even after
            // a bad line or a too-small declaration, within the ledger limit.
            if (status=="FAIL" && failed.Count<128 && !failed.Contains(pair[1])) failed.Add(pair[1]);
            if (duplicate || i>=count.Value) continue;
            switch (status)
            {
                case "PASS": passed.Add(pair[1]); break;
                case "NA": excluded.Add(pair[1]); break;
                case "UNKNOWN": unknown.Add(pair[1]); break;
            }
        }
        if (diagnostic != null) diagnostic = diagnostic with { Valid=names.Count };
        else if (count != lines.Length && (complete || lines.Length>0))
            diagnostic = new(count.Value,lines.Length,names.Count,"count",lines.Length>count ? count.Value+1 : 0);
        complete &= diagnostic == null;
        return result with { Manifest=diagnostic, Complete = complete, Passed = complete ? [.. passed] : [],
            Failed = [.. failed], Excluded = complete ? [.. excluded] : [],
            Points = complete && points.Count > 0 ? [..points] : null,
            Settled = complete && settled.Count > 0 ? [..settled] : null,
            Unobserved = complete && unknown.Count > 0 ? [..unknown] : null };
    }

    internal static string ProbeId(string command, string? expected) => Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(command + "\0" + expected)));

    internal CheckResult Bind(InputSample? before, InputSample after)
    {
        if (before?.Stamp != null && before.Stamp == after.Stamp)
        {
            var compared = Complete && before.Compared != null && after.Compared != null
                ? before.Compared.Intersect(after.Compared).ToArray() : null;
            return this with { Stamp = before.Stamp, Compared = compared };
        }
        // Preserve the actual limit even if it was hit on just one side. A
        // one-sided failure is not a stable budget failure eligible for migration.
        var problem = before?.Problem ?? after.Problem ?? InputProblem.Changed;
        if (before?.Problem == InputProblem.Private || after.Problem == InputProblem.Private)
            problem = InputProblem.Private;
        else if (after.Problem is InputProblem.Access or InputProblem.Unsafe)
            problem = after.Problem.Value;
        // Retract provenance tags together with the positive manifest. Otherwise
        // replay sees dangling case references and discards real failures too.
        return this with { Passed = [], Complete = false, Points = null, Settled = null,
            WorkspaceId = before?.Workspace == after.Workspace ? after.Workspace : null,
            Problem = problem,
            InputIssue = before?.Problem != after.Problem ? Inconsistent :
                before?.Stamp == null || after.Stamp == null ? Unmeasured : "检查期间输入变化" };
    }

    internal string Paths => Problem == InputProblem.Private || Inputs?.Any(VerificationInputs.PrivatePath) == true
        ? "已隐藏" : Inputs == null ? "工作区" :
        string.Join(", ", Inputs.Take(4).Select(p => p.Length > 80 ? p[..80]+"…" : p)) + (Inputs.Length>4 ? "…" : "");

    internal string InputDetail => InputIssue == null ? "" : " · " +
        (InputIssue == Unmeasured && !OverBudget(Problem) ? "输入无法安全核对" : InputIssue) + SamplingDetail(Problem);

    internal string SamplingDetail(InputProblem? problem) => "（" + (problem switch
    {
        InputProblem.Bytes => "超过 32 MiB",
        InputProblem.Entries => "超过 4096 个目录条目",
        InputProblem.Time => "采样超过 1.5 秒",
        InputProblem.Depth => "目录超过 64 层",
        InputProblem.Private => "敏感依赖已隐藏",
        InputProblem.Access => "无权读取",
        InputProblem.Changed => "执行前后输入或采样状态不一致",
        InputProblem.Unsafe => "路径不安全或不可读",
        _ => "旧记录没有保存采样失败原因"
    }) + $"；checkPaths: {(problem == InputProblem.Private ? "已隐藏" : Paths)}）" + (OverBudget(problem)
        ? "。改用源码、项目与测试文件，避开构建目录；修复后用原命令和断言复测。" : "");

    internal static bool OverBudget(InputProblem? problem) =>
        problem is InputProblem.Bytes or InputProblem.Entries or InputProblem.Time or InputProblem.Depth;

    internal string Summary => $"{Id}/{Scope} v{Version} · " +
        (Complete ? $"通过 {Passed.Length}" : "证据不完整") +
        (Manifest == null ? "" : " · " + Manifest.Detail) +
        (Complete || Failed.Length > 0 ? $" · 失败 {Failed.Length}" : "") +
        InputDetail +
        (Failed.Length == 0 ? "" : " · " + string.Join(", ", Failed.Take(8))) +
        (Points == null ? "" : $" · 指针 {Points.Length} 项") +
        (Settled == null ? "" : $" · 回调后状态 {Settled.Length} 项") +
        (Unobserved == null ? "" : " · 未核实（信号缺失或超时）" + string.Join(", ",Unobserved.Take(8))) +
        (Basis is null ? "" : $" · 基准 {Basis}") +
        (Excluded is { Length: > 0 } ? $" · 声明不适用 {string.Join(", ", Excluded.Take(8))}（待核实）" : "");

    internal static CheckResult? Read(string json)
    {
        try
        {
            var c = JsonSerializer.Deserialize<CheckResult>(json);
            if (c is not { Passed.Length: <= 128, Failed.Length: <= 128, Version: >= 0 } || !Valid(c.Id) || !Valid(c.Scope)
                || c.Manifest is { } diagnostic && (!diagnostic.IsValid || c.Complete || c.Passed.Length>0)
                || c.Visual is { Valid:false } || c.Visual != null && (c.Probe == null || c.Basis != null ||
                    c.Complete && (c.Stamp == null || c.Passed.Length+c.Failed.Length != 1))
                || c.Basis != null && !Valid(c.Basis) || c.Excluded is { Length: > 128 } || !ValidInputs(c.Inputs)
                || c.Stamp is { Valid:false } || c.Excluded is { Length: > 0 } && c.Basis == null
                || c.Problem is { } problem && (!Enum.IsDefined(problem) || c.Complete || c.Stamp != null)
                || c.Compared is { Length: >16 } || c.Compared?.Any(s => s is not { Valid:true }) == true
                || new[]{ c.Probe,c.WorkspaceId }.Any(s=>s != null && (s.Length != 64 || !s.All(char.IsAsciiHexDigit)))
                || c.Inputs?.Any(VerificationInputs.PrivatePath) == true
                || c.InputIssue is not (null or Unmeasured or Inconsistent or "检查期间输入变化")) return null;
            var names = c.Passed.Concat(c.Failed).Concat(c.Excluded ?? []).Concat(c.Unobserved ?? []).ToArray();
            var steps = (c.Points ?? []).Concat(c.Settled ?? []).ToArray();
            if (steps.Distinct().Count()!=steps.Length || steps.Except(c.Passed.Concat(c.Failed)).Any()) return null;
            return names.Length <= 128 && names.All(Valid) && names.Distinct().Count()==names.Length
                && (!c.Complete || names.Length>0 && c.InputIssue==null) ? c : null;
        }
        catch (JsonException) { return null; }
    }
}

internal readonly record struct CheckDeclaration(string? Expected, string? Id, string? Scope, int? Count, string? Baseline,
    string[]? Inputs = null, string? PointerProbe = null, bool Desktop = false)
{
    internal string? Error
    {
        get
        {
            if (this == default) return null;
            if (!CheckResult.ValidInputs(Inputs)) return CheckResult.InputsHelp;
            if (Id != null && !CheckResult.Valid(Id)) return "checkId: " + CheckResult.IdFormat;
            if (Scope != null && !CheckResult.Valid(Scope)) return "scope: " + CheckResult.IdFormat;
            if (Baseline != null && !CheckResult.Valid(Baseline)) return "baseline: " + CheckResult.IdFormat;
            if (Expected != null)
                return Expected.Length == 0 || Count != null ? "Use nonempty expectedStdout without expectedChecks." : null;
            return Id == null || Scope == null || Count is not (>= 1 and <= 128)
                ? "Declare checkId, scope and expectedChecks (1..128) together." : null;
        }
    }

    internal string? ResolveId(string command) => Id ??
        (string.IsNullOrEmpty(Expected) ? null : "literal-" + CheckResult.ProbeId(command, Expected)[..16]);

    internal CheckResult? Evaluate(string command, int version, string output = "", bool complete = false)
    {
        bool? assertion = string.IsNullOrEmpty(Expected) ? null : output.Contains(Expected, StringComparison.Ordinal);
        var check = CheckResult.Parse(ResolveId(command), Scope, Count, Baseline, version, assertion, output, complete, Desktop);
        return check == null ? null : check with
            { Inputs = Inputs, Probe = CheckResult.ProbeId(command, Expected), PointerProbe = PointerProbe };
    }
}

internal sealed partial class VerificationLedger
{
    private readonly record struct Evidence(CheckResult Result, string State, int ValidThrough, string? Drift = null,
        string? Blocked = null, string? CurrentContent = null, CheckResult? Candidate = null, InputProblem? DriftProblem = null);
    private readonly record struct CaseKey(string Id, string Scope, string Case, int Slot = 0)
    {
        internal CaseKey Next() => this with { Slot = Slot + 1 };
    }
    private readonly Dictionary<CaseKey, Evidence> _cases = [];
    private readonly Dictionary<(string Id,string Scope),ManifestDiagnostic> _manifestIssues = [];

    // One public case can have several independent failing images/questions.
    // Slot zero stays unresolved for behavior mappings until the last repair.
    private CaseKey FindCase(CheckResult result, string name, bool addingFailure = false)
    {
        var first = new CaseKey(result.Id,result.Scope,name);
        var key = first;
        while (_cases.TryGetValue(key,out var prior))
        {
            if (prior.State != "失败" || !DifferentVisual(prior.Result,result)) return key;
            key = key.Next();
        }
        // An unrelated PASS must still go through the original correction guard.
        return addingFailure ? key : first;
    }

    private void RecordPass(CaseKey key, CheckResult result, bool replay)
    {
        if (key.Slot == 0 && !_cases.ContainsKey(key.Next()))
        {
            _cases[key] = new(result, "通过", result.Version, replay && result.Stamp == null ? "旧记录无输入快照" : null);
            return;
        }
        // Remove just the matched failure, keeping the other slots contiguous.
        while (_cases.TryGetValue(key.Next(),out var remaining))
        {
            _cases[key] = remaining;
            key = key.Next();
        }
        _cases.Remove(key);
    }
    // A missing prerequisite is useful feedback for this Turn, never a persisted verdict.
    private readonly Dictionary<(string Id, string Scope), string> _deferred = [];
    internal int Version { get; private set; }
    internal bool HasDelivery { get; private set; }
    internal void Edited(string? path = null)
    {
        Version++;
        if (string.IsNullOrEmpty(path)) return;
        path = path.Replace(Path.DirectorySeparatorChar, '/');
        _edits[path] = Version;
        HasDelivery |= Path.GetExtension(path).ToLowerInvariant() is not (".md" or ".mdx" or ".rst" or ".txt" or ".adoc");
        foreach (var (key, item) in _cases)
            if (item.Result.AffectedBy(path))
                _cases[key] = item with { Blocked = null, CurrentContent = null };
            else if (item.ValidThrough == Version - 1)
                _cases[key] = item with { ValidThrough = Version };
    }

    private bool Pending(Evidence x) => x.State != "通过" || x.ValidThrough < Version;
    private bool Earlier(Evidence x) => !Pending(x) && (x.Result.Version < Version || x.Drift != null);
    internal bool HasCases => _cases.Count > 0;
    internal bool HasEarlierPasses => _cases.Values.Any(Earlier);
    internal int CurrentPasses => _cases.Values.Count(x => !Pending(x) && !Earlier(x));
    internal bool NeedsReview => _cases.Values.Any(Pending);
    internal bool Open => _deferred.Count != 0 || NeedsReview;
    internal void DeferVision(string id, string scope, string reason) => _deferred[(id, scope)] = reason;

    // A lost write race is not a Janus edit. It does mean that prior evidence
    // may describe stale contents. Preserve failures and permit a fresh check.
    internal bool Invalidate()
    {
        var current = _cases.Where(p => !Pending(p.Value)).ToArray();
        foreach (var (key, value) in current)
            _cases[key] = value with { ValidThrough = Version - 1 };
        return current.Length != 0;
    }

    internal IEnumerable<CheckResult> ToRecheck() =>
        _cases.Values.Where(e => e.Result.Stamp != null && e.ValidThrough >= Version && e.Drift != "无法核对输入")
            .Select(e => e.Result).DistinctBy(r=>r.Stamp).ToArray();

    internal bool Invalidate(InputDrift change)
    {
        bool changed = false;
        foreach (var (key,item) in _cases)
        {
            if (item.Result.Stamp != change.Stamp || item.ValidThrough < Version || item.Drift == change.Reason) continue;
            changed = true;
            var advisory = change.Reason == "文档变化";
            _cases[key] = item with { Drift = change.Reason, ValidThrough = advisory ? item.ValidThrough : Version-1,
                CurrentContent = change.CurrentContent, Blocked = null, DriftProblem = change.Problem };
        }
        return changed;
    }

    internal string Record(CheckResult result, bool replay = false)
    {
        if (result.Version != Version)
            result = result with { Complete = false, Passed = [], Version = Version };
        if (result.Visual != null) _deferred.Remove((result.Id, result.Scope));
        if (result.Manifest != null) _manifestIssues[(result.Id,result.Scope)] = result.Manifest;
        else if (result.Complete) _manifestIssues.Remove((result.Id,result.Scope));
        var incomplete = new CaseKey(result.Id, result.Scope, "?");
        // The placeholder represents an unknown case, not an extra failure
        // next to named ones from an incomplete manifest.
        if (result.Complete || result.Failed.Length > 0) _cases.Remove(incomplete);
        else _cases[incomplete] = new(result, "未核实", result.Version);
        if (!result.Complete)
        {
            foreach (var (key,item) in _cases)
                if (key.Id == result.Id && key.Scope == result.Scope && item.State == "通过")
                    _cases[key] = item with { ValidThrough = Version - 1 };
        }
        if (result.Failed.Length > 0 && result.Stamp != null) AnchorLegacyFailures(result);
        foreach (var name in result.Failed)
        {
            var key = FindCase(result,name,addingFailure:true);
            var failure = result;
            if (_cases.TryGetValue(key,out var old) && old.State == "失败")
            {
                // An unrelated command cannot take ownership of a known failure.
                var prior = old.Result;
                if (DifferentCheck(prior,result)) continue;
                // A narrower failing retry cannot replace the original dependency
                // evidence until the original scope has a demonstrable change.
                if (prior.Stamp != null && prior.Stamp.Scope != result.Stamp?.Scope &&
                    CorrectionBlocker(old, result) != null) continue;
                // A retry refreshes the sample, not the correction chain. Keep
                // this per case and leave the recorded invocation unchanged.
                if (prior.Version == result.Version && prior.Probe == result.Probe && prior.Basis != null)
                    failure = result with { Basis = prior.Basis };
            }
            _cases[key] = new(failure, "失败", result.Version);
        }
        if (!result.Complete) return "";
        int corrected=0, repaired=0;
        foreach (var name in result.Unobserved ?? [])
        {
            var key = new CaseKey(result.Id,result.Scope,name);
            if (!_cases.TryGetValue(key,out var prior) || prior.State != "失败")
                _cases[key] = new(result, "未核实（信号缺失或超时）", result.Version);
        }
        foreach (var name in result.Excluded ?? [])
        {
            var key = new CaseKey(result.Id,result.Scope,name);
            if (!_cases.TryGetValue(key,out var prior) || prior.State != "失败")
                _cases[key] = new(result, "不适用声明待核实", result.Version);
        }
        foreach (var name in result.Passed)
        {
            var key = FindCase(result,name);
            if (_cases.TryGetValue(key, out var old) && old.State != "通过" && old.Result.Unobserved?.Contains(name) != true)
            {
                if (CorrectionBlocker(old, result) is { } reason)
                {
                    _cases[key] = old with { Blocked = reason,
                        Candidate = LegacyCandidate(old.Result,result) ? old.Candidate ?? result : old.Candidate };
                    continue;
                }
                if (old.Candidate != null) ReconciledLegacy = true;
                if (old.State=="失败")
                {
                    if (old.Result.Probe!=result.Probe && Corrects(old.Result,result)) corrected++;
                    else repaired++;
                }
            }
            RecordPass(key,result,replay);
        }
        return (repaired>0 ? $" · 原检查复测消除 {repaired} 项失败" : "") +
            (corrected>0 ? $" · 修正测试基准后消除 {corrected} 项失败（非产品修复证明）" : "");
    }

    internal string FinalSummary
    {
        get
        {
            var scopes = _cases.Where(entry => !Pending(entry.Value) && !Earlier(entry.Value))
                .GroupBy(entry => (entry.Key.Id, entry.Key.Scope))
                .Take(6).Select(group => $"{group.Key.Id}/{group.Key.Scope}（{group.Count()} 项）：" +
                    string.Join("、", group.Take(4).Select(entry => entry.Key.Case)) + (group.Count() > 4 ? "…" : "")).ToArray();
            var current = _cases.Where(p=>!Pending(p.Value) && !Earlier(p.Value)).ToArray();
            var target = current.Count(p=>p.Value.Result.Visual?.Source=="avalonia");
            var preview = current.Count(p=>p.Value.Result.Visual?.Source=="preview");
            var points = current.Count(p=>p.Value.Result.Points?.Contains(p.Key.Case)==true);
            var settled = current.Count(p=>p.Value.Result.Settled?.Contains(p.Key.Case)==true);
            var failed = _cases.Values.Count(e=>e.State=="失败" && e.Result.Visual!=null);
            var label = $"声明断言 {current.Length-target-preview} 项（含指针 {points}、回调后状态 {settled}）" +
                $" · 独立视觉：目标 {target}、普通预览 {preview} 项通过，失败 {failed} 项" +
                (target==0 ? " · 目标外观未核实" : " · 仅限受检目标和问题");
            var summary = Summary;
            if (_cases.Count > 0) summary = summary.Insert(summary.IndexOf('。')+1," " + label);
            var inspected = current.Where(p=>p.Value.Result.Visual!=null).Take(6).Select(p=>
            {
                var v = p.Value.Result.Visual!;
                return $"\n独立视觉 · {v.Target ?? "普通预览（控件来源未知）"} · {p.Key.Scope}/{p.Key.Case} · {v.Purpose} · {v.Digest[..12]}";
            });
            return summary + (scopes.Length == 0 ? "" : "\n当前版本已通过的范围（最多列 6 组）：" + string.Join("、", scopes)) +
                string.Concat(inspected);
        }
    }

    internal string Summary
    {
        get
        {
            var limits = _deferred.Count == 0 ? "" : "视觉效果尚未核实：\n" + string.Join("\n",
                _deferred.Take(6).Select(entry => $"{entry.Key.Id}/{entry.Key.Scope} · {entry.Value}"));
            if (_cases.Count == 0) return limits;
            var earlier = _cases.Where(x => Earlier(x.Value)).ToArray();
            var pending = _cases.Where(x => Pending(x.Value))
                .OrderBy(x => x.Value.State == "通过").ToArray();
            var reported = new HashSet<string>(StringComparer.Ordinal);
            string Once(string? detail) => !string.IsNullOrEmpty(detail) && reported.Add(detail) ? detail : "";
            var lines = pending.Take(12).Select(x =>
                $"{x.Key.Id}/{x.Key.Scope}/{x.Key.Case} · {(x.Value.State == "通过" ? "旧版通过" : x.Value.State)}" +
                (x.Value.State == "失败" ? $" v{x.Value.Result.Version}" : "") +
                (x.Value.Result.Visual is { } visual
                    ? $" · {visual.Target ?? x.Value.Result.Paths} · {visual.Purpose} · {visual.Digest[..12]}" : "") +
                (x.Value.ValidThrough < Version ? "，修改后待复测" : "") +
                (x.Value.Drift is { } drift ? $" · {drift}" : "") +
                Once(x.Value.DriftProblem != null ? x.Value.Result.SamplingDetail(x.Value.DriftProblem) : x.Value.Result.InputDetail) +
                Once(x.Value.Blocked == null ? "" : $" · {x.Value.Blocked}") +
                (x.Value.Result.Basis is { } b ? $" · 基准 {b}" : ""));
            return $"验证记录 · 当前版本通过 {_cases.Count - pending.Length - earlier.Length} 项，未解决 {pending.Length} 项。" +
                string.Concat(_manifestIssues.Take(6).Select(x=>$"\n{x.Key.Id}/{x.Key.Scope} · {x.Value.Detail}")) +
                (earlier.Length == 0 ? "" : $"\n另有 {earlier.Length} 项此前通过，未复测：" +
                    string.Join("、", earlier.Select(x => x.Key.Id + "/" + x.Key.Scope +
                        (x.Value.Drift is { } reason ? $"（{reason}）" : "")).Distinct().Take(6))) +
                (pending.Length == 0 ? "" : "\n" + string.Join("\n", lines) +
                  (pending.Length > 12 ? "\n其余项目见轨迹。" : "") + "\n仅覆盖已声明的检查，仍有项目待核实。") +
                (limits.Length == 0 ? "" : "\n" + limits);
        }
    }
}
