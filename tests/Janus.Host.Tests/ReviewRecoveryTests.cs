using Janus.Ahp;
using Janus.Runtime;
using A = Janus.Ahp.Action;

namespace Janus.Host.Tests;

public class ReviewRecoveryTests
{
    [Fact]
    public void DetachedBuildDoesNotReportCommitAsBranch()
    {
        Assert.Equal("detached HEAD", JanusBuildInfo.BranchName("ab12345","ab12345"));
        Assert.Equal("main", JanusBuildInfo.BranchName("main","ab12345"));
    }

    [Fact]
    public void CompletedHistoryExcludesRealApprovalPayloads()
    {
        var state = HostResume.Replay([
            A.NewSessionCreated("t","demo","ws","coding"),
            ActionMapper.StartTurn("t","u","before"),
            A.NewItemUpserted("t","u",Item.NewApproval("a","a","WriteFile","approval-only-marker",ApprovalStatus.Pending)),
            A.NewItemUpserted("t","u",Item.NewAgentMessage("m","after")),
            A.NewTurnCompleted("t","u")]);
        var history = SessionHistory.FromCompleted(Assert.Single(state.Sessions));
        var (messages,summary) = ModelContext.Build(new TurnRequest("t","next","ws","next",new CodingLiteMode(),history),
            compact:new CompactSettings(10000,null));
        Assert.Null(summary);
        Assert.Equal(["before","after","next"],messages.Select(m=>m.Text));
        Assert.DoesNotContain(history,h=>h.ToString()!.Contains("approval-only-marker"));
    }

    [Theory]
    [InlineData("old", "summary", false)]
    [InlineData("new", "Compacted 5 earlier messages in this Turn's model context.", true)]
    [InlineData("new", "Compacted 5 earlier messages in this Turn's model context. Protected messages still exceed the estimated input budget.", true)]
    public void SummaryKeepsCurrentInputAndTrimmingDoesNotEraseDialogue(string through, string text, bool keepOld)
    {
        var state = HostResume.Replay([
            A.NewSessionCreated("t", "test", "ws", "coding"),
            ActionMapper.StartTurn("t", "old", "old request"),
            A.NewTurnCompleted("t", "old"),
            ActionMapper.StartTurn("t", "new", "current request"),
            A.NewItemUpserted("t", "new", Item.NewCompaction("compaction", text, through)),
            A.NewTurnCompleted("t", "new")]);
        var prior = SessionHistory.FromCompleted(Assert.Single(state.Sessions));
        var messages = ModelContext.PrefixMessages(new TurnRequest("t", "next", "ws", "next", new CodingLiteMode(), prior));
        Assert.Equal("current request", messages.Last().Text);
        Assert.Equal(keepOld ? "old request" : "summary", messages.First().Text);
        Assert.Equal("next", TurnContextRetention.FromHistory("next", prior).OriginalTarget);
    }

    [Fact]
    public void ConsecutiveSummariesKeepOnlyTheLatestBoundaryAndAllNewerInputs()
    {
        var state = HostResume.Replay([
            A.NewSessionCreated("t", "test", "ws", "coding"),
            ActionMapper.StartTurn("t", "old", "covered"),
            A.NewTurnCompleted("t", "old"),
            ActionMapper.StartTurn("t", "later", "keep this"),
            A.NewTurnCompleted("t", "later"),
            ActionMapper.StartTurn("t", "new", "new request"),
            A.NewItemUpserted("t","new", Item.NewCompaction("first","obsolete","old")),
            A.NewItemUpserted("t","new", Item.NewUserMessage("steer","correction")),
            A.NewItemUpserted("t","new", Item.NewCompaction("second","latest","old")),
            A.NewTurnCompleted("t", "new")]);
        var prior = SessionHistory.FromCompleted(Assert.Single(state.Sessions));
        var messages = ModelContext.PrefixMessages(new TurnRequest("t", "next", "ws", "next", new CodingLiteMode(), prior));
        Assert.Equal(["latest","keep this","new request","correction"],messages.Select(m=>m.Text));
    }

    [Fact]
    public async Task RecoveredCommandIsUnknownAndRetainsOutputAfterTwoRestarts()
    {
        var root = Directory.CreateTempSubdirectory("janus-replay-");
        try
        {
            using (var log = new RolloutStore(Path.Combine(root.FullName, "rollout.jsonl")))
            {
                log.Append(A.NewSessionCreated("t", "test", root.FullName, "coding"));
                log.Append(ActionMapper.StartTurn("t", "u", "test"));
                log.Append(A.NewItemUpserted("t", "u", Item.NewCommandExecution("c", "echo", CommandStatus.Running, "partial")));
            }
            for (int i = 0; i < 2; i++)
            {
                await using var host = new JanusHost(root.FullName, new ScriptedTurnEngine());
                var turn = Assert.Single(host.FindSession("t")!.Turns);
                var command = Assert.Single(turn.Items.OfType<Item.CommandExecution>());
                Assert.Equal(CommandStatus.Unknown, command.status);
                Assert.Equal("partial", command.output);
                Assert.Equal(TurnStatus.Aborted, turn.Status);
            }
        }
        finally { root.Delete(true); }
    }
}
