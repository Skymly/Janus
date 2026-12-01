using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;

namespace Janus.Host.Tests;

public class HostRolloutTests
{
    [Fact]
    public async Task ResumeReplaysItemsInOrder()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        string threadId;

        await using (var host = new JanusHost(data, new ScriptedTurnEngine()))
        {
            threadId = host.CreateThread("Demo", workspace);
            Assert.True(host.TryStartTurn(threadId, "edit readme", out _));
            await WaitFor(() => HasApprovalKind(host, threadId, "Write"));
            Assert.True(host.ResolveApproval(threadId, FindApproval(host, threadId, "Write"), true));
            await WaitFor(() => HasApprovalKind(host, threadId, "RunCommand"));
            Assert.True(host.ResolveApproval(threadId, FindApproval(host, threadId, "RunCommand"), true));
            await WaitFor(() => host.FindActiveTurn(threadId) is null);
        }

        await using var resumed = new JanusHost(data, new ScriptedTurnEngine());
        var thread = resumed.FindThread(threadId);
        Assert.NotNull(thread);
        Assert.NotNull(thread.CreatedAtUtcOrNull);
        Assert.NotNull(thread.UpdatedAtUtcOrNull);
        Assert.True(thread.UpdatedAtUtcOrNull >= thread.CreatedAtUtcOrNull);
        Assert.True(thread.Turns.Length >= 1);
        Assert.Equal(TurnStatus.Completed, thread.Turns[0].Status);
        Assert.True(thread.Turns[0].Items.Length >= 3);
        Assert.True(thread.Turns[0].Items[0].IsUserMessage);
    }

    [Fact]
    public async Task ResumeSkipsUnknownAndCorruptRolloutLines()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-rollout-skip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        await File.WriteAllTextAsync(
            Path.Combine(data, "rollout.jsonl"),
            string.Join(Environment.NewLine,
            [
                """{"type":"ThreadCreated","threadId":"t1","title":"Demo","workspace":"ws","mode":"coding"}""",
                """not json""",
                """{"type":"NotARealAction","threadId":"t1"}""",
                """{"type":"ThreadCreated","threadId":"t2","title":"Keep","workspace":"ws","mode":"coding"}"""
            ]) + Environment.NewLine);

        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        Assert.NotNull(host.FindThread("t1"));
        Assert.NotNull(host.FindThread("t2"));
        Assert.Equal("Keep", host.FindThread("t2")!.Title);
    }

    [Fact]
    public async Task LateApprovalIsDiscarded()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-late-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);

        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateThread("Demo", workspace);
        Assert.True(host.TryStartTurn(threadId, "edit readme", out _));
        await WaitFor(() => HasApprovalKind(host, threadId, "Write"));
        var approvalId = FindApproval(host, threadId, "Write");
        Assert.True(host.ResolveApproval(threadId, approvalId, true));
        await WaitFor(() => HasApprovalKind(host, threadId, "RunCommand"));
        Assert.True(host.ResolveApproval(threadId, FindApproval(host, threadId, "RunCommand"), true));
        await WaitFor(() => host.FindActiveTurn(threadId) is null);

        var beforeCount = host.FindThread(threadId)!.Turns[0].Items.Length;
        Assert.False(host.ResolveApproval(threadId, approvalId, true));
        Assert.Contains(approvalId, host.DiscardedApprovals);
        Assert.Equal(beforeCount, host.FindThread(threadId)!.Turns[0].Items.Length);
    }

    private static string FindApproval(JanusHost host, string threadId, string kindPart)
    {
        var turn = host.FindActiveTurn(threadId) ?? throw new InvalidOperationException("No active turn.");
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

    private static bool HasApprovalKind(JanusHost host, string threadId, string kindPart)
    {
        var turn = host.FindActiveTurn(threadId);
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
