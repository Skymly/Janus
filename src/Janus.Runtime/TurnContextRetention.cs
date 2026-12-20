using System.Text;

namespace Janus.Runtime;

/// <summary>
/// State that must survive model-context compaction even when its source
/// dialogue is removed. The Host may provide durable values and the Runtime
/// adds steers as the Turn advances. The engine projects structured progress
/// separately as untrusted tool data after compaction.
/// </summary>
public sealed record TurnContextRetention(
    string OriginalTarget,
    IReadOnlyList<string>? UnresolvedSteers = null,
    IReadOnlyList<string>? SafetyConstraints = null,
    string? StructuredState = null,
    string? Anchor = null)
{
    public static TurnContextRetention Empty { get; } = new("");

    public IReadOnlyList<string> Steers => UnresolvedSteers ?? [];
    public IReadOnlyList<string> Constraints => SafetyConstraints ?? [];

    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(OriginalTarget)
        && Steers.Count == 0
        && Constraints.Count == 0
        && string.IsNullOrWhiteSpace(StructuredState)
        && string.IsNullOrWhiteSpace(Anchor);

    public static TurnContextRetention FromHistory(
        string currentText,
        IReadOnlyList<HistoryItem> history,
        string? safetyConstraints = null)
    {
        var original = history
            .OfType<UserMessageHistory>()
            .Select(item => item.Text)
            .FirstOrDefault(text => !string.IsNullOrWhiteSpace(text))
            ?? currentText;
        var anchor = history
            .Select(item => item.TurnId)
            .LastOrDefault(id => !string.IsNullOrWhiteSpace(id));
        IReadOnlyList<string> constraints = string.IsNullOrWhiteSpace(safetyConstraints)
            ? Array.Empty<string>()
            : [Clip(safetyConstraints, 8_000)];
        return new TurnContextRetention(original, SafetyConstraints: constraints, Anchor: anchor);
    }

    internal string Render()
    {
        var builder = new StringBuilder("[Durable Turn State]\n");
        Append(builder, "Original target", OriginalTarget, 8_000);
        AppendList(builder, "Unresolved steer", Steers, 4_000);
        AppendList(builder, "Safety constraint", Constraints, 8_000);
        Append(builder, "Structured state", StructuredState, 8_000);
        Append(builder, "Anchor", Anchor, 512);
        return builder.ToString().TrimEnd();
    }

    private static void Append(StringBuilder builder, string label, string? value, int limit)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        builder.Append(label).Append(": ").AppendLine(Clip(value, limit));
    }

    private static void AppendList(
        StringBuilder builder,
        string label,
        IReadOnlyList<string> values,
        int limit)
    {
        foreach (var value in values.Where(value => !string.IsNullOrWhiteSpace(value)).TakeLast(8))
        {
            builder.Append(label).Append(": ").AppendLine(Clip(value, limit));
        }
    }

    private static string Clip(string value, int limit) =>
        value.Length <= limit ? value : value[..Math.Max(0, limit - 16)] + "\n[…state omitted…]";
}
