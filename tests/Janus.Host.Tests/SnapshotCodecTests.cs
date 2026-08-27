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
    public void SnapshotRoundtripKeepsCompactionQueueToolCallAndPlan()
    {
        var compaction = Item.NewCompaction("c1", "summary janus-0.10", "turn1");
        var call = Item.NewToolCall("tc1", "env", "echo", "hi", CommandStatus.Completed, "hi");
        var plan = Item.NewPlan(
            "p1",
            "Edit",
            ListModule.OfSeq([new PlanStep("s1", "Write", PlanStepStatus.Completed)]));
        var turn = new Turn(
            "turn2",
            TurnStatus.Completed,
            ListModule.OfSeq([compaction, call, plan]),
            FSharpOption<string>.None);
        var thread = new Janus.Ahp.Thread(
            "t1",
            "Demo",
            "ws",
            "coding",
            FSharpOption<string>.None,
            ListModule.OfSeq([turn]),
            FSharpOption<string>.Some("queued next"));
        var session = new Session(
            "default",
            ListModule.OfSeq([thread]),
            ListModule.OfSeq(Array.Empty<Changeset>()),
            ListModule.OfSeq(Array.Empty<Terminal>()),
            FSharpOption<string>.None);

        var restored = AhpSnapshot.Read(AhpSnapshot.Write(session));
        var restoredThread = restored.TryThreadOrNull("t1")!;
        Assert.Equal("queued next", restoredThread.QueuedTextOrNull);
        var items = restoredThread.Turns[0].Items;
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

        var session = SessionWith(item);
        var fromSnapshot = AhpSnapshot.Read(AhpSnapshot.Write(session))
            .TryThreadOrNull("t1")!.Turns[0].Items.OfType<Item.Compaction>().Single();

        Assert.Equal(jsonlItem.compactedThroughTurnId, fromSnapshot.compactedThroughTurnId);
        Assert.Equal("turn1", fromSnapshot.compactedThroughTurnId);
        Assert.Equal("", Codec.toDto(action).Kind);
        Assert.Equal("turn1", Codec.toDto(action).CompactedThroughTurnId);
    }

    [Fact]
    public void SnapshotPreservesTitleAfterTurnStartedRetitle()
    {
        var created = Unwrap(Reducer.reduce(SessionModule.empty, AhpAction.NewThreadCreated("t1", "Thread", "ws", "coding")));
        var started = Unwrap(Reducer.reduce(created, AhpAction.NewTurnStarted("t1", "turn1", "remember janus-0.11")));
        Assert.Contains("janus-0.11", started.TryThreadOrNull("t1")!.Title);

        var restored = AhpSnapshot.Read(AhpSnapshot.Write(started));
        Assert.Equal(started.TryThreadOrNull("t1")!.Title, restored.TryThreadOrNull("t1")!.Title);
        Assert.Equal("janus-ahp/1", AhpJson.ProtocolVersion);
    }

    [Fact]
    public void SnapshotPreservesFailedTurnError()
    {
        var created = Unwrap(Reducer.reduce(SessionModule.empty, AhpAction.NewThreadCreated("t1", "Thread", "ws", "coding")));
        var started = Unwrap(Reducer.reduce(created, AhpAction.NewTurnStarted("t1", "turn1", "hello")));
        var failed = Unwrap(Reducer.reduce(started, AhpAction.NewTurnFailed("t1", "turn1", "boom janus-0.12")));
        var restored = AhpSnapshot.Read(AhpSnapshot.Write(failed));
        Assert.Equal("boom janus-0.12", restored.TryThreadOrNull("t1")!.Turns[0].ErrorOrNull);
        Assert.Equal("janus-ahp/1", AhpJson.ProtocolVersion);
    }

    [Fact]
    public void SnapshotAndJsonlAgreeAbortedTurn()
    {
        var created = Unwrap(Reducer.reduce(SessionModule.empty, AhpAction.NewThreadCreated("t1", "Thread", "ws", "coding")));
        var started = Unwrap(Reducer.reduce(created, AhpAction.NewTurnStarted("t1", "turn1", "hello")));
        var aborted = Unwrap(Reducer.reduce(started, AhpAction.NewTurnAborted("t1", "turn1", "")));
        Assert.True(aborted.TryThreadOrNull("t1")!.Turns[0].Status.IsAborted);

        var restored = AhpSnapshot.Read(AhpSnapshot.Write(aborted));
        Assert.True(restored.TryThreadOrNull("t1")!.Turns[0].Status.IsAborted);
        Assert.Null(restored.TryThreadOrNull("t1")!.Turns[0].ErrorOrNull);
        Assert.Equal("janus-ahp/1", AhpJson.ProtocolVersion);

        var action = AhpAction.NewTurnAborted("t1", "turn1", "");
        var fromJsonl = Assert.IsType<Janus.Ahp.Action.TurnAborted>(Codec.ofDto(Codec.toDto(action)));
        Assert.Equal("t1", fromJsonl.threadId);
        Assert.Equal("turn1", fromJsonl.turnId);
        Assert.Equal("", fromJsonl.error);
    }

    [Fact]
    public void SnapshotAndJsonlAgreeAbortedTurnError()
    {
        foreach (var reason in new[] { "interrupted", "leftover" })
        {
            var created = Unwrap(Reducer.reduce(SessionModule.empty, AhpAction.NewThreadCreated("t1", "Thread", "ws", "coding")));
            var started = Unwrap(Reducer.reduce(created, AhpAction.NewTurnStarted("t1", "turn1", "hello")));
            var aborted = Unwrap(Reducer.reduce(started, AhpAction.NewTurnAborted("t1", "turn1", reason)));
            var restored = AhpSnapshot.Read(AhpSnapshot.Write(aborted));
            Assert.Equal(reason, restored.TryThreadOrNull("t1")!.Turns[0].ErrorOrNull);
            Assert.True(restored.TryThreadOrNull("t1")!.Turns[0].Status.IsAborted);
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
        Assert.Equal("t1", action.threadId);
        Assert.Equal("turn1", action.turnId);
        Assert.Equal("", action.error);
        Assert.Equal("janus-ahp/1", AhpJson.ProtocolVersion);
    }

    [Fact]
    public void SnapshotPreservesFocusedThreadId()
    {
        var created = Unwrap(Reducer.reduce(SessionModule.empty, AhpAction.NewThreadCreated("t1", "A", "ws", "coding")));
        var started = Unwrap(Reducer.reduce(created, AhpAction.NewTurnStarted("t1", "turn1", "hello")));
        var withEmpty = Unwrap(Reducer.reduce(started, AhpAction.NewThreadCreated("t2", "B", "ws", "coding")));
        Assert.Equal("t1", OptionModule.ToObj(withEmpty.FocusedThreadId));

        var restored = AhpSnapshot.Read(AhpSnapshot.Write(withEmpty));
        Assert.Equal("t1", OptionModule.ToObj(restored.FocusedThreadId));
        Assert.Equal("janus-ahp/1", AhpJson.ProtocolVersion);
    }

    [Fact]
    public void SnapshotWithoutFocusedThreadIdLoadsNone()
    {
        var started = Unwrap(Reducer.reduce(
            Unwrap(Reducer.reduce(SessionModule.empty, AhpAction.NewThreadCreated("t1", "A", "ws", "coding"))),
            AhpAction.NewTurnStarted("t1", "turn1", "hello")));
        var dto = AhpSnapshot.Write(started);
        dto.FocusedThreadId = null;
        var restored = AhpSnapshot.Read(dto);
        Assert.Null(OptionModule.ToObj(restored.FocusedThreadId));
        Assert.Equal("janus-ahp/1", AhpJson.ProtocolVersion);
    }

    [Fact]
    public void SnapshotWithoutErrorFieldLoadsNone()
    {
        var started = Unwrap(Reducer.reduce(
            Unwrap(Reducer.reduce(SessionModule.empty, AhpAction.NewThreadCreated("t1", "Thread", "ws", "coding"))),
            AhpAction.NewTurnStarted("t1", "turn1", "hello")));
        var dto = AhpSnapshot.Write(started);
        dto.Threads[0].Turns[0].Error = null;
        var restored = AhpSnapshot.Read(dto);
        Assert.Null(restored.TryThreadOrNull("t1")!.Turns[0].ErrorOrNull);
    }

    [Fact]
    public void SnapshotAndJsonlAgreeForkedFrom()
    {
        var session = Unwrap(Reducer.reduce(SessionModule.empty, AhpAction.NewThreadCreated("t1", "First", "ws", "coding")));
        session = Unwrap(Reducer.reduce(session, AhpAction.NewTurnStarted("t1", "turn1", "first")));
        session = Unwrap(Reducer.reduce(session, AhpAction.NewTurnCompleted("t1", "turn1")));
        session = Unwrap(Reducer.reduce(session, AhpAction.NewThreadForked("t2", "t1", "turn1")));
        Assert.Equal("t1", session.TryThreadOrNull("t2")!.ForkedFromOrNull);

        var restored = AhpSnapshot.Read(AhpSnapshot.Write(session));
        Assert.Equal("t1", restored.TryThreadOrNull("t2")!.ForkedFromOrNull);
        Assert.Null(restored.TryThreadOrNull("t1")!.ForkedFromOrNull);
        Assert.Equal(session.TryThreadOrNull("t2")!.Title, restored.TryThreadOrNull("t2")!.Title);
        Assert.Equal("janus-ahp/1", AhpJson.ProtocolVersion);

        var action = AhpAction.NewThreadForked("t2", "t1", "turn1");
        var fromJsonl = Assert.IsType<Janus.Ahp.Action.ThreadForked>(Codec.ofDto(Codec.toDto(action)));
        Assert.Equal("t2", fromJsonl.threadId);
        Assert.Equal("t1", fromJsonl.sourceThreadId);
        Assert.Equal("turn1", fromJsonl.sourceTurnId);
        Assert.Equal("t1", Codec.toDto(action).SourceThreadId);
    }

    [Fact]
    public void SnapshotAndJsonlAgreeQueuedText()
    {
        var session = Unwrap(Reducer.reduce(SessionModule.empty, AhpAction.NewThreadCreated("t1", "First", "ws", "coding")));
        session = Unwrap(Reducer.reduce(session, AhpAction.NewTurnStarted("t1", "turn1", "first")));
        session = Unwrap(Reducer.reduce(session, AhpAction.NewThreadPromptQueued("t1", "remember janus-0.18")));
        Assert.Equal("remember janus-0.18", session.TryThreadOrNull("t1")!.QueuedTextOrNull);

        var restored = AhpSnapshot.Read(AhpSnapshot.Write(session));
        Assert.Equal("remember janus-0.18", restored.TryThreadOrNull("t1")!.QueuedTextOrNull);
        Assert.Equal(session.TryThreadOrNull("t1")!.QueuedTextOrNull, restored.TryThreadOrNull("t1")!.QueuedTextOrNull);
        Assert.Equal("janus-ahp/1", AhpJson.ProtocolVersion);

        var action = AhpAction.NewThreadPromptQueued("t1", "remember janus-0.18");
        var fromJsonl = Assert.IsType<Janus.Ahp.Action.ThreadPromptQueued>(Codec.ofDto(Codec.toDto(action)));
        Assert.Equal("t1", fromJsonl.threadId);
        Assert.Equal("remember janus-0.18", fromJsonl.text);
        Assert.Equal("remember janus-0.18", Codec.toDto(action).Text);
        Assert.Equal("ThreadPromptQueued", Codec.toDto(action).Type);
    }

    [Fact]
    public void SnapshotAndJsonlAgreeMode()
    {
        var session = Unwrap(Reducer.reduce(SessionModule.empty, AhpAction.NewThreadCreated("t1", "First", "ws", "coding")));
        session = Unwrap(Reducer.reduce(session, AhpAction.NewThreadCreated("t2", "Notes", "ws", "cowork")));
        Assert.Equal("coding", session.TryThreadOrNull("t1")!.Mode);
        Assert.Equal("cowork", session.TryThreadOrNull("t2")!.Mode);

        var restored = AhpSnapshot.Read(AhpSnapshot.Write(session));
        Assert.Equal("coding", restored.TryThreadOrNull("t1")!.Mode);
        Assert.Equal("cowork", restored.TryThreadOrNull("t2")!.Mode);
        Assert.Equal(session.TryThreadOrNull("t2")!.Mode, restored.TryThreadOrNull("t2")!.Mode);
        Assert.Equal("janus-ahp/1", AhpJson.ProtocolVersion);

        var action = AhpAction.NewThreadCreated("t2", "Notes", "ws", "cowork");
        var fromJsonl = Assert.IsType<Janus.Ahp.Action.ThreadCreated>(Codec.ofDto(Codec.toDto(action)));
        Assert.Equal("t2", fromJsonl.threadId);
        Assert.Equal("cowork", fromJsonl.mode);
        Assert.Equal("cowork", Codec.toDto(action).Mode);
        Assert.Equal("ThreadCreated", Codec.toDto(action).Type);
    }

    private static Session Unwrap(Microsoft.FSharp.Core.FSharpResult<Session, ReduceError> result)
    {
        if (result.IsError)
        {
            throw new InvalidOperationException(result.ErrorValue.ToString());
        }

        return result.ResultValue;
    }

    private static Session SessionWith(Item item)
    {
        var turn = new Turn("turn2", TurnStatus.Completed, ListModule.OfSeq([item]), FSharpOption<string>.None);
        var thread = new Janus.Ahp.Thread(
            "t1",
            "Demo",
            "ws",
            "coding",
            FSharpOption<string>.None,
            ListModule.OfSeq([turn]),
            FSharpOption<string>.None);
        return new Session(
            "default",
            ListModule.OfSeq([thread]),
            ListModule.OfSeq(Array.Empty<Changeset>()),
            ListModule.OfSeq(Array.Empty<Terminal>()),
            FSharpOption<string>.None);
    }
}
