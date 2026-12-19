using System.Text.Json;

namespace Janus.Runtime;

// Only declared, complete check manifests carry a verdict. Never parse arbitrary logs.
internal sealed record CheckResult(string Id, string Scope, int Version, string[] Passed, string[] Failed,
    bool Complete, string? Basis = null, string[]? Excluded = null)
{
    public const string Server = "janus.checks";
    public const string Help = " Optionally set expectedStdout for a literal assertion, or checkId, scope and expectedChecks (1..128) for stdout containing exactly one PASS id or FAIL id per line. Use stable IDs per suite and case; scope includes viewport/camera/theme. Use baseline for a corrected reference ID. NA id requires a documented reference in baseline and is never a pass. IDs: letters, digits, ._- only, <=64.";
    public static bool Valid(string? id) => id is { Length: > 0 and <= 64 }
        && id.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_');

    public static CheckResult? Parse(string? id, string? scope, int? count, string? basis, int version,
        bool? assertion, string output, bool complete)
    {
        if (id is null && count is null && assertion is null && scope is null && basis is null) return null;
        var result = new CheckResult(Valid(id) ? id! : "stdout", Valid(scope) ? scope! : "default",
            version, [], [], false, Valid(basis) ? basis : null);
        if (id != null && !Valid(id) || scope != null && !Valid(scope) || basis != null && !Valid(basis)) return result;
        if (assertion is bool matched && count is null)
            return result with { Passed = matched && complete ? ["literal"] : [],
                Failed = !matched && complete ? ["literal"] : [], Complete = complete };
        if (count is not (>= 1 and <= 128) || !Valid(id) || !Valid(scope) || assertion is not null) return result;
        var lines = output.Split(['\r','\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var names = new HashSet<string>(StringComparer.Ordinal);
        List<string> passed = [], failed = [], excluded = [];
        foreach (var line in lines.Take(count.Value))
        {
            var pair = line.Split(' ');
            if (pair.Length != 2 || !Valid(pair[1]) || !names.Add(pair[1])) return result;
            switch (pair[0])
            {
                case "PASS": passed.Add(pair[1]); break;
                case "FAIL": failed.Add(pair[1]); break;
                case "NA" when Valid(basis): excluded.Add(pair[1]); break;
                default: return result;
            }
        }
        complete &= count == lines.Length;
        return result with { Complete = complete, Passed = complete ? [.. passed] : [],
            Failed = [.. failed], Excluded = complete ? [.. excluded] : [] };
    }

    internal string Summary => $"{Id}/{Scope} v{Version} · " +
        (Complete ? $"通过 {Passed.Length} · 失败 {Failed.Length}" : "证据不完整") +
        (Failed.Length == 0 ? "" : " · " + string.Join(", ", Failed.Take(8))) +
        (Basis is null ? "" : $" · 基准 {Basis}") +
        (Excluded is { Length: > 0 } ? $" · 声明不适用 {string.Join(", ", Excluded.Take(8))}（待核实）" : "");

    internal static CheckResult? Read(string json)
    {
        try
        {
            var c = JsonSerializer.Deserialize<CheckResult>(json);
            return c is { Passed.Length: <= 128, Failed.Length: <= 128 } && Valid(c.Id) && Valid(c.Scope)
                && (c.Basis == null || Valid(c.Basis)) && c.Excluded is not { Length: > 128 }
                && c.Passed.Concat(c.Failed).Concat(c.Excluded ?? []).All(Valid) ? c : null;
        }
        catch (JsonException) { return null; }
    }
}

internal readonly record struct CheckDeclaration(string? Expected, string? Id, string? Scope, int? Count, string? Baseline)
{
    internal CheckResult? Evaluate(string command, int version, string output = "", bool complete = false)
    {
        var id = Id;
        bool? assertion = null;
        if (!string.IsNullOrEmpty(Expected))
        {
            assertion = output.Contains(Expected, StringComparison.Ordinal);
            id ??= "literal-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(command + "\0" + Expected)))[..16];
        }
        return CheckResult.Parse(id, Scope, Count, Baseline, version, assertion, output, complete);
    }
}

internal sealed class VerificationLedger
{
    private readonly Dictionary<(string Id, string Scope, string Case), (CheckResult Result, string State)> _cases = [];
    internal int Version { get; private set; }
    internal void Edited() => Version++;
    internal bool Open => _cases.Values.Any(x => x.State != "通过" || x.Result.Version < Version);

    // A lost write race is not a Janus edit. It does mean that prior evidence
    // may describe stale contents. Preserve failures and permit a fresh check.
    internal bool Invalidate()
    {
        var current = _cases.Where(p => p.Value.State == "通过" && p.Value.Result.Version == Version).ToArray();
        foreach (var (key, value) in current)
            _cases[key] = (value.Result with { Version = Version - 1 }, value.State);
        return current.Length != 0;
    }

    internal void Record(CheckResult result)
    {
        Version = Math.Max(Version, result.Version);
        var incomplete = (result.Id, result.Scope, "?");
        if (result.Complete) _cases.Remove(incomplete);
        else _cases[incomplete] = (result, "未核实");
        foreach (var name in result.Failed) _cases[(result.Id, result.Scope, name)] = (result, "失败");
        if (!result.Complete) return;
        foreach (var name in result.Excluded ?? []) _cases[(result.Id, result.Scope, name)] = (result, "不适用声明待核实");
        foreach (var name in result.Passed)
        {
            var key = (result.Id, result.Scope, name);
            if (_cases.TryGetValue(key, out var old) && old.State != "通过" &&
                old.Result.Version >= result.Version && (result.Basis == null || old.Result.Basis == result.Basis)) continue;
            _cases[key] = (result, "通过");
        }
    }

    internal string FinalSummary
    {
        get
        {
            var scopes = _cases.Where(entry => entry.Value.State == "通过" && entry.Value.Result.Version == Version)
                .GroupBy(entry => (entry.Key.Id, entry.Key.Scope))
                .Take(6).Select(group => $"{group.Key.Id}/{group.Key.Scope}（{group.Count()} 项）").ToArray();
            return Summary + (scopes.Length == 0 ? "" : "\n当前版本已通过的范围（最多列 6 组）：" + string.Join("、", scopes));
        }
    }

    internal string Summary
    {
        get
        {
            if (_cases.Count == 0) return "";
            var pending = _cases.Where(x => x.Value.State != "通过" || x.Value.Result.Version < Version)
                .OrderBy(x => x.Value.State == "通过").ToArray();
            var lines = pending.Take(12).Select(x =>
                $"{x.Key.Id}/{x.Key.Scope}/{x.Key.Case} · {(x.Value.State == "通过" ? "旧版通过" : x.Value.State)}" +
                (x.Value.Result.Version < Version ? "，修改后待复测" : "") +
                (x.Value.Result.Basis is { } b ? $" · 基准 {b}" : ""));
            return $"验证记录 · 当前版本通过 {_cases.Count - pending.Length} 项，未解决 {pending.Length} 项。" +
                (pending.Length == 0 ? "" : "\n" + string.Join("\n", lines) +
                 (pending.Length > 12 ? "\n其余项目见轨迹。" : "") + "\n仅覆盖已声明的检查，尚不能确认全部通过。");
        }
    }
}
