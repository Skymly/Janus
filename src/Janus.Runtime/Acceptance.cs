using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Janus.Runtime;

// A model-supplied coverage map is descriptive. Only an exact case in the
// ledger can contribute a verdict; neither a task nor this map can create one.
internal sealed record Acceptance(string Id, string Kind, string Behavior, string? CheckId, string? Scope,
    string? CaseName, string? Reason, string[]? CaseNames = null,string? Evidence=null,string? Target=null,string? Observe=null,string? ScopeChange=null)
{
    internal string[] Names => CaseNames ?? (CaseName == null ? [] : [CaseName]);
    internal const int Limit = 32;
    private const int TextLimit = 200;
    private static readonly string[] Kinds = ["build","startup","interaction","visual","other"];
    private const string Linked = """{"id":"again","kind":"interaction","behavior":"Second input","checkId":"ui","scope":"pointer","caseName":"second"}""";
    private const string Unlinked = """{"id":"appearance","kind":"visual","behavior":"Full view","reason":"No vision route"}""";
    private const string Build = """{"id":"app","kind":"build","behavior":"Compile app","checkId":"compile","scope":"release","caseName":"build"}""";
    private const string Examples = "Example: " + Linked + " OR " + Unlinked;
    internal static readonly string Help = $"Map requirements, no verdict. Max {Limit} IDs; reuse id to update. " +
        "For critical interaction set evidence=effect or settled, target=control name, observe=window state. Each id binds one target and observation. Use a new id for a second observation. Use controlled RunAvaloniaCheck actions. " +
        "Use checkId + scope + caseName (build for build=true, literal for expectedStdout) or caseNames:[\"first\",\"second\"] (ALL required). " +
        "Use scopeChange with a reason only after user Steer changes a requirement. Use exact emitted IDs. Alternatively supply reason alone. " + Examples;

    // Keep a flat object for providers without support for conditional schemas.
    internal static readonly JsonElement Schema = CreateSchema();
    private static JsonElement CreateSchema()
    {
        var key = new { type="string",minLength=1,maxLength=64,description=CheckResult.IdFormat };
        var text = new { type="string",minLength=1,maxLength=TextLimit,description="Nonblank single line" };
        return JsonSerializer.SerializeToElement(new {
            type="object", additionalProperties=false, required=new[] { "id","kind","behavior" },
            properties=new { id=key,kind=new { type="string", @enum=Kinds },behavior=text,
                checkId=key,scope=key,caseName=key,evidence=key,target=key,observe=key,scopeChange=text,caseNames=new { type="array",items=key,minItems=1,maxItems=128,uniqueItems=true },reason=text }
        });
    }

    private static bool Text(string? s) => s is { Length: > 0 and <= TextLimit } &&
        !string.IsNullOrWhiteSpace(s) && !s.Any(c=>char.IsControl(c) || c is '\u2028' or '\u2029');
    private string? Error()
    {
        if (!CheckResult.Valid(Id)) return "id: "+CheckResult.IdFormat;
        if (!Kinds.Contains(Kind)) return "kind: use "+string.Join("/",Kinds);
        if (!Text(Behavior)) return $"behavior: nonblank single line, max {TextLimit}";
        if (ScopeChange!=null && !Text(ScopeChange)) return "scopeChange: explain the user correction";
        if (Evidence!=null || Target!=null || Observe!=null)
            if (Kind!="interaction" || Evidence is not ("effect" or "settled") ||
                !CheckResult.Valid(Target) || !CheckResult.Valid(Observe)) return "interaction needs evidence effect/settled, target and observe";
        if (Reason != null)
        {
            if (!Text(Reason)) return $"reason: nonblank single line, max {TextLimit}";
            return CheckId==null && Scope==null && CaseName==null && CaseNames==null ? null : "reason: omit checkId, scope and caseName(s)";
        }
        if (!CheckResult.Valid(CheckId)) return "checkId: "+CheckResult.IdFormat+" or give reason alone";
        if (!CheckResult.Valid(Scope)) return "scope: "+CheckResult.IdFormat;
        if (CaseNames != null)
            return CaseName==null && CaseNames.Length is >0 and <=128 && CaseNames.All(CheckResult.Valid) &&
                CaseNames.Distinct(StringComparer.Ordinal).Count()==CaseNames.Length
                ? null : "caseNames: 1-128 unique case IDs, omit caseName";
        if (!CheckResult.Valid(CaseName)) return "caseName: "+CheckResult.IdFormat+"; literal for expectedStdout";
        return null;
    }
    internal bool Valid => Error()==null;

    internal static string? Bind(IDictionary<string,object?>? args, HashSet<string> ids, out Acceptance? item)
    {
        item = null;
        var values = new Dictionary<string,string>(StringComparer.Ordinal);
        string[]? names=null;
        var fields = Schema.GetProperty("properties");
        if (args == null) return "id: required. "+Examples;
        foreach (var (field,value) in args)
        {
            if (!fields.TryGetProperty(field,out _)) return "fields: unexpected parameter. "+Examples;
            if (field=="caseNames")
            {
                names=value switch
                {
                    string[] array => array,
                    JsonElement {ValueKind:JsonValueKind.Array} list when list.GetArrayLength()<=128 &&
                        list.EnumerateArray().All(v=>v.ValueKind==JsonValueKind.String) =>
                            list.EnumerateArray().Select(v=>v.GetString()!).ToArray(),
                    _ => null
                };
                if (names==null) return "caseNames: expected an array of IDs. "+Examples;
            }
            else if (value is string s) values[field]=s;
            else if (value is JsonElement { ValueKind:JsonValueKind.String } element) values[field]=element.GetString()!;
            else return field+": expected string. "+Examples;
        }
        var candidate = new Acceptance(values.GetValueOrDefault("id",""),values.GetValueOrDefault("kind",""),
            values.GetValueOrDefault("behavior",""),values.GetValueOrDefault("checkId"),values.GetValueOrDefault("scope"),
            values.GetValueOrDefault("caseName"),values.GetValueOrDefault("reason"),names,values.GetValueOrDefault("evidence"),values.GetValueOrDefault("target"),values.GetValueOrDefault("observe"),values.GetValueOrDefault("scopeChange"));
        if (candidate.Error() is { } error)
        {
            // Show one valid shape, never echo untrusted field values or invent a binding.
            var example = candidate.Reason != null ? Unlinked : candidate.Kind == "build" ? Build : Linked;
            return error + ". Example: " + example;
        }
        if (ids.Count>=Limit && !ids.Contains(candidate.Id)) return $"id: max {Limit}; update an existing id. "+Examples;
        ids.Add(candidate.Id);
        item = candidate;
        return null;
    }

    internal static Acceptance? Read(string data)
    {
        try { return JsonSerializer.Deserialize<Acceptance>(data) is { Valid:true } item ? item : null; }
        catch (JsonException) { return null; }
    }
}

internal sealed class BehaviorFunction(WorkspaceTools tools) : AIFunction
{
    public override string Name => "DeclareBehavior";
    public override string Description => Acceptance.Help;
    public override JsonElement JsonSchema => Acceptance.Schema;

    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments,CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var error = Acceptance.Bind(arguments,tools.Checks.BehaviorIds(),out var item);
        return error ?? await tools.DeclareBehaviorAsync(item!);
    }
}

public sealed partial class WorkspaceTools
{
    internal async Task<string> DeclareBehaviorAsync(Acceptance item)
    {
        if (!Checks.Declare(item))
        {
            _toolOutcome = ToolOutcome.Failed;
            return Checks.DeclarationIssue(item);
        }
        await EmitToolCallAsync(new ToolCallEvent(_request.SessionId,_request.TurnId,OperationId+":behavior",
            CheckResult.Server,"Behavior",JsonSerializer.Serialize(item),CommandExecutionStatus.Completed,"已登记模型声明的行为 · "+item.Kind),settles:false);
        return "Recorded. Evidence must come from every specified assertion." + Checks.MappingHint(item);
    }
}

internal sealed partial class VerificationLedger
{
    private readonly Dictionary<string,Acceptance> _behaviors = new(StringComparer.Ordinal);
    internal HashSet<string> BehaviorIds() => new(_behaviors.Keys,StringComparer.Ordinal);
    internal bool HasBehaviors => _behaviors.Count != 0;
    private string? BarrierFor(Acceptance row) => row.CheckId!=null && row.Scope!=null &&
        _barriers.TryGetValue((row.CheckId,row.Scope),out var result) ? result.Barrier : null;
    private bool Weak(Acceptance row) => row.Evidence!=null && row.Names.Any(name=>
        TryEvidence(row,name,out var e) && e.State=="通过" &&
        e.Result.Actions?.Any(a=>a.Case==name && a.Target==row.Target && a.Observe==row.Observe &&
            (row.Evidence!="settled" || a.Signal!=null))!=true);
    private bool MissingLink(Acceptance row) => row.Reason == null && BarrierFor(row)==null &&
        (Weak(row) || row.Names.Any(name=>!TryEvidence(row,name,out _)));
    internal bool MissingLinks => _behaviors.Values.Any(MissingLink);
    private bool ScriptOnly(Acceptance row) => row.Kind == "interaction" && row.Reason == null &&
        row.Evidence == null && row.Names.All(n => TryEvidence(row, n, out var e) && e.State == "通过");
    private bool UnverifiedRequirement(Acceptance row) =>
        row.Reason != null && row.ScopeChange == null || ScriptOnly(row) ||
        row.Names.Any(n => TryEvidence(row, n, out var e) && (Earlier(e) ||
            row.Kind != "visual" && e.Result.Visual != null ||
            row.Kind == "startup" && e.Result.Native?.Passed != true ||
            row.Kind == "build" && e.Result.Build?.ExitCode != 0));
    private bool BehaviorGap(Acceptance row) => MissingLink(row) || UnverifiedRequirement(row) ||
        row.Kind == "visual" && row.Reason != null ||
        row.Names.Any(n => TryEvidence(row,n,out var e) && (Pending(e) ||
            row.Kind == "visual" && e.Result.Visual?.Source != "avalonia"));
    private int BehaviorGaps => _behaviors.Values.Count(BehaviorGap);
    // Explicit visual requirements remain actionable without requesting another
    // model step merely because an optional inspection was unavailable.
    private bool PendingVision(Acceptance row) => row.Kind=="visual" && BehaviorGap(row);
    internal bool VisualGap => _behaviors.Values.Any(PendingVision);

    private static CaseKey Binding(Acceptance row, string name) =>
        new(row.CheckId!, row.Scope!, name, Target: row.Target, Observe: row.Observe);

    private bool TryEvidence(Acceptance row,string name,out Evidence evidence) =>
        _cases.TryGetValue(Binding(row, name), out evidence) ||
        row.Target != null && _cases.TryGetValue(new(row.CheckId!,row.Scope!,name),out evidence);

    private static string ListNames(string[] names) => string.Join(", ",names.Take(8)) +
        (names.Length>8 ? $" …（共 {names.Length} 项）" : "");

    internal string MappingHint(Acceptance row)
    {
        if (row.Reason!=null || BarrierFor(row)!=null) return "";
        if (row.Kind=="visual" && row.Names is [var name] && name.Length<=57 && row.CheckId!="vision-"+name)
            return $" · {row.Id}：CaptureAvalonia 对应 checkId=vision-{name}，scope={row.Scope}，caseName={name}";
        var missing=row.Names.Where(n=>!TryEvidence(row,n,out _)).ToArray();
        if (missing.Length==0) return Weak(row) ? $" · {row.Id} 实际输入后业务效果未核实。RunAvaloniaCheck actions: target={row.Target}, observe={row.Observe}, evidence={row.Evidence}" : "";
        if (row.Target!=null)
        {
            var other=_cases.Keys.Where(k=>k.Id==row.CheckId && k.Scope==row.Scope &&
                k.Target!=null && missing.Contains(k.Case)).Select(k=>k.Label).Take(3).ToArray();
            if (other.Length!=0)
                return $" · {row.Id} 已记录同名不同观察项 {string.Join(", ",other)}。保留原绑定，"+
                    $"用 RunAvaloniaCheck actions 核对 {ListNames(missing)}，target={row.Target} observe={row.Observe} evidence={row.Evidence}。";
        }
        var known=_cases.Keys.Where(k=>k.Id==row.CheckId && k.Scope==row.Scope && k.Case!="?")
            .Select(k=>k.Case).Distinct().ToArray();
        if (known.Length==0)
        {
            // A matching name elsewhere is a suggestion, never evidence for this mapping.
            var alternatives = _cases.Keys.Where(k=>missing.Contains(k.Case) &&
                    (k.Id==row.CheckId || k.Scope==row.Scope))
                .Select(k=>$"{k.Id}/{k.Scope}/{k.Case}").Distinct().Take(3).ToArray();
            return $" · {row.Id}：{row.CheckId}/{row.Scope} 暂无可用断言，请核对 checkId 和 scope。" +
                (alternatives.Length==0 ? "" : $"已记录同名断言：{string.Join(", ",alternatives)}。");
        }
        return $" · {row.Id} 未找到断言 {ListNames(missing)}；已记录 {ListNames(known)}。用原 id 更新 DeclareBehavior 的 caseName 或 caseNames。";
    }

    internal string MappingHints(CheckResult check) => string.Concat(_behaviors.Values
        .Where(row=>row.CheckId==check.Id && row.Scope==check.Scope)
        .Select(MappingHint).Where(s=>s.Length>0).Take(3));

    private string CoverageStatus(Acceptance row)
    {
        if (row.Reason!=null) return "未核实";
        if (BarrierFor(row) is { } barrier) return "未核实 · "+barrier;
        var names=row.Names;
        var missing=names.Where(n=>!TryEvidence(row,n,out _)).ToArray();
        var known=names.Except(missing).Select(n => { TryEvidence(row,n,out var item); return item; }).ToArray();
        var failed=known.Any(e=>e.State=="失败");
        if (missing.Length>0) return (failed ? "失败；" : "") + $"未核实（未找到断言：{ListNames(missing)}）";
        if (failed) return "失败";
        foreach (var e in known)
            if (e.State!="通过") return e.State;
        if (known.Any(Pending)) return "旧版通过，待复测";
        if (known.Any(Earlier)) return "此前通过，未复测";
        if (row.Kind=="visual") return known.All(e=>e.Result.Visual?.Source=="avalonia")
            ? "独立视觉通过（仅限该图与该问题）" : "未核实（没有关联目标帧的独立判定）";
        if (known.Any(e=>e.Result.Visual!=null)) return "未核实（只有视觉证据）";
        if (row.Kind=="startup" && known.Any(e=>e.Result.Native!=null))
            return known.All(e=>e.Result.Native?.Passed==true) ? "原生启动、窗口查询与退出通过" : "原生启动未核实";
        if (row.Kind=="build" && known.All(e=>e.Result.Build?.ExitCode==0)) return "指定目标直接构建通过";
        if (row.Kind is "startup" or "build") return "关联断言通过（仅脚本，未确认指定构建目标或原生窗口）";
        if (Weak(row)) return "部分验证（只有脚本断言，实际输入后业务效果未核实）";
        if (row.Evidence!=null) return $"{row.Target} 输入 → {row.Observe} "+(row.Evidence=="settled" ? "回调后" : "")+"业务效果通过";
        return row.Kind=="interaction" ? "关联断言通过（仅限脚本声明，控件输入与业务效果未核实）" : "关联断言通过";
    }

    // A Steer can change a declared requirement, never a measured failure.
    // Replay applies only the already accepted Behavior Items.
    private HashSet<string> _beforeSteer=[];
    internal void OnSteer() => _beforeSteer=BehaviorIds();

    internal string DeclarationIssue(Acceptance item)
    {
        if (!item.Valid) return "id: invalid declaration. "+Acceptance.Help;
        if (item.ScopeChange!=null) return "scopeChange: requires a new user Steer changing the requirement; retain the original scope.";
        if (!_behaviors.TryGetValue(item.Id,out var prior)) return $"id: max {Acceptance.Limit}. Update an existing id.";
        return $"evidence: retain {prior.Evidence}, target={prior.Target}, observe={prior.Observe} and cases {ListNames(prior.Names)}. "+
            $"Keep id={prior.Id} bound to {prior.CheckId}/{prior.Scope}. Use a new id for a different observation. "+
            "Separate probes do not prove simultaneous effects. Only a user Steer permits scopeChange.";
    }

    internal bool Declare(Acceptance item,bool replay=false)
    {
        if (!item.Valid || _behaviors.Count >= Acceptance.Limit && !_behaviors.ContainsKey(item.Id)) return false;
        if (item.ScopeChange!=null)
        {
            if (!replay && !_beforeSteer.Contains(item.Id)) return false;
        }
        else if (_behaviors.TryGetValue(item.Id,out var original) && original.Evidence!=null &&
            (original.Evidence=="settled" && item.Evidence!="settled" || item.Evidence==null ||
             original.Target!=item.Target || original.Observe!=item.Observe ||
             original.Names.Length>item.Names.Length ||
             original.Names.Except(item.Names).Any(name=>TryEvidence(original,name,out _) &&
                !item.Names.Any(next=>_assigned.TryGetValue(Binding(item,next),out var key) &&
                    key==Binding(original,name))))) return false;
        _beforeSteer.Remove(item.Id);
        _behaviors[item.Id] = item;
        return true;
    }

    private static string BehaviorLink(Acceptance row) =>
        row.Reason ?? $"{row.CheckId}/{row.Scope}/{ListNames(row.Names)}";

    // The original tool call may be absent after recovery or compaction. Put
    // actionable IDs before settled rows so the request budget clips them last.
    internal string BehaviorProgress => string.Join("\n", _behaviors.Values
        .OrderByDescending(MissingLink)
        .Select(row => $"DeclareBehavior id={row.Id} · {row.Kind} · {row.Behavior} → {BehaviorLink(row)} · {CoverageStatus(row)}" +
            (MissingLink(row) ? MappingHint(row) : "")));

    internal string Coverage
    {
        get
        {
            List<string> lines = [];
            foreach (var (kind,title) in new[] { ("build","构建"),("startup","启动"),("interaction","交互"),("visual","视觉"),("other","其他") })
            {
                var rows = _behaviors.Values.Where(b=>b.Kind==kind).ToArray();
                if (rows.Length==0 && kind!="other") lines.Add($"{title}：未关联行为");
                foreach (var row in rows)
                    lines.Add($"{title} · {row.Behavior} → {BehaviorLink(row)} · {CoverageStatus(row)}" +
                        (row.ScopeChange==null ? "" : $" · 追加要求后调整（模型说明）{row.ScopeChange}"));
            }
            return "行为范围（模型提供关联，未关联部分未核实）：\n- " + string.Join("\n- ",lines);
        }
    }
}
