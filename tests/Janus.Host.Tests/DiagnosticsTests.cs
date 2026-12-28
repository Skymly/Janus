using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Janus.Host;
using Janus.Runtime;

namespace Janus.Host.Tests;

public class DiagnosticsTests
{
    [Fact]
    public async Task RateLimitAndChildWaitAreScopedToIssuerAndOldReadersCannotInspectNewTurns()
    {
        var root = Directory.CreateTempSubdirectory("janus-rate-");
        try
        {
            var engine = new EvidenceEngine();
            await using var host = new JanusHost(root.FullName, engine);
            var id = host.CreateSession("private-marker", root.CreateSubdirectory("work").FullName);
            Assert.Contains("NoDefinition", host.GetDiagnostics(id, "mcp").Facts);
            Assert.True(host.TryStartTurn(id, "private-marker", out _));
            var reader = await engine.Reader.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Contains("WaitingChildren", reader("current-turn").Facts);
            Assert.Contains("HTTP_429", reader("provider").Facts);
            Assert.DoesNotContain("private-marker", JsonSerializer.Serialize(reader("recent-errors")));
            Assert.True(host.Interrupt(id, out _));
            await McpPhase1Files.WaitFor(() => !host.IsTurnActive(id));
            Assert.True(host.TryStartTurn(id, "again", out _));
            Assert.Equal("denied", reader("gateway").State);
        }
        finally { root.Delete(true); }
    }

    private sealed class EvidenceEngine : ITurnEngine
    {
        internal TaskCompletionSource<Func<string, DiagnosticSnapshot>> Reader { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async IAsyncEnumerable<RuntimeEvent> RunAsync(TurnRequest request, ApprovalGate approvals, SteerMailbox mailbox,
            [EnumeratorCancellation] CancellationToken token)
        {
            yield return new ModelAttemptEvent(request.SessionId, request.TurnId, 1, 1, "Retry",
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Category: "HTTP_429");
            yield return new ToolClaimedEvent(request.SessionId, request.TurnId, "wait", "builtin", "WaitSubagents", "private-marker");
            Reader.TrySetResult(request.Diagnostics!);
            await Task.Delay(Timeout.Infinite, token);
        }
    }

    [Theory]
    [InlineData("ask")]
    [InlineData("plan")]
    public async Task DiagnosticEvidenceDistinguishesModeAndMissingDataWithoutExecutingOrLeaking(string mode)
    {
        var root = Directory.CreateTempSubdirectory("janus-doctor-");
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        try
        {
            var work = root.CreateSubdirectory("work");
            var path = work.CreateSubdirectory(".janus/mcp");
            File.WriteAllText(Path.Combine(path.FullName, "private-marker.json"), """{"command":"never-start"}""");
            await using var gateway = await LocalAhp.ListenAsync(root.FullName, new ScriptedTurnEngine(), port);
            var id = gateway.Client.CreateSession("private-marker", work.FullName);
            Assert.True(gateway.Client.SetSessionWorkMode(id, mode, out _));
            await using var observer = await LocalGateway.ConnectAsync(root.FullName, port, true);
            var before = File.ReadAllBytes(Path.Combine(root.FullName, "rollout.jsonl"));
            var snapshot = observer.Client.GetDiagnostics(id, "mcp");
            Assert.Equal("observed", snapshot.State);
            Assert.Contains("ReadOnlyWorkMode", snapshot.Facts);
            Assert.DoesNotContain("private-marker", JsonSerializer.Serialize(snapshot));
            Assert.Equal("not-collected", observer.Client.GetDiagnostics(id, "current-worker").State);
            Assert.Equal("denied", observer.Client.GetDiagnostics(id, "grant-trust").State);
            Assert.Equal(before, File.ReadAllBytes(Path.Combine(root.FullName, "rollout.jsonl")));
        }
        finally { root.Delete(true); }
    }
}
