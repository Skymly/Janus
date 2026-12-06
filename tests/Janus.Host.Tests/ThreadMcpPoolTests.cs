using System.Text.Json;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;

namespace Janus.Host.Tests;

public class ThreadMcpPoolTests
{
    [Theory]
    [InlineData("coding")]
    [InlineData("cowork")]
    public async Task ReplacementKeepsCapturedConfigurationUntilTurnAndInFlightCallFinish(string mode)
    {
        using var files = new McpPhase1Files();
        var engine = new McpHeldEngine();
        var clients = new List<McpSpy>();
        await using var host = files.Host(engine, clients);
        var thread = host.CreateThread("Replace", files.Workspace, mode);
        AttachTrusted(host, thread, "before");
        Assert.True(host.TryStartTurn(thread, "held", out var error), error);
        var old = engine.Requests[thread].Extra.Single();
        var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        clients[0].Pending = pending;
        var call = old.CallAsync("echo", "x", CancellationToken.None);
        Assert.True(host.AttachThreadMcp(thread, "desk", "after", null, out error), error);
        var binding = host.FindThread(thread)!.McpBindings.Single();
        Assert.Equal(McpTrust.Pending, binding.Trust);
        var row = files.Row(host, thread, "desk");
        Assert.True(row.CanRevokeTrust);
        Assert.True(host.SetThreadMcpTrust(thread, binding.Name, binding.DefinitionId, true, out error), error);
        Assert.Equal(2, clients.Count);
        Assert.False(clients[0].Disposed);
        await engine.Finish(host, thread);
        Assert.False(clients[0].Disposed);
        pending.TrySetResult("before");
        Assert.Equal("before", await call);
        await McpPhase1Files.WaitFor(() => clients[0].Disposed);
        Assert.False(clients[1].Disposed);
        Assert.True(host.TryStartTurn(thread, "next snapshot", out error), error);
        Assert.Equal("after", await engine.Requests[thread].Extra.Single().CallAsync("echo", "x", CancellationToken.None));
        await engine.Finish(host, thread);
        Assert.True(host.TryStartTurn(thread, "reuse", out error), error);
        Assert.Equal("after", await engine.Requests[thread].Extra.Single().CallAsync("echo", "x", CancellationToken.None));
        Assert.Equal(2, clients.Count);
    }

    [Fact]
    public async Task RevokingCurrentBindingAlsoRevokesRetiredGenerationsAndPendingApprovals()
    {
        using var files = new McpPhase1Files();
        var engine = new McpHeldEngine();
        var clients = new List<McpSpy>();
        await using var host = files.Host(engine, clients);
        var thread = host.CreateThread("Revoke", files.Workspace);
        AttachTrusted(host, thread, "before");
        Assert.True(host.TryStartTurn(thread, "old snapshot", out var error), error);
        var request = engine.Requests[thread];
        var old = request.Extra.Single();
        Assert.True(host.AttachThreadMcp(thread, "desk", "after", null, out error), error);
        var current = host.FindThread(thread)!.McpBindings.Single();
        Assert.True(host.SetThreadMcpTrust(thread, current.Name, current.DefinitionId, true, out error), error);
        var approvals = new ApprovalGate();
        var events = new List<RuntimeEvent>();
        var tools = new WorkspaceTools(request, approvals, ev => { events.Add(ev); return Task.CompletedTask; }, CancellationToken.None, request.Extra);
        var pending = tools.CallMcpAsync("desk", "echo", "wait for approval");
        var approval = events.OfType<ApprovalRequestedEvent>().Single();
        Assert.True(host.SetThreadMcpTrust(thread, current.Name, current.DefinitionId, false, out error), error);
        Assert.All(clients, client => Assert.True(client.Disposed));
        Assert.True(host.SetThreadMcpTrust(thread, current.Name, current.DefinitionId, true, out error), error);
        Assert.Equal(3, clients.Count);
        Assert.True(approvals.TryResolve(approval.ApprovalId, true));
        using var result = JsonDocument.Parse(await pending);
        Assert.True(result.RootElement.GetProperty("isError").GetBoolean());
        Assert.Empty(await old.ListToolsAsync(CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => old.CallAsync("echo", "x", CancellationToken.None));
        Assert.All(clients, client => Assert.Equal(0, client.Calls));
    }

    [Fact]
    public async Task IdenticalThreadDefinitionsHaveIndependentTrustAndRevocationScopes()
    {
        using var files = new McpPhase1Files();
        var engine = new McpHeldEngine();
        var clients = new List<McpSpy>();
        await using var host = files.Host(engine, clients);
        var one = host.CreateThread("One", files.Workspace);
        var two = host.CreateThread("Two", files.Workspace);
        var binding = AttachTrusted(host, one, "same");
        Assert.True(host.AttachThreadMcp(two, "desk", "same", null, out var error), error);
        Assert.Equal(binding.DefinitionId, host.FindThread(two)!.McpBindings.Single().DefinitionId);
        Assert.True(host.TryStartTurn(two, "untrusted", out error), error);
        Assert.Empty(engine.Requests[two].Extra);
        await engine.Finish(host, two);
        Assert.True(host.SetThreadMcpTrust(two, "desk", binding.DefinitionId, true, out error), error);
        foreach (var thread in new[] { one, two }) Assert.True(host.TryStartTurn(thread, "held", out error), error);
        var other = engine.Requests[two].Extra.Single();
        Assert.True(host.SetThreadMcpTrust(one, "desk", binding.DefinitionId, false, out error), error);
        Assert.True(clients[0].Disposed);
        Assert.False(clients[1].Disposed);
        Assert.Equal("same", await other.CallAsync("echo", "x", CancellationToken.None));
        Assert.True(host.ReconcileThreadMcp(two, [], out error), error);
        Assert.True(clients[1].Disposed);
        await Assert.ThrowsAsync<InvalidOperationException>(() => other.CallAsync("echo", "x", CancellationToken.None));
        Assert.Equal(McpTrust.Pending, host.FindThread(two)!.McpBindings.Single().Trust);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrdinaryDetachAndClearRetireOldSnapshotAndRestoreInheritedDefinitionNextTurn(bool clear)
    {
        using var files = new McpPhase1Files();
        files.DefineRaw("desk", """{"command":"inherited"}""");
        var engine = new McpHeldEngine();
        var clients = new List<McpSpy>();
        await using var host = files.Host(engine, clients);
        var thread = host.CreateThread("Detach", files.Workspace);
        files.Trust(host, thread, "desk");
        AttachTrusted(host, thread, "thread-specific");
        Assert.True(host.TryStartTurn(thread, "old", out var error), error);
        var old = engine.Requests[thread].Extra.Single();
        Assert.True(clear ? host.ClearThreadMcp(thread, out error) : host.DetachThreadMcp(thread, "desk", out error), error);
        Assert.False(clients[0].Disposed);
        Assert.Equal("thread-specific", await old.CallAsync("echo", "x", CancellationToken.None));
        await engine.Finish(host, thread);
        await McpPhase1Files.WaitFor(() => clients[0].Disposed);
        Assert.True(host.TryStartTurn(thread, "inherited", out error), error);
        Assert.Equal("inherited", await engine.Requests[thread].Extra.Single().CallAsync("echo", "x", CancellationToken.None));
        Assert.Equal(2, clients.Count);
    }

    [Theory]
    [InlineData("ask")]
    [InlineData("plan")]
    public async Task TrustedThreadBindingsAreExcludedFromReadOnlyTurnSnapshots(string workMode)
    {
        using var files = new McpPhase1Files();
        var engine = new McpHeldEngine();
        await using var host = files.Host(engine, []);
        var thread = host.CreateThread("Read only", files.Workspace);
        AttachTrusted(host, thread, "echo");
        Assert.True(host.SetThreadWorkMode(thread, workMode, out var error), error);
        Assert.True(host.TryStartTurn(thread, "read only", out error), error);
        Assert.Empty(engine.Requests[thread].Extra);
        Assert.Equal(McpAvailability.ReadOnlyWorkMode, files.Row(host, thread, "desk").Reason);
    }

    private static ThreadMcpBinding AttachTrusted(IAhpClient client, string thread, string command)
    {
        Assert.True(client.AttachThreadMcp(thread, "desk", command, null, out var error), error);
        var binding = client.FindThread(thread)!.McpBindings.Single();
        Assert.True(client.SetThreadMcpTrust(thread, binding.Name, binding.DefinitionId, true, out error), error);
        return binding;
    }
}
