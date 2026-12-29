using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Net;
using System.Text.Json.Nodes;
using System.Net.Sockets;
using System.Text.Json;
using Janus.Host;
using Janus.Runtime;
using Microsoft.Extensions.AI;

namespace Janus.Protocols.Acp.Tests;

public partial class AcpAttachTests
{
    [Fact]
    public async Task IsolatedWorkerCanDiscoverNuGetConfigurationWithoutInheritingProviderSecrets()
    {
        var (data, workspace, port) = NewEndpoint("worker-nuget");
        var marker = "JANUS_TEST_PRIVATE_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(marker, "must-not-inherit");
        try
        {
            var command = OperatingSystem.IsWindows()
                ? $"if defined {marker} (exit /b 9) else if defined JANUS_API_KEY (exit /b 9) else (dotnet nuget list source >nul)"
                : $"test -z \"${marker}$JANUS_API_KEY\" || exit 9; dotnet nuget list source >/dev/null";
            var engine = HostEngines.Create(false, isolateSessions: true, modelClient: () => new WriteModel(commandProbe: command));
            var providers = ProviderResolution.Isolated(new Dictionary<string, string?>
            {
                ["JANUS_API_KEY"] = "test-only", ["JANUS_MODEL"] = "offline-model",
                ["JANUS_BASE_URL"] = $"http://127.0.0.1:{port}/never-connect"
            });
            await using var gateway = await LocalAhp.ListenAsync(data, engine, port, providers: () => providers);
            var host = gateway.Host!;
            var id = host.CreateSession("nuget", workspace);
            Assert.True(host.SetSessionApprovalPolicy(id, "bypass", out var error), error);
            Assert.True(host.TryStartTurn(id, "probe", out error), error);
            var turn = await WaitFor(() => host.FindSession(id)?.Turns.FirstOrDefault(t => t.Status.IsCompleted));
            var probe = Assert.Single(turn.Items.OfType<Janus.Ahp.Item.CommandExecution>());
            Assert.True(probe.status.IsCompleted, probe.output);
        }
        finally
        {
            Environment.SetEnvironmentVariable(marker, null);
            Directory.Delete(data, true);
        }
    }

    [Fact]
    public async Task ManagementCommandsObserveButNeverLaunchOrWriteHistory()
    {
        var (data, workspace, port) = NewEndpoint("management");
        async Task<string> Run(string command, int code = 0)
        {
            var launch = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "janus.exe" : "janus"), command)
                { UseShellExecute = false, RedirectStandardOutput = true };
            launch.Environment["JANUS_GATEWAY_DIRECTORY"] = data;
            launch.Environment["JANUS_AHP_PORT"] = port.ToString();
            launch.Environment["JANUS_FAKE"] = "1";
            using var child = Process.Start(launch)!;
            var output = await child.StandardOutput.ReadToEndAsync();
            await child.WaitForExitAsync();
            Assert.Equal(code, child.ExitCode);
            Assert.DoesNotContain("private-marker", output);
            Assert.DoesNotContain(data, output);
            return output;
        }
        try
        {
            Assert.Contains("unavailable", await Run("gateway status", 2));
            Assert.Empty(Directory.GetFiles(data));
            await using var owner = await HostEngines.ListenAsync(true, data, port);
            var host = owner.Host!;
            var id = host.CreateSession("private-marker", workspace);
            Assert.True(host.TryStartTurn(id, "private-marker", out _));
            await WaitFor(() => host.FindActiveTurn(id)?.Items.OfType<Janus.Ahp.Item.Approval>().FirstOrDefault());
            var log = Path.Combine(data, "rollout.jsonl");
            var before = File.ReadAllBytes(log);
            Assert.Contains("Responding", await Run("gateway status"));
            Assert.Contains(id, await Run("session list"));
            Assert.Contains("WaitingApproval", await Run("worker logs"));
            Assert.Equal(before, File.ReadAllBytes(log));
        }
        finally { Directory.Delete(data, true); }
    }

    [Fact]
    public async Task ConcurrentWorkerWritesRespectExternalSaveAndFirstClientDecision()
    {
        var (data, workspace, port) = NewEndpoint("worker-conflict");
        try
        {
            var engine = HostEngines.Create(false, isolateSessions: true, modelClient: () => new WriteModel());
            var providers = ProviderResolution.Isolated(new Dictionary<string, string?>
            {
                ["JANUS_API_KEY"] = "test-only", ["JANUS_MODEL"] = "offline-model",
                ["JANUS_BASE_URL"] = $"http://127.0.0.1:{port}/never-connect"
            });
            await using var gateway = await LocalAhp.ListenAsync(data, engine, port, providers: () => providers);
            var host = gateway.Host!;
            await using var first = await LocalGateway.ConnectAsync(data, port, false);
            await using var second = await LocalGateway.ConnectAsync(data, port, false);
            var a = host.CreateSession("A", workspace);
            var b = host.CreateSession("B", workspace);
            Assert.True(host.TryStartTurn(a, "write", out _));
            var approval = await WaitFor(() => host.FindActiveTurn(a)?.Items.OfType<Janus.Ahp.Item.Approval>().FirstOrDefault());
            Assert.True(host.TryStartTurn(b, "write", out _));
            await WaitFor(() => host.FindActiveTurn(b)?.Items.OfType<Janus.Ahp.Item.ToolCall>().FirstOrDefault(t => t.name == "WriteFile"));
            var path = Path.Combine(workspace, "result.txt");
            File.WriteAllText(path, "external");
            var results = await Task.WhenAll(new[] { first, second }.Select(client =>
                Task.Run(() => client.Client.ResolveApproval(a, approval.approvalId, true))));
            Assert.Single(results, ok => ok);
            var next = await WaitFor(() => host.FindActiveTurn(b)?.Items.OfType<Janus.Ahp.Item.Approval>().FirstOrDefault());
            Assert.True(host.ResolveApproval(b, next.approvalId, false));
            await WaitFor(() => host.FindSession(a)?.Turns.FirstOrDefault(t => t.Status.IsCompleted));
            await WaitFor(() => host.FindSession(b)?.Turns.FirstOrDefault(t => t.Status.IsCompleted));
            Assert.Equal("external", File.ReadAllText(path));
        }
        finally { Directory.Delete(data, true); }
    }

    [Fact]
    public async Task KillingOnlyWorkerReapsBackgroundTreeAndUnblocksWorkspaceSampling()
    {
        var (data, workspace, port) = NewEndpoint("worker-job");
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var engine = HostEngines.Create(false, isolateSessions: true, modelClient: () => new WriteModel(background: blocked.Task));
            var providers = ProviderResolution.Isolated(new Dictionary<string, string?>
            {
                ["JANUS_API_KEY"] = "test-only", ["JANUS_MODEL"] = "offline-model",
                ["JANUS_BASE_URL"] = $"http://127.0.0.1:{port}/never-connect"
            });
            await using var gateway = await LocalAhp.ListenAsync(data, engine, port, providers: () => providers);
            var host = gateway.Host!;
            var id = host.CreateSession("tree", workspace);
            Assert.True(host.TryStartTurn(id, "background", out _));
            var item = await WaitFor(() => host.FindActiveTurn(id)?.Items.OfType<Janus.Ahp.Item.Approval>().FirstOrDefault());
            Assert.True(host.ResolveApproval(id, item.approvalId, true));
            var path = Path.Combine(workspace, "child.pid");
            var pid = await WaitFor(() => File.Exists(path) && int.TryParse(File.ReadAllText(path), out var n) ? n.ToString() : null);
            using var child = Process.GetProcessById(int.Parse(pid));
            Assert.Equal(WorkspaceReviewIssue.BackgroundCommand, host.ReviewWorkspace(id).Issue);
            using var worker = Process.GetProcessById(host.Workers.Single().Pid);
            worker.Kill(entireProcessTree: false);
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(6));
            var failed = await WaitFor(() => host.FindSession(id)?.Turns.FirstOrDefault(t => t.Status.IsFailed));
            Assert.Contains(failed.Items.OfType<Janus.Ahp.Item.CommandExecution>(), c => c.status.IsUnknown);
            Assert.NotEqual(WorkspaceReviewIssue.BackgroundCommand, host.ReviewWorkspace(id).Issue);
        }
        finally { blocked.TrySetResult(); Directory.Delete(data, true); }
    }

    [Fact]
    public async Task SaturatedParentsHaveReservedChildProcessesAndCancellationReleasesTheQueue()
    {
        var (data, workspace, port) = NewEndpoint("worker-budget");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var engine = HostEngines.Create(false, isolateSessions: true, modelClient: () => new WriteModel(release.Task));
            var providers = ProviderResolution.Isolated(new Dictionary<string, string?>
            {
                ["JANUS_API_KEY"] = "test-only", ["JANUS_MODEL"] = "offline-model",
                ["JANUS_BASE_URL"] = $"http://127.0.0.1:{port}/never-connect"
            });
            await using var gateway = await LocalAhp.ListenAsync(data, engine, port, providers: () => providers);
            var host = gateway.Host!;
            var ids = Enumerable.Range(0, 4).Select(i => host.CreateSession("Parent " + i, workspace)).ToArray();
            foreach (var id in ids) Assert.True(host.TryStartTurn(id, "parallel", out _));
            var running = await WaitFor(() => host.Workers.Where(w => w.State == "Running").ToArray() is { Length: 5 } rows
                && rows.Count(w => !ids.Contains(w.SessionId)) == 2 ? rows : null);
            Assert.Equal(5, running.Select(w => w.Pid).Distinct().Count());
            var child = running.First(w => !ids.Contains(w.SessionId));
            var parent = host.FindSession(child.SessionId)!.ParentOrNull!.ParentSessionId;
            using var process = Process.GetProcessById(child.Pid);
            Assert.True(host.Interrupt(parent, out _));
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
            release.TrySetResult();
            foreach (var id in ids.Where(id => id != parent))
                await WaitFor(() => host.FindSession(id)?.Turns.FirstOrDefault(t => t.Status.IsCompleted));
            Assert.True(host.Snapshot.Sessions.Count(s => s.ParentOrNull != null && s.Turns.Any(t => t.Status.IsCompleted)) >= 3);
        }
        finally { release.TrySetResult(); Directory.Delete(data, true); }
    }

    [Fact]
    public async Task DoctorWithNoGatewayReportsUnknownWithoutOpeningCredentialsOrChangingFiles()
    {
        var (data, _, port) = NewEndpoint("doctor");
        try
        {
            using var occupied = new TcpListener(IPAddress.Loopback, port);
            occupied.Start();
            File.WriteAllText(Path.Combine(data, "providers.json"), "{\"private-marker\":");
            File.WriteAllText(Path.Combine(data, "ahp-token"), "private-marker");
            var before = Directory.GetFiles(data);
            var launch = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "janus.exe" : "janus"))
                { UseShellExecute = false, RedirectStandardOutput = true, ArgumentList = { "doctor" } };
            launch.Environment["JANUS_GATEWAY_DIRECTORY"] = data;
            launch.Environment["JANUS_AHP_PORT"] = port.ToString();
            launch.Environment["JANUS_FAKE"] = "1";
            using var child = Process.Start(launch)!;
            var output = await child.StandardOutput.ReadToEndAsync();
            await child.WaitForExitAsync();
            Assert.Equal(0, child.ExitCode);
            Assert.Contains("providers: invalid format", output);
            Assert.Contains("gateway: unknown", output);
            Assert.Contains("port: occupied", output);
            Assert.Contains("gateway.authentication", output);
            Assert.DoesNotContain("private-marker", output);
            Assert.DoesNotContain(data, output);
            Assert.False(occupied.Pending());
            Assert.Equal(before, Directory.GetFiles(data));
        }
        finally { Directory.Delete(data, true); }
    }

    [Fact]
    public async Task WorkerLossLeavesUnsettledWriteUnknownAndFencesOldApproval()
    {
        var (data, workspace, port) = NewEndpoint("worker-model");
        try
        {
            var engine = HostEngines.Create(false, isolateSessions: true, modelClient: () => new WriteModel());
            var providers = ProviderResolution.Isolated(new Dictionary<string, string?>
            {
                ["JANUS_API_KEY"] = "private-test-sentinel", ["JANUS_MODEL"] = "offline-model",
                ["JANUS_BASE_URL"] = $"http://127.0.0.1:{port}/never-connect"
            });
            await using var gateway = await LocalAhp.ListenAsync(data, engine, port, providers: () => providers);
            var host = gateway.Host!;
            var id = host.CreateSession("write", workspace);
            async Task<string> Start()
            {
                Assert.True(host.TryStartTurn(id, "write", out var error), error);
                var item = await WaitFor(() => host.FindActiveTurn(id)?.Items.OfType<Janus.Ahp.Item.Approval>().FirstOrDefault()
                    ?? (host.IsTurnActive(id) ? null : throw new InvalidOperationException(host.Workers.Single().LastPhase)));
                return item.approvalId;
            }
            var old = await Start();
            Assert.Contains("WaitingApproval", host.GetDiagnostics(id, "current-turn").Facts);
            var first = host.Workers.Single();
            Assert.True(host.Steer(id, "pending", out _, "steer-pending"));
            Assert.True(host.QueueTurn(id, "do not run", out _, "queue-pending"));
            using (var worker = Process.GetProcessById(first.Pid)) worker.Kill(true);
            var failed = await WaitFor(() => host.FindSession(id)?.Turns.FirstOrDefault(t => t.Status.IsFailed));
            Assert.Contains(failed.Items.OfType<Janus.Ahp.Item.ToolCall>(), tool => tool.status.IsUnknown);
            Assert.Contains("Faulted", host.GetDiagnostics(id, "current-worker").Facts);
            Assert.False(File.Exists(Path.Combine(workspace, "result.txt")));
            Assert.False(host.IsTurnActive(id));
            Assert.Contains(host.FindSession(id)!.Inputs, i => i.Id == "steer-pending" && i.Status.IsCancelled);
            Assert.Contains(host.FindSession(id)!.Inputs, i => i.Id == "queue-pending" && i.Status.IsPending);
            Assert.True(host.ClearQueue(id, out _));
            var fresh = await Start();
            Assert.True(host.Workers.Single().Epoch > first.Epoch);
            Assert.False(host.ResolveApproval(id, old, true));
            Assert.True(host.ResolveApproval(id, fresh, true));
            await WaitFor(() => host.FindSession(id)?.Turns.FirstOrDefault(t => t.Status.IsCompleted));
            Assert.Equal("safe", File.ReadAllText(Path.Combine(workspace, "result.txt")));
            Assert.DoesNotContain("private-test-sentinel", File.ReadAllText(Path.Combine(data, "rollout.jsonl")));
        }
        finally { Directory.Delete(data, true); }
    }

    private sealed class WriteModel(Task? waitForChild = null, Task? background = null, string? commandProbe = null) : IChatClient
    {
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            if (background != null)
            {
                if (messages.Any(m => m.Role == ChatRole.Tool)) await background.WaitAsync(cancellationToken);
                var command = OperatingSystem.IsWindows()
                    ? "powershell.exe -NoProfile -NonInteractive -Command \"[IO.File]::WriteAllText('child.pid', [string]$PID); Start-Sleep -Seconds 30\""
                    : "echo $$ > child.pid; sleep 30";
                yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent("bg", "StartBackgroundCommand",
                    new Dictionary<string, object?> { ["command"] = command })]) { FinishReason = ChatFinishReason.ToolCalls };
            }
            else if (waitForChild != null && options?.Tools?.Any(t => t.Name == "SpawnSubagents") != true)
            {
                await waitForChild.WaitAsync(cancellationToken);
                yield return new ChatResponseUpdate(ChatRole.Assistant, "child complete") { FinishReason = ChatFinishReason.Stop };
            }
            else if (messages.Any(m => m.Role == ChatRole.Tool))
                yield return new ChatResponseUpdate(ChatRole.Assistant, "done") { FinishReason = ChatFinishReason.Stop };
            else if (commandProbe != null)
                yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent("probe", "RunCommand",
                    new Dictionary<string, object?> { ["command"] = commandProbe })]) { FinishReason = ChatFinishReason.ToolCalls };
            else if (waitForChild != null)
                yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent("spawn", "SpawnSubagents",
                    new Dictionary<string, object?> { ["tasks"] = new[] { new { role = "researcher", prompt = "inspect" } },
                        ["wait"] = true })]) { FinishReason = ChatFinishReason.ToolCalls };
            else
                yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent("write", "WriteFile",
                    new Dictionary<string, object?> { ["path"] = "result.txt", ["contents"] = "safe" })])
                    { FinishReason = ChatFinishReason.ToolCalls };
        }
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    [Fact]
    public async Task ThreeSessionsHaveIndependentProcessesAndLosingOneDoesNotEndItsPeers()
    {
        var (data, workspace, port) = NewEndpoint("process-isolation");
        var children = new List<Process>();
        try
        {
            await using (var gateway = await HostEngines.ListenAsync(true, data, port))
            {
                var host = gateway.Host!;
                var ids = Enumerable.Range(0, 3).Select(i => host.CreateSession("Session " + i, workspace)).ToArray();
                Assert.True(host.SetSessionPinned(ids[0], true, out _));
                Assert.True(host.SetSessionArchived(ids[1], true, out _));
                Assert.True(host.SetSessionArchived(ids[1], false, out _));
                Assert.Empty(host.Workers);
                foreach (var id in ids) Assert.True(host.TryStartTurn(id, "edit", out _));
                var approvals = await Task.WhenAll(ids.Select(id => WaitFor(() => host.FindActiveTurn(id)?.Items
                    .OfType<Janus.Ahp.Item.Approval>().FirstOrDefault(a => a.status.IsPending))));
                foreach (var id in ids)
                {
                    var worker = Assert.Single(host.Workers, w => w.SessionId == id);
                    Assert.NotEqual(Environment.ProcessId, worker.Pid);
                    children.Add(Process.GetProcessById(worker.Pid));
                }
                Assert.Equal(3, children.Select(p => p.Id).Distinct().Count());
                children[0].Kill(entireProcessTree: true);
                await WaitFor(() => host.FindSession(ids[0])?.Turns.FirstOrDefault(t => t.Status.IsFailed));
                Assert.False(host.ResolveApproval(ids[0], approvals[0].approvalId, true));
                Assert.NotNull(host.Workers.Single(w => w.SessionId == ids[0]).ExitCode);
                await using var reviewer = await LocalGateway.ConnectAsync(data, port, true);
                var target = host.Workers.Single(w => w.SessionId == ids[0]).WorkerId.ToString("N");
                var restart = Assert.IsType<RepairProposal>(reviewer.Client.ProposeRepair(ids[0], "restart-worker", target));
                var stale = Assert.IsType<RepairProposal>(reviewer.Client.ProposeRepair(ids[0], "restart-worker", target));
                Assert.Equal("stale", host.DecideRepair(restart.Id, true).Outcome);
                var checkedResult = reviewer.Client.DecideRepair(restart.Id, true);
                Assert.Equal("resolved", checkedResult.Outcome);
                Assert.True(checkedResult.Evidence!.Epoch > restart.Epoch);
                Assert.Equal("stale", reviewer.Client.DecideRepair(stale.Id, true).Outcome);
                Assert.Single(host.FindSession(ids[0])!.Turns);
                children.Add(Process.GetProcessById(host.Workers.Single(w => w.SessionId == ids[0]).Pid));
                foreach (var i in new[] { 1, 2 })
                {
                    Assert.True(host.ResolveApproval(ids[i], approvals[i].approvalId, false));
                    await WaitFor(() => host.FindSession(ids[i])?.Turns.FirstOrDefault(t => t.Status.IsCompleted));
                }
                Assert.True(host.TryStartTurn(ids[1], "again", out _));
                await WaitFor(() => host.FindActiveTurn(ids[1])?.Items.OfType<Janus.Ahp.Item.Approval>().FirstOrDefault());
                Assert.Equal(children[1].Id, host.Workers.Single(w => w.SessionId == ids[1]).Pid);
            }
            Assert.All(children, child => Assert.True(child.HasExited));
        }
        finally
        {
            foreach (var child in children) child.Dispose();
            Directory.Delete(data, true);
        }
    }

    [Fact]
    public async Task ConcurrentColdStartSharesIndependentGatewayAndOutlivesClients()
    {
        var (data, workspace, port) = NewEndpoint("cold-start");
        try
        {
            var clients = await Task.WhenAll(Enumerable.Range(0, 2)
                .Select(_ => Task.Run(() => HostEngines.ListenOrAttachAsync(true, data, port))));
            await using var first = clients[0];
            await using var second = clients[1];
            Assert.False(first.OwnsHost || second.OwnsHost);
            var owner = GatewayLease.Read(data)!;
            Assert.NotEqual(Environment.ProcessId, owner.Pid);
            Assert.True(owner.Scripted);
            Assert.Equal(port, owner.Port);
            await Assert.ThrowsAsync<InvalidOperationException>(() => HostEngines.ListenOrAttachAsync(true, data, FreePort()));
            await Assert.ThrowsAsync<InvalidOperationException>(() => HostEngines.ListenOrAttachAsync(false, data, port));
            var id = first.Client.CreateSession("shared", workspace);
            Assert.True(first.Client.TryStartTurn(id, "edit", out var error), error);
            await first.DisposeAsync();
            var approval = await WaitFor(() => second.Client.FindActiveTurn(id)?.Items
                .OfType<Janus.Ahp.Item.Approval>().FirstOrDefault(a => a.status.IsPending));
            await using (var editor = await AcpPipeFixture.AttachAsync(data, workspace, port))
            {
                await editor.RequestAsync("initialize", new { protocolVersion = 1 });
                await editor.RequestAsync("session/load", new { sessionId = id, cwd = workspace });
                Assert.Equal("shared", editor.Client.FindSession(id)!.Title);
            }
            await second.DisposeAsync();
            await using (var returning = await HostEngines.ListenOrAttachAsync(true, data, port))
            {
                Assert.True(returning.Client.ResolveApproval(id, approval.approvalId, true));
                var command = await WaitFor(() => returning.Client.FindActiveTurn(id)?.Items
                    .OfType<Janus.Ahp.Item.Approval>().FirstOrDefault(a => a.status.IsPending && a.approvalId != approval.approvalId));
                Assert.True(returning.Client.ResolveApproval(id, command.approvalId, true));
            }
            await WaitFor(() =>
            {
                using var input = File.Open(Path.Combine(data, "rollout.jsonl"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(input);
                return reader.ReadToEnd().Contains("TurnCompleted") ? id : null;
            });
            await using var reopened = await HostEngines.ListenOrAttachAsync(true, data, port);
            Assert.True(Assert.Single(reopened.Client.FindSession(id)!.Turns).Status.IsCompleted);
            Assert.Equal(owner, GatewayLease.Read(data));
        }
        finally
        {
            if (GatewayLease.Read(data) is { } info && info.Pid != Environment.ProcessId)
            {
                using var child = Process.GetProcessById(info.Pid);
                child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync();
            }
            Directory.Delete(data, true);
        }
    }

    [Fact]
    public async Task LegacyRolloutKeepsResourceAndConversationIdentitiesAcrossAttachLoadAndAppend()
    {
        var (data, workspace, port) = NewEndpoint("legacy");
        var path = Path.Combine(data, "rollout.jsonl");
        var ws = JsonSerializer.Serialize(workspace);
        var original = $$"""
            {"type":"ThreadCreated","threadId":"a","title":"Alpha","workspace":{{ws}},"mode":"coding"}
            {"type":"ThreadCreated","threadId":"b","title":"Beta","workspace":{{ws}},"mode":"coding"}
            {"type":"TurnStarted","threadId":"b","turnId":"b1","text":"unrelated"}
            {"type":"TurnCompleted","threadId":"b","turnId":"b1"}
            {"type":"TurnStarted","threadId":"a","turnId":"a1","text":"first"}
            {"type":"ItemUpserted","threadId":"a","turnId":"a1","itemKind":"AgentMessage","itemId":"reply","itemText":"one"}
            {"type":"StreamDelta","threadId":"a","turnId":"a1","itemKind":"AgentMessage","itemId":"reply","count":3,"itemText":" two"}
            {"type":"SubagentThreadCreated","threadId":"c","title":"Child","workspace":{{ws}},"mode":"coding","parent":{"parentThreadId":"a","parentTurnId":"a1","role":"worker"} }
            {"type":"TurnStarted","threadId":"c","turnId":"c1","text":"child-only"}
            {"type":"ItemUpserted","threadId":"c","turnId":"c1","itemKind":"FileChange","itemId":"edit","path":"test.txt","patch":"+test","status":"Applied"}
            {"type":"TurnCompleted","threadId":"c","turnId":"c1"}
            {"type":"TurnCompleted","threadId":"a","turnId":"a1"}
            """ + Environment.NewLine;
        File.WriteAllText(path, original);
        static ProviderResolution Providers() => ProviderResolution.Isolated(new Dictionary<string, string?>());
        await using (var owner = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port, providers: Providers))
        {
            await using var editor = await AcpPipeFixture.AttachAsync(data, workspace, port);
            var state = editor.Client.Snapshot;
            Assert.Equal("default", state.Id);
            Assert.Equal(3, state.Sessions.Length);
            Assert.DoesNotContain(state.Sessions, t => t.Id == state.Id);
            Assert.Equal("a", state.FocusedSessionId!.Value);
            var parent = editor.Client.FindSession("c")!.Parent!.Value;
            Assert.Equal(("a", "a1"), (parent.ParentSessionId, parent.ParentTurnId));
            var changes = Assert.Single(state.Changesets);
            Assert.Equal(("c", "c1"), (changes.SessionId, changes.TurnId));
            Assert.Equal(new[] { "UserMessage", "AgentMessage" }, ItemKinds(editor.Client.FindSession("a")!));
            Assert.True(editor.Client.SetSessionTitle("b", "Renamed", out var error), error);
            await editor.RequestAsync("initialize", new { protocolVersion = 1 });
            await editor.RequestAsync("session/load", new { sessionId = "a", cwd = workspace, mcpServers = Array.Empty<object>() });
            var replay = editor.TakeInbox(m => m["method"]?.GetValue<string>() == "session/update");
            Assert.All(replay, m => Assert.Equal("a", m["params"]!["sessionId"]!.GetValue<string>()));
            Assert.Contains(replay, m => m.ToJsonString().Contains("one two"));
            Assert.DoesNotContain(replay, m => m.ToJsonString().Contains("unrelated") || m.ToJsonString().Contains("child-only"));
            var prompt = await editor.PromptUntilDoneAsync("a", [new { type = "text", text = "edit readme" }]);
            Assert.Equal("end_turn", prompt.Result["stopReason"]!.GetValue<string>());
        }
        var appended = File.ReadAllText(path);
        Assert.StartsWith(original, appended);
        Assert.Contains("\"threadId\":\"a\"", appended[original.Length..]);
        await using var restarted = new JanusHost(data, new ScriptedTurnEngine(), Providers);
        Assert.Equal("Renamed", restarted.FindSession("b")!.Title);
        Assert.Single(restarted.FindSession("b")!.Turns);
        Assert.Single(restarted.FindSession("c")!.Turns);
        var turns = restarted.FindSession("a")!.Turns;
        Assert.Equal(2, turns.Length);
        Assert.Equal("a1", turns[0].Id);
        Assert.True(turns[1].Status.IsCompleted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FakeAttachmentRequiresConfirmedScriptedHost(bool fake)
    {
        var (data, _, port) = NewEndpoint("janus-fake-attach");
        await using var host = await LocalAhp.ListenAsync(data, HostEngines.Create(fake), port);
        if (!fake)
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => HostEngines.ListenOrAttachAsync(true, data, port));
            Assert.Contains("scripted mode", ex.Message);
            Assert.Empty(host.Client.Snapshot.Sessions);
            return;
        }
        await using var client = await HostEngines.ListenOrAttachAsync(true, data, port);
        Assert.False(client.OwnsHost);
    }

    [Fact]
    public async Task UnconfiguredCoWorkFailsBeforeAnyFileChange()
    {
        var (data, workspace, _) = NewEndpoint("janus-no-model");
        var readme = Path.Combine(workspace, "README.md");
        File.WriteAllText(readme, "existing");
        await using var host = new JanusHost(data, HostEngines.Create(false),
            () => ProviderResolution.Isolated(new Dictionary<string, string?>()));
        var id = host.CreateSession("No model", workspace, "cowork");
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.SnapshotChanged += (_, _) =>
        {
            if (host.FindSession(id)!.Turns.Any(t => t.Status == Janus.Ahp.TurnStatus.Failed)) done.TrySetResult();
        };
        Assert.True(host.TryStartTurn(id, "How are you?", out var error), error);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var turn = Assert.Single(host.FindSession(id)!.Turns);
        Assert.Contains("No model configured", turn.Error!.Value);
        Assert.DoesNotContain(turn.Items, item => item is Janus.Ahp.Item.Approval or Janus.Ahp.Item.FileChange);
        Assert.Equal("existing", File.ReadAllText(readme));
    }

    [Fact]
    public async Task AttachToExistingHostSharesSessionItemsAndEndsTurn()
    {
        var (data, workspace, port) = NewEndpoint("acp-attach");
        await using var hostSide = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port);
        using var observer = hostSide.Host!.Subscribe();
        await using var fixture = await AcpPipeFixture.AttachAsync(data, workspace, port);

        Assert.False(fixture.OwnsHost);
        Assert.NotSame(hostSide.Client, fixture.Client);

        await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
        var created = await fixture.RequestAsync("session/new", new
        {
            cwd = workspace,
            mcpServers = Array.Empty<object>()
        });
        var sessionId = created["sessionId"]!.GetValue<string>();
        Assert.Equal("coding", created["modes"]!["currentModeId"]!.GetValue<string>());

        var prompt = await fixture.PromptUntilDoneAsync(sessionId, [new { type = "text", text = "edit readme" }]);
        Assert.Equal("end_turn", prompt.Result["stopReason"]!.GetValue<string>());
        Assert.True(prompt.Permissions >= 1);

        var hostSession = await WaitFor(() => hostSide.Client.FindSession(sessionId));
        var observerSession = await WaitFor(() => observer.FindSession(sessionId));
        Assert.Equal(hostSession.Id, observerSession.Id);
        Assert.Equal(workspace, observerSession.Workspace);
        Assert.Equal(ItemKinds(hostSession), ItemKinds(observerSession));
        Assert.Contains("UserMessage", ItemKinds(observerSession));
        Assert.Contains("janus-0.1", File.ReadAllText(Path.Combine(workspace, "README.md")));
        Assert.True(File.Exists(Path.Combine(data, "rollout.jsonl")));
        Assert.False(Directory.Exists(Path.Combine(data, "acp")));
    }

    [Fact]
    public async Task AttachCancelReturnsCancelled()
    {
        var (data, workspace, port) = NewEndpoint("acp-attach-cancel");
        await using var hostSide = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port);
        using var observer = hostSide.Host!.Subscribe();
        await using var fixture = await AcpPipeFixture.AttachAsync(data, workspace, port);

        await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
        var created = await fixture.RequestAsync("session/new", new
        {
            cwd = workspace,
            mcpServers = Array.Empty<object>()
        });
        var sessionId = created["sessionId"]!.GetValue<string>();
        var promptTask = fixture.RequestAsync("session/prompt", new
        {
            sessionId,
            prompt = new object[] { new { type = "text", text = "edit readme" } }
        });

        await fixture.WaitForAsync(message =>
            message["method"]?.GetValue<string>() == "session/request_permission");
        await fixture.NotifyAsync("session/cancel", new { sessionId });
        var prompt = await promptTask;
        Assert.Equal("cancelled", prompt["stopReason"]!.GetValue<string>());
        await WaitFor(() => observer.FindSession(sessionId)?.Turns[0].Status.IsAborted == true ? observer : null);
    }

    private static IReadOnlyList<string> ItemKinds(Janus.Ahp.Session thread) =>
        thread.Turns.SelectMany(turn => turn.Items).Select(item => item.GetType().Name).ToList();

    private static (string Data, string Workspace, int Port) NewEndpoint(string label)
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-" + label + "-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        File.WriteAllText(Path.Combine(workspace, "README.md"), "hello" + Environment.NewLine);
        return (data, workspace, FreePort());
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task<T> WaitFor<T>(Func<T?> condition)
        where T : class
    {
        var start = DateTime.UtcNow;
        while (true)
        {
            var value = condition();
            if (value is not null)
            {
                return value;
            }

            if (DateTime.UtcNow - start > TimeSpan.FromSeconds(8))
            {
                throw new TimeoutException("Condition not met.");
            }

            await Task.Delay(30);
        }
    }
}
