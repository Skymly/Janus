using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;

namespace Janus.Host.Tests;

public class HostPlanChangesetTests
{
    [Fact]
    public async Task ScriptedTurnLeavesPlanAndReadmeChangeset()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-plan-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);

        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateSession("Demo", workspace);
        Assert.True(host.TryStartTurn(threadId, "edit readme", out _));
        await WaitFor(() => HasApprovalKind(host, threadId, "Write"));
        Assert.True(host.ResolveApproval(threadId, FindApproval(host, threadId, "Write"), true));
        await WaitFor(() => HasApprovalKind(host, threadId, "RunCommand"));
        Assert.True(host.ResolveApproval(threadId, FindApproval(host, threadId, "RunCommand"), true));
        await WaitFor(() => host.FindActiveTurn(threadId) is null);

        var thread = host.FindSession(threadId)!;
        var plan = thread.Turns[0].Items.OfType<Item.Plan>().Single();
        Assert.Equal("Edit README", plan.title);
        Assert.Equal(2, plan.steps.Length);
        Assert.True(plan.steps.Last().Status.IsCompleted);

        var changeset = Assert.Single(host.Snapshot.Changesets);
        Assert.Equal(threadId, changeset.SessionId);
        Assert.Equal("README.md", changeset.Files[0].Path);
        Assert.True(changeset.Files[0].Status.IsApplied);
    }

    [Fact]
    public async Task RolloutReplayKeepsPlanStepsAndChangesetFiles()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-plan-rollout-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        string threadId;

        await using (var host = new JanusHost(data, new ScriptedTurnEngine()))
        {
            threadId = host.CreateSession("Demo", workspace);
            Assert.True(host.TryStartTurn(threadId, "edit readme", out _));
            await WaitFor(() => HasApprovalKind(host, threadId, "Write"));
            Assert.True(host.ResolveApproval(threadId, FindApproval(host, threadId, "Write"), true));
            await WaitFor(() => HasApprovalKind(host, threadId, "RunCommand"));
            Assert.True(host.ResolveApproval(threadId, FindApproval(host, threadId, "RunCommand"), true));
            await WaitFor(() => host.FindActiveTurn(threadId) is null);
        }

        await using var resumed = new JanusHost(data, new ScriptedTurnEngine());
        var thread = resumed.FindSession(threadId)!;
        var plan = thread.Turns[0].Items.OfType<Item.Plan>().Single();
        Assert.Equal("Edit README", plan.title);
        Assert.Equal("Completed", plan.steps[0].Status.ToString());
        Assert.Equal("Completed", plan.steps[1].Status.ToString());

        var changeset = Assert.Single(resumed.Snapshot.Changesets);
        Assert.Equal(threadId, changeset.SessionId);
        Assert.Contains(changeset.Files, file => file.Path == "README.md");
    }

    [Fact]
    public async Task SecondTurnStillBlockedWhileFirstIsActive()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-plan-busy-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateSession("Demo", workspace);
        Assert.True(host.TryStartTurn(threadId, "edit readme", out _));
        await WaitFor(() => HasApprovalKind(host, threadId, "Write"));
        Assert.False(host.TryStartTurn(threadId, "again", out var error));
        Assert.Contains("already", error, StringComparison.OrdinalIgnoreCase);
        Assert.False(host.ResolveApproval(threadId, "missing", true));
        Assert.Contains("missing", host.DiscardedApprovals);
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
