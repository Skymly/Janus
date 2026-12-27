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

    internal bool Valid => CheckResult.Valid(Case) && CheckResult.Valid(Target) && Identifier(Observe) &&
        !Observe.Contains('.') && Expected is { Length:<=200 } && (Key==null || CheckResult.Valid(Key) && X==null && Y==null) &&
        (X==null || double.IsFinite(X.Value)) && (Y==null || double.IsFinite(Y.Value)) &&
        (Signal==null ? Until==null : Identifier(Signal) && !Signal.Contains('.') && Signal!=Observe && Until is {Length:<=200}) &&
        TimeoutMs is >=1 and <=30000;

    // Only a fixed runner can bind case IDs to observations. No expression, selector
    // script or user-provided C# is interpolated into this path.
    internal static string? Program(string? app,string? type,DesktopAction[] actions)
    {
        if (!Identifier(app) || !Identifier(type) || actions.Length is <1 or >128 ||
            actions.Any(a=>a is not {Valid:true}) || actions.DistinctBy(a=>a.Case).Count()!=actions.Length) return null;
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
