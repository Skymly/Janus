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
    public NativeEvidence? Native { get; init; }
    public BuildEvidence? Build { get; init; }
    public ArtifactUse? Artifact { get; init; }
    public bool MissingInputs { get; init; }
    public int Deviation { get; init; }
    internal const string ProgressHelp = "progress:{case,end,maxIdle,minSamples,maxSamples}: one stdout line per step: running/paused/done/closed/cancelled/heartbeat + space + nondecreasing completed count. Repeat terminal sample. Declared trace only.";
    public ActionReceipt[]? Actions { get; init; }
    // A failed action identifies the observation to invalidate but grants no receipt.
    public ActionObservation[]? Unconfirmed { get; init; }
    internal bool Pointer(string name) => Points?.Contains(name) == true ||
        Actions?.Any(a => a.Case == name && a.Method == "click") == true;
    internal bool AfterCallback(string name) => Settled?.Contains(name) == true ||
        Actions?.Any(a => a.Case == name && a.Signal != null) == true;
    public string? Run { get; init; }
    public string[]? Roles { get; init; }
    public string[]? Digests { get; init; }
    public string[]? Observed { get; init; }
    public string? Execution { get; init; }
    internal string? Barrier => Complete ? null : (Execution ?? (Manifest != null ? "输出无效" :
        InputIssue != null ? "输入未核实" : "执行未完成")) +
        $"（已观察 {Observed?.Length ?? Failed.Length}，采信通过 0，明确失败 {Failed.Length}）" +
        (Manifest == null ? "" : " · "+Manifest.Detail);
    public ManifestDiagnostic? Manifest { get; init; }
    public const string Server = "janus.checks";
    internal const string Unmeasured = "输入无法安全核对，请缩小 checkPaths";
    private const string Inconsistent = "执行前后采样状态不一致";
    internal const string IdFormat = "1-64 letters/digits/._- only; no spaces or slashes";
    internal const string InputsHelp = " Optional checkPaths: all dependencies (1-16 relative files/dirs, / separator, no globs; 32 MiB, 4096 entries). Prefer sources + test files to whole build trees.";
    public const string Help = " Optional literal expectedStdout OR checkId + scope + expectedChecks (1-128 unique stdout lines: PASS id / FAIL id). Corrected baseline ID required for NA (unverified). Stable IDs incl. scope: " + IdFormat + "." + InputsHelp + " Optional checkRoles parallel to checkPaths: product/test/fixture/config/mixed. Separate files, stable case IDs; revisions require fresh evidence.";
    public static bool Valid(string? id) => id is { Length: > 0 and <= 64 }
        && id.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_');

    internal static bool ValidInputs(string[]? paths) => paths == null ||
        paths is { Length: > 0 and <= 16 } && paths.All(path => path is { Length: > 0 and <= 256 } &&
            !path.Any(char.IsControl) && path.IndexOfAny(['\\', ':', '*', '?']) < 0 &&
            path.Split('/').All(part => part is not ("" or "." or "..") && part.Trim() == part));

    internal static bool ValidRoles(string[]? inputs,string[]? roles) => roles==null ||
        inputs != null && inputs.Length==roles.Length &&
        roles.All(x=>x is "product" or "test" or "fixture" or "config" or "mixed") &&
        inputs.All(p => inputs.Count(q=>Covers([q],p))==1);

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
        return result with { Observed=names.Take(128).ToArray(), Manifest=diagnostic, Complete = complete, Passed = complete ? [.. passed] : [],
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
            return this with { Stamp = before.Stamp, Compared = compared, MissingInputs=before.Missing || after.Missing,
                Digests = Inputs != null && before.Parts != null ? Inputs.Select(p=>before.Parts[p]).ToArray() : null };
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
        return this with { Passed = [], Complete = false, Actions=null, Unconfirmed=null, Points = null, Settled = null,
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
        InputProblem.Background => "后台命令正在启动或运行，请在结束后复测",
        InputProblem.Changed => "执行前后输入或采样状态不一致",
        InputProblem.Unsafe => "路径不安全或不可读",
        _ => "旧记录没有保存采样失败原因"
    }) + $"；checkPaths: {(problem == InputProblem.Private ? "已隐藏" : Paths)}）" + (OverBudget(problem)
        ? "。改用源码、项目与测试文件，避开构建目录；修复后用原命令和断言复测。" : "");

    internal static bool OverBudget(InputProblem? problem) =>
        problem is InputProblem.Bytes or InputProblem.Entries or InputProblem.Time or InputProblem.Depth;

    internal string Summary => $"{Id}/{Scope} v{Version} · " +
        (Complete ? $"通过 {Passed.Length}" : "证据不完整") +
        (Barrier == null ? Complete && Execution!=null ? " · "+Execution : "" : " · " + Barrier) +
        (Complete || Failed.Length > 0 ? $" · 失败 {Failed.Length}" : "") +
        InputDetail +
        (Failed.Length == 0 ? "" : " · " + string.Join(", ", Failed.Take(8))) +
        (Native==null ? "" : $" · {Native.Summary}") +
        (Build==null ? "" : $" · {Build.Summary} · buildRun={Run}") +
        (Deviation>0 ? $" · 首次偏离第 {Deviation} 步" : "") +
        (Passed.Count(Pointer) is var clicks && clicks > 0 ? $" · 指针 {clicks} 项" : "") +
        (Passed.Count(AfterCallback) is var callbacks && callbacks > 0 ? $" · 回调后状态 {callbacks} 项" : "") +
        (Unobserved == null ? "" : " · 未核实（信号缺失或超时）" + string.Join(", ",Unobserved.Take(8))) +
        (Basis is null ? "" : $" · 基准 {Basis}") +
        (Excluded is { Length: > 0 } ? $" · 声明不适用 {string.Join(", ", Excluded.Take(8))}（待核实）" : "");

    internal static CheckResult? Read(string json)
    {
        try
        {
            var c = JsonSerializer.Deserialize<CheckResult>(json);
            if (c is not { Passed.Length: <= 128, Failed.Length: <= 128, Version: >= 0 } || !Valid(c.Id) || !Valid(c.Scope)
                || c.Unconfirmed != null && (c.Actions == null || !c.Complete || c.Unconfirmed.Length > 128 ||
                    c.Unconfirmed.Any(a => a == null || !Valid(a.Target) || !DesktopAction.Identifier(a.Observe) ||
                        !c.Failed.Contains(a.Case) && c.Unobserved?.Contains(a.Case) != true) ||
                    c.Unconfirmed.DistinctBy(a => a.Case).Count() != c.Unconfirmed.Length)
                || c.Actions!=null && (c.Actions.Length>128 || c.Actions.Any(a=>a==null || !Valid(a.Case) ||
                    !Valid(a.Target) || !Valid(a.Method) || !DesktopAction.Identifier(a.Observe) ||
                    a.Signal!=null && !DesktopAction.Identifier(a.Signal) || !c.Passed.Contains(a.Case)))
                || c.Actions!=null && (c.Actions.DistinctBy(a=>a.Case).Count()!=c.Actions.Length ||
                    c.Build!=null || c.Native!=null || c.Visual!=null || !c.Complete && c.Actions.Length>0)
                || c.Native is { } native && (!Guid.TryParseExact(native.BuildRun,"N",out _) || c.Visual!=null || c.Build!=null ||
                    c.Passed.Length>0 && (!native.Passed || c.Passed is not ["window"] || c.Stamp==null))
                || c.Build!=null && (c.Visual!=null || c.Build.Arguments is not { Length:>=2 } args ||
                    args.Any(string.IsNullOrEmpty) || args[1]!=c.Build.Project ||
                    c.Passed.Length>0 && (c.Passed is not ["build"] || c.Build.ExitCode!=0 || c.Stamp==null) ||
                    !ValidInputs([c.Build.Project]) || VerificationInputs.PrivatePath(c.Build.Project) ||
                    c.Build.Artifact!=null && (!ValidInputs([c.Build.Artifact]) || VerificationInputs.PrivatePath(c.Build.Artifact)) ||
                    c.Build.Output is { Valid:false } || c.Build.Output!=null && c.Build.Artifact==null)
                || c.Run!=null && !Guid.TryParseExact(c.Run,"N",out _)
                || c.Artifact is { } a && (c.Build!=null || c.Native!=null || c.Visual!=null || c.Run==null ||
                    !Guid.TryParseExact(a.BuildRun,"N",out _) || !ValidInputs([a.Path]) || VerificationInputs.PrivatePath(a.Path) ||
                    a.Output is not {Valid:true} || c.Complete && c.Stamp?.Workspace!=a.Output.Workspace)
                || !ValidRoles(c.Inputs,c.Roles)
                || c.Digests!=null && (c.Digests.Length!=c.Inputs?.Length ||
                    c.Digests.Any(d=>d is not { Length:64 } || !d.All(char.IsAsciiHexDigit)))
                || c.Observed is { Length: >128 } || c.Observed?.Any(n=>!Valid(n))==true
                || c.Execution is not (null or "Hook 拦截，未执行" or "未启动" or "未获授权" or "超时" or "取消" or "非零退出" or "采集不完整" or "编译失败" or "构建失败")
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
    string[]? Inputs = null, string? PointerProbe = null, bool Desktop = false, string[]? Roles = null, DesktopAction[]? Actions = null, ProgressContract? Progress=null,BuildEvidence? Build=null, NativeProbe? Native=null)
{
    internal string? Error
    {
        get
        {
            if (this == default) return null;
            if (!CheckResult.ValidInputs(Inputs)) return CheckResult.InputsHelp;
            if (!CheckResult.ValidRoles(Inputs,Roles)) return "checkRoles: product/test/fixture/config/mixed, one per non-overlapping checkPaths entry.";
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
        if (Native!=null)
        {
            bool passed=complete && Native.Result.Passed;
            check=new CheckResult(Id!,Scope!,version,passed ? ["window"]:[],
                !passed && Native.Result.Started ? ["window"]:[],complete) { Native=Native.Result };
        }
        if (Build!=null)
            check=new CheckResult(Id!,Scope!,version,complete ? ["build"]:[],[],complete) { Build=Build };
        if (Progress!=null && check!=null)
        {
            var outcome=Progress.Evaluate(output.Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries));
            check=new CheckResult(Id!,Scope!,version,complete && outcome.Pass==true ? [Progress.Case]:[],
                outcome.Pass==false ? [Progress.Case]:[],complete,Baseline)
                { Deviation=outcome.Deviation,Unobserved=complete && outcome.Pass==null ? [Progress.Case]:null };
        }
        if (Actions!=null && check is { Complete:true })
        {
            if (!Actions.Select(a=>a.Case).SequenceEqual(check.Observed ?? []))
                check=check with { Complete=false,Passed=[],Points=null,Settled=null };
            else check=check with
            {
                Actions=Actions.Where(a=>check.Passed.Contains(a.Case))
                    .Select(a=>new ActionReceipt(a.Case,a.Target,a.Key ?? "click",a.Observe,a.Signal)).ToArray(),
                Unconfirmed=Actions.Where(a=>!check.Passed.Contains(a.Case))
                    .Select(a=>new ActionObservation(a.Case,a.Target,a.Observe)).ToArray()
            };
        }
        return check == null ? null : check with
            { Inputs = Inputs, Roles = Roles, Run = Guid.NewGuid().ToString("N"), Probe = CheckResult.ProbeId(command, Expected), PointerProbe = PointerProbe };
    }
}

// Replay only validated verification facts in order. No command text, approvals, or live capabilities.
internal sealed record VerificationStep(string? Edit = null, Acceptance? Behavior = null, CheckResult? Check = null,
    CheckRevision? Revision = null, InputDrift? Drift = null, bool Conflict = false, LayoutReview? Layout = null);

internal sealed partial class VerificationLedger
{
    internal List<VerificationStep> History { get; } = [];

    internal bool Restore(VerificationStep step)
    {
        switch (step)
        {
            case { Edit: { } path }: Edited(path); break;
            case { Behavior: { } behavior }: return Declare(behavior, replay: true);
            case { Check: { } check }: Record(check, replay: true); break;
            case { Revision: { } revision }: return ConfirmRevision(revision);
            case { Drift: { Reason: RemovedProject } retired }: return Retire(retired);
            case { Drift: { } change }: Invalidate(change); break;
            case { Layout: { Valid: true } scan }: ReviewLayout(scan); break;
            case { Conflict: true }: Invalidate(); break;
            default: return false;
        }
        return true;
    }

    private readonly record struct Evidence(CheckResult Result, string State, int ValidThrough, string? Drift = null,
        string? Blocked = null, string? CurrentContent = null, CheckResult? Candidate = null, InputProblem? DriftProblem = null);
    private readonly record struct CaseKey(string Id, string Scope, string Case, int Slot = 0,
        string? Target = null, string? Observe = null)
    {
        internal CaseKey Next() => this with { Slot = Slot + 1 };
        internal string Label => Target == null ? Case : $"{Case} ({Target} → {Observe})";
    }
    private readonly Dictionary<CaseKey, Evidence> _cases = [];
    private readonly Dictionary<(string Id,string Scope),CheckResult> _barriers = [];

    // One public case can have several independent failing images/questions.
    // Slot zero stays unresolved for behavior mappings until the last repair.
    private CaseKey FindCase(CheckResult result, string name, bool addingFailure = false)
    {
        var first = new CaseKey(result.Id,result.Scope,name);
        if (result.Actions?.FirstOrDefault(a => a.Case == name) is { } action)
            return first with { Target = action.Target, Observe = action.Observe };
        if (result.Unconfirmed?.FirstOrDefault(a => a.Case == name) is { } attempt)
            return first with { Target = attempt.Target, Observe = attempt.Observe };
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
    private readonly Dictionary<(string Id, string Scope), (string Code, string Message)> _deferred = [];
    internal int ProgressVersion { get; private set; }
    // A stated limitation qualifies the handoff but does not itself offer a recoverable action.
    internal bool NeedsDeliveryReview => NeedsReview || MissingLinks || VisualGap || LayoutGap;
    internal string DeliveryState => NeedsDeliveryReview || BehaviorGaps != 0 || _deferred.Count != 0 ? "review" :
        CurrentPasses>0 ? "verified" : HasEarlierPasses ? "previous" : "undeclared";
    internal int Version { get; private set; }
    internal bool HasDelivery { get; private set; }
    internal void Edited(string? path = null)
    {
        Version++;
        if (string.IsNullOrEmpty(path)) return;
        path = path.Replace(Path.DirectorySeparatorChar, '/');
        if (_cases.Count==0 ? !CheckResult.Documentation(path) : _cases.Values.Any(x=>x.Result.AffectedBy(path)))
            ProgressVersion++;
        _edits[path] = Version;
        HasDelivery |= Path.GetExtension(path).ToLowerInvariant() is not (".md" or ".mdx" or ".rst" or ".txt" or ".adoc");
        foreach (var (key, item) in _cases)
            if (item.Result.AffectedBy(path))
                _cases[key] = item with { Blocked = null, CurrentContent = null };
            else if (item.ValidThrough == Version - 1)
                _cases[key] = item with { ValidThrough = Version };
    }

    // This Turn owns a background job and will remeasure after it exits.
    // Suspend existing verdicts without inventing a durable input change.
    internal bool AwaitingBackground { get; set; }
    private bool Unresolved(Evidence x) => x.State != "通过" || x.ValidThrough < Version;
    private bool Pending(Evidence x) => Unresolved(x) || AwaitingBackground && x.Result.Stamp != null;
    // A direct build has an explicit source set and its output is rechecked
    // at the completion boundary. An edit in a sibling module doesn't age it.
    private bool Earlier(Evidence x) => !Pending(x) &&
        (x.Drift!=null || x.Result.Version<Version && x.Result.Build==null);
    internal bool HasCases => _cases.Count > 0 || _resolutions.Count>0;
    internal bool HasEarlierPasses => _cases.Values.Any(Earlier);
    internal int CurrentPasses => _cases.Values.Count(x => !Pending(x) && !Earlier(x));
    internal int Accepted(CheckResult run) => run.Run==null ? 0 :
        _cases.Values.Count(e=>e.Result.Run==run.Run && !Pending(e) && !Earlier(e));
    internal bool NeedsReview => _cases.Values.Any(Pending);
    internal bool Open => _deferred.Count != 0 || NeedsReview || LayoutGap;
    internal void DeferVision(string id, string scope, string code, string message)
    {
        _deferred[(id, scope)] = (code, message);
        VisionDeclined |= code == "Declined";
    }

    // A lost write race is not a Janus edit. It does mean that prior evidence
    // may describe stale contents. Preserve failures and permit a fresh check.
    internal bool Invalidate()
    {
        var current = _cases.Where(p => !Unresolved(p.Value)).ToArray();
        foreach (var (key, value) in current)
            _cases[key] = value with { ValidThrough = Version - 1 };
        return current.Length != 0;
    }

    internal IEnumerable<CheckResult> ToRecheck() =>
        _cases.Values.Where(e => e.Result.Stamp != null && e.ValidThrough >= Version && e.Drift != "无法核对输入")
            .Select(e => e.Result).DistinctBy(r=>(r.Stamp,BuildRun:r.Build?.Output==null && r.Artifact==null ? null : r.Run))
            .OrderBy(r=>r.Inputs==null).ToArray(); // A workspace scan must not starve explicit targets.

    internal bool Invalidate(InputDrift change)
    {
        bool changed = false;
        foreach (var (key,item) in _cases)
        {
            if (change.BuildRun!=null && (item.Result.Build==null && item.Result.Artifact==null || item.Result.Run!=change.BuildRun)) continue;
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
            result = result with { Complete = false, Passed = [], Actions=null, Unconfirmed=null, Version = Version };
        TrackProducer(result);
        if (OtherIdentity(result) is { } original)
        {
            // Preserve the raw Item under its supplied ID. Only carry negative
            // evidence back to the owner; a renamed PASS cannot settle it.
            if (result.Failed.Length==0) return "";
            result=result with { Id=original.Id, Scope=original.Scope, Passed=[] };
        }
        _latest[(result.Id,result.Scope)] = result;
        if (result.Visual != null) _deferred.Remove((result.Id, result.Scope));
        if (!result.Complete) _barriers[(result.Id,result.Scope)] = result;
        else _barriers.Remove((result.Id,result.Scope));
        var incomplete = new CaseKey(result.Id, result.Scope, "?");
        // The placeholder represents an unknown case, not an extra failure
        // next to named ones from an incomplete manifest.
        if (result.Complete || result.Failed.Length > 0) _cases.Remove(incomplete);
        else _cases[incomplete] = new(result, "未核实", result.Version);
        // A narrower manifest cannot leave an omitted sibling green, even
        // before the next disk checkpoint or when replaying the Turn offline.
        if (!result.Complete || result.Observed!=null)
        {
            foreach (var (key,item) in _cases)
                if (key.Id == result.Id && key.Scope == result.Scope && item.State == "通过" &&
                    (!result.Complete || item.Result.Probe==result.Probe && !result.Observed!.Contains(key.Case)))
                    _cases[key] = item with { ValidThrough = Version - 1 };
        }
        if (result.Failed.Length > 0 && result.Stamp != null) AnchorLegacyFailures(result);
        // Replacing a script assertion with a controlled observation must not double count it.
        // A failed script still requires its own correction chain.
        if (result.Actions != null)
            foreach (var name in result.Observed ?? [])
            {
                var key = new CaseKey(result.Id, result.Scope, name);
                if (!_cases.TryGetValue(key, out var previous)) continue;
                if (previous.State == "通过" && previous.Result.Visual == null &&
                    previous.Result.Build == null && previous.Result.Native == null)
                    _cases.Remove(key);
                // Older receipts named the observation only for successful actions. An exact
                // probe can supply its identity, but the usual correction checks must still run.
                else if (previous.Result is { Actions: not null, Unconfirmed: null, Probe: { } probe } &&
                    probe == result.Probe && FindCase(result, name) is { Target: not null } observed &&
                    _cases.TryAdd(observed, previous))
                    _cases.Remove(key);
            }
        foreach (var name in result.Failed)
        {
            var key = FindCase(result,name,addingFailure:true);
            var failure = result;
            if (_cases.TryGetValue(key,out var old) && old.State == "失败")
            {
                // An unrelated command cannot take ownership of a known failure.
                var prior = old.Result;
                if (DifferentCheck(prior,result) || RevisionBarrier(prior,result)!=null) continue;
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
            var key = FindCase(result,name);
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
                    else
                    {
                        repaired++;
                        RememberResolution($"{result.Id}/{result.Scope}/{name} · {ChangeKind(old.Result,result)}");
                    }
                }
            }
            RecordPass(key,result,replay);
        }
        return (repaired>0 ? $" · 原检查复测消除 {repaired} 项失败（仅限检查结果，见输入归因）" : "") +
            (corrected>0 ? $" · 修正测试基准后消除 {corrected} 项失败（非产品修复证明）" : "");
    }

    internal string FinalSummary
    {
        get
        {
            var scopes = _cases.Where(entry => !Pending(entry.Value) && !Earlier(entry.Value))
                .GroupBy(entry => (entry.Key.Id, entry.Key.Scope))
                .Take(6).Select(group => $"{group.Key.Id}/{group.Key.Scope}（{group.Count()} 项）：" +
                    string.Join("、", group.Take(4).Select(entry => entry.Key.Label)) + (group.Count() > 4 ? "…" : "")).ToArray();
            var current = _cases.Where(p=>!Pending(p.Value) && !Earlier(p.Value)).ToArray();
            var target = current.Count(p=>p.Value.Result.Visual?.Source=="avalonia");
            var preview = current.Count(p=>p.Value.Result.Visual?.Source=="preview");
            var points = current.Count(p => p.Value.Result.Pointer(p.Key.Case));
            var settled = current.Count(p => p.Value.Result.AfterCallback(p.Key.Case));
            var failed = _cases.Values.Count(e=>e.State=="失败" && e.Result.Visual!=null);
            var label = $"声明断言 {current.Length-target-preview} 项（含指针 {points}、回调后状态 {settled}）" +
                $" · 独立视觉：目标 {target}、普通预览 {preview} 项通过，失败 {failed} 项" +
                (target==0 ? " · 目标外观未核实" : " · 仅限受检目标和问题");
            var summary = Summary;
            if (_cases.Count > 0)
            {
                var gaps = BehaviorGaps;
                var coverage = gaps == 0 ? "" : $" 另有 {gaps} 项行为待核实。";
                summary = summary.Insert(summary.IndexOf('。')+1, coverage + " " + label);
            }
            var inspected = current.Where(p=>p.Value.Result.Visual!=null).Take(6).Select(p=>
            {
                var v = p.Value.Result.Visual!;
                return $"\n独立视觉 · {v.Target ?? "普通预览（控件来源未知）"} · {p.Key.Scope}/{p.Key.Case} · {v.Purpose} · {v.Digest[..12]}";
            });
            var builds=current.Select(p=>p.Value.Result).Where(c=>c.Build!=null).Take(6)
                .Select(c=>$"\n直接构建 · {c.Build!.Summary} · buildRun={c.Run}");
            var native=_latest.Values.Where(c=>c.Native!=null).TakeLast(6).Select(c=>$"\n{c.Scope} · {c.Native!.Summary}");
            return summary + string.Concat(native) + string.Concat(builds) + (scopes.Length == 0 ? "" : "\n当前版本已通过的范围（最多列 6 组）：" + string.Join("、", scopes)) +
                string.Concat(inspected) + string.Concat(_resolutions.TakeLast(8).Select(s=>"\n复测 · "+s));
        }
    }

    internal string Summary
    {
        get
        {
            var limits = _deferred.Count == 0 ? "" : "视觉效果尚未核实：\n" + string.Join("\n",
                _deferred.Take(6).Select(entry => $"{entry.Key.Id}/{entry.Key.Scope} · {entry.Value.Message}"));
            if (LayoutGap) limits = (LayoutSummary + "\n" + limits).TrimEnd();
            if (!HasCases) return limits;
            var earlier = _cases.Where(x => Earlier(x.Value)).ToArray();
            var pending = _cases.Where(x => Pending(x.Value))
                .OrderBy(x => x.Value.State == "通过").ToArray();
            var reported = new HashSet<string>(StringComparer.Ordinal);
            string Once(string? detail) => !string.IsNullOrEmpty(detail) && reported.Add(detail) ? detail : "";
            var lines = pending.Take(12).Select(x =>
                $"{x.Key.Id}/{x.Key.Scope}/{x.Key.Case} · {(x.Value.State == "通过" ? "旧版通过" : x.Value.State)}" +
                (x.Key.Target == null ? "" : $" · {x.Key.Target} → {x.Key.Observe}") +
                (x.Value.State == "失败" ? $" v{x.Value.Result.Version}" : "") +
                (x.Value.Result.Visual is { } visual
                    ? $" · {visual.Target ?? x.Value.Result.Paths} · {visual.Purpose} · {visual.Digest[..12]}" : "") +
                (x.Value.ValidThrough < Version ? "，修改后待复测" :
                    !Unresolved(x.Value) && AwaitingBackground ? "，等待后台命令结束后核对输入" : "") +
                (x.Value.Drift is { } drift ? $" · {drift}" : "") +
                Once(x.Value.DriftProblem != null ? x.Value.Result.SamplingDetail(x.Value.DriftProblem) : x.Value.Result.InputDetail) +
                Once(x.Value.Blocked == null ? "" : $" · {x.Value.Blocked}") +
                (x.Value.State=="失败" && x.Value.Result.Run!=null ? $" · 失败引用 {x.Value.Result.Run}" : "") +
                (x.Value.Result.Basis is { } b ? $" · 基准 {b}" : ""));
            return $"验证记录 · 当前版本通过 {_cases.Count - pending.Length - earlier.Length} 项，未解决 {pending.Length} 项。" +
                string.Concat(_barriers.Take(6).Select(x=>$"\n{x.Key.Id}/{x.Key.Scope} · {x.Value.Barrier}")) +
                (earlier.Length == 0 ? "" : $"\n另有 {earlier.Length} 项此前通过，未复测：" +
                    string.Join("、", earlier.Select(x => x.Key.Id + "/" + x.Key.Scope +
                        (x.Value.Drift is { } reason ? $"（{reason}）" : "")).Distinct().Take(6))) +
                (pending.Length == 0 ? "" : "\n" + string.Join("\n", lines) +
                  (pending.Length > 12 ? "\n其余项目见轨迹。" : "") + "\n仅覆盖已声明的检查，仍有项目待核实。") +
                (limits.Length == 0 ? "" : "\n" + limits);
        }
    }
}
