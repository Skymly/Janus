using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;
using AhpAction = Janus.Ahp.Action;

namespace Janus.Host.Tests;

public class ActionMapperTests
{
    [Fact]
    public void CommandStatusMapsFromEnumNotString()
    {
        var action = ActionMapper.FromEvent(new CommandExecutionEvent(
            "t", "u", "i", "git diff", CommandExecutionStatus.Completed, "+ line"));
        var upserted = Assert.IsType<AhpAction.ItemUpserted>(action);
        var item = Assert.IsType<Item.CommandExecution>(upserted.item);
        Assert.True(item.status.IsCompleted);
        Assert.Equal("git diff", item.command);
        Assert.Equal("+ line", item.output);
    }

    [Fact]
    public void FileStatusMapsFromEnumNotString()
    {
        var action = ActionMapper.FromEvent(new FileChangeEvent(
            "t", "u", "i", "README.md", "+ janus", Janus.Runtime.FileChangeStatus.Applied));
        var upserted = Assert.IsType<AhpAction.ItemUpserted>(action);
        var item = Assert.IsType<Item.FileChange>(upserted.item);
        Assert.True(item.status.IsApplied);
    }

    [Fact]
    public void ToolCallStatusMapsFromEnumNotString()
    {
        var action = ActionMapper.FromEvent(new ToolCallEvent(
            "t", "u", "i", "env", "echo", "hi", CommandExecutionStatus.Declined, ""));
        var upserted = Assert.IsType<AhpAction.ItemUpserted>(action);
        var item = Assert.IsType<Item.ToolCall>(upserted.item);
        Assert.True(item.status.IsDeclined);
        Assert.Equal("env", item.server);
        Assert.Equal("echo", item.name);
    }

    [Fact]
    public void PlanStepStatusMapsFromEnumNotString()
    {
        var action = ActionMapper.FromEvent(new PlanUpdatedEvent(
            "t",
            "u",
            "plan",
            "Edit README",
            [new PlanStepState("s1", "Write", Janus.Runtime.PlanStepStatus.InProgress), new PlanStepState("s2", "Diff", Janus.Runtime.PlanStepStatus.Pending)]));
        var upserted = Assert.IsType<AhpAction.ItemUpserted>(action);
        var item = Assert.IsType<Item.Plan>(upserted.item);
        Assert.True(item.steps[0].Status.IsInProgress);
        Assert.True(item.steps[1].Status.IsPending);
    }

    [Fact]
    public void TurnAbortedMapsInterrupted()
    {
        var action = ActionMapper.FromEvent(new TurnAbortedEvent("t", "u"));
        var aborted = Assert.IsType<AhpAction.TurnAborted>(action);
        Assert.Equal("t", aborted.sessionId);
        Assert.Equal("u", aborted.turnId);
        Assert.Equal("interrupted", aborted.error);
    }

    [Fact]
    public void CompactionStillMaps()
    {
        var action = ActionMapper.FromEvent(new CompactionEvent("t", "u", "c", "summary", "turn1"));
        var upserted = Assert.IsType<AhpAction.ItemUpserted>(action);
        var item = Assert.IsType<Item.Compaction>(upserted.item);
        Assert.Equal("summary", item.summary);
        Assert.Equal("turn1", item.compactedThroughTurnId);
    }
}