using System.Collections.Concurrent;
using Janus.Ahp;
using Janus.Protocols.Worker;
using Janus.Runtime;

namespace Janus.Host;

internal sealed class GatewayDiagnostics(Func<HostState> state, ScopedMcpRegistry mcp, Func<WorkerObservation[]> workers)
{
    private sealed class Evidence(long epoch, string route)
    {
        internal readonly long Epoch = epoch;
        internal readonly long Started = Environment.TickCount64;
        internal readonly string Route = route;
        internal volatile bool Active = true;
        internal volatile string? Provider;
        internal readonly ConcurrentQueue<GatewayError> Errors = new();
    }

    private readonly ConcurrentDictionary<string, Evidence> _latest = new();
    private readonly Queue<long> _queries = new();

    internal long? Elapsed(string id) => _latest.TryGetValue(id, out var e) && e.Active
        ? Environment.TickCount64 - e.Started : null;

    internal void Begin(ExecutionIdentity id, TurnRequest request) =>
        _latest[id.SessionId] = new(id.Epoch, request.Mode.Name == "external" ? "External" :
            request.Model == null ? "NotCollected" : "RouteSelected");

    internal void Observe(ExecutionIdentity id, RuntimeEvent ev)
    {
        if (!_latest.TryGetValue(id.SessionId, out var evidence) || evidence.Epoch != id.Epoch) return;
        if (ev is ModelAttemptEvent attempt)
        {
            if (attempt.Category == "HTTP_429")
            {
                evidence.Provider = "HTTP_429";
                evidence.Errors.Enqueue(GatewayErrors.Describe("HTTP_429"));
            }
            else if (attempt.Name is "Completed" or "Recovered") evidence.Provider = "Responded";
            else if (attempt.Name == "Failed") evidence.Provider = "RequestFailed";
        }
        if (ev is TurnFailedEvent) evidence.Errors.Enqueue(GatewayErrors.Describe("TURN_FAILED"));
        if (ev is TurnCompletedEvent or TurnAbortedEvent or TurnFailedEvent) evidence.Active = false;
        while (evidence.Errors.Count > 8) evidence.Errors.TryDequeue(out _);
    }

    internal DiagnosticSnapshot Read(string id, string area, long? caller = null)
    {
        if (!DiagnosticSnapshot.Known(area)) return DiagnosticSnapshot.Missing(area, "denied");
        _latest.TryGetValue(id, out var evidence);
        if (caller != null && (evidence?.Epoch != caller || !evidence!.Active))
            return DiagnosticSnapshot.Missing(area, "denied");
        lock (_queries)
        {
            var stamp = Environment.TickCount64;
            while (_queries.TryPeek(out var at) && stamp - at >= 1000) _queries.Dequeue();
            if (_queries.Count >= 64) return DiagnosticSnapshot.Missing(area, "denied");
            _queries.Enqueue(stamp);
        }
        var now = DateTimeOffset.UtcNow;
        DiagnosticSnapshot Observed(string[] facts, string? wiki = null) => new(area, "observed", now, facts, wiki, evidence?.Epoch);
        if (area == "product") return Observed([JanusBuildInfo.Current.Version, WikiCatalog.Current.Manifest.ContentVersion], "reference.cli");
        if (area == "gateway") return Observed(["Responding", AhpJson.ProtocolVersion], "gateway.start");
        var snapshot = state();
        if (snapshot.TrySessionOrNull(id) is not { } session) return DiagnosticSnapshot.Missing(area, "denied");
        try
        {
            switch (area)
            {
                case "current-session":
                    return Observed([Modes.Resolve(session.Mode).Name, WorkModes.Resolve(session.WorkModeOrNull).Id,
                        session.ParentOrNull == null ? "Primary" : "Child"], "concepts.modes");
                case "current-turn":
                    if (session.ActiveTurnOrNull is not { } turn) return Observed(["Idle"]);
                    if (turn.Items.OfType<Item.Approval>().Any(a => a.status.IsPending))
                        return Observed(["WaitingApproval"], "concepts.approval");
                    if (turn.Items.OfType<Item.ToolCall>().Any(t => t.status.IsRunning && t.name is "WaitSubagent" or "WaitSubagents"))
                        return Observed(["WaitingChildren"]);
                    return Observed(["Running"]);
                case "current-worker":
                    var worker = workers().FirstOrDefault(w => w.SessionId == id);
                    if (worker == null) return DiagnosticSnapshot.Missing(area);
                    if (caller != null && worker.Epoch != caller) return DiagnosticSnapshot.Missing(area, "denied");
                    var stale = worker.State is "Running" or "WaitingApproval" && now - worker.Heartbeat > TimeSpan.FromSeconds(6);
                    return new(area, stale ? "stale" : "observed", worker.SampledAt,
                        [worker.State, worker.LastPhase, worker.Reason ?? "NoExitObserved"], "gateway.workers", worker.Epoch);
                case "provider":
                    if (evidence == null || evidence.Route == "NotCollected" && evidence.Provider == null) break;
                    return Observed([evidence.Route, evidence.Provider ?? "OutcomeUnknown"],
                        evidence.Provider == "HTTP_429" ? "troubleshooting.rate-limit" : "providers.routes");
                case "mcp":
                    var view = mcp.Discover(session);
                    if (!view.WorkModeAllowsMcp) return Observed(["ReadOnlyWorkMode"], "concepts.modes");
                    if (view.Definitions.IsEmpty) return view.Diagnostics.IsEmpty
                        ? Observed(["NoDefinition"], "troubleshooting.mcp") : DiagnosticSnapshot.Missing(area, "query-failed");
                    return Observed(view.Definitions.Where(d => d.IsPreferred)
                        .Select(d => $"{d.Reason}:{d.Connection}").Distinct().Take(16).ToArray(), "troubleshooting.mcp");
                case "recent-errors" when evidence != null:
                    var errors = evidence.Errors.ToArray();
                    return Observed(errors.Select(e => $"{e.ObservedAt:O} {e.Code}").ToArray(), errors.LastOrDefault()?.WikiId);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException)
        {
            return DiagnosticSnapshot.Missing(area, "query-failed");
        }
        return DiagnosticSnapshot.Missing(area);
    }
}
