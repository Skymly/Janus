using System.Runtime.CompilerServices;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Janus.Host;
using Janus.Runtime;

namespace Janus.Host.Tests;

public class SessionExecutionTests
{
    [Fact]
    public async Task ReplacementRejectsRetiredMessagesAndEscalatesUnresponsiveCancellation()
    {
        var root = Directory.CreateTempSubdirectory("janus-fencing-");
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        try
        {
            var engine = new CompositeTurnEngine(new ScriptedTurnEngine())
                { IsScripted = true, IsolateSessions = true, WorkerExecutable = "Janus.Worker.Fixture" };
            await using var gateway = await LocalAhp.ListenAsync(root.FullName, engine, port);
            var host = gateway.Host!;
            var id = host.CreateSession("fence", root.CreateSubdirectory("work").FullName);
            for (var round = 0; round < 2; round++)
            {
                Assert.True(host.TryStartTurn(id, "start", out _));
                await McpPhase1Files.WaitFor(() => host.FindActiveTurn(id)?.Items.OfType<Janus.Ahp.Item.AgentMessage>().Any() == true);
                using var child = Process.GetProcessById(host.Workers.Single().Pid);
                Assert.Empty(host.FindActiveTurn(id)!.Items.OfType<Janus.Ahp.Item.Approval>());
                Assert.False(host.ResolveApproval(id, "old", true));
                Assert.True(host.Interrupt(id, out _));
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(7));
                Assert.NotEqual(4, child.ExitCode);
                await McpPhase1Files.WaitFor(() => !host.IsTurnActive(id));
                Assert.Contains("cancel-timeout", host.GetDiagnostics(id, "current-worker").Facts);
            }
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task ConcurrentClientsCanSettleAnApprovalOnlyOnce()
    {
        var root = Directory.CreateTempSubdirectory("janus-decision-");
        try
        {
            await using var host = new JanusHost(root.FullName, new ScriptedTurnEngine());
            using var first = host.Subscribe();
            using var second = host.Subscribe();
            var id = host.CreateSession("choices", root.CreateSubdirectory("work").FullName);
            var ready = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            host.SnapshotChanged += (_, _) =>
            {
                if (host.FindActiveTurn(id)?.Items.OfType<Janus.Ahp.Item.Approval>().FirstOrDefault() is { } item)
                    ready.TrySetResult(item.approvalId);
            };
            Assert.True(host.TryStartTurn(id, "edit", out _));
            var approval = await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var decisions = await Task.WhenAll(Task.Run(() => first.ResolveApproval(id, approval, false)),
                Task.Run(() => second.ResolveApproval(id, approval, false)));
            Assert.Single(decisions, won => won);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task EngineCannotCompleteAnotherLiveSessionByChangingEventIdentity()
    {
        var root = Directory.CreateTempSubdirectory("janus-identity-");
        try
        {
            var engine = new MisroutedEngine();
            await using var host = new JanusHost(root.FullName, engine);
            var work = root.CreateSubdirectory("work").FullName;
            var victim = host.CreateSession("victim", work);
            var other = host.CreateSession("other", work);
            Assert.True(host.TryStartTurn(victim, "wait", out _));
            Assert.True(host.TryStartTurn(other, "send", out _));
            await engine.Processed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(host.IsTurnActive(victim));
            Assert.True(host.Interrupt(victim, out _));
        }
        finally { root.Delete(true); }
    }

    private sealed class MisroutedEngine : ITurnEngine
    {
        private readonly TaskCompletionSource<TurnRequest> _victim = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Processed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async IAsyncEnumerable<RuntimeEvent> RunAsync(TurnRequest request, ApprovalGate approvals,
            SteerMailbox mailbox, [EnumeratorCancellation] CancellationToken token)
        {
            if (request.UserText == "wait")
            {
                _victim.SetResult(request);
                await Task.Delay(Timeout.Infinite, token);
            }
            var victim = await _victim.Task.WaitAsync(token);
            yield return new TurnCompletedEvent(victim.SessionId, victim.TurnId);
            Processed.TrySetResult();
            yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
        }
    }

    [Fact]
    public async Task BlockingEngineStartupDoesNotHoldGatewayOrPreventControlMessages()
    {
        var root = Directory.CreateTempSubdirectory("janus-blocked-");
        using var release = new ManualResetEventSlim();
        var engine = new BlockingEngine(release);
        try
        {
            await using var host = new JanusHost(root.FullName, engine);
            var workspace = root.CreateSubdirectory("work").FullName;
            var id = host.CreateSession("blocked", workspace);
            var start = Task.Run(() => host.TryStartTurn(id, "start", out _));
            try
            {
                await engine.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.True(await start.WaitAsync(TimeSpan.FromSeconds(2)));
                var other = host.CreateSession("other", workspace);
                Assert.NotEqual(id, other);
                Assert.True(host.Steer(id, "append", out _));
                Assert.True(host.Interrupt(id, out _));
            }
            finally { release.Set(); }
            await engine.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { root.Delete(true); }
    }

    private sealed class BlockingEngine(ManualResetEventSlim release) : ITurnEngine
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async IAsyncEnumerable<RuntimeEvent> RunAsync(TurnRequest request, ApprovalGate approvals,
            SteerMailbox mailbox, [EnumeratorCancellation] CancellationToken token)
        {
            Entered.TrySetResult();
            release.Wait(TimeSpan.FromSeconds(10));
            await using var registration = token.Register(() => Cancelled.TrySetResult());
            await Task.Delay(Timeout.Infinite, token);
            yield break;
        }
    }
}
