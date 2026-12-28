using Janus.Host;
using Janus.Runtime;

namespace Janus.Host.Tests;

public class RepairTests
{
    [Theory]
    [InlineData("approve", "resolved", 1)]
    [InlineData("reject", "declined", 0)]
    [InlineData("expire", "stale", 0)]
    [InlineData("revoke", "stale", 0)]
    [InlineData("change", "stale", 0)]
    [InlineData("fail", "unresolved", 1)]
    [InlineData("drift-after-start", "unresolved", 1)]
    public async Task TrustedConnectionRepairIsSingleUseAndChecksObservedHealth(string scenario, string expected, int starts)
    {
        using var files = new McpPhase1Files();
        var clock = new Clock();
        var count = 0;
        files.DefineRaw("desk", """{"command":"private-command"}""");
        await using var host = new JanusHost(files.Data, new ScriptedTurnEngine(), null, request =>
        {
            count++;
            if (scenario == "drift-after-start") files.DefineRaw("desk", """{"command":"different"}""");
            return scenario == "fail" ? null : new McpSpy(request);
        }, clock: clock);
        var id = host.CreateSession("private-title", files.Workspace);
        var row = files.Row(host, id, "desk");
        Assert.Null(host.ProposeRepair(id, "reconnect-mcp", row.DefinitionId));
        files.Trust(host, id, "desk");
        Assert.Null(host.ProposeRepair(id, "run-command", "private-command"));
        var proposal = Assert.IsType<RepairProposal>(host.ProposeRepair(id, "reconnect-mcp", row.DefinitionId));
        Assert.Equal(0, count);
        if (scenario == "expire") clock.Advance();
        if (scenario == "change") files.DefineRaw("desk", """{"command":"changed"}""");
        if (scenario == "revoke") Assert.True(host.SetMcpDefinitionTrust(id, row.DefinitionId, row.ConfigHash, false, out _));
        var result = host.DecideRepair(proposal.Id, scenario != "reject");
        Assert.Equal(expected, result.Outcome);
        Assert.Equal("stale", host.DecideRepair(proposal.Id, true).Outcome);
        Assert.Equal(starts, count);
        if (expected == "resolved") Assert.Contains("Ready:Connected", result.Evidence!.Facts);
        if (scenario == "revoke") Assert.False(files.Row(host, id, "desk").Trusted);
        var audit = File.ReadAllText(Path.Combine(files.Data, "repair-audit.jsonl"));
        Assert.DoesNotContain("private-", audit);
        Assert.Contains(expected, audit);
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        internal void Advance() => _now += TimeSpan.FromMinutes(5);
    }
}
