using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Janus.Runtime;

/// <summary>Bound model-visible text across all calls in one response, including JSON and MCP results.</summary>
internal sealed class ToolResultBudget(WorkspaceToolLimits limits, int calls)
{
    internal const string Server = "janus.tools";
    private int _remaining = Math.Max(0, limits.BatchBytes);
    private int _calls = calls;
    internal sealed record Result(object? Value, bool Trace, int Bytes, int Sent, bool Truncated, bool Failed, bool Binary)
    {
        internal ToolCallEvent Event(TurnRequest request, FunctionCallContent call, long elapsed, string? itemId = null) =>
            new(request.ThreadId, request.TurnId, itemId ?? Guid.NewGuid().ToString("N") + ":result", Server,
                call.Name, "", Failed ? CommandExecutionStatus.Failed : CommandExecutionStatus.Completed,
                $"{Bytes} B → {Sent} B · ≈{(Sent + 3L) / 4} tok · {elapsed} ms" +
                (Binary ? " · binary skipped" : "") + (Truncated ? " · truncated" : ""));
    }

    public Result Take(FunctionCallContent call, object? value)
    {
        var text = value?.ToString() ?? "";
        var bytes = Encoding.UTF8.GetByteCount(text);
        int allowance = Math.Max(0, Math.Min(limits.ResultBytes, _remaining / _calls--));
        var binary = text.StartsWith("(binary:", StringComparison.Ordinal);
        var command = call.Name is "RunCommand" or "RunProcess" or "RunScript" or "RunTurnFile";
        var failed = text.StartsWith("(missing ", StringComparison.Ordinal) ||
            text.StartsWith("Error calling ", StringComparison.Ordinal) ||
            text.StartsWith("Tool call blocked", StringComparison.Ordinal) ||
            call.Name != "ReadFile" && StallDetector.LooksLikeFailure(text);
        bool trace = call.Name is "ReadFile" or "ListDir" or "Glob" or "Grep";
        bool trimmed = bytes > allowance;
        var sent = bytes;
        if (trimmed && command && text.StartsWith("{\"exitCode\":", StringComparison.Ordinal))
        {
            value = FitCommand(text, allowance);
            sent = Encoding.UTF8.GetByteCount((string)value);
        }
        else if (trimmed)
        {
            var continuation = call.Name == "ReadFile" && call.Arguments is { } args &&
                !args.ContainsKey("startLine") && !args.ContainsKey("endLine") &&
                !text.StartsWith("Applicable path Rules", StringComparison.Ordinal);
            var hint = continuation ? "\n(truncated; startChar=0000000000)" :
                call.Name == "ReadFile" ? "\n(truncated; use a smaller line range or advance startChar)" : "\n(truncated; narrow the request)";
            if (hint.Length > allowance) hint = "(truncated)";
            if (hint.Length > allowance) hint = "";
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
            command && text.Contains("\"truncated\":true", StringComparison.Ordinal), failed, binary);
    }

    // Preserve the command envelope even when the serialized (escaped) streams exceed the batch allowance.
    private static string FitCommand(string text, int allowance)
    {
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        var stdout = root.GetProperty("stdout").GetString() ?? "";
        var stderr = root.GetProperty("stderr").GetString() ?? "";
        static string Cut(string value, int length)
        {
            if (length >= value.Length) return value;
            if (length > 0 && char.IsHighSurrogate(value[length - 1])) length--;
            return value[..length];
        }
        int lo = 0, hi = Math.Min(allowance, Math.Max(stdout.Length, stderr.Length));
        string best = allowance >= 18 ? "{\"truncated\":true}" : allowance >= 2 ? "{}" : "";
        var core = JsonSerializer.Serialize(new
        {
            exitCode = root.GetProperty("exitCode"), timedOut = root.GetProperty("timedOut"),
            assertionPassed = root.GetProperty("assertionPassed"), truncated = true, stdout = "", stderr = ""
        });
        if (Encoding.UTF8.GetByteCount(core) <= allowance) best = core;
        while (lo <= hi)
        {
            var n = lo + (hi - lo) / 2;
            var candidate = JsonSerializer.Serialize(new
            {
                exitCode = root.GetProperty("exitCode"), timedOut = root.GetProperty("timedOut"),
                assertionPassed = root.GetProperty("assertionPassed"), truncated = true,
                verification = root.TryGetProperty("verification", out var verification) ? verification.GetString() : null,
                stdout = Cut(stdout, n), stderr = Cut(stderr, n)
            });
            if (Encoding.UTF8.GetByteCount(candidate) > allowance) hi = n - 1;
            else { best = candidate; lo = n + 1; }
        }
        return best;
    }
}
