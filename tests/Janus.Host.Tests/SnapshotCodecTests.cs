using System.Text.Json;
using Janus.Ahp;
using Janus.Host;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using AhpAction = Janus.Ahp.Action;

namespace Janus.Host.Tests;

public class SnapshotCodecTests
{
    [Fact]
    public void SessionScopedGrantsAndMcpOverridesKeepLegacyWireNames()
    {
        var approval = Item.NewApproval("item", "approval", "WriteFile", "write", ApprovalStatus.SessionGrant);
        var row = Codec.toDto(AhpAction.NewItemUpserted("a", "turn", approval));
        Assert.Equal("ThreadGrant", row.Status);
        Assert.Equal("a", row.ThreadId);
        Assert.Equal(approval, Assert.IsType<AhpAction.ItemUpserted>(Codec.ofDto(row)).item);
        Assert.Equal("\"ThreadOverride\"", JsonSerializer.Serialize(McpDefinitionSource.SessionOverride, AhpJson.Options));
        Assert.Equal("\"DisabledForThread\"", JsonSerializer.Serialize(McpAvailability.DisabledForSession, AhpJson.Options));
        Assert.Equal(McpAvailability.DisabledForSession, JsonSerializer.Deserialize<McpAvailability>("\"DisabledForThread\"", AhpJson.Options));
    }

    [Fact]
    public void SnapshotRoundtripKeepsCompactionQueueToolCallAndPlan()
    {
        var compaction = Item.NewCompaction("c1", "summary janus-0.10", "turn1");
        var call = Item.NewToolCall("tc1", "env", "echo", "hi", CommandStatus.Completed, "hi");
        var plan = Item.NewPlan(
            "p1",
            "Edit",
            ListModule.OfSeq([PlanStepModule.create("s1", "Write", PlanStepStatus.Completed)]));
        var hostState = HostStateBuilder.WithItems("queued next", compaction, call, plan);

        var restored = AhpSnapshot.Read(AhpSnapshot.Write(hostState));
        var restoredSession = restored.TrySessionOrNull("t1")!;
        Assert.Equal("queued next", restoredSession.QueuedTextOrNull);
        var items = restoredSession.Turns[0].Items;
        var backCompaction = items.OfType<Item.Compaction>().Single();
        Assert.Equal("summary janus-0.10", backCompaction.summary);
        Assert.Equal("turn1", backCompaction.compactedThroughTurnId);
        var backCall = items.OfType<Item.ToolCall>().Single();
        Assert.Equal("env", backCall.server);
        Assert.Equal("echo", backCall.name);
        var backPlan = items.OfType<Item.Plan>().Single();
        Assert.Equal("Edit", backPlan.title);
        Assert.True(backPlan.steps[0].Status.IsCompleted);
    }

    [Fact]
    public void JsonlAndSnapshotAgreeOnCompactionThroughTurn()
    {
        var item = Item.NewCompaction("c1", "summary", "turn1");
        var action = AhpAction.NewItemUpserted("t1", "turn2", item);
        var fromJsonl = Codec.ofDto(Codec.toDto(action));
        var upserted = Assert.IsType<Janus.Ahp.Action.ItemUpserted>(fromJsonl);
        var jsonlItem = Assert.IsType<Item.Compaction>(upserted.item);

        var hostState = HostStateBuilder.WithItems("", item);
        var fromSnapshot = AhpSnapshot.Read(AhpSnapshot.Write(hostState))
            .TrySessionOrNull("t1")!.Turns[0].Items.OfType<Item.Compaction>().Single();

        Assert.Equal(jsonlItem.compactedThroughTurnId, fromSnapshot.compactedThroughTurnId);
        Assert.Equal("turn1", fromSnapshot.compactedThroughTurnId);
        Assert.Equal("", Codec.toDto(action).Kind);
        Assert.Equal("turn1", Codec.toDto(action).CompactedThroughTurnId);
    }

    [Fact]
    public void SnapshotPreservesTitleAfterTurnStartedRetitle()
    {
        var started = HostStateBuilder.Reduce(
            AhpAction.NewSessionCreated("t1", "Thread", "ws", "coding"),
            AhpAction.NewTurnStarted("t1", "turn1", "remember janus-0.11"));
        Assert.Contains("janus-0.11", started.TrySessionOrNull("t1")!.Title);

        var restored = AhpSnapshot.Read(AhpSnapshot.Write(started));
        Assert.Equal(started.TrySessionOrNull("t1")!.Title, restored.TrySessionOrNull("t1")!.Title);
        Assert.Equal("janus-ahp/1", AhpJson.ProtocolVersion);
    }

    [Fact]
    public void SnapshotPreservesFailedTurnError()
    {
        var failed = HostStateBuilder.Reduce(
            AhpAction.NewSessionCreated("t1", "Thread", "ws", "coding"),
            AhpAction.NewTurnStarted("t1", "turn1", "hello"),
            AhpAction.NewTurnFailed("t1", "turn1", "boom janus-0.12"));
        var restored = AhpSnapshot.Read(AhpSnapshot.Write(failed));
        Assert.Equal("boom janus-0.12", restored.TrySessionOrNull("t1")!.Turns[0].ErrorOrNull);
        Assert.Equal("janus-ahp/1", AhpJson.ProtocolVersion);
    }

    [Fact]
    public void SnapshotAndJsonlAgreeAbortedTurn()
    {
        var aborted = HostStateBuilder.Reduce(
            AhpAction.NewSessionCreated("t1", "Thread", "ws", "coding"),
            AhpAction.NewTurnStarted("t1", "turn1", "hello"),
            AhpAction.NewTurnAborted("t1", "turn1", ""));
        Assert.True(aborted.TrySessionOrNull("t1")!.Turns[0].Status.IsAborted);

        var restored = AhpSnapshot.Read(AhpSnapshot.Write(aborted));
        Assert.True(restored.TrySessionOrNull("t1")!.Turns[0].Status.IsAborted);
        Assert.Null(restored.TrySessionOrNull("t1")!.Turns[0].ErrorOrNull);
        Assert.Equal("janus-ahp/1", AhpJson.ProtocolVersion);

        var action = AhpAction.NewTurnAborted("t1", "turn1", "");
        var fromJsonl = Assert.IsType<Janus.Ahp.Action.TurnAborted>(Codec.ofDto(Codec.toDto(action)));
        Assert.Equal("t1", fromJsonl.sessionId);
        Assert.Equal("turn1", fromJsonl.turnId);
        Assert.Equal("", fromJsonl.error);
    }

    [Fact]
    public void SnapshotAndJsonlAgreeAbortedTurnError()
    {
        foreach (var reason in new[] { "interrupted", "leftover" })
        {
            var aborted = HostStateBuilder.Reduce(
                AhpAction.NewSessionCreated("t1", "Thread", "ws", "coding"),
                AhpAction.NewTurnStarted("t1", "turn1", "hello"),
                AhpAction.NewTurnAborted("t1", "turn1", reason));
            var restored = AhpSnapshot.Read(AhpSnapshot.Write(aborted));
            Assert.Equal(reason, restored.TrySessionOrNull("t1")!.Turns[0].ErrorOrNull);
            Assert.True(restored.TrySessionOrNull("t1")!.Turns[0].Status.IsAborted);
            Assert.Equal("janus-ahp/1", AhpJson.ProtocolVersion);

            var action = AhpAction.NewTurnAborted("t1", "turn1", reason);
            var fromJsonl = Assert.IsType<Janus.Ahp.Action.TurnAborted>(Codec.ofDto(Codec.toDto(action)));
            Assert.Equal(reason, fromJsonl.error);
            Assert.Equal(reason, Codec.toDto(action).Text);
        }
    }

    [Fact]
    public void JsonlTurnAbortedWithoutTextLoadsEmptyError()
    {
        var dto = JsonSerializer.Deserialize<Codec.ActionDto>(
            """{"type":"TurnAborted","threadId":"t1","turnId":"turn1"}""",
            AhpJson.Options);
        var action = Assert.IsType<Janus.Ahp.Action.TurnAborted>(Codec.ofDto(dto!));
        Assert.Equal("t1", action.sessionId);
        Assert.Equal("turn1", action.turnId);
        Assert.Equal("", action.error);
        Assert.Equal("janus-ahp/1", AhpJson.ProtocolVersion);
    }

    [Fact]
    public void SnapshotPreservesFocusedSessionId()
    {
        var withEmpty = HostStateBuilder.Reduce(
            AhpAction.NewSessionCreated("t1", "A", "ws", "coding"),
            AhpAction.NewTurnStarted("t1", "turn1", "hello"),
            AhpAction.NewSessionCreated("t2", "B", "ws", "coding"));
        Assert.Equal("t1", OptionModule.ToObj(withEmpty.FocusedSessionId));

        var restored = AhpSnapshot.Read(AhpSnapshot.Write(withEmpty));
        Assert.Equal("t1", OptionModule.ToObj(restored.FocusedSessionId));
        Assert.Equal("janus-ahp/1", AhpJson.ProtocolVersion);
    }

    [Fact]
    public void SnapshotWithoutFocusedSessionIdLoadsNone()
    {
        var started = HostStateBuilder.Reduce(
            AhpAction.NewSessionCreated("t1", "A", "ws", "coding"),
            AhpAction.NewTurnStarted("t1", "turn1", "hello"));
        var dto = AhpSnapshot.Write(started);
        dto.FocusedThreadId = null;
        var restored = AhpSnapshot.Read(dto);
        Assert.Null(OptionModule.ToObj(restored.FocusedSessionId));
        Assert.Equal("janus-ahp/1", AhpJson.ProtocolVersion);
    }

    [Fact]
    public void SnapshotWithoutErrorFieldLoadsNone()
    {
        var started = HostStateBuilder.Reduce(
            AhpAction.NewSessionCreated("t1", "Thread", "ws", "coding"),
            AhpAction.NewTurnStarted("t1", "turn1", "hello"));
        var dto = AhpSnapshot.Write(started);
        dto.Threads[0].Turns[0].Error = null;
        var restored = AhpSnapshot.Read(dto);
        Assert.Null(restored.TrySessionOrNull("t1")!.Turns[0].ErrorOrNull);
    }

    [Fact]
    public void SnapshotAndJsonlAgreeForkedFrom()
    {
        var hostState = HostStateBuilder.Reduce(
            AhpAction.NewSessionCreated("t1", "First", "ws", "coding"),
            AhpAction.NewTurnStarted("t1", "turn1", "first"),
            AhpAction.NewTurnCompleted("t1", "turn1"),
            AhpAction.NewSessionForked("t2", "t1", "turn1"));
        Assert.Equal("t1", hostState.TrySessionOrNull("t2")!.ForkedFromOrNull);

        var restored = AhpSnapshot.Read(AhpSnapshot.Write(hostState));
        Assert.Equal("t1", restored.TrySessionOrNull("t2")!.ForkedFromOrNull);
        Assert.Null(restored.TrySessionOrNull("t1")!.ForkedFromOrNull);
        Assert.Equal(hostState.TrySessionOrNull("t2")!.Title, restored.TrySessionOrNull("t2")!.Title);
        Assert.Equal("janus-ahp/1", AhpJson.ProtocolVersion);

        var action = AhpAction.NewSessionForked("t2", "t1", "turn1");
        var fromJsonl = Assert.IsType<Janus.Ahp.Action.SessionForked>(Codec.ofDto(Codec.toDto(action)));
        Assert.Equal("t2", fromJsonl.sessionId);
        Assert.Equal("t1", fromJsonl.sourceSessionId);
        Assert.Equal("turn1", fromJsonl.sourceTurnId);
        Assert.Equal("t1", Codec.toDto(action).SourceThreadId);
    }

    [Fact]
    public void SnapshotAndJsonlAgreeQueuedText()
    {
        var hostState = HostStateBuilder.Reduce(
            AhpAction.NewSessionCreated("t1", "First", "ws", "coding"),
            AhpAction.NewTurnStarted("t1", "turn1", "first"),
            AhpAction.NewSessionPromptQueued("t1", "remember janus-0.18"));
        Assert.Equal("remember janus-0.18", hostState.TrySessionOrNull("t1")!.QueuedTextOrNull);

        var restored = AhpSnapshot.Read(AhpSnapshot.Write(hostState));
        Assert.Equal("remember janus-0.18", restored.TrySessionOrNull("t1")!.QueuedTextOrNull);
        Assert.Equal(hostState.TrySessionOrNull("t1")!.QueuedTextOrNull, restored.TrySessionOrNull("t1")!.QueuedTextOrNull);
        Assert.Equal("janus-ahp/1", AhpJson.ProtocolVersion);

        var action = AhpAction.NewSessionPromptQueued("t1", "remember janus-0.18");
        var fromJsonl = Assert.IsType<Janus.Ahp.Action.SessionPromptQueued>(Codec.ofDto(Codec.toDto(action)));
        Assert.Equal("t1", fromJsonl.sessionId);
        Assert.Equal("remember janus-0.18", fromJsonl.text);
        Assert.Equal("remember janus-0.18", Codec.toDto(action).Text);
        Assert.Equal("ThreadPromptQueued", Codec.toDto(action).Type);
    }

    [Fact]
    public void SnapshotAndJsonlAgreeMode()
    {
        var hostState = HostStateBuilder.Reduce(
            AhpAction.NewSessionCreated("t1", "First", "ws", "coding"),
            AhpAction.NewSessionCreated("t2", "Notes", "ws", "cowork"));
        Assert.Equal("coding", hostState.TrySessionOrNull("t1")!.Mode);
        Assert.Equal("cowork", hostState.TrySessionOrNull("t2")!.Mode);

        var restored = AhpSnapshot.Read(AhpSnapshot.Write(hostState));
        Assert.Equal("coding", restored.TrySessionOrNull("t1")!.Mode);
        Assert.Equal("cowork", restored.TrySessionOrNull("t2")!.Mode);
        Assert.Equal(hostState.TrySessionOrNull("t2")!.Mode, restored.TrySessionOrNull("t2")!.Mode);
        Assert.Equal("janus-ahp/1", AhpJson.ProtocolVersion);

        var action = AhpAction.NewSessionCreated("t2", "Notes", "ws", "cowork");
        var fromJsonl = Assert.IsType<Janus.Ahp.Action.SessionCreated>(Codec.ofDto(Codec.toDto(action)));
        Assert.Equal("t2", fromJsonl.sessionId);
        Assert.Equal("cowork", fromJsonl.mode);
        Assert.Equal("cowork", Codec.toDto(action).Mode);
        Assert.Equal("ThreadCreated", Codec.toDto(action).Type);
    }

}
