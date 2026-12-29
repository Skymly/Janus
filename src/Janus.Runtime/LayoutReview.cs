namespace Janus.Runtime;

// Geometry is a reason to investigate, never a successful interaction or independent visual check.
internal sealed record LayoutReview(string Probe, string Scope, string Check, int Width, int Height,
    string[] Clipped, string[] Visible)
{
    internal bool Valid => Probe is { Length: 64 } && Probe.All(char.IsAsciiHexDigit) &&
        CheckResult.Valid(Scope) && CheckResult.Valid(Check) && Width > 0 && Height > 0 &&
        Clipped is { Length: <= 1024 } && Visible is { Length: <= 1024 } &&
        Clipped.All(CheckResult.Valid) && Visible.All(CheckResult.Valid);
}

internal sealed partial class VerificationLedger
{
    private readonly Dictionary<string, LayoutReview> _layout = [];
    internal bool LayoutGap => _layout.Count != 0;
    internal bool HasLayoutReview(string probe) => _layout.ContainsKey(probe);
    internal string LayoutSummary => string.Join("\n", _layout.Values.Take(6).Select(r =>
        $"窗口越界待复核 · {r.Scope}/{r.Check}（{r.Width}×{r.Height}）· {string.Join("、", r.Clipped.Take(8))}"));

    internal void ReviewLayout(LayoutReview scan)
    {
        // A wider window, a hidden control or an incomplete scan cannot settle the original warning.
        var remaining = (_layout.GetValueOrDefault(scan.Probe)?.Clipped ?? [])
            .Except(scan.Visible).Union(scan.Clipped).ToArray();
        if (remaining.Length == 0) _layout.Remove(scan.Probe);
        else _layout[scan.Probe] = scan with { Clipped = remaining, Visible = [] };
    }

    private string? LayoutReminder()
    {
        foreach (var scan in _layout.Values)
            if (_reminded.Add((scan.Probe, "layout", scan.Check, null, Version)))
                return $"CaptureAvalonia {scan.Scope}/{scan.Check} ({scan.Width}x{scan.Height}): " +
                    $"check window clipping of {string.Join(", ", scan.Clipped.Take(8))}. " +
                    "Inspect the layout, repair unintended clipping within the authorized scope, then repeat the same capture at the original size and state. " +
                    "If blocked or intentional, explain the limitation. Do not just enlarge the test viewport.";
        return null;
    }
}
