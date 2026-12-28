using System.Text.Json;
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
            threadId = host.CreateSession("Demo", workspace);
            Assert.True(host.TryStartTurn(threadId, "edit readme", out _));
            await WaitFor(() => HasApprovalKind(host, threadId, "Write"));
            Assert.True(host.ResolveApproval(threadId, FindApproval(host, threadId, "Write"), true));
            await WaitFor(() => HasApprovalKind(host, threadId, "RunCommand"));
            Assert.True(host.ResolveApproval(threadId, FindApproval(host, threadId, "RunCommand"), true));
            await WaitFor(() => host.FindActiveTurn(threadId) is null);
        }

        await using var resumed = new JanusHost(data, new ScriptedTurnEngine());
        var thread = resumed.FindSession(threadId);
        Assert.NotNull(thread);
        Assert.NotNull(thread.CreatedAtUtcOrNull);
        Assert.NotNull(thread.UpdatedAtUtcOrNull);
        Assert.True(thread.UpdatedAtUtcOrNull >= thread.CreatedAtUtcOrNull);
        Assert.True(thread.Turns.Length >= 1);
        Assert.Equal(TurnStatus.Completed, thread.Turns[0].Status);
        var build = thread.Turns[0].JanusBuild?.Value;
        Assert.NotNull(build);
        Assert.Equal(JanusBuildInfo.Current, build);
        Assert.Equal(JanusProduct.Version, build.Version.Split('+')[0]);
        Assert.False(string.IsNullOrWhiteSpace(build.TargetFramework));
        Assert.True(thread.Turns[0].Items.Length >= 3);
        Assert.True(thread.Turns[0].Items[0].IsUserMessage);
    }

    [Fact]
    public void ForkAndWireSnapshotPreserveEachTurnsOriginalHostBuild()
    {
        using var log = new StringReader("""
            {"type":"ThreadCreated","threadId":"t","title":"Demo","workspace":"ws","mode":"coding"}
            {"type":"TurnStarted","threadId":"t","turnId":"a","text":"legacy"}
            {"type":"TurnCompleted","threadId":"t","turnId":"a"}
            {"type":"TurnStarted","threadId":"t","turnId":"b","text":"again","intent":"continue","janusBuild":{"version":"0.9.0","configuration":"Release","commit":"1234567890abcdef","branch":"stable"}}
            {"type":"TurnCompleted","threadId":"t","turnId":"b"}
            {"type":"ThreadForked","threadId":"fork","sourceThreadId":"t","turnId":"b"}
            {"type":"TurnStarted","threadId":"fork","turnId":"c","text":"more","janusBuild":{"version":"1.1.0","configuration":"Debug","commit":"abcdef1234","branch":"main"}}
            {"type":"TurnAborted","threadId":"fork","turnId":"c"}
            """);
        var replayed = HostResume.ReplayStamped(RolloutStore.Decode(log, strict: true));
        var json = JsonSerializer.Serialize(AhpSnapshot.Write(replayed), AhpJson.Options);
        var restored = AhpSnapshot.Read(JsonSerializer.Deserialize<Codec.SessionDto>(json, AhpJson.Options)!);
        var turns = restored.TrySessionOrNull("fork")!.Turns;

        Assert.Null(turns[0].JanusBuild);
        Assert.Equal("continue", GoalProgress.intent(turns[1]));
        Assert.Equal(new JanusBuild("0.9.0", "Release", "1234567890abcdef", "stable", null), turns[1].JanusBuild?.Value);
        Assert.Equal("abcdef1234", turns[2].JanusBuild?.Value.Commit);
        Assert.True(turns[2].Status.IsAborted);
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
        Assert.NotNull(host.FindSession("t1"));
        Assert.NotNull(host.FindSession("t2"));
        Assert.Equal("Keep", host.FindSession("t2")!.Title);
    }

    [Fact]
    public async Task LateApprovalIsDiscarded()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-late-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);

        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateSession("Demo", workspace);
        Assert.True(host.TryStartTurn(threadId, "edit readme", out _));
        await WaitFor(() => HasApprovalKind(host, threadId, "Write"));
        var approvalId = FindApproval(host, threadId, "Write");
        Assert.True(host.ResolveApproval(threadId, approvalId, true));
        await WaitFor(() => HasApprovalKind(host, threadId, "RunCommand"));
        Assert.True(host.ResolveApproval(threadId, FindApproval(host, threadId, "RunCommand"), true));
        await WaitFor(() => host.FindActiveTurn(threadId) is null);

        var beforeCount = host.FindSession(threadId)!.Turns[0].Items.Length;
        Assert.False(host.ResolveApproval(threadId, approvalId, true));
        Assert.Contains(approvalId, host.DiscardedApprovals);
        Assert.Equal(beforeCount, host.FindSession(threadId)!.Turns[0].Items.Length);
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
