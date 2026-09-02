namespace Janus.Runtime;

public sealed record HarnessRuntimeSettings(int MaxIterations, int? ContextWindowTokens, int? MaxOutputTokens)
{
    public const int DefaultMaxIterations = 40;

    public bool EnableInLoopCompaction =>
        ContextWindowTokens is int context && context > 0 && MaxOutputTokens is int output && output > 0;

    public static HarnessRuntimeSettings FromEnvironment()
    {
        var maxIterations = ParsePositive("JANUS_HARNESS_MAX_ITERATIONS") ?? DefaultMaxIterations;
        return new HarnessRuntimeSettings(
            maxIterations,
            ParsePositive("JANUS_CONTEXT_WINDOW_TOKENS"),
            ParsePositive("JANUS_MAX_OUTPUT_TOKENS"));
    }

    internal static int? ParsePositive(string name)
    {
        var raw = Environment.GetEnvironmentVariable(name);
        return int.TryParse(raw, out var n) && n > 0 ? n : null;
    }
}

public sealed record WorkspaceToolLimits(int CommandTimeoutMs, int CommandOutputChars, int ReadFileChars)
{
    public const int DefaultCommandTimeoutMs = 60_000;
    public const int DefaultCommandOutputChars = 32 * 1024;
    public const int DefaultReadFileChars = 256 * 1024;

    public static WorkspaceToolLimits Default { get; } = new(
        DefaultCommandTimeoutMs,
        DefaultCommandOutputChars,
        DefaultReadFileChars);

    public static WorkspaceToolLimits FromEnvironment() =>
        new(
            HarnessRuntimeSettings.ParsePositive("JANUS_COMMAND_TIMEOUT_MS") ?? DefaultCommandTimeoutMs,
            HarnessRuntimeSettings.ParsePositive("JANUS_COMMAND_OUTPUT_CHARS") ?? DefaultCommandOutputChars,
            HarnessRuntimeSettings.ParsePositive("JANUS_READ_FILE_CHARS") ?? DefaultReadFileChars);
}
