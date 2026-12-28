using System.Text.Json;
using Janus.Ahp;
using Janus.Runtime;

namespace Janus.Host;

public sealed record RepairProposal(Guid Id, string Action, string SessionId, string Target, string Version,
    long Epoch, DateTimeOffset Expires, string Impact, string Alternative, string Criterion, DiagnosticSnapshot Evidence);
public sealed record RepairResult(string Outcome, DiagnosticSnapshot? Evidence);

public sealed partial class JanusHost
{
    private sealed record PendingRepair(RepairProposal Proposal, object Issuer, Session Session);
    private readonly Dictionary<Guid, PendingRepair> _repairs = [];
    private readonly TimeProvider _repairClock;
    private readonly object _auditGate = new();

    public RepairProposal? ProposeRepair(string sessionId, string action, string target) =>
        ProposeRepair(sessionId, action, target, this);

    internal RepairProposal? ProposeRepair(string sessionId, string action, string target, object issuer)
    {
        var session = FindSession(sessionId);
        if (session is not { ActiveTurnOrNull: null, ParentOrNull: null }) return null;
        var now = _repairClock.GetUtcNow();
        var worker = Workers.FirstOrDefault(w => w.SessionId == sessionId);
        RepairProposal proposal;
        if (action == "restart-worker" && worker is { State: "Faulted" } && target == worker.WorkerId.ToString("N"))
        {
            proposal = new(Guid.NewGuid(), action, sessionId, target, JanusBuildInfo.Current.Version, worker.Epoch,
                now.AddMinutes(2), "仅启动空闲进程，不重放任务，不执行工具。", "保留故障证据，稍后手动开始新一轮。",
                "新代次完成就绪握手并处于保温状态。", GetDiagnostics(sessionId, "current-worker"));
        }
        else if (action == "reconnect-mcp" && _scopedMcp.Discover(session).Definitions.FirstOrDefault(d =>
            d.DefinitionId == target) is { Effective: true, Trusted: true, Connection: not McpConnectionState.Connected } row)
        {
            proposal = new(Guid.NewGuid(), action, sessionId, target, row.ConfigHash, worker?.Epoch ?? 0,
                now.AddMinutes(2), "重新连接已信任的 " + row.Name + " 并查询工具列表；保留其他轮的现有连接。",
                "检查配置或手动停用该连接。", "原配置仍受信任，工具发现成功且连接可用。", GetDiagnostics(sessionId, "mcp"));
        }
        else return null;
        if (proposal.Evidence.State != "observed") return null;
        lock (_repairs)
        {
            foreach (var pending in _repairs.Values.Where(p => p.Proposal.Expires <= now).ToArray())
                _repairs.Remove(pending.Proposal.Id);
            if (_repairs.Count >= 64) return null;
            _repairs.Add(proposal.Id, new(proposal, issuer, session));
        }
        return proposal;
    }

    public RepairResult DecideRepair(Guid id, bool approve) => DecideRepair(id, approve, this);

    internal RepairResult DecideRepair(Guid id, bool approve, object issuer)
    {
        PendingRepair pending;
        lock (_repairs)
        {
            if (!_repairs.TryGetValue(id, out pending!) || !ReferenceEquals(issuer, pending.Issuer)) return new("stale", null);
            _repairs.Remove(id);
        }
        var p = pending.Proposal;
        RepairResult Record(string outcome, DiagnosticSnapshot? snapshot = null)
        {
            var entry = new { at = _repairClock.GetUtcNow(), p.Id, p.Action, p.Epoch, outcome };
            lock (_auditGate)
                File.AppendAllText(Path.Combine(_dataDirectory, "repair-audit.jsonl"), JsonSerializer.Serialize(entry) + Environment.NewLine);
            return new(outcome, snapshot);
        }
        if (!approve) return Record("declined");
        Task<bool>? execution;
        _gate.Wait();
        try
        {
            var session = FindSession(p.SessionId);
            var worker = Workers.FirstOrDefault(w => w.SessionId == p.SessionId);
            if (_disposed != 0 || _repairClock.GetUtcNow() >= p.Expires || !ReferenceEquals(pending.Session, session)
                || (worker?.Epoch ?? 0) != p.Epoch) return Record("stale");
            Record("authorized");
            execution = p.Action switch
            {
                "restart-worker" when worker?.WorkerId.ToString("N") == p.Target => _turns.Restart(session!, p.Epoch),
                "reconnect-mcp" when _scopedMcp.Reconnect(session!, p.Target, p.Version) is { } lease =>
                    Task.Run(() => ProbeAsync(lease)),
                _ => null
            };
        }
        finally { _gate.Release(); }
        if (execution == null) return Record("stale");
        var succeeded = execution.GetAwaiter().GetResult();
        var after = GetDiagnostics(p.SessionId, p.Evidence.Area);
        if (after.State != "observed") return Record("unconfirmed", after);
        if (!ReferenceEquals(FindSession(p.SessionId), pending.Session)) return Record("unconfirmed", after);
        var verified = p.Action == "restart-worker"
            ? after.Epoch > p.Epoch && after.Facts.Contains("Warm") && after.Facts.Contains("Ready")
            : _scopedMcp.Discover(pending.Session).Definitions.Any(d => d.DefinitionId == p.Target &&
                d.ConfigHash == p.Version && d.Trusted && d.Effective && d.Connection == McpConnectionState.Connected);
        return Record(succeeded && verified ? "resolved" : "unresolved", after);
    }

    private static async Task<bool> ProbeAsync(IMcpClient lease)
    {
        await using var owned = lease;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            await lease.ListToolsAsync(timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
            return lease.IsAvailable;
        }
        catch (Exception) { return false; }
    }
}
