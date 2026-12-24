using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Janus.Runtime;

// A model-supplied coverage map is descriptive. Only an exact case in the
// ledger can contribute a verdict; neither a task nor this map can create one.
internal sealed record Acceptance(string Id, string Kind, string Behavior, string? CheckId, string? Scope,
    string? CaseName, string? Reason)
{
    internal const int Limit = 32;
    private const int TextLimit = 200;
    private static readonly string[] Kinds = ["build","startup","interaction","visual","other"];
    private const string Examples =
        """Example: {"id":"again","kind":"interaction","behavior":"Second input","checkId":"ui","scope":"pointer","caseName":"second"}""" +
        """ OR {"id":"appearance","kind":"visual","behavior":"Full view","reason":"No vision route"}""";
    internal static readonly string Help = $"Map requirements, no verdict. Max {Limit} IDs; reuse id to update. " +
        "Use checkId + scope + caseName (literal for expectedStdout) OR reason alone. " + Examples;

    // Keep a flat object for providers without support for conditional schemas.
    internal static readonly JsonElement Schema = CreateSchema();
    private static JsonElement CreateSchema()
    {
        var key = new { type="string",minLength=1,maxLength=64,description=CheckResult.IdFormat };
        var text = new { type="string",minLength=1,maxLength=TextLimit,description="Nonblank single line" };
        return JsonSerializer.SerializeToElement(new {
            type="object", additionalProperties=false, required=new[] { "id","kind","behavior" },
            properties=new { id=key,kind=new { type="string", @enum=Kinds },behavior=text,
                checkId=key,scope=key,caseName=key,reason=text }
        });
    }

    private static bool Text(string? s) => s is { Length: > 0 and <= TextLimit } &&
        !string.IsNullOrWhiteSpace(s) && !s.Any(c=>char.IsControl(c) || c is '\u2028' or '\u2029');
    private string? Error()
    {
        if (!CheckResult.Valid(Id)) return "id: "+CheckResult.IdFormat;
        if (!Kinds.Contains(Kind)) return "kind: use "+string.Join("/",Kinds);
        if (!Text(Behavior)) return $"behavior: nonblank single line, max {TextLimit}";
        if (Reason != null)
        {
            if (!Text(Reason)) return $"reason: nonblank single line, max {TextLimit}";
            return CheckId==null && Scope==null && CaseName==null ? null : "reason: omit checkId, scope and caseName";
        }
        if (!CheckResult.Valid(CheckId)) return "checkId: "+CheckResult.IdFormat+" or give reason alone";
        if (!CheckResult.Valid(Scope)) return "scope: "+CheckResult.IdFormat;
        if (!CheckResult.Valid(CaseName)) return "caseName: "+CheckResult.IdFormat+"; literal for expectedStdout";
        return null;
    }
    internal bool Valid => Error()==null;

    internal static string? Bind(IDictionary<string,object?>? args, HashSet<string> ids, out Acceptance? item)
    {
        item = null;
        var values = new Dictionary<string,string>(StringComparer.Ordinal);
        var fields = Schema.GetProperty("properties");
        if (args == null) return "id: required. "+Examples;
        foreach (var (field,value) in args)
        {
            if (!fields.TryGetProperty(field,out _)) return "fields: unexpected parameter. "+Examples;
            if (value is string s) values[field]=s;
            else if (value is JsonElement { ValueKind:JsonValueKind.String } element) values[field]=element.GetString()!;
            else return field+": expected string. "+Examples;
        }
        var candidate = new Acceptance(values.GetValueOrDefault("id",""),values.GetValueOrDefault("kind",""),
            values.GetValueOrDefault("behavior",""),values.GetValueOrDefault("checkId"),values.GetValueOrDefault("scope"),
            values.GetValueOrDefault("caseName"),values.GetValueOrDefault("reason"));
        if (candidate.Error() is { } error) return error+". "+Examples;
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
            return "id: cannot register. " + Acceptance.Help;
        }
        await EmitToolCallAsync(new ToolCallEvent(_request.ThreadId,_request.TurnId,OperationId+":behavior",
            CheckResult.Server,"Behavior",JsonSerializer.Serialize(item),CommandExecutionStatus.Completed,"已登记模型声明的行为 · "+item.Kind),settles:false);
        return "Recorded. Evidence must come from the specified assertion.";
    }
}

internal sealed partial class VerificationLedger
{
    private readonly Dictionary<string,Acceptance> _behaviors = new(StringComparer.Ordinal);
    internal HashSet<string> BehaviorIds() => new(_behaviors.Keys,StringComparer.Ordinal);
    internal bool HasBehaviors => _behaviors.Count != 0;
    // Explicit visual requirements remain actionable without requesting another
    // model step merely because an optional inspection was unavailable.
    internal bool VisualGap => _behaviors.Values.Any(row => row.Kind=="visual" &&
        (row.Reason!=null || !_cases.TryGetValue(new(row.CheckId!,row.Scope!,row.CaseName!),out var e) ||
            e.Result.Visual?.Source!="avalonia" || Pending(e) || Earlier(e)));

    internal bool Declare(Acceptance item)
    {
        if (!item.Valid || _behaviors.Count >= Acceptance.Limit && !_behaviors.ContainsKey(item.Id)) return false;
        _behaviors[item.Id] = item;
        return true;
    }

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
                {
                    var link = row.Reason == null ? $"{row.CheckId}/{row.Scope}/{row.CaseName}" : row.Reason;
                    var status = "未核实";
                    if (row.Reason == null && _cases.TryGetValue(new(row.CheckId!,row.Scope!,row.CaseName!),out var e))
                        status = e.State != "通过" ? e.State : Pending(e) ? "旧版通过，待复测" : Earlier(e) ? "此前通过，未复测" :
                            kind=="visual" ? e.Result.Visual?.Source=="avalonia" ? "独立视觉通过（仅限该图与该问题）" :
                                "未核实（没有关联目标帧的独立判定）" :
                            e.Result.Visual!=null ? "未核实（只有视觉证据）" :
                            kind=="interaction" ? "关联断言通过（仅限脚本声明的操作，不代表全部交互）" : "关联断言通过";
                    lines.Add($"{title} · {row.Behavior} → {link} · {status}");
                }
            }
            return "行为范围（模型提供关联，未关联部分未核实）：\n- " + string.Join("\n- ",lines);
        }
    }
}
