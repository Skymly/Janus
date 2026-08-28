using Microsoft.Extensions.AI;
using Janus.Runtime;

namespace Janus.Runtime.Tests;

public class ModelContextTests
{
    private static readonly SemaphoreSlim EnvLock = new(1, 1);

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
    public void CommandFileToolAndPlanMapAsLabeledUserMessages()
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
        Assert.All(messages, m => Assert.Equal(ChatRole.User, m.Role));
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
    public async Task InjectedSummaryShortCircuitsModelSummarize()
    {
        await EnvLock.WaitAsync();
        var oldChars = Environment.GetEnvironmentVariable("JANUS_COMPACT_CHARS");
        var oldSummary = Environment.GetEnvironmentVariable("JANUS_COMPACT_SUMMARY");
        Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", "10");
        Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", "injected");
        try
        {
            var request = Request(
                HistoryItem.User("turn1", new string('x', 40)),
                HistoryItem.Agent("turn1", "ok"));
            Assert.False(ModelContext.ShouldAttemptModelSummary(request));
            var (messages, compaction) = ModelContext.Build(request);
            Assert.Equal("injected", compaction!.Summary);
            Assert.Equal("turn1", compaction.CompactedThroughTurnId);
            Assert.Equal("injected", messages[0].Text);
            Assert.Equal("next", messages[^1].Text);
        }
        finally
        {
            Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", oldChars);
            Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", oldSummary);
            EnvLock.Release();
        }
    }

    [Fact]
    public async Task CompactionThroughUsesCompactedThroughTurnId()
    {
        await EnvLock.WaitAsync();
        var oldChars = Environment.GetEnvironmentVariable("JANUS_COMPACT_CHARS");
        var oldSummary = Environment.GetEnvironmentVariable("JANUS_COMPACT_SUMMARY");
        Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", "10");
        Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", "injected");
        try
        {
            var request = Request(HistoryItem.Compaction("turn2", new string('x', 40), "turn1"));
            var (_, compaction) = ModelContext.Build(request);
            Assert.Equal("turn1", compaction!.CompactedThroughTurnId);
        }
        finally
        {
            Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", oldChars);
            Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", oldSummary);
            EnvLock.Release();
        }
    }

    [Fact]
    public async Task ForceCompactIgnoresCharThreshold()
    {
        await EnvLock.WaitAsync();
        var oldChars = Environment.GetEnvironmentVariable("JANUS_COMPACT_CHARS");
        var oldSummary = Environment.GetEnvironmentVariable("JANUS_COMPACT_SUMMARY");
        Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", "32000");
        Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", "forced-summary");
        try
        {
            var history = new HistoryItem[] { HistoryItem.User("turn1", "hi"), HistoryItem.Agent("turn1", "ok") };
            var request = new TurnRequest("t1", "turn9", Path.GetTempPath(), "next", new CodingLiteMode(), history, true);
            Assert.False(ModelContext.ShouldAttemptModelSummary(request));
            var (messages, compaction) = ModelContext.Build(request);
            Assert.Equal("forced-summary", compaction!.Summary);
            Assert.Equal("forced-summary", messages[0].Text);
            Assert.Equal("next", messages[^1].Text);
        }
        finally
        {
            Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", oldChars);
            Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", oldSummary);
            EnvLock.Release();
        }
    }

    private static TurnRequest Request(params HistoryItem[] history) =>
        new("t1", "turn9", Path.GetTempPath(), "next", new CodingLiteMode(), history);
}