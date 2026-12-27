using System.Runtime.CompilerServices;

namespace Janus.Runtime.Tests;

internal static class LiveWriteProbe
{
    internal const string Original = "Janus workspace";

    internal static bool Allows(ApprovalRequestedEvent request) =>
        request.Kind == ApprovalKind.WriteFile &&
        request.Summary is "Write README.md (+1 -0)" or "Edit README.md (+1 -0)";

    internal static async Task RunAsync(ITurnEngine engine, TimeSpan timeout, string marker)
    {
        using var workspace = new TempWorkspace();
        var file = Path.Combine(workspace.FullName, "README.md");
        File.WriteAllText(file, Original + "\n");
        var request = new TurnRequest("t", "turn", workspace.FullName,
            $"Append the exact line {marker} to README.md using the write tool. Preserve existing lines and LF endings. Do not ask questions.",
            new CodingLiteMode()) { AllowedWritePaths = ["README.md"], HostManagesMcp = true };
        var approvals = new ApprovalGate();
        using var deadline = new CancellationTokenSource(timeout);
        var events = new List<RuntimeEvent>();
        await foreach (var ev in engine.RunAsync(request, approvals, new SteerMailbox(), deadline.Token))
        {
            events.Add(ev);
            if (ev is ApprovalRequestedEvent pending)
                Assert.True(approvals.TryResolve(pending.ApprovalId, Allows(pending)));
        }
        deadline.Token.ThrowIfCancellationRequested();
        Assert.IsType<TurnCompletedEvent>(events.Last());
        var id = Assert.Single(events.OfType<ApprovalRequestedEvent>()).ApprovalId;
        Assert.Contains(events, e => e is ApprovalResolvedEvent { Accepted: true } resolved && resolved.ApprovalId == id);
        var change = Assert.Single(events.OfType<FileChangeEvent>());
        Assert.Equal(FileChangeStatus.Applied, change.Status);
        Assert.Equal("README.md", change.Path);
        Assert.Equal(id + ":file", change.ItemId);
        Assert.Equal([Original, marker], File.ReadAllLines(file));
    }
}

public class LiveWriteProbeTests
{
    [Theory]
    [InlineData(ApprovalKind.WriteFile, "Write README.md (+1 -0)", true)]
    [InlineData(ApprovalKind.WriteFile, "Write other/README.md (+1 -0)", false)]
    [InlineData(ApprovalKind.WriteFile, "Write README.md (+1 -1)", false)]
    [InlineData(ApprovalKind.RunCommand, "Write README.md (+1 -0)", false)]
    public void OnlyReadmeAppendIsApproved(ApprovalKind kind, string summary, bool expected) =>
        Assert.Equal(expected, LiveWriteProbe.Allows(new("t","u","i","a",kind,summary)));

    [Fact]
    public async Task DeadlineCancelsAndDrainsEngine()
    {
        var engine = new ProbeEngine(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            LiveWriteProbe.RunAsync(engine, TimeSpan.FromMilliseconds(100), "marker"));
        Assert.True(engine.Stopped);
    }

    [Fact]
    public async Task VerifiedWriteRoundTrips() =>
        await LiveWriteProbe.RunAsync(new ProbeEngine(false), TimeSpan.FromSeconds(5), "marker");

    private sealed class ProbeEngine(bool stall) : ITurnEngine
    {
        internal bool Stopped;
        public async IAsyncEnumerable<RuntimeEvent> RunAsync(TurnRequest request, ApprovalGate approvals,
            SteerMailbox mailbox, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            try
            {
                if (stall) await Task.Delay(Timeout.Infinite, cancellationToken);
                var events = System.Threading.Channels.Channel.CreateUnbounded<RuntimeEvent>();
                using var tools = new WorkspaceTools(request, approvals, e => events.Writer.WriteAsync(e).AsTask(), cancellationToken);
                var write = tools.WriteFileAsync("README.md", LiveWriteProbe.Original + "\nmarker\n");
                while (!write.IsCompleted)
                {
                    var ready = events.Reader.WaitToReadAsync(cancellationToken).AsTask();
                    if (await Task.WhenAny(ready, write) == write) break;
                    yield return await events.Reader.ReadAsync(cancellationToken);
                }
                await write;
                while (events.Reader.TryRead(out var e)) yield return e;
                yield return new TurnCompletedEvent("t", "turn");
            }
            finally { Stopped = true; }
        }
    }
}
