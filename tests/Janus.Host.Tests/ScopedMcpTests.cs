using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;
using Janus.Tests.Shared;

namespace Janus.Host.Tests;

[Collection("MCP environment")]
public class ScopedMcpTests
{
    [Fact]
    public async Task LegacySessionWithoutWorkspaceStillOpensItsGlobalCustomizationView()
    {
        using var files = new Files();
        files.Define(false, "desk", "echo");
        File.WriteAllText(Path.Combine(files.Data, "rollout.jsonl"),
            """{"type":"ThreadCreated","threadId":"legacy","title":"Legacy","workspace":"","mode":"coding"}""" + Environment.NewLine);
        await using var host = files.Host(new HeldEngine(), []);
        var discovery = Discover(host, "legacy");
        Assert.Equal(McpDefinitionSource.Global, Assert.Single(discovery.Definitions).Source);
        Assert.Equal("", discovery.WorkspaceDirectory);
    }

    [Fact]
    public async Task DiscoveryTrustAndReloadAreInertAndPrecedenceNeverFallsBackToUntrustedSource()
    {
        using var files = new Files();
        files.Define(false, "desk", "GLOBAL-PRIVATE", ["ARG-PRIVATE"]);
        files.Define(true, "desk", "WORKSPACE-PRIVATE");
        files.Define(false, "global", "echo");
        var engine = new HeldEngine();
        var clients = new List<Spy>();
        await using var host = files.Host(engine, clients);
        var thread = host.CreateSession("Scoped", files.Workspace);
        var rows = Discover(host, thread);
        var global = rows.Definitions.Single(d => d.Name == "desk" && d.Source == McpDefinitionSource.Global);
        var local = rows.Definitions.Single(d => d.Name == "desk" && d.Source == McpDefinitionSource.Workspace);
        Assert.False(global.IsPreferred);
        Assert.True(local.IsPreferred);
        Assert.True(host.SetMcpDefinitionTrust(thread, global.DefinitionId, global.ConfigHash, true, out var error), error);
        Assert.True(host.ReloadCustomizations(thread, out error), error);
        Assert.Empty(clients);
        Assert.True(host.TryStartTurn(thread, "no untrusted tools", out error), error);
        Assert.Empty(engine.Requests[thread].Extra);
        await Finish(host, engine, thread);
        Assert.True(host.SetMcpDefinitionTrust(thread, local.DefinitionId, local.ConfigHash, true, out error), error);
        Assert.Empty(clients);
        Assert.True(host.TryStartTurn(thread, "local", out error), error);
        var handle = Assert.Single(engine.Requests[thread].Extra);
        Assert.Empty(clients);
        Assert.Equal("WORKSPACE-PRIVATE", await handle.CallAsync("echo", "value", CancellationToken.None));
        Assert.Equal("WORKSPACE-PRIVATE", Assert.Single(clients).Command);
        Assert.True(host.AttachSessionMcp(thread, "desk", "THREAD-PRIVATE", "", out error), error);
        await Finish(host, engine, thread);
        Assert.True(host.TryStartTurn(thread, "pending Thread binding shadows local", out error), error);
        Assert.Empty(engine.Requests[thread].Extra);
        var projection = JsonSerializer.Serialize(Discover(host, thread));
        var rollout = File.ReadAllText(Path.Combine(files.Data, "rollout.jsonl"));
        foreach (var secret in new[] { "GLOBAL-PRIVATE", "WORKSPACE-PRIVATE", "ARG-PRIVATE", "THREAD-PRIVATE" })
        {
            Assert.DoesNotContain(secret, projection);
            Assert.DoesNotContain(secret, rollout);
        }
    }

    [Fact]
    public async Task PoolReusesConnectionsWithinAWorkspaceAndIsolatesOtherWorkspaces()
    {
        using var files = new Files();
        files.Define(false, "desk", "first");
        var engine = new HeldEngine();
        var clients = new List<Spy>();
        await using var host = files.Host(engine, clients);
        var one = host.CreateSession("One", files.Workspace);
        var two = host.CreateSession("Two", files.Workspace);
        var other = host.CreateSession("Other", files.OtherWorkspace);
        Trust(host, one, "desk");
        foreach (var thread in new[] { one, two, other })
        {
            Assert.True(host.TryStartTurn(thread, "use", out var error), error);
            var handle = Assert.Single(engine.Requests[thread].Extra);
            Assert.Equal("first", await handle.CallAsync("echo", "x", CancellationToken.None));
        }
        Assert.Equal(2, clients.Count);
        Assert.Equal(2, clients[0].Calls);
        Assert.Equal(1, clients[1].Calls);
        await Finish(host, engine, one);
        await Finish(host, engine, two);
        Assert.False(clients[0].Disposed);
        Assert.True(host.TryStartTurn(one, "reuse next Turn", out var nextError), nextError);
        await engine.Requests[one].Extra.Single().CallAsync("echo", "x", CancellationToken.None);
        Assert.Equal(2, clients.Count);
    }

    [Fact]
    public async Task ConfigurationChangeKeepsOldTurnSnapshotAndDisposesItAfterItsLeaseEnds()
    {
        using var files = new Files();
        files.Define(true, "desk", "first");
        var engine = new HeldEngine();
        var clients = new List<Spy>();
        await using var host = files.Host(engine, clients);
        var one = host.CreateSession("One", files.Workspace);
        var two = host.CreateSession("Two", files.Workspace);
        var before = Trust(host, one, "desk");
        Assert.True(host.TryStartTurn(one, "held", out var error), error);
        var old = engine.Requests[one].Extra.Single();
        Assert.Equal("first", await old.CallAsync("echo", "x", CancellationToken.None));
        files.Define(true, "desk", "second");
        Assert.True(host.ReloadCustomizations(one, out error), error);
        var after = Discover(host, one).Definitions.Single();
        Assert.Equal(before.DefinitionId, after.DefinitionId);
        Assert.NotEqual(before.ConfigHash, after.ConfigHash);
        Assert.False(after.Trusted);
        Assert.False(host.SetMcpDefinitionTrust(one, before.DefinitionId, before.ConfigHash, true, out _));
        Trust(host, one, "desk");
        Assert.True(host.TryStartTurn(two, "new config", out error), error);
        Assert.Equal("second", await engine.Requests[two].Extra.Single().CallAsync("echo", "x", CancellationToken.None));
        Assert.Equal("first", await old.CallAsync("echo", "x", CancellationToken.None));
        Assert.False(clients[0].Disposed);
        await Finish(host, engine, one);
        await WaitFor(() => clients[0].Disposed);
        Assert.False(clients[1].Disposed);
    }

    [Fact]
    public async Task RevocationBlocksCapturedAndRetiredHandlesEvenAfterRegrantAndPendingApproval()
    {
        using var files = new Files();
        files.Define(true, "desk", "first");
        var engine = new HeldEngine();
        var clients = new List<Spy>();
        await using var host = files.Host(engine, clients);
        var one = host.CreateSession("One", files.Workspace);
        var two = host.CreateSession("Two", files.Workspace);
        var definition = Trust(host, one, "desk");
        Assert.True(host.TryStartTurn(one, "held", out var error), error);
        var oldRequest = engine.Requests[one];
        var old = oldRequest.Extra.Single();
        await old.ListToolsAsync(CancellationToken.None);
        files.Define(true, "desk", "second");
        definition = Trust(host, one, "desk");
        Assert.True(host.TryStartTurn(two, "new", out error), error);
        var fresh = engine.Requests[two].Extra.Single();
        await fresh.ListToolsAsync(CancellationToken.None);
        var approvals = new ApprovalGate();
        var events = new List<RuntimeEvent>();
        var tools = new WorkspaceTools(oldRequest, approvals, ev => { events.Add(ev); return Task.CompletedTask; }, CancellationToken.None, oldRequest.Extra);
        var pending = tools.CallMcpAsync("desk", "echo", "sensitive invocation");
        var approval = Assert.Single(events.OfType<ApprovalRequestedEvent>());
        Assert.True(host.SetMcpDefinitionTrust(one, definition.DefinitionId, definition.ConfigHash, false, out error), error);
        Trust(host, one, "desk");
        Assert.True(approvals.TryResolve(approval.ApprovalId, true));
        using var failure = JsonDocument.Parse(await pending);
        Assert.True(failure.RootElement.GetProperty("isError").GetBoolean());
        await Assert.ThrowsAsync<InvalidOperationException>(() => old.CallAsync("echo", "x", CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fresh.CallAsync("echo", "x", CancellationToken.None));
        Assert.All(clients, spy => Assert.Equal(0, spy.Calls));
        await WaitFor(() => clients.All(spy => spy.Disposed));
    }

    [Fact]
    public async Task DisabledDefinitionsAndSessionOverridesNeverBypassTrustOrReadOnlyModes()
    {
        using var files = new Files();
        files.Define(true, "desk", "echo");
        var engine = new HeldEngine();
        var clients = new List<Spy>();
        await using var host = files.Host(engine, clients);
        var one = host.CreateSession("One", files.Workspace);
        var two = host.CreateSession("Two", files.Workspace);
        var definition = Discover(host, one).Definitions.Single();
        Assert.True(host.SetMcpOverride(one, "desk", McpOverride.Enable, out var error), error);
        Assert.True(host.TryStartTurn(one, "enable cannot grant trust", out error), error);
        Assert.Empty(engine.Requests[one].Extra);
        await Finish(host, engine, one);
        definition = Trust(host, one, "desk");
        Assert.True(host.SetMcpDefinitionEnabled(one, definition.DefinitionId, definition.ConfigHash, false, out error), error);
        Assert.True(host.TryStartTurn(one, "Thread enable", out error), error);
        Assert.Single(engine.Requests[one].Extra);
        Assert.True(host.TryStartTurn(two, "inherit disabled source", out error), error);
        Assert.Empty(engine.Requests[two].Extra);
        await Finish(host, engine, one);
        await Finish(host, engine, two);
        Assert.True(host.SetMcpOverride(one, "desk", McpOverride.Inherit, out error), error);
        Assert.True(host.TryStartTurn(one, "inherit", out error), error);
        Assert.Empty(engine.Requests[one].Extra);
        await Finish(host, engine, one);
        Assert.True(host.SetMcpDefinitionEnabled(one, definition.DefinitionId, definition.ConfigHash, true, out error), error);
        Assert.True(host.SetMcpOverride(one, "desk", McpOverride.Disable, out error), error);
        Assert.False(Discover(host, one).Definitions.Single().Effective);
        Assert.True(host.SetMcpOverride(one, "desk", McpOverride.Inherit, out error), error);
        foreach (var mode in new[] { "ask", "plan" })
        {
            Assert.True(host.SetSessionWorkMode(one, mode, out error), error);
            Assert.False(Discover(host, one).Definitions.Single().Effective);
            Assert.True(host.TryStartTurn(one, mode, out error), error);
            Assert.Empty(engine.Requests[one].Extra);
            await Finish(host, engine, one);
        }
        Assert.Empty(clients);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SourceDisableWaitsForAnExistingTurnAndItsInFlightCall(bool editFile)
    {
        using var files = new Files();
        files.Define(true, "desk", "echo");
        var engine = new HeldEngine();
        var clients = new List<Spy>();
        await using var host = files.Host(engine, clients);
        var one = host.CreateSession("One", files.Workspace);
        var two = host.CreateSession("Two", files.Workspace);
        var definition = Trust(host, one, "desk");
        Assert.True(host.TryStartTurn(one, "snapshot", out var error), error);
        var handle = engine.Requests[one].Extra.Single();
        await handle.ListToolsAsync(CancellationToken.None);
        var client = Assert.Single(clients);
        client.PendingCall = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var call = handle.CallAsync("echo", "value", CancellationToken.None);
        if (editFile) files.Define(true, "desk", "echo", enabled: false);
        else Assert.True(host.SetMcpDefinitionEnabled(one, definition.DefinitionId, definition.ConfigHash, false, out error), error);
        Assert.True(host.TryStartTurn(two, "disabled source", out error), error);
        Assert.Empty(engine.Requests[two].Extra);
        await Finish(host, engine, one);
        Assert.False(client.Disposed);
        client.PendingCall.TrySetResult("finished");
        Assert.Equal("finished", await call);
        await WaitFor(() => client.Disposed);
    }

    [Fact]
    public async Task EditedOrDeletedDefinitionCanRevokeItsOlderTrustedSnapshot()
    {
        using var files = new Files();
        files.Define(true, "desk", "first");
        var engine = new HeldEngine();
        var clients = new List<Spy>();
        await using var host = files.Host(engine, clients);
        var thread = host.CreateSession("Old", files.Workspace);
        var first = Trust(host, thread, "desk");
        Assert.True(host.TryStartTurn(thread, "snapshot", out var error), error);
        var old = engine.Requests[thread].Extra.Single();
        await old.ListToolsAsync(CancellationToken.None);
        files.Define(true, "desk", "second");
        var changed = Discover(host, thread).Definitions.Single();
        Assert.False(changed.Trusted);
        Assert.True(changed.CanRevokeTrust);
        Assert.True(host.SetMcpDefinitionTrust(thread, first.DefinitionId, first.ConfigHash, false, out error), error);
        await Assert.ThrowsAsync<InvalidOperationException>(() => old.CallAsync("echo", "x", CancellationToken.None));
        await Finish(host, engine, thread);
        var second = Trust(host, thread, "desk");
        Assert.True(host.TryStartTurn(thread, "new snapshot", out error), error);
        var current = engine.Requests[thread].Extra.Single();
        File.Delete(Path.Combine(files.Workspace, ".janus", "mcp", "desk.json"));
        Assert.True(host.SetMcpDefinitionTrust(thread, second.DefinitionId, second.ConfigHash, false, out error), error);
        await Assert.ThrowsAsync<InvalidOperationException>(() => current.CallAsync("echo", "x", CancellationToken.None));
        Assert.Equal(0, clients.Sum(client => client.Calls));
    }

    [Fact]
    public async Task ForkAndResumePreserveOverridesAndWorkspaceTrustDoesNotCrossScopes()
    {
        using var files = new Files();
        files.Define(true, "desk", "echo");
        var otherDirectory = Path.Combine(files.OtherWorkspace, ".janus", "mcp");
        Directory.CreateDirectory(otherDirectory);
        File.WriteAllText(Path.Combine(otherDirectory, "desk.json"), """{"command":"echo"}""");
        string fork;
        var engine = new HeldEngine();
        var clients = new List<Spy>();
        await using (var host = files.Host(engine, clients))
        {
            var one = host.CreateSession("One", files.Workspace);
            var other = host.CreateSession("Other", files.OtherWorkspace);
            Trust(host, one, "desk");
            Assert.False(Discover(host, other).Definitions.Single().Trusted);
            Assert.True(host.SetMcpOverride(one, "desk", McpOverride.Disable, out var error), error);
            Assert.True(host.TryStartTurn(one, "fork boundary", out error), error);
            await Finish(host, engine, one);
            fork = host.ForkSession(one, host.FindSession(one)!.Turns.Single().Id, out error)!;
            Assert.NotNull(fork);
            Assert.Equal(McpOverride.Disable, Discover(host, fork).Definitions.Single().Override);
            Assert.False(Discover(host, fork).Definitions.Single().Effective);
        }
        await using (var resumed = files.Host(new HeldEngine(), clients))
        {
            var definition = Discover(resumed, fork).Definitions.Single();
            Assert.True(definition.Trusted);
            Assert.Equal(McpOverride.Disable, definition.Override);
        }
        Assert.Empty(clients);
    }

    [Fact]
    public async Task UnrelatedOverrideDoesNotRestoreDefaultEnvironmentTrust()
    {
        using var files = new Files();
        files.Define(true, "desk", "echo");
        Directory.CreateDirectory(Path.Combine(files.Data,"customizations"));
        File.WriteAllText(Path.Combine(files.Data,"customizations","mcp-state.json"), "{bad");
        await McpTestEnv.Gate.WaitAsync();
        var previous = Environment.GetEnvironmentVariable("JANUS_MCP_COMMAND");
        try
        {
            Environment.SetEnvironmentVariable("JANUS_MCP_COMMAND","echo");
            string thread;
            await using (var host = files.Host(new HeldEngine(), []))
            {
                thread = host.CreateSession("Repair",files.Workspace);
                Assert.True(host.SetMcpOverride(thread,"desk",McpOverride.Disable,out var error),error);
                Assert.False(Discover(host,thread).Definitions.Single(d => d.Name == "env").Trusted);
            }
            await using var replay = files.Host(new HeldEngine(), []);
            Assert.False(Discover(replay,thread).Definitions.Single(d => d.Name == "env").Trusted);
        }
        finally
        {
            Environment.SetEnvironmentVariable("JANUS_MCP_COMMAND",previous);
            McpTestEnv.Gate.Release();
        }
    }

    [Fact]
    public async Task CorruptDecisionStateFailsClosedAndFailedSaveCannotGrantTrust()
    {
        using var files = new Files();
        files.Define(true, "desk", "echo");
        var statePath = Path.Combine(files.Data, "customizations", "mcp-state.json");
        Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
        File.WriteAllText(statePath, "{invalid");
        await using var host = files.Host(new HeldEngine(), []);
        var thread = host.CreateSession("Corrupt", files.Workspace);
        var discovery = Discover(host, thread);
        Assert.False(discovery.Definitions.Single().Trusted);
        Assert.Contains(discovery.Diagnostics, d => d.Location == "customizations/mcp-state.json");
        File.Delete(statePath);
        Directory.CreateDirectory(statePath);
        var definition = discovery.Definitions.Single();
        Assert.False(host.SetMcpDefinitionTrust(thread, definition.DefinitionId, definition.ConfigHash, true, out _));
        Assert.False(Discover(host, thread).Definitions.Single().Trusted);
    }

    [Fact]
    public async Task TrustPersistsByScopeAndHashWhileStartupFailureIsIsolatedAndRedacted()
    {
        using var files = new Files();
        files.Define(false, "good", "good-command");
        files.Define(true, "bad", "BAD-PRIVATE", ["BAD-SECRET"]);
        var engine = new HeldEngine();
        var clients = new List<Spy>();
        string thread;
        await using (var host = new JanusHost(files.Data, engine, null, (command, _, name) =>
        {
            if (name == "bad") throw new InvalidOperationException("BAD-SECRET");
            var spy = new Spy(command, name);
            clients.Add(spy);
            return spy;
        }))
        {
            thread = host.CreateSession("Persist", files.Workspace);
            Trust(host, thread, "good");
            Trust(host, thread, "bad");
            Assert.True(host.SetMcpOverride(thread, "good", McpOverride.Disable, out var error), error);
            Assert.True(host.SetMcpOverride(thread, "good", McpOverride.Inherit, out error), error);
            Assert.True(host.TryStartTurn(thread, "discovery", out error), error);
            var warnings = new List<string>();
            var bindings = await McpCatalog.BindAsync(engine.Requests[thread].Extra, CancellationToken.None, warnings.Add);
            Assert.Equal("good", Assert.Single(bindings).Server);
            Assert.Contains(warnings, warning => warning.Contains("bad", StringComparison.Ordinal));
            var result = Discover(host, thread);
            Assert.Equal(McpConnectionState.Failed, result.Definitions.Single(d => d.Name == "bad").Connection);
            Assert.DoesNotContain("BAD-SECRET", JsonSerializer.Serialize(result));
            Assert.DoesNotContain("BAD-SECRET", string.Join("\n", warnings));
            await Finish(host, engine, thread);
        }
        await using (var resumed = files.Host(new HeldEngine(), clients))
        {
            var result = Discover(resumed, thread);
            Assert.All(result.Definitions, row => Assert.True(row.Trusted));
            Assert.Single(clients);
            Assert.All(result.Definitions, row => Assert.Equal(McpConnectionState.Disconnected, row.Connection));
        }
        var decisions = File.ReadAllText(Path.Combine(files.Data, "customizations", "mcp-state.json"));
        Assert.DoesNotContain("BAD-SECRET", decisions);
        Assert.DoesNotContain("BAD-PRIVATE", decisions);
        Assert.DoesNotContain("good-command", decisions);
    }

    [Fact]
    public async Task RevocationBeforeFirstUsePreventsProcessLaunchAndModesFilterBothBuiltInModes()
    {
        using var files = new Files();
        files.Define(true, "desk", "echo");
        files.Define(false, "code-only", "echo", modes: ["coding"]);
        var engine = new HeldEngine();
        var clients = new List<Spy>();
        await using var host = files.Host(engine, clients);
        var coding = host.CreateSession("Coding", files.Workspace);
        var cowork = host.CreateSession("CoWork", files.Workspace, "cowork");
        var external = host.CreateSession("External", files.Workspace, "external");
        var definition = Trust(host, coding, "desk");
        Trust(host, coding, "code-only");
        Assert.True(host.TryStartTurn(coding, "snapshot", out var error), error);
        var old = engine.Requests[coding].Extra.Single(c => c.ServerName == "desk");
        Assert.True(host.SetMcpDefinitionTrust(coding, definition.DefinitionId, definition.ConfigHash, false, out error), error);
        await Assert.ThrowsAsync<InvalidOperationException>(() => old.CallAsync("echo", "x", CancellationToken.None));
        Assert.Empty(clients);
        Trust(host, coding, "desk");
        Assert.True(host.TryStartTurn(cowork, "snapshot", out error), error);
        Assert.Equal("desk", Assert.Single(engine.Requests[cowork].Extra).ServerName);
        Assert.True(host.TryStartTurn(external, "snapshot", out error), error);
        Assert.Equal("desk", Assert.Single(engine.Requests[external].Extra).ServerName);
        var externalView = Discover(host, external);
        Assert.True(externalView.ExternalMode);
        Assert.False(externalView.RuntimeSupported);
    }

    [Fact]
    public async Task ControlPlaneRejectsMalformedValuesAndCreatesOnlyScopedDirectories()
    {
        using var files = new Files();
        files.Define(true, "desk", "echo");
        await using var host = files.Host(new HeldEngine(), []);
        var thread = host.CreateSession("Control", files.Workspace);
        var definition = Discover(host, thread).Definitions.Single();
        var args = new JsonObject { ["threadId"] = thread, ["definitionId"] = definition.DefinitionId, ["configHash"] = definition.ConfigHash };
        foreach (var method in new[] { AhpMethods.McpDefinitionSetTrust, AhpMethods.McpDefinitionSetEnabled })
        {
            Assert.False(Assert.IsType<OkResult>(AhpMethods.Dispatch(host, method, args)).Ok);
            args["trusted"] = "true";
            args["enabled"] = 1;
            Assert.False(Assert.IsType<OkResult>(AhpMethods.Dispatch(host, method, args)).Ok);
            Assert.False(Discover(host, thread).Definitions.Single().Trusted);
        }
        args["name"] = "desk";
        args["value"] = "999";
        Assert.False(Assert.IsType<OkResult>(AhpMethods.Dispatch(host, AhpMethods.McpSetOverride, args)).Ok);
        Assert.False(host.SetMcpOverride(thread, "desk", (McpOverride)999, out _));
        Assert.True(host.TryGetCustomizationsDirectory(thread, true, out var directory, out var error), error);
        Assert.Equal(Path.Combine(files.Workspace, ".janus"), directory);
        Assert.True(Directory.Exists(Path.Combine(directory, "rules")));
        Assert.True(host.TryGetCustomizationsDirectory(thread, false, out directory, out error), error);
        Assert.Equal(Path.Combine(files.Data, "customizations"), directory);
        Assert.False(host.TryGetCustomizationsDirectory("missing", false, out _, out _));
    }

    private static McpDiscoveryResult Discover(IAhpClient host, string thread)
    {
        Assert.True(host.TryDiscoverSessionMcp(thread, out var result, out var error), error);
        return result;
    }

    private static McpDefinitionInfo Trust(IAhpClient host, string thread, string name)
    {
        var definition = Discover(host, thread).Definitions.Single(row => row.Name == name && row.IsPreferred);
        Assert.True(host.TryDescribeMcpDefinition(thread, definition.DefinitionId, definition.ConfigHash, out var preview, out var error), error);
        Assert.Contains("command", preview);
        Assert.True(host.SetMcpDefinitionTrust(thread, definition.DefinitionId, definition.ConfigHash, true, out error), error);
        return definition;
    }

    private static async Task Finish(IAhpClient host, HeldEngine engine, string thread)
    {
        engine.Release(thread);
        await WaitFor(() => !host.IsTurnActive(thread));
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }

    private sealed class Files : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "janus-scoped-mcp-" + Guid.NewGuid().ToString("N"));
        internal string Data => Path.Combine(_root, "data");
        internal string Workspace => Path.Combine(_root, "workspace");
        internal string OtherWorkspace => Path.Combine(_root, "other");
        internal Files()
        {
            Directory.CreateDirectory(Data);
            Directory.CreateDirectory(Workspace);
            Directory.CreateDirectory(OtherWorkspace);
        }
        internal void Define(bool workspace, string name, string command, string[]? args = null, string[]? modes = null, bool enabled = true)
        {
            var directory = Path.Combine(workspace ? Workspace : Data, workspace ? ".janus" : "customizations", "mcp");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, name + ".json"), JsonSerializer.Serialize(new { command, args = args ?? [], modes = modes ?? [], enabled }));
        }
        internal JanusHost Host(HeldEngine engine, List<Spy> clients) => new(Data, engine, null, (command, _, name) =>
        {
            var spy = new Spy(command, name);
            clients.Add(spy);
            return spy;
        });
        public void Dispose() => Directory.Delete(_root, true);
    }

    private sealed class HeldEngine : ITurnEngine
    {
        internal ConcurrentDictionary<string, TurnRequest> Requests { get; } = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _release = new();
        internal void Release(string thread) => _release[thread].TrySetResult();
        public async IAsyncEnumerable<RuntimeEvent> RunAsync(TurnRequest request, ApprovalGate approvals, SteerMailbox mailbox, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _release[request.SessionId] = release;
            Requests[request.SessionId] = request;
            yield return new TurnStartedEvent(request.SessionId, request.TurnId, request.UserText);
            await release.Task.WaitAsync(cancellationToken);
            yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
        }
    }

    private sealed class Spy(string command, string name) : IMcpClient
    {
        private int _calls;
        private int _disposed;
        internal string Command => command;
        internal int Calls => Volatile.Read(ref _calls);
        internal bool Disposed => Volatile.Read(ref _disposed) != 0;
        internal TaskCompletionSource<string>? PendingCall { get; set; }
        public string ServerName => name;
        public Task<IReadOnlyList<McpTool>> ListToolsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<McpTool>>([new("echo", "echo")]);
        public Task<string> CallAsync(string name, JsonElement arguments, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return PendingCall?.Task ?? Task.FromResult(command);
        }
        public ValueTask DisposeAsync() { Interlocked.Exchange(ref _disposed, 1); return ValueTask.CompletedTask; }
    }
}
