namespace Janus.Runtime;

public sealed record SubagentSpec(
    string Role,
    string Prompt,
    string? TaskId = null,
    string? WorkMode = null,
    string? ModelTier = null);

public sealed record SubagentStatus(
    string SubagentId,
    string Role,
    string? TaskId,
    string State,
    string? ResultSummary,
    int StepCount,
    long ElapsedMs);

public interface ISubagentOrchestrator
{
    Task<SubagentStatus> SpawnAsync(SubagentSpec spec, CancellationToken cancellationToken);
    Task<IReadOnlyList<SubagentStatus>> WaitAsync(IReadOnlyList<string> subagentIds, int? timeoutMs, CancellationToken cancellationToken);
    Task<SubagentStatus> SteerAsync(string subagentId, string message, CancellationToken cancellationToken);
    Task CancelAsync(string subagentId, CancellationToken cancellationToken);
    Task<IReadOnlyList<SubagentStatus>> ListAsync(CancellationToken cancellationToken);
}
