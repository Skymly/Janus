using Janus.Ahp;

namespace Janus.Host;

public sealed record AgentObservation(string SessionId, string? ParentId, string State, WorkerObservation? Worker,
    long? ElapsedMs, long? Tokens, int Background, int Approvals, int? Connected, bool Active);

public sealed partial class JanusHost
{
    public AgentObservation[] ObserveAgents()
    {
        // Capture immutable state and lease references only. Don't perform
        // discovery or acquire a transport lock on the dispatch path.
        HostState snapshot;
        Dictionary<string, IConnectionObservation[]> leases;
        Dictionary<string, WorkerObservation> workers;
        _gate.Wait();
        try
        {
            snapshot = _hostState;
            leases = _turns.ActiveConnections();
            workers = Workers.ToDictionary(w => w.SessionId);
        }
        finally { _gate.Release(); }
        var rows = new List<AgentObservation>();
        foreach (var session in snapshot.Sessions)
        {
            workers.TryGetValue(session.Id, out var worker);
            var turn = session.Turns.LastOrDefault();
            var active = turn?.Status.IsInProgress == true;
            if (!active && worker == null && turn?.Status.IsFailed != true) continue;
            var approvals = active ? turn!.Items.OfType<Item.Approval>().Count(a => a.status.IsPending) : 0;
            var background = active ? turn!.Items.OfType<Item.CommandExecution>()
                .Count(c => c.status.IsRunning && c.command.StartsWith("[后台] ", StringComparison.Ordinal)) : 0;
            var waiting = active && turn!.Items.OfType<Item.ToolCall>().Any(t =>
                t.status.IsRunning && t.name is "WaitSubagent" or "WaitSubagents" or "SpawnSubagents");
            var status = !active ? worker?.State ?? "Failed" : approvals > 0 ? "WaitingApproval" :
                waiting ? "WaitingChildren" : worker?.State is "Running" or "Starting" ? worker.State :
                _turns.UsesWorkers ? "Queued" : "Running";
            var usage = turn?.Usage?.Value;
            rows.Add(new(session.Id, session.ParentOrNull?.ParentSessionId, status, worker,
                _turns.Diagnostics.Elapsed(session.Id) ?? usage?.ElapsedMs, usage?.InputTokens + usage?.OutputTokens,
                background, approvals, leases.GetValueOrDefault(session.Id)?.Count(c => c.State == McpConnectionState.Connected), active));
        }
        return rows.ToArray();
    }
}
