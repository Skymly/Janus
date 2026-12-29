using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Janus.Runtime;

internal sealed record DesktopAction(string Case,string Target,string Observe,string Expected,
    string? Key=null,double? X=null,double? Y=null,string? Signal=null,string? Until=null,int TimeoutMs=5000)
{
    internal static bool Identifier(string? value) => value is { Length:>0 and <=200 } &&
        Regex.IsMatch(value,@"\A[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*\z",RegexOptions.NonBacktracking);

    internal const string Example = """{"appType":"Demo.App","windowType":"Demo.Window","expectedChecks":1,"actions":[{"case":"add","target":"Add","observe":"Count","expected":"1","signal":"CompletedCount","until":"1"}]}""";

    private string? Issue =>
        !CheckResult.Valid(Case) ? "case: "+CheckResult.IdFormat :
        !CheckResult.Valid(Target) ? "target: use a unique Control.Name" :
        !Identifier(Observe) || Observe.Contains('.') ? "observe: public scalar property on window, not an expression" :
        Expected is not { Length:<=200 } ? "expected: invariant string, max 200" :
        Key!=null && (!CheckResult.Valid(Key) || X!=null || Y!=null) ? "key: PhysicalKey name without x/y" :
        X!=null && !double.IsFinite(X.Value) || Y!=null && !double.IsFinite(Y.Value) ? "x/y: finite local coordinates" :
        Signal==null && Until!=null ? "signal: until requires a separate public completion property" :
        Signal==Observe ? "signal: must differ from observe. Use a completion counter that changes to until, or omit BOTH signal and until for immediate effects only" :
        Signal!=null && (!Identifier(Signal) || Signal.Contains('.')) ? "signal: use a public completion property name without dots" :
        Signal!=null && Until is not {Length:<=200} ? "until: expected completion value as a string, max 200" :
        TimeoutMs is <1 or >30000 ? "timeoutMs: 1..30000" : null;

    internal static string? Error(string? app,string? type,DesktopAction[] actions)
    {
        if (!Identifier(app) || !Identifier(type)) return "appType/windowType: fully qualified public types";
        if (actions.Length is <1 or >128) return "actions: provide 1..128 steps";
        HashSet<string> names=[];
        for (var i=0;i<actions.Length;i++)
        {
            if (actions[i]==null) return $"actions[{i}]: expected an object";
            if (actions[i].Issue is { } issue) return $"actions[{i}].{issue}";
            if (!names.Add(actions[i].Case)) return $"actions[{i}].case: duplicate ID";
        }
        return null;
    }

    // Only a fixed runner can bind case IDs to observations. No expression, selector
    // script or user-provided C# is interpolated into this path.
    internal static string? Program(string? app,string? type,DesktopAction[] actions)
    {
        if (Error(app,type,actions)!=null) return null;
        var body=new StringBuilder($"Boot<global::{app}>(); var instance=new global::{type}(); instance.Show(); PumpLayout();\n");
        foreach (var a in actions) body.AppendLine(a.Invoke("instance"));
        return body.Append("instance.Close();").ToString();
    }

    internal string Invoke(string window)
    {
        static string Q(string? value)=>JsonSerializer.Serialize(value);
        static string D(double? value)=>value?.ToString("R",CultureInfo.InvariantCulture) ?? "null";
        return $"Exercise({window},{Q(Case)},{Q(Target)},{Q(Observe)},{Q(Expected)},{Q(Key)},{D(X)},{D(Y)},{Q(Signal)},{Q(Until)},{TimeoutMs});";
    }
}

internal sealed record ActionReceipt(string Case,string Target,string Method,string Observe,string? Signal);
internal sealed record ActionObservation(string Case, string Target, string Observe);
