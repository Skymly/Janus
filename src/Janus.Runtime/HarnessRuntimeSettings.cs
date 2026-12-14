namespace Janus.Runtime;

public sealed record HarnessRuntimeSettings(
    int MaxIterations,
    int? ContextWindowTokens,
    int? MaxOutputTokens,
    int MaxCompletionNudges = HarnessRuntimeSettings.DefaultMaxCompletionNudges,
    int StallThreshold = HarnessRuntimeSettings.DefaultStallThreshold,
    int MaxSubagentDepth = HarnessRuntimeSettings.DefaultMaxSubagentDepth,
    int MaxConcurrentSubagents = HarnessRuntimeSettings.DefaultMaxConcurrentSubagents)
{
    public const int DefaultMaxIterations = 120;
    public const int DefaultMaxCompletionNudges = 2;
    public const int DefaultStallThreshold = 3;
    public const int DefaultMaxSubagentDepth = 1;
    public const int DefaultMaxConcurrentSubagents = 4;

    public bool EnableInLoopCompaction =>
        ContextWindowTokens is int context && context > 0 && MaxOutputTokens is int output && output > 0;

    public static HarnessRuntimeSettings FromEnvironment()
    {
        var maxIterations = ParsePositive("JANUS_HARNESS_MAX_ITERATIONS") ?? DefaultMaxIterations;
        var maxNudges = ParseNonNegative("JANUS_MAX_COMPLETION_NUDGES") ?? DefaultMaxCompletionNudges;
        var stallThreshold = ParseNonNegative("JANUS_STALL_THRESHOLD") ?? DefaultStallThreshold;
        var maxSubagentDepth = ParseNonNegative("JANUS_MAX_SUBAGENT_DEPTH") ?? DefaultMaxSubagentDepth;
        var maxConcurrentSubagents = ParsePositive("JANUS_MAX_CONCURRENT_SUBAGENTS") ?? DefaultMaxConcurrentSubagents;
        return new HarnessRuntimeSettings(
            maxIterations,
            ParsePositive("JANUS_CONTEXT_WINDOW_TOKENS"),
            ParsePositive("JANUS_MAX_OUTPUT_TOKENS"),
            maxNudges,
            stallThreshold,
            maxSubagentDepth,
            maxConcurrentSubagents);
    }

    internal static int? ParsePositive(string name)
    {
        var raw = Environment.GetEnvironmentVariable(name);
        return int.TryParse(raw, out var n) && n > 0 ? n : null;
    }

    internal static int? ParseNonNegative(string name)
    {
        var raw = Environment.GetEnvironmentVariable(name);
        return int.TryParse(raw, out var n) && n >= 0 ? n : null;
    }
}

public sealed record WorkspaceToolLimits(
    int CommandTimeoutMs,
    int CommandOutputChars,
    int ReadFileChars,
    int MaxCommandTimeoutMs = WorkspaceToolLimits.DefaultMaxCommandTimeoutMs)
{
    public const int DefaultCommandTimeoutMs = 60_000;
    public const int DefaultMaxCommandTimeoutMs = 600_000;
    public const int DefaultCommandOutputChars = 32 * 1024;
    public const int DefaultReadFileChars = 256 * 1024;

    public static WorkspaceToolLimits Default { get; } = new(
        DefaultCommandTimeoutMs,
        DefaultCommandOutputChars,
        DefaultReadFileChars,
        DefaultMaxCommandTimeoutMs);

    public static WorkspaceToolLimits FromEnvironment() =>
        new(
            HarnessRuntimeSettings.ParsePositive("JANUS_COMMAND_TIMEOUT_MS") ?? DefaultCommandTimeoutMs,
            HarnessRuntimeSettings.ParsePositive("JANUS_COMMAND_OUTPUT_CHARS") ?? DefaultCommandOutputChars,
            HarnessRuntimeSettings.ParsePositive("JANUS_READ_FILE_CHARS") ?? DefaultReadFileChars,
            HarnessRuntimeSettings.ParsePositive("JANUS_MAX_COMMAND_TIMEOUT_MS") ?? DefaultMaxCommandTimeoutMs);
}
