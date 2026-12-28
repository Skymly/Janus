using System.Text.Json;

namespace Janus.Runtime;

// Turn-local readback. Only keep already captured data, never launch a command
// or reopen an arbitrary file to satisfy a request for more output.
internal sealed class CommandReports
{
    // Excerpts are diagnostics, not assertion evidence or an exit status.
    internal static string? FirstError(string stream)
    {
        foreach (var line in stream.EnumerateLines())
        {
            var at=line.IndexOf("error",StringComparison.OrdinalIgnoreCase);
            if (at<0) at=line.IndexOf("错误",StringComparison.Ordinal);
            if (at<0) at=line.IndexOf("exception",StringComparison.OrdinalIgnoreCase);
            if (at<0) continue;
            var excerpt=line[Math.Max(0,at-48)..];
            return excerpt[..Math.Min(240,excerpt.Length)].ToString();
        }
        return null;
    }

    internal static string? FailureKey(string text)
    {
        if (!text.StartsWith("{\"exitCode\":",StringComparison.Ordinal)) return null;
        using var doc=JsonDocument.Parse(text);
        var report=doc.RootElement;
        if (report.GetProperty("exitCode") is not {ValueKind:JsonValueKind.Number} code || code.GetInt32()==0)
            return null;
        var diagnostic = FirstError(report.GetProperty("stderr").GetString() ?? "") ??
            FirstError(report.GetProperty("stdout").GetString() ?? "");
        if (diagnostic == null) return null;
        // MSBuild prefixes the same diagnostic with an SDK path and appends the project.
        // Ignore those locations only for loop feedback, never for verification or display.
        var at = diagnostic.IndexOf("error", StringComparison.OrdinalIgnoreCase);
        if (at < 0) at = diagnostic.IndexOf("错误", StringComparison.Ordinal);
        if (at >= 0) diagnostic = diagnostic[at..];
        var project = diagnostic.LastIndexOf(" [", StringComparison.Ordinal);
        if (project > 0 && diagnostic.TrimEnd().EndsWith(']')) diagnostic = diagnostic[..project];
        return CheckResult.ProbeId(code.GetRawText(), diagnostic.Trim());
    }

    private sealed record Entry(string Id, string Text, string Stdout, string Stderr);
    private readonly Queue<Entry> _recent = new();
    private int _sequence;

    // Count the terminal process facts, independently of an assertion verdict,
    // presentation clipping, repeated job reads or output eviction.
    private readonly Dictionary<int,int> _exits = [];
    internal int Declined { get; set; }
    internal int BlockedByHook { get; set; }
    internal int NotStarted { get; set; }
    internal bool HasUnstarted => Declined > 0 || BlockedByHook > 0 || NotStarted > 0;
    internal int TimedOut { get; set; }
    internal int Stopped { get; set; }
    private int _unknown;
    internal bool OnlyZeroExits => _exits.Count == 1 && _exits.ContainsKey(0) &&
        _unknown == 0 && TimedOut == 0 && Stopped == 0 && !HasUnstarted;

    internal void Exited(int? exitCode)
    {
        if (exitCode is int code) _exits[code] = _exits.GetValueOrDefault(code) + 1;
        else _unknown++;
    }

    internal string? ExecutionSummary
    {
        get
        {
            var parts = _exits.Take(6).Select(e => $"退出码 {e.Key} × {e.Value}").ToList();
            if (_exits.Count > 6) parts.Add($"其他退出码 × {_exits.Skip(6).Sum(e => e.Value)}");
            if (_unknown > 0) parts.Add($"退出码未知 × {_unknown}");
            if (TimedOut > 0) parts.Add($"超时 × {TimedOut}");
            if (Stopped > 0) parts.Add($"主动停止 × {Stopped}");
            if (Declined > 0) parts.Add($"未获批准 × {Declined}");
            if (BlockedByHook > 0) parts.Add($"Hook 拦截 × {BlockedByHook}");
            if (NotStarted > 0) parts.Add($"未能启动 × {NotStarted}");
            return parts.Count == 0 ? null : "本轮命令：" + string.Join("，", parts) + "。";
        }
    }

    internal (string Id, bool Repeated) Remember(string text)
    {
        foreach (var item in _recent)
            if (item.Text == text) return (item.Id, true);
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        var id = $"out{++_sequence}";
        if (_recent.Count == 8) _recent.Dequeue();
        _recent.Enqueue(new(id,text,root.GetProperty("stdout").GetString() ?? "",root.GetProperty("stderr").GetString() ?? ""));
        return (id,false);
    }

    internal string Read(string outputId, string stream, int startChar)
    {
        var item = _recent.FirstOrDefault(x=>x.Id==outputId)
            ?? throw new ArgumentException("Unknown or expired outputId.");
        var text = stream switch
        {
            "stdout" => item.Stdout,
            "stderr" => item.Stderr,
            _ => throw new ArgumentException("Choose stdout or stderr.")
        };
        if (startChar < 0 || startChar > text.Length || startChar < text.Length && char.IsLowSurrogate(text[startChar]))
            throw new ArgumentOutOfRangeException(nameof(startChar));
        return text[startChar..];
    }
}

public sealed partial class WorkspaceTools
{
    internal string ReadCommandOutput(string outputId, string stream = "stdout", int startChar = 0) =>
        Reports.Read(outputId,stream,startChar);
}
