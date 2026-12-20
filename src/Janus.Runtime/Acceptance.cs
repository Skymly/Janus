using System.Text.Json;

namespace Janus.Runtime;

// A model-supplied coverage map is descriptive. Only an exact case in the
// ledger can contribute a verdict; neither a task nor this map can create one.
internal sealed record Acceptance(string Id, string Kind, string Behavior, string? CheckId, string? Scope,
    string? CaseName, string? Reason)
{
    internal const string Help = "Map one observable requirement (id, behavior, kind: build/startup/interaction/visual/other) " +
        "to checkId + scope + caseName (literal for expectedStdout) OR reason it cannot be verified. No verdict. Batch with work.";

    private static bool Text(string? s) => s is { Length: > 0 and <= 200 } && !string.IsNullOrWhiteSpace(s) && !s.Any(char.IsControl);
    internal bool Valid => CheckResult.Valid(Id) && Text(Behavior) && Kind is "build" or "startup" or "interaction" or "visual" or "other" &&
        (Reason == null ? CheckResult.Valid(CheckId) && CheckResult.Valid(Scope) && CheckResult.Valid(CaseName)
            : Text(Reason) && CheckId==null && Scope==null && CaseName==null);

    internal static Acceptance? Read(string data)
    {
        try { return JsonSerializer.Deserialize<Acceptance>(data) is { Valid:true } item ? item : null; }
        catch (JsonException) { return null; }
    }
}

public sealed partial class WorkspaceTools
{
    internal async Task<string> DeclareBehaviorAsync(string id,string kind,string behavior,string? checkId=null,
        string? scope=null,string? caseName=null,string? reason=null)
    {
        var item = new Acceptance(id,kind,behavior,checkId,scope,caseName,reason);
        if (!Checks.Declare(item))
        {
            _toolOutcome = ToolOutcome.Failed;
            return "Invalid behavior. Max 32; single line <=200 chars; stable IDs. " + Acceptance.Help;
        }
        await EmitToolCallAsync(new ToolCallEvent(_request.ThreadId,_request.TurnId,OperationId+":behavior",
            CheckResult.Server,"Behavior",JsonSerializer.Serialize(item),CommandExecutionStatus.Completed,"已登记模型声明的行为 · "+kind),settles:false);
        return "Recorded. Evidence must come from the specified assertion.";
    }
}

internal sealed partial class VerificationLedger
{
    private readonly Dictionary<string,Acceptance> _behaviors = new(StringComparer.Ordinal);
    internal bool HasBehaviors => _behaviors.Count != 0;

    internal bool Declare(Acceptance item)
    {
        if (!item.Valid || _behaviors.Count >= 32 && !_behaviors.ContainsKey(item.Id)) return false;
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
                    if (row.Reason == null && _cases.TryGetValue((row.CheckId!,row.Scope!,row.CaseName!),out var e))
                        status = e.State != "通过" ? e.State : Pending(e) ? "旧版通过，待复测" : Earlier(e) ? "此前通过，未复测" : "关联断言通过";
                    lines.Add($"{title} · {row.Behavior} → {link} · {status}");
                }
            }
            return "行为范围（模型提供关联，未关联部分未核实）：\n- " + string.Join("\n- ",lines);
        }
    }
}
