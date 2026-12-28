using System.Text.Json;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;

namespace Janus.Host.Tests;

public class SessionMcpPoolTests
{
    [Fact]
    public async Task NextLeaseReplacesAnExitedStdioServer()
    {
        if (!OperatingSystem.IsWindows()) return;
        var starts = 0;
        McpStdioClient? first = null;
        await using var pool = new McpConnectionPool(request =>
        {
            if (++starts == 1)
                return first = McpStdioClient.Start(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c exit 0", "ended");
            return new McpSpy(request);
        });
        var definition = new McpDefinition(new("fixture", McpDefinitionSource.Global, "", McpDefinitionStatus.Trusted, true),
            new McpLaunch("fixture", ""), []);
        await using var old = pool.Acquire(definition, "", ResolvedMcpCredentials.Empty);
        await Assert.ThrowsAnyAsync<IOException>(() => old.ListToolsAsync(CancellationToken.None));
        await McpPhase1Files.WaitFor(() => first!.Closed);
        await using var fresh = pool.Acquire(definition, "", ResolvedMcpCredentials.Empty);
        await fresh.ListToolsAsync(CancellationToken.None);
        Assert.Equal(2, starts);
    }

    [Fact]
    public async Task DefinitionRevocationAlsoRevokesTheActualSessionBinding()
    {
        using var files = new McpPhase1Files();
        var clients = new List<McpSpy>();
        await using var host = files.Host(new McpHeldEngine(), clients);
        var id = host.CreateSession("test", files.Workspace);
        AttachTrusted(host, id, "before");
        var binding = Assert.Single(host.FindSession(id)!.McpBindings);
        Assert.False(host.SetMcpDefinitionTrust(id, binding.DefinitionId, "stale", false, out _));
        Assert.True(host.SetMcpDefinitionTrust(id, binding.DefinitionId, binding.DefinitionId, false, out var error), error);
        Assert.Equal(McpTrust.Pending, Assert.Single(host.FindSession(id)!.McpBindings).Trust);
        await McpPhase1Files.WaitFor(() => clients[0].Disposed);
    }

    [Theory]
    [InlineData("coding")]
    [InlineData("cowork")]
    public async Task ReplacementKeepsCapturedConfigurationUntilTurnAndInFlightCallFinish(string mode)
    {
        using var files = new McpPhase1Files();
        var engine = new McpHeldEngine();
        var clients = new List<McpSpy>();
        await using var host = files.Host(engine, clients);
        var thread = host.CreateSession("Replace", files.Workspace, mode);
        AttachTrusted(host, thread, "before");
        Assert.True(host.TryStartTurn(thread, "held", out var error), error);
        var old = (await engine.Received(host, thread)).Extra.Single();
        var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        clients[0].Pending = pending;
        var call = old.CallAsync("echo", "x", CancellationToken.None);
        Assert.True(host.AttachSessionMcp(thread, "desk", "after", null, out error), error);
        var binding = host.FindSession(thread)!.McpBindings.Single();
        Assert.Equal(McpTrust.Pending, binding.Trust);
        var row = files.Row(host, thread, "desk");
        Assert.True(row.CanRevokeTrust);
        Assert.True(host.SetSessionMcpTrust(thread, binding.Name, binding.DefinitionId, true, out error), error);
        Assert.Equal(2, clients.Count);
        Assert.False(clients[0].Disposed);
        await engine.Finish(host, thread);
        Assert.False(clients[0].Disposed);
        pending.TrySetResult("before");
        Assert.Equal("before", await call);
        await McpPhase1Files.WaitFor(() => clients[0].Disposed);
        Assert.False(clients[1].Disposed);
        Assert.True(host.TryStartTurn(thread, "next snapshot", out error), error);
        Assert.Equal("after", await (await engine.Received(host, thread)).Extra.Single().CallAsync("echo", "x", CancellationToken.None));
        await engine.Finish(host, thread);
        Assert.True(host.TryStartTurn(thread, "reuse", out error), error);
        Assert.Equal("after", await (await engine.Received(host, thread)).Extra.Single().CallAsync("echo", "x", CancellationToken.None));
        Assert.Equal(2, clients.Count);
    }

    [Fact]
    public async Task RevokingCurrentBindingAlsoRevokesRetiredGenerationsAndPendingApprovals()
    {
        using var files = new McpPhase1Files();
        var engine = new McpHeldEngine();
        var clients = new List<McpSpy>();
        await using var host = files.Host(engine, clients);
        var thread = host.CreateSession("Revoke", files.Workspace);
        AttachTrusted(host, thread, "before");
        Assert.True(host.TryStartTurn(thread, "old snapshot", out var error), error);
        var request = (await engine.Received(host, thread));
        var old = request.Extra.Single();
        Assert.True(host.AttachSessionMcp(thread, "desk", "after", null, out error), error);
        var current = host.FindSession(thread)!.McpBindings.Single();
        Assert.True(host.SetSessionMcpTrust(thread, current.Name, current.DefinitionId, true, out error), error);
        var approvals = new ApprovalGate();
        var events = new List<RuntimeEvent>();
        var tools = new WorkspaceTools(request, approvals, ev => { events.Add(ev); return Task.CompletedTask; }, CancellationToken.None, request.Extra);
        var pending = tools.CallMcpAsync("desk", "echo", "wait for approval");
        var approval = events.OfType<ApprovalRequestedEvent>().Single();
        Assert.True(host.SetSessionMcpTrust(thread, current.Name, current.DefinitionId, false, out error), error);
        Assert.All(clients, client => Assert.True(client.Disposed));
        Assert.True(host.SetSessionMcpTrust(thread, current.Name, current.DefinitionId, true, out error), error);
        Assert.Equal(3, clients.Count);
        Assert.True(approvals.TryResolve(approval.ApprovalId, true));
        using var result = JsonDocument.Parse(await pending);
        Assert.True(result.RootElement.GetProperty("isError").GetBoolean());
        Assert.Empty(await old.ListToolsAsync(CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => old.CallAsync("echo", "x", CancellationToken.None));
        Assert.All(clients, client => Assert.Equal(0, client.Calls));
    }

    [Fact]
    public async Task IdenticalSessionDefinitionsHaveIndependentTrustAndRevocationScopes()
    {
        using var files = new McpPhase1Files();
        var engine = new McpHeldEngine();
        var clients = new List<McpSpy>();
        await using var host = files.Host(engine, clients);
        var one = host.CreateSession("One", files.Workspace);
        var two = host.CreateSession("Two", files.Workspace);
        var binding = AttachTrusted(host, one, "same");
        Assert.True(host.AttachSessionMcp(two, "desk", "same", null, out var error), error);
        Assert.Equal(binding.DefinitionId, host.FindSession(two)!.McpBindings.Single().DefinitionId);
        Assert.True(host.TryStartTurn(two, "untrusted", out error), error);
        Assert.Empty((await engine.Received(host, two)).Extra);
        await engine.Finish(host, two);
        Assert.True(host.SetSessionMcpTrust(two, "desk", binding.DefinitionId, true, out error), error);
        foreach (var thread in new[] { one, two }) Assert.True(host.TryStartTurn(thread, "held", out error), error);
        var other = (await engine.Received(host, two)).Extra.Single();
        Assert.True(host.SetSessionMcpTrust(one, "desk", binding.DefinitionId, false, out error), error);
        Assert.True(clients[0].Disposed);
        Assert.False(clients[1].Disposed);
        Assert.Equal("same", await other.CallAsync("echo", "x", CancellationToken.None));
        Assert.True(host.ReconcileSessionMcp(two, [], out error), error);
        Assert.True(clients[1].Disposed);
        await Assert.ThrowsAsync<InvalidOperationException>(() => other.CallAsync("echo", "x", CancellationToken.None));
        Assert.Equal(McpTrust.Pending, host.FindSession(two)!.McpBindings.Single().Trust);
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
        var thread = host.CreateSession("Detach", files.Workspace);
        files.Trust(host, thread, "desk");
        AttachTrusted(host, thread, "thread-specific");
        Assert.True(host.TryStartTurn(thread, "old", out var error), error);
        var old = (await engine.Received(host, thread)).Extra.Single();
        Assert.True(clear ? host.ClearSessionMcp(thread, out error) : host.DetachSessionMcp(thread, "desk", out error), error);
        Assert.False(clients[0].Disposed);
        Assert.Equal("thread-specific", await old.CallAsync("echo", "x", CancellationToken.None));
        await engine.Finish(host, thread);
        await McpPhase1Files.WaitFor(() => clients[0].Disposed);
        Assert.True(host.TryStartTurn(thread, "inherited", out error), error);
        Assert.Equal("inherited", await (await engine.Received(host, thread)).Extra.Single().CallAsync("echo", "x", CancellationToken.None));
        Assert.Equal(2, clients.Count);
    }

    [Theory]
    [InlineData("ask")]
    [InlineData("plan")]
    public async Task TrustedSessionBindingsAreExcludedFromReadOnlyTurnSnapshots(string workMode)
    {
        using var files = new McpPhase1Files();
        var engine = new McpHeldEngine();
        await using var host = files.Host(engine, []);
        var thread = host.CreateSession("Read only", files.Workspace);
        AttachTrusted(host, thread, "echo");
        Assert.True(host.SetSessionWorkMode(thread, workMode, out var error), error);
        Assert.True(host.TryStartTurn(thread, "read only", out error), error);
        Assert.Empty((await engine.Received(host, thread)).Extra);
        Assert.Equal(McpAvailability.ReadOnlyWorkMode, files.Row(host, thread, "desk").Reason);
    }

    private static SessionMcpBinding AttachTrusted(IAhpClient client, string thread, string command)
    {
        Assert.True(client.AttachSessionMcp(thread, "desk", command, null, out var error), error);
        var binding = client.FindSession(thread)!.McpBindings.Single();
        Assert.True(client.SetSessionMcpTrust(thread, binding.Name, binding.DefinitionId, true, out error), error);
        return binding;
    }
}
