using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;

namespace Janus.Host.Tests;

public class HostFanoutTests
{
    [Fact]
    public async Task StartTurnOnOneClientAppearsInTheOtherSnapshot()
    {
        var (host, workspace) = CreateHost("fanout-start");
        await using (host)
        {
            using var a = host.Subscribe();
            using var b = host.Subscribe();
            var threadId = a.CreateSession("Demo", workspace);

            Assert.True(a.TryStartTurn(threadId, "edit readme", out _));

            var turnA = a.FindActiveTurn(threadId);
            var turnB = b.FindActiveTurn(threadId);
            Assert.NotNull(turnA);
            Assert.NotNull(turnB);
            Assert.Equal(turnA.Id, turnB.Id);
            Assert.Equal(turnA.Id, b.FindSession(threadId)!.Turns[0].Id);
        }
    }

    [Fact]
    public async Task SecondApprovalOfTheSameItemIsDiscarded()
    {
        var (host, workspace) = CreateHost("fanout-approve");
        await using (host)
        {
            using var a = host.Subscribe();
            using var b = host.Subscribe();
            var threadId = a.CreateSession("Demo", workspace);
            Assert.True(a.TryStartTurn(threadId, "edit readme", out _));
            await WaitFor(() => HasApprovalKind(b, threadId, "Write"));

            var approvalId = FindApproval(b, threadId, "Write");
            Assert.True(b.ResolveApproval(threadId, approvalId, true));
            Assert.Equal(ApprovalStatus.Accepted, ApprovalItemStatus(b, threadId, approvalId));
            Assert.Equal(ApprovalStatus.Accepted, ApprovalItemStatus(a, threadId, approvalId));

            var beforeStatusA = ApprovalItemStatus(a, threadId, approvalId);
            var beforeStatusB = ApprovalItemStatus(b, threadId, approvalId);
            Assert.False(a.ResolveApproval(threadId, approvalId, true));
            Assert.Equal(beforeStatusA, ApprovalItemStatus(a, threadId, approvalId));
            Assert.Equal(beforeStatusB, ApprovalItemStatus(b, threadId, approvalId));
            Assert.Equal(ApprovalStatus.Accepted, beforeStatusA);
            Assert.Equal(ApprovalStatus.Accepted, beforeStatusB);
        }
    }

    [Fact]
    public async Task ConcurrentStartTurnOnSameSessionOneFails()
    {
        var (host, workspace) = CreateHost("fanout-race-start");
        await using (host)
        {
            using var a = host.Subscribe();
            using var b = host.Subscribe();
            var threadId = a.CreateSession("Demo", workspace);

            using var insideStart = new ManualResetEventSlim();
            System.Threading.Thread? contender = null;
            var overlap = false;
            // Hold the host gate inside the first start until the other client is actually
            // waiting for it. Two sequential attempts against an open approval are insufficient.
            host.ActionApplied += (_, action) =>
            {
                if (!action.IsTurnStartedWithIntent || insideStart.IsSet) return;
                insideStart.Set();
                overlap = SpinWait.SpinUntil(() =>
                    Volatile.Read(ref contender)?.ThreadState.HasFlag(System.Threading.ThreadState.WaitSleepJoin) == true,
                    TimeSpan.FromSeconds(10));
            };
            var startB = Task.Factory.StartNew(() =>
            {
                Assert.True(insideStart.Wait(TimeSpan.FromSeconds(10)));
                Volatile.Write(ref contender, System.Threading.Thread.CurrentThread);
                return (b.TryStartTurn(threadId, "from-b", out var error), error);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            var startA = Task.Run(() => (a.TryStartTurn(threadId, "from-a", out var error), error));

            var results = await Task.WhenAll(startA, startB);
            Assert.True(overlap, "The second client did not contend for the host gate.");
            Assert.Equal(1, results.Count(result => result.Item1));
            Assert.Equal(1, results.Count(result => !result.Item1));
            Assert.Contains("progress", results.Single(result => !result.Item1).Item2, StringComparison.OrdinalIgnoreCase);

            var turnA = a.FindActiveTurn(threadId);
            var turnB = b.FindActiveTurn(threadId);
            Assert.NotNull(turnA);
            Assert.NotNull(turnB);
            Assert.Equal(turnA.Id, turnB.Id);
            Assert.Equal(1, a.FindSession(threadId)!.Turns.Length);
            Assert.Equal(1, b.FindSession(threadId)!.Turns.Length);
        }
    }

    [Fact]
    public async Task StartTurnWhileInProgressFailsAndLateApprovalIsDiscarded()
    {
        var (host, workspace) = CreateHost("fanout-invariants");
        await using (host)
        {
            using var a = host.Subscribe();
            using var b = host.Subscribe();
            var threadId = a.CreateSession("Demo", workspace);
            Assert.True(a.TryStartTurn(threadId, "edit readme", out _));
            await WaitFor(() => HasApprovalKind(b, threadId, "Write"));

            Assert.False(b.TryStartTurn(threadId, "another turn", out var startError));
            Assert.Contains("progress", startError, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, a.FindSession(threadId)!.Turns.Length);
            Assert.Equal(1, b.FindSession(threadId)!.Turns.Length);

            var approvalId = FindApproval(b, threadId, "Write");
            Assert.True(a.Interrupt(threadId, out _));
            await WaitFor(() =>
            {
                var thread = b.FindSession(threadId);
                return thread is not null
                    && thread.Turns.Length == 1
                    && thread.Turns[0].Status.IsAborted;
            });

            var before = SnapshotItems(b.FindSession(threadId)!);
            Assert.False(a.ResolveApproval(threadId, approvalId, true));
            Assert.Equal(before, SnapshotItems(a.FindSession(threadId)!));
            Assert.Equal(before, SnapshotItems(b.FindSession(threadId)!));
            Assert.True(b.FindSession(threadId)!.Turns[0].Status.IsAborted);
            Assert.Null(b.FindActiveTurn(threadId));
        }
    }

    private static (JanusHost Host, string Workspace) CreateHost(string label)
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-" + label + "-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        return (new JanusHost(data, new ScriptedTurnEngine()), workspace);
    }

    private static string SnapshotItems(Janus.Ahp.Session thread) =>
        string.Join("|", thread.Turns.SelectMany(turn => turn.Items.Select(item => item.ToString())));

    private static ApprovalStatus ApprovalItemStatus(IAhpClient client, string threadId, string approvalId)
    {
        var thread = client.FindSession(threadId) ?? throw new InvalidOperationException("Thread missing.");
        foreach (var turn in thread.Turns)
        {
            foreach (var item in turn.Items)
            {
                var approval = Codec.tryApproval(item);
                if (approval != null)
                {
                    var (id, _, status) = approval.Value;
                    if (id == approvalId)
                    {
                        return status;
                    }
                }
            }
        }

        throw new InvalidOperationException("Approval not found: " + approvalId);
    }

    private static string FindApproval(IAhpClient client, string threadId, string kindPart)
    {
        var turn = client.FindActiveTurn(threadId) ?? throw new InvalidOperationException("No active turn.");
        foreach (var item in turn.Items)
        {
            var approval = Codec.tryApproval(item);
            if (approval != null)
            {
                var (approvalId, kind, _) = approval.Value;
                if (kind.Contains(kindPart, StringComparison.OrdinalIgnoreCase))
                {
                    return approvalId;
                }
            }
        }

        throw new InvalidOperationException("Approval not found: " + kindPart);
    }

    private static bool HasApprovalKind(IAhpClient client, string threadId, string kindPart)
    {
        var turn = client.FindActiveTurn(threadId);
        if (turn is null)
        {
            return false;
        }

        foreach (var item in turn.Items)
        {
            var approval = Codec.tryApproval(item);
            if (approval != null)
            {
                var (_, kind, _) = approval.Value;
                if (kind.Contains(kindPart, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        var start = DateTime.UtcNow;
        while (!condition())
        {
            if (DateTime.UtcNow - start > TimeSpan.FromSeconds(8))
            {
                throw new TimeoutException("Condition not met.");
            }

            await Task.Delay(30);
        }
    }
}

