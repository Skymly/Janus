using Microsoft.Extensions.AI;
using Janus.Runtime;

namespace Janus.Runtime.Tests;

public class ModelContextTests
{
    [Fact]
    public void PrefixMapsUserAndAgentWithoutKindStrings()
    {
        var request = Request(
            HistoryItem.User("turn1", "remember janus-0.10"),
            HistoryItem.Agent("turn1", "ok"));
        var messages = ModelContext.PrefixMessages(request);
        Assert.Equal(2, messages.Count);
        Assert.Equal(ChatRole.User, messages[0].Role);
        Assert.Equal("remember janus-0.10", messages[0].Text);
        Assert.Equal(ChatRole.Assistant, messages[1].Role);
        Assert.Equal("ok", messages[1].Text);
    }

    [Fact]
    public void PrefixStartsAtLastCompactionSummary()
    {
        var request = Request(
            HistoryItem.User("turn1", "old"),
            HistoryItem.Compaction("turn1", "kept summary", "turn1"),
            HistoryItem.User("turn2", "after compact"),
            HistoryItem.Agent("turn2", "ack"));
        var messages = ModelContext.PrefixMessages(request);
        Assert.Equal(["kept summary", "after compact", "ack"], messages.Select(m => m.Text).ToArray());
        Assert.Equal(ChatRole.Assistant, messages[0].Role);
    }

    [Fact]
    public void ToolEvidenceIsLabeledAndNeverReplayedAsUserInstructions()
    {
        var request = Request(
            HistoryItem.Command("turn1", "git status out"),
            HistoryItem.FileChange("turn1", "README.md patch"),
            HistoryItem.ToolCall("turn1", "echo hi"),
            HistoryItem.Plan("turn1", "Do the work"));
        var messages = ModelContext.PrefixMessages(request);
        Assert.Equal(
            [
                "CommandExecution: git status out",
                "FileChange: README.md patch",
                "ToolCall: echo hi",
                "Plan: Do the work"
            ],
            messages.Select(m => m.Text).ToArray());
        Assert.All(messages, m => Assert.Equal(ChatRole.Assistant, m.Role));
    }

    [Fact]
    public void SummaryAndFallbackExcludeReasoningAndKeepBoundedDialogue()
    {
        var request = Request(
            HistoryItem.User("one", "draw pelican"),
            HistoryItem.Reasoning("one", "PRIVATE" + new string('r', 240_000)),
            HistoryItem.Agent("one", "decision " + new string('a', 100_000) + " final.svg"),
            HistoryItem.User("two", "keep the sky"),
            HistoryItem.Plan("two", "still blocked on rendering"));
        Assert.True(ModelContext.ShouldAttemptModelSummary(request, CompactSettings.Default));
        var (fallback, _) = ModelContext.Build(request, compact: CompactSettings.Default);
        foreach (var messages in new[] { fallback, ModelContext.SummarizeRequest(request) })
        {
            var body = string.Join(" ", messages.Select(m => m.Text));
            Assert.DoesNotContain("PRIVATE", body);
            Assert.Contains("final.svg", body);
            Assert.Contains("draw pelican", body);
            Assert.Contains("keep the sky", body);
            Assert.Contains("still blocked", body);
            Assert.True(body.Length < 33_000);
        }
    }

    [Fact]
    public void BuildDoesNotPutCurrentPromptInPrior()
    {
        var request = Request(HistoryItem.User("turn1", "earlier"));
        var (messages, compaction) = ModelContext.Build(request);
        Assert.Null(compaction);
        Assert.Equal("earlier", messages[0].Text);
        Assert.Equal("next", messages[^1].Text);
    }

    [Fact]
    public void InjectedSummaryShortCircuitsModelSummarize()
    {
        var compact = new CompactSettings(10, "injected");
        var request = Request(
            HistoryItem.User("turn1", new string('x', 40)),
            HistoryItem.Agent("turn1", "ok"));
        Assert.False(ModelContext.ShouldAttemptModelSummary(request, compact));
        var (messages, compaction) = ModelContext.Build(request, compact: compact);
        Assert.Equal("injected", compaction!.Summary);
        Assert.Equal("turn1", compaction.CompactedThroughTurnId);
        Assert.Equal("injected", messages[0].Text);
        Assert.Equal("next", messages[^1].Text);
    }

    [Fact]
    public void CompactionThroughUsesCompactedThroughTurnId()
    {
        var compact = new CompactSettings(10, "injected");
        var request = Request(HistoryItem.Compaction("turn2", new string('x', 40), "turn1"));
        var (_, compaction) = ModelContext.Build(request, compact: compact);
        Assert.Equal("turn1", compaction!.CompactedThroughTurnId);
    }

    [Fact]
    public void ForceCompactIgnoresCharThreshold()
    {
        var compact = new CompactSettings(32000, "forced-summary");
        var history = new HistoryItem[] { HistoryItem.User("turn1", "hi"), HistoryItem.Agent("turn1", "ok") };
        var request = new TurnRequest("t1", "turn9", Path.GetTempPath(), "next", new CodingLiteMode(), history, true);
        Assert.False(ModelContext.ShouldAttemptModelSummary(request, compact));
        var (messages, compaction) = ModelContext.Build(request, compact: compact);
        Assert.Equal("forced-summary", compaction!.Summary);
        Assert.Equal("forced-summary", messages[0].Text);
        Assert.Equal("next", messages[^1].Text);
    }

    [Fact]
    public void ForceCompactWithoutInjectedSummaryDoesNotStubCompaction()
    {
        var compact = new CompactSettings(32000, null);
        var history = new HistoryItem[] { HistoryItem.User("turn1", "hi"), HistoryItem.Agent("turn1", "ok") };
        var request = new TurnRequest("t1", "turn9", Path.GetTempPath(), "Compact", new CodingLiteMode(), history, true);
        Assert.True(ModelContext.ShouldAttemptModelSummary(request, compact));
        var (messages, compaction) = ModelContext.Build(request, compact: compact);
        Assert.Null(compaction);
        Assert.DoesNotContain(messages, m => m.Text == "Compacted.");
        Assert.Equal("Compact", messages[^1].Text);
    }

    [Fact]
    public void CompactionCarriesDurableTurnState()
    {
        var request = Request(
            HistoryItem.User("turn1", "old target"),
            HistoryItem.Agent("turn1", "old response")) with
        {
            ForceCompact = true,
            ContextRetention = new TurnContextRetention(
                "ship the fix",
                ["also update the regression test"],
                ["never write outside the workspace"],
                "Task Board: verify; Checks: pending",
                "turn1")
        };

        var (messages, compaction) = ModelContext.Build(
            request,
            "short summary",
            new CompactSettings(32000, null));

        Assert.NotNull(compaction);
        var summary = messages[0].Text;
        Assert.Contains("short summary", summary);
        Assert.Contains("ship the fix", summary);
        Assert.Contains("also update the regression test", summary);
        Assert.Contains("never write outside the workspace", summary);
        Assert.Contains("Task Board: verify", summary);
        Assert.Contains("turn1", summary);
    }

    private static TurnRequest Request(params HistoryItem[] history) =>
        new("t1", "turn9", Path.GetTempPath(), "next", new CodingLiteMode(), history);
}
