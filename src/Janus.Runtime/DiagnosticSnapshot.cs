using System.Text.Json;

namespace Janus.Runtime;

public sealed record DiagnosticSnapshot(string Area, string State, DateTimeOffset ObservedAt,
    string[] Facts, string? WikiId = null, long? Epoch = null)
{
    public static bool Known(string area) => area is "product" or "gateway" or "current-session" or "current-turn"
        or "current-worker" or "provider" or "mcp" or "recent-errors";
    public static DiagnosticSnapshot Missing(string area, string state = "not-collected") =>
        new(Known(area) ? area : "unknown", state, DateTimeOffset.UtcNow, []);
}

internal sealed class DiagnosticReader(TurnRequest request)
{
    private int _count;
    public string GetDiagnostics(string area)
    {
        if (!DiagnosticSnapshot.Known(area) || Interlocked.Increment(ref _count) > 16)
            return JsonSerializer.Serialize(DiagnosticSnapshot.Missing(area, "denied"));
        var snapshot = request.Diagnostics?.Invoke(area) ?? DiagnosticSnapshot.Missing(area);
        return JsonSerializer.Serialize(snapshot);
    }
}
