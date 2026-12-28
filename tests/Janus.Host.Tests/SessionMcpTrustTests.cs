using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;

namespace Janus.Host.Tests;

public class SessionMcpTrustTests
{
    [Fact]
    public async Task NewProtectedRegistrationDoesNotFallBackToMatchingLegacyPlaintext()
    {
        if (!OperatingSystem.IsWindows()) return;
        var data = Path.Combine(Path.GetTempPath(), "janus-mcp-legacy-protected-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        var original = string.Join(Environment.NewLine,
        [
            JsonSerializer.Serialize(new { type = "ThreadCreated", threadId = "legacy", title = "Legacy", workspace = data, mode = "coding" }),
            """{"type":"ThreadMcpAttached","threadId":"legacy","title":"desk","command":"test-command","text":"same-args"}"""
        ]) + Environment.NewLine;
        File.WriteAllText(Path.Combine(data, "rollout.jsonl"), original);
        string id;
        try
        {
            await using (var host = new JanusHost(data, new ScriptedTurnEngine(), null, (_, _, name) => new SpyClient(name)))
            {
                Assert.True(host.AttachSessionMcp("legacy", "desk", "test-command", "same-args", out var error), error);
                id = Assert.Single(host.FindSession("legacy")!.McpBindings).DefinitionId;
            }
            File.Delete(Path.Combine(data, "customizations", "mcp-bindings", id + ".bin"));
            var starts = 0;
            await using (var resumed = new JanusHost(data, new ScriptedTurnEngine(), null, (_, _, name) => { starts++; return new SpyClient(name); }))
            {
                Assert.Equal(McpTrust.Missing, Assert.Single(resumed.FindSession("legacy")!.McpBindings).Trust);
                Assert.False(resumed.TryDescribeSessionMcp("legacy", "desk", id, out _, out _));
                Assert.False(resumed.SetSessionMcpTrust("legacy", "desk", id, true, out _));
                Assert.Equal(0, starts);
            }
        }
        finally
        {
            Directory.Delete(data, true);
        }
    }

    [Fact]
    public async Task RestoredMcpDefinitionsAreRecheckedBeforeDescribeAndConfirm()
    {
        var root = Path.Combine(Path.GetTempPath(), "janus-mcp-vault-" + Guid.NewGuid().ToString("N"));
        var data = Path.Combine(root, "data");
        var workspace = Path.Combine(root, "workspace");
        Directory.CreateDirectory(workspace);
        const string command = "test-only-command";
        const string arguments = "VAULT-SECRET";
        string thread;
        try
        {
            await using (var initial = new JanusHost(data, new ScriptedTurnEngine(), null, (_, _, name) => new SpyClient(name)))
            {
                thread = initial.CreateSession("Vault", workspace);
                Assert.True(initial.AttachSessionMcp(thread, "one", command, arguments, out var error), error);
                Assert.True(initial.AttachSessionMcp(thread, "two", command, "other-secret", out error), error);
            }

            var starts = new List<SpyClient>();
            var engine = new HeldEngine();
            await using (var resumed = new JanusHost(data, engine, null, (_, _, name) =>
            {
                var spy = new SpyClient(name);
                starts.Add(spy);
                return spy;
            }))
            {
                var one = resumed.FindSession(thread)!.McpBindings.Single(b => b.Name == "one");
                var two = resumed.FindSession(thread)!.McpBindings.Single(b => b.Name == "two");
                if (!OperatingSystem.IsWindows())
                {
                    Assert.Equal(McpTrust.Missing, one.Trust);
                    Assert.Equal(McpTrust.Missing, two.Trust);
                    Assert.False(resumed.TryDescribeSessionMcp(thread, one.Name, one.DefinitionId, out _, out _));
                    Assert.True(resumed.AttachSessionMcp(thread, one.Name, command, arguments, out var error), error);
                    one = resumed.FindSession(thread)!.McpBindings.Single(b => b.Name == "one");
                    Assert.Equal(McpTrust.Pending, one.Trust);
                    Assert.True(resumed.TryDescribeSessionMcp(thread, one.Name, one.DefinitionId, out var preview, out error), error);
                    Assert.Equal(arguments, JsonDocument.Parse(preview).RootElement.GetProperty("arguments").GetString());
                    Assert.True(resumed.SetSessionMcpTrust(thread, one.Name, one.DefinitionId, true, out error), error);
                    Assert.Single(starts);
                }
                else
                {
                    Assert.Equal(McpTrust.Pending, one.Trust);
                    Assert.Equal(McpTrust.Pending, two.Trust);
                    Assert.True(resumed.TryDescribeSessionMcp(thread, one.Name, one.DefinitionId, out var preview, out var error), error);
                    Assert.Equal(arguments, JsonDocument.Parse(preview).RootElement.GetProperty("arguments").GetString());
                    Assert.True(resumed.SetSessionMcpTrust(thread, one.Name, one.DefinitionId, true, out error), error);
                    Assert.True(resumed.SetSessionMcpTrust(thread, two.Name, two.DefinitionId, true, out error), error);
                    Assert.True(resumed.SetSessionMcpTrust(thread, two.Name, two.DefinitionId, true, out error), error);
                    Assert.Equal(2, starts.Count);
                    Assert.True(resumed.TryStartTurn(thread, "hold", out error), error);
                    await WaitFor(() => engine.Request != null);
                    var oldOne = engine.Request!.Extra.Single(client => client.ServerName == "one");
                    var oldTwo = engine.Request.Extra.Single(client => client.ServerName == "two");
                    var directory = Path.Combine(data, "customizations", "mcp-bindings");
                    File.Delete(Path.Combine(directory, one.DefinitionId + ".bin"));
                    Assert.False(resumed.TryDescribeSessionMcp(thread, one.Name, one.DefinitionId, out _, out error));
                    Assert.DoesNotContain(arguments, error);
                    Assert.Equal(McpTrust.Missing, resumed.FindSession(thread)!.McpBindings.Single(b => b.Name == "one").Trust);
                    await Assert.ThrowsAsync<InvalidOperationException>(async () => await oldOne.CallAsync("echo", "x", CancellationToken.None));
                    File.WriteAllBytes(Path.Combine(directory, two.DefinitionId + ".bin"), [1, 2, 3]);
                    Assert.False(resumed.SetSessionMcpTrust(thread, two.Name, two.DefinitionId, true, out error));
                    Assert.Equal(McpTrust.Missing, resumed.FindSession(thread)!.McpBindings.Single(b => b.Name == "two").Trust);
                    await Assert.ThrowsAsync<InvalidOperationException>(async () => await oldTwo.CallAsync("echo", "x", CancellationToken.None));
                    Assert.False(resumed.SetSessionMcpTrust(thread, one.Name, one.DefinitionId, true, out _));
                    Assert.False(resumed.TryDescribeSessionMcp(thread, two.Name, two.DefinitionId, out _, out _));
                    Assert.All(starts, spy => Assert.Equal(0, spy.Calls));
                    Assert.Equal(2, starts.Count);
                    engine.Release();
                    await WaitFor(() => resumed.FindActiveTurn(thread) is null);
                }
            }
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task McpReconcileRetainsOtherDefinitionsWhenOneProtectedSaveFails()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), "janus-mcp-save-failure-" + Guid.NewGuid().ToString("N"));
        var data = Path.Combine(root, "data");
        var workspace = Path.Combine(root, "workspace");
        Directory.CreateDirectory(workspace);
        try
        {
            var starts = 0;
            await using var host = new JanusHost(data, new ScriptedTurnEngine(), null, (_, _, name) => { starts++; return new SpyClient(name); });
            var thread = host.CreateSession("Save failure", workspace);
            Assert.True(host.AttachSessionMcp(thread, "old", "test-command", "", out var error), error);
            var badId = Janus.Ahp.SessionMcp.definitionId("bad", "test-command", "bad-args");
            Directory.CreateDirectory(Path.Combine(data, "customizations", "mcp-bindings", badId + ".bin"));
            Assert.True(host.ReconcileSessionMcp(thread,
                [new("bad", "test-command", "bad-args"), new("good", "test-command", "good-args")], out error), error);
            var bindings = host.FindSession(thread)!.McpBindings;
            Assert.Equal(2, bindings.Length);
            Assert.Equal(McpTrust.Missing, bindings.Single(b => b.Name == "bad").Trust);
            Assert.Equal(McpTrust.Pending, bindings.Single(b => b.Name == "good").Trust);
            Assert.False(host.TryDescribeSessionMcp(thread, "bad", badId, out _, out _));
            Assert.True(host.TryDescribeSessionMcp(thread, "good", bindings.Single(b => b.Name == "good").DefinitionId, out _, out error), error);
            Assert.Equal(0, starts);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task LegacyMcpIsPendingAndNewRegistrationNeverWritesLaunchData()
    {
        var root = Path.Combine(Path.GetTempPath(), "janus-mcp-trust-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(root, "workspace");
        var data = Path.Combine(root, "data");
        Directory.CreateDirectory(workspace);
        Directory.CreateDirectory(data);
        var rolloutPath = Path.Combine(data, "rollout.jsonl");
        const string command = "benign-dummy-command";
        const string secret = "LEGACY-SECRET-SENTINEL";
        const string newSecret = "NEW-SECRET-SENTINEL";
        var original = string.Join(Environment.NewLine,
        [
            JsonSerializer.Serialize(new { type = "ThreadCreated", threadId = "legacy", title = "Legacy", workspace, mode = "coding" }),
            JsonSerializer.Serialize(new { type = "ThreadMcpAttached", threadId = "legacy", title = "desk", command, text = secret }),
            JsonSerializer.Serialize(new { type = "ThreadMcpRegistered", threadId = "legacy", title = "missing", definitionId = new string('a', 64) }),
            JsonSerializer.Serialize(new { type = "ThreadMcpTrustChanged", threadId = "legacy", title = "desk", definitionId = Janus.Ahp.SessionMcp.definitionId("desk", command, secret), status = "trusted" })
        ]) + Environment.NewLine;
        File.WriteAllText(rolloutPath, original);
        var starts = 0;
        var engine = new HeldEngine();
        try
        {
            await using (var host = new JanusHost(data, engine, null, (_, _, name) => { starts++; return new SpyClient(name); }))
            {
                var legacy = host.FindSession("legacy")!;
                var desk = Assert.Single(legacy.McpBindings, b => b.Name == "desk");
                Assert.Equal(McpTrust.Pending, desk.Trust);
                Assert.Equal(McpTrust.Missing, Assert.Single(legacy.McpBindings, b => b.Name == "missing").Trust);
                Assert.Equal(0, starts);
                Assert.True(host.TryDescribeSessionMcp("legacy", desk.Name, desk.DefinitionId, out var preview, out var error), error);
                var description = JsonDocument.Parse(preview).RootElement;
                Assert.Equal(command, description.GetProperty("command").GetString());
                Assert.Equal(secret, description.GetProperty("arguments").GetString());
                Assert.False(host.SetSessionMcpTrust("legacy", "missing", new string('a', 64), true, out _));
                Assert.Equal(0, starts);

                Assert.True(host.TryStartTurn("legacy", "ordinary", out error), error);
                engine.Release();
                await WaitFor(() => host.FindActiveTurn("legacy") is null);
                var fork = host.ForkSession("legacy", host.FindSession("legacy")!.Turns[0].Id, out error);
                Assert.NotNull(fork);
                Assert.Equal(McpTrust.Pending, Assert.Single(host.FindSession(fork!)!.McpBindings, b => b.Name == "desk").Trust);
                Assert.Equal(0, starts);
                Assert.True(host.SetSessionMcpTrust("legacy", "desk", desk.DefinitionId, true, out error), error);
                Assert.Equal(1, starts);
                Assert.True(host.ReconcileSessionMcp("legacy", [], out error), error);
                Assert.Equal(McpTrust.Pending, host.FindSession("legacy")!.McpBindings.Single(b => b.Name == "desk").Trust);
                Assert.Equal(McpTrust.Missing, host.FindSession("legacy")!.McpBindings.Single(b => b.Name == "missing").Trust);
                Assert.True(host.AttachSessionMcp("legacy", "new", "other-dummy-command", newSecret, out error), error);
                var snapshot = JsonSerializer.Serialize(Codec.hostStateToDto(host.Snapshot));
                Assert.DoesNotContain(command, snapshot);
                Assert.DoesNotContain(secret, snapshot);
                Assert.DoesNotContain(newSecret, snapshot);
                var added = File.ReadAllText(rolloutPath);
                Assert.StartsWith(original, added);
                Assert.DoesNotContain(command, added[original.Length..]);
                Assert.DoesNotContain(secret, added[original.Length..]);
                Assert.DoesNotContain(newSecret, added[original.Length..]);
                if (OperatingSystem.IsWindows())
                {
                    var files = Directory.GetFiles(Path.Combine(data, "customizations", "mcp-bindings"), "*.bin");
                    var blob = Encoding.UTF8.GetString(File.ReadAllBytes(Assert.Single(files)));
                    Assert.DoesNotContain(newSecret, blob);
                    Assert.DoesNotContain("other-dummy-command", blob);
                }
            }
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task RevocationInvalidatesCapturedHandlesAndStaleDefinitions()
    {
        var root = Path.Combine(Path.GetTempPath(), "janus-mcp-revoke-" + Guid.NewGuid().ToString("N"));
        var data = Path.Combine(root, "data");
        var workspace = Path.Combine(root, "workspace");
        var otherWorkspace = Path.Combine(root, "other");
        Directory.CreateDirectory(workspace);
        Directory.CreateDirectory(otherWorkspace);
        var engine = new HeldEngine();
        var clients = new List<SpyClient>();
        try
        {
            await using (var host = new JanusHost(data, engine, null, (_, _, name) =>
            {
                var spy = new SpyClient(name);
                clients.Add(spy);
                return spy;
            }))
            {
                var thread = host.CreateSession("Demo", workspace);
                Assert.True(host.AttachSessionMcp(thread, "one", "dummy", "one", out var error), error);
                Assert.True(host.AttachSessionMcp(thread, "two", "dummy", "two", out error), error);
                var one = host.FindSession(thread)!.McpBindings.Single(b => b.Name == "one");
                var two = host.FindSession(thread)!.McpBindings.Single(b => b.Name == "two");
                Assert.True(host.SetSessionMcpTrust(thread, one.Name, one.DefinitionId, true, out error), error);
                Assert.True(host.SetSessionMcpTrust(thread, two.Name, two.DefinitionId, true, out error), error);
                Assert.True(host.TryStartTurn(thread, "hold", out error), error);
                await WaitFor(() => engine.Request != null);
                var old = engine.Request!.Extra.Single(c => c.ServerName == "one");
                var other = engine.Request.Extra.Single(c => c.ServerName == "two");
                await old.ListToolsAsync(CancellationToken.None);
                Assert.Equal(1, clients[0].Lists);
                var approvals = new ApprovalGate();
                var events = new List<RuntimeEvent>();
                var tools = new WorkspaceTools(engine.Request, approvals, ev => { events.Add(ev); return Task.CompletedTask; },
                    CancellationToken.None, engine.Request.Extra);
                var arguments = JsonSerializer.Deserialize<JsonElement>("""{"nested":{"items":[1,null,true]}}""");
                var pendingCall = tools.CallMcpAsync("one", "echo", arguments);
                var approval = Assert.Single(events.OfType<ApprovalRequestedEvent>());
                Assert.Equal(0, clients[0].Calls);
                Assert.True(host.SetSessionMcpTrust(thread, one.Name, one.DefinitionId, false, out error), error);
                Assert.True(host.SetSessionMcpTrust(thread, one.Name, one.DefinitionId, true, out error), error);
                Assert.Equal(3, clients.Count);
                Assert.True(approvals.TryResolve(approval.ApprovalId, true));
                using (var result = JsonDocument.Parse(await pendingCall))
                {
                    Assert.True(result.RootElement.GetProperty("isError").GetBoolean());
                    Assert.Equal("MCP trust was revoked.", result.RootElement.GetProperty("message").GetString());
                }
                var failed = Assert.Single(events.OfType<ToolCallEvent>());
                Assert.Equal(CommandExecutionStatus.Failed, failed.Status);
                Assert.Equal(arguments.GetRawText(), failed.Arguments);
                Assert.Empty(await old.ListToolsAsync(CancellationToken.None));
                await Assert.ThrowsAsync<InvalidOperationException>(async () => await old.CallAsync("echo", "x", CancellationToken.None));
                Assert.Equal(0, clients[0].Calls);
                Assert.Equal(1, clients[0].Lists);
                Assert.Equal("ok", await other.CallAsync("echo", "x", CancellationToken.None));
                Assert.Equal(1, clients[1].Calls);
                await Assert.ThrowsAsync<InvalidOperationException>(async () => await old.CallAsync("echo", "x", CancellationToken.None));
                Assert.True(host.AttachSessionMcp(thread, "one", "dummy", "changed", out error), error);
                Assert.False(host.SetSessionMcpTrust(thread, "one", one.DefinitionId, true, out _));
                Assert.Equal(3, clients.Count);
                engine.Release();
                await WaitFor(() => host.FindActiveTurn(thread) is null);
                Assert.True(host.SetSessionWorkspace(thread, otherWorkspace, out error), error);
                Assert.All(host.FindSession(thread)!.McpBindings, binding => Assert.Equal(McpTrust.Pending, binding.Trust));
                await Assert.ThrowsAsync<InvalidOperationException>(async () => await other.CallAsync("echo", "x", CancellationToken.None));
            }
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException();
            await Task.Delay(20);
        }
    }

    private sealed class HeldEngine : ITurnEngine
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TurnRequest? Request { get; private set; }
        public void Release() => _release.TrySetResult();
        public async IAsyncEnumerable<RuntimeEvent> RunAsync(TurnRequest request, ApprovalGate approvals, SteerMailbox mailbox, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Request = request;
            yield return new TurnStartedEvent(request.SessionId, request.TurnId, request.UserText);
            await _release.Task.WaitAsync(cancellationToken);
            yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
        }
    }

    private sealed class SpyClient(string name) : IMcpClient
    {
        public string ServerName => name;
        public int Lists { get; private set; }
        public int Calls { get; private set; }
        public Task<IReadOnlyList<McpTool>> ListToolsAsync(CancellationToken cancellationToken)
        {
            Lists++;
            return Task.FromResult<IReadOnlyList<McpTool>>([new("echo", "echo")]);
        }
        public Task<string> CallAsync(string name, JsonElement arguments, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult("ok");
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
