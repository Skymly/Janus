using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Janus.Runtime;

/// <summary>Bound model-visible text across all calls in one response, including JSON and MCP results.</summary>
internal sealed class ToolResultBudget(WorkspaceToolLimits limits, int calls, CommandReports? reports = null,
    Func<int>? stateBytes = null, Dictionary<string,string>? deliveredReads = null)
{
    internal const string Server = "janus.tools";
    private int _remaining = Math.Max(0, limits.BatchBytes);
    private int _calls = calls;
    internal sealed record Result(object? Value, bool Trace, int Bytes, int Sent, bool Truncated, bool Binary)
    {
        internal ToolCallEvent Event(TurnRequest request, FunctionCallContent call, long elapsed, string itemId, CommandExecutionStatus status) =>
            new(request.SessionId, request.TurnId, itemId, Server, call.Name, "", status,
                $"{Bytes} B → {Sent} B · ≈{(Sent + 3L) / 4} tok · {elapsed} ms" +
                (Binary ? " · binary skipped" : "") + (Truncated ? " · truncated" : ""));
    }

    public Result Take(FunctionCallContent call, object? value)
    {
        var text = value?.ToString() ?? "";
        var bytes = Encoding.UTF8.GetByteCount(text);
        int allowance = Math.Max(0, Math.Min(limits.ResultBytes, _remaining / _calls--));
        var binary = text.StartsWith("(binary:", StringComparison.Ordinal);
        var command = call.Name is "RunCommand" or "RunProcess" or "VerifyNativeWindow" or "RunScript" or "RunTurnFile" or "RunAvaloniaCheck";
        // Leave room in the final command envelope for the request-local
        // snapshot. Always prefer usable command metadata in very small budgets.
        if (_calls == 0 && command && allowance >= 512 && stateBytes != null)
        {
            var reserved = stateBytes();
            if (allowance - reserved >= 512) allowance -= reserved;
        }
        bool trace = call.Name is "ReadFile" or "ListDir" or "Glob" or "Grep" or "ReadCommandOutput";
        bool trimmed = bytes > allowance;
        var sent = bytes;
        var structured=command && text.StartsWith("{\"exitCode\":",StringComparison.Ordinal);
        if (structured)
        {
            var saved = (bytes >= 1024 || trimmed) ? reports?.Remember(text) : null;
            var repeated = saved?.Repeated == true;
            // Page long diagnostics, not successful data-producing commands.
            // The full captured streams remain available via ReadCommandOutput.
            var longReport=saved!=null && bytes>4096 &&
                (!text.StartsWith("{\"exitCode\":0,",StringComparison.Ordinal) ||
                 text.Contains("\"verification\":\"",StringComparison.Ordinal));
            if (trimmed || repeated || longReport)
            {
                value = FitCommand(text, Math.Min(allowance,repeated ? 480 : longReport ? 4096 : allowance), saved?.Id, repeated);
                sent = Encoding.UTF8.GetByteCount((string)value);
                trimmed = true;
            }
        }
        if (deliveredReads!=null && call.Name is "ReadFile" or "Grep" or "Glob" or "ListDir")
        {
            // Compare only with the last response for this range. A -> B -> A
            // is a change, even if A is still somewhere in the context.
            var key=StallDetector.Signature(call);
            if (trimmed || bytes<1024 || text.Contains("(truncated",StringComparison.Ordinal) ||
                text.StartsWith("Applicable path Rules",StringComparison.Ordinal))
                deliveredReads.Remove(key);
            else
            {
                var digest=CheckResult.ProbeId(text,null);
                if (deliveredReads.GetValueOrDefault(key)==digest)
                {
                    value=$"{call.Name}: unchanged ({bytes} bytes). Use the earlier identical result or request a narrower range.";
                    sent=Encoding.UTF8.GetByteCount((string)value);
                }
                deliveredReads[key]=digest;
            }
        }
        if (trimmed && !structured)
        {
            var continuation = call.Name is "ReadFile" or "ReadCommandOutput" && call.Arguments is { } args &&
                !args.ContainsKey("startLine") && !args.ContainsKey("endLine") &&
                !text.StartsWith("Applicable path Rules", StringComparison.Ordinal);
            var hint = continuation ? "\n(truncated; startChar=0000000000)" :
                call.Name == "ReadFile" ? "\n(truncated; use a smaller line range or advance startChar)" : "\n(truncated; narrow the request)";
            if (hint.Length > allowance) hint = "(truncated)";
            if (hint.Length > allowance) hint = "";
            if (call.Name == "DeclareBehavior") hint = ""; // preserve field and reason first
            var length = 0;
            sent = hint.Length;
            foreach (var rune in text.EnumerateRunes())
            {
                if (sent + rune.Utf8SequenceLength > allowance) break;
                length += rune.Utf16SequenceLength;
                sent += rune.Utf8SequenceLength;
            }
            if (continuation && hint.Contains("startChar", StringComparison.Ordinal))
            {
                int start = 0;
                if (call.Arguments!.TryGetValue("startChar", out var raw)) int.TryParse(raw?.ToString(), out start);
                hint = $"\n(truncated; startChar={(long)Math.Max(0, start) + length})";
            }
            value = text[..length] + hint;
            sent = Encoding.UTF8.GetByteCount((string)value);
        }
        _remaining -= sent;
        return new(value, trace || trimmed, bytes, sent, trimmed || text.Contains("(truncated", StringComparison.Ordinal) ||
            command && text.Contains("\"truncated\":true", StringComparison.Ordinal), binary);
    }

    // Preserve the command envelope even when the serialized (escaped) streams exceed the batch allowance.
    private static string FitCommand(string text, int allowance, string? outputId, bool repeated)
    {
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        var stdout = root.GetProperty("stdout").GetString() ?? "";
        var stderr = root.GetProperty("stderr").GetString() ?? "";
        var manifest = root.TryGetProperty("manifest",out var issue) && issue.ValueKind==JsonValueKind.Object
            ? (JsonElement?)issue : null;
        var executionHint = root.TryGetProperty("executionHint",out var hint) ? hint.GetString() : null;
        static string Cut(string value, int length)
        {
            if (length >= value.Length) return value;
            if (length > 0 && char.IsHighSurrogate(value[length - 1])) length--;
            return value[..length];
        }
        var diagnostic = CommandReports.FirstError(stderr) ?? CommandReports.FirstError(stdout);
        if (diagnostic == null)
            foreach (var line in stderr.EnumerateLines())
                if (!line.IsWhiteSpace()) { diagnostic = Cut(line.ToString(),120); break; }
        int lo = 0, hi = Math.Min(allowance, Math.Max(stdout.Length, stderr.Length));
        string best = allowance >= 18 ? "{\"truncated\":true}" : allowance >= 2 ? "{}" : "";
        var minimal = JsonSerializer.Serialize(new
        {
            exitCode = root.GetProperty("exitCode"), timedOut = root.GetProperty("timedOut"), truncated = true
        });
        if (minimal.Length <= allowance) best = minimal;
        var core = JsonSerializer.Serialize(new
        {
            exitCode = root.GetProperty("exitCode"), timedOut = root.GetProperty("timedOut"),
            assertionPassed = root.GetProperty("assertionPassed"), truncated = true
        });
        if (Encoding.UTF8.GetByteCount(core) <= allowance) best = core;
        if (outputId != null)
        {
            var pointer = minimal[..^1] + ",\"outputId\":" + JsonSerializer.Serialize(outputId) + "}";
            if (pointer.Length <= allowance) best = pointer;
            var capture = pointer[..^1] + ",\"captureComplete\":" + root.GetProperty("captureComplete").GetRawText() + "}";
            if (capture.Length <= allowance) best = capture;
            var metadata = JsonSerializer.Serialize(new
            {
                exitCode = root.GetProperty("exitCode"), timedOut = root.GetProperty("timedOut"),
                assertionPassed = root.GetProperty("assertionPassed"), truncated = true,
                captureComplete = root.GetProperty("captureComplete"), outerOnly = root.GetProperty("outerOnly"),
                outputId, repeated
            });
            if (metadata.Length <= allowance) best = metadata;
            if (root.TryGetProperty("stage",out var stage) && stage.ValueKind==JsonValueKind.String)
            {
                var counts = ",\"stage\":"+stage.GetRawText()+",\"observed\":"+root.GetProperty("observed").GetRawText()+
                    ",\"accepted\":"+root.GetProperty("accepted").GetRawText()+",\"failures\":"+root.GetProperty("failures").GetRawText()+"}";
                if (pointer.Length+counts.Length-1<=allowance) best=pointer[..^1]+counts;
                if (metadata.Length+counts.Length-1<=allowance) best=metadata=metadata[..^1]+counts;
            }
            if (manifest.HasValue)
            {
                var reason=metadata[..^1]+",\"manifest\":"+manifest.Value.GetRawText()+"}";
                if (Encoding.UTF8.GetByteCount(reason)<=allowance)
                    best=metadata=reason;
            }
            // Escaped non-ASCII text or a long verification summary can eat
            // the entire excerpt budget. Keep a usable diagnostic in that case.
            while (diagnostic is { Length: > 0 })
            {
                var excerpt = metadata[..^1] + ",\"diagnostic\":" + JsonSerializer.Serialize(diagnostic) + "}";
                if (excerpt.Length <= allowance) { best = excerpt; break; }
                diagnostic = Cut(diagnostic, diagnostic.Length / 2);
            }
        }
        while (lo <= hi)
        {
            var n = lo + (hi - lo) / 2;
            var candidate = JsonSerializer.Serialize(new
            {
                exitCode = root.GetProperty("exitCode"), timedOut = root.GetProperty("timedOut"),
                assertionPassed = root.GetProperty("assertionPassed"), truncated = true,
                captureComplete = root.GetProperty("captureComplete"), outerOnly = root.GetProperty("outerOnly"),
                outputId, repeated, diagnostic, manifest, executionHint, stage = root.TryGetProperty("stage",out var s) ? s : (JsonElement?)null,
                recovery = root.TryGetProperty("recovery",out var recovery) ? recovery.GetString() : null,
                buildRun = root.TryGetProperty("buildRun",out var buildRun) ? buildRun.GetString() : null,
                verification = root.TryGetProperty("verification", out var verification) ? verification.GetString() : null,
                stdout = Cut(stdout, n), stderr = Cut(stderr, n)
            });
            if (Encoding.UTF8.GetByteCount(candidate) > allowance) hi = n - 1;
            else { best = candidate; lo = n + 1; }
        }
        return best;
    }
}
