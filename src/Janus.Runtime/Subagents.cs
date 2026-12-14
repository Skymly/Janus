namespace Janus.Runtime;

public sealed record SubagentSpec(
    string Role,
    string Prompt,
    string? TaskId = null,
    string? WorkMode = null,
    string? ModelTier = null,
    IReadOnlyList<string>? WritablePaths = null);

public sealed record SubagentStatus(
    string SubagentId,
    string Role,
    string? TaskId,
    string State,
    string? ResultSummary,
    int StepCount,
    long ElapsedMs,
    IReadOnlyList<string>? WritablePaths = null,
    int? QueuePosition = null);

public sealed record SubagentBatchCounts(
    int Total,
    int Completed,
    int Running,
    int Queued,
    int Failed,
    int Aborted,
    int NotFound);

public sealed record SubagentBatchSummary(
    bool AllCompleted,
    bool TimedOut,
    int MaxConcurrency,
    SubagentBatchCounts Counts,
    IReadOnlyList<SubagentStatus> Results)
{
    public static SubagentBatchSummary FromStatuses(
        IReadOnlyList<SubagentStatus> statuses,
        bool timedOut,
        int maxConcurrency)
    {
        int completed = 0, running = 0, queued = 0, failed = 0, aborted = 0, notFound = 0;
        foreach (var status in statuses)
        {
            switch (status.State)
            {
                case "completed":
                    completed++;
                    break;
                case "running":
                    running++;
                    break;
                case "queued":
                case "pending":
                    queued++;
                    break;
                case "failed":
                    failed++;
                    break;
                case "aborted":
                    aborted++;
                    break;
                case "not_found":
                    notFound++;
                    break;
            }
        }

        var allCompleted = statuses.Count > 0
            && running == 0
            && queued == 0
            && failed == 0
            && aborted == 0
            && notFound == 0;

        return new SubagentBatchSummary(
            allCompleted,
            timedOut,
            maxConcurrency,
            new SubagentBatchCounts(statuses.Count, completed, running, queued, failed, aborted, notFound),
            statuses);
    }
}

public interface ISubagentOrchestrator
{
    int MaxConcurrency => HarnessRuntimeSettings.DefaultMaxConcurrentSubagents;

    Task<SubagentStatus> SpawnAsync(SubagentSpec spec, CancellationToken cancellationToken);

    async Task<IReadOnlyList<SubagentStatus>> SpawnBatchAsync(IReadOnlyList<SubagentSpec> specs, CancellationToken cancellationToken)
    {
        var results = new List<SubagentStatus>(specs.Count);
        foreach (var spec in specs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(await SpawnAsync(spec, cancellationToken).ConfigureAwait(false));
        }

        return results;
    }

    Task<IReadOnlyList<SubagentStatus>> WaitAsync(IReadOnlyList<string> subagentIds, int? timeoutMs, CancellationToken cancellationToken);

    async Task<SubagentBatchSummary> WaitBatchAsync(
        IReadOnlyList<string>? subagentIds,
        int? timeoutMs,
        bool waitForAll,
        CancellationToken cancellationToken)
    {
        var targetIds = subagentIds is { Count: > 0 }
            ? subagentIds
            : (await ListAsync(cancellationToken).ConfigureAwait(false)).Select(s => s.SubagentId).ToArray();
        var statuses = targetIds.Count == 0
            ? Array.Empty<SubagentStatus>()
            : await WaitAsync(targetIds, timeoutMs, cancellationToken).ConfigureAwait(false);
        var timedOut = timeoutMs is > 0 && statuses.Any(s => s.State is "running" or "queued" or "pending");
        return SubagentBatchSummary.FromStatuses(statuses, timedOut, MaxConcurrency);
    }

    Task<SubagentStatus> SteerAsync(string subagentId, string message, CancellationToken cancellationToken);
    Task CancelAsync(string subagentId, CancellationToken cancellationToken);
    Task<IReadOnlyList<SubagentStatus>> ListAsync(CancellationToken cancellationToken);
}
