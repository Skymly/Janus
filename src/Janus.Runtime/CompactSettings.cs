namespace Janus.Runtime;

public sealed record CompactSettings(int Chars, string? Summary)
{
    public const int DefaultChars = 32000;

    public static CompactSettings Default { get; } = new(DefaultChars, null);

    public static CompactSettings FromEnvironment()
    {
        var raw = Environment.GetEnvironmentVariable("JANUS_COMPACT_CHARS");
        var chars = int.TryParse(raw, out var n) && n > 0 ? n : DefaultChars;
        var summary = Environment.GetEnvironmentVariable("JANUS_COMPACT_SUMMARY");
        return new CompactSettings(chars, string.IsNullOrWhiteSpace(summary) ? null : summary);
    }
}
