module Janus.Ahp.Tests.CodecTests

open Xunit
open Janus.Ahp

[<Fact>]
let compactionUsesCompactedThroughTurnIdNotKind () =
    let action = ItemUpserted("t1", "turn2", Compaction("c1", "summary janus-0.10", "turn1"))
    let dto = Codec.toDto action
    Assert.Equal("turn1", dto.CompactedThroughTurnId)
    Assert.Equal("", dto.Kind)
    match Codec.ofDto dto with
    | ItemUpserted("t1", "turn2", Compaction("c1", "summary janus-0.10", "turn1")) -> ()
    | other -> failwithf "roundtrip failed: %A" other

[<Fact>]
let legacyJsonlCompactionKindStillReplays () =
    let legacy =
        { Codec.emptyDto with
            Type = "ItemUpserted"
            ThreadId = "t1"
            TurnId = "turn2"
            ItemKind = "Compaction"
            ItemId = "c1"
            ItemText = "old summary"
            Kind = "turn1" }
    match Codec.ofDto legacy with
    | ItemUpserted("t1", "turn2", Compaction("c1", "old summary", "turn1")) -> ()
    | other -> failwithf "legacy failed: %A" other

[<Fact>]
let itemDtoRoundtripsQueueToolCallAndPlan () =
    let call = ToolCall("tc1", "env", "echo", "hi", CommandStatus.Completed, "hi")
    let plan =
        Plan(
            "p1",
            "Edit",
            [ { Id = "s1"; Label = "Write"; Status = PlanStepStatus.Completed } ])
    match Codec.itemFromDto (Codec.itemToDto call) with
    | ToolCall("tc1", "env", "echo", "hi", CommandStatus.Completed, "hi") -> ()
    | other -> failwithf "tool: %A" other
    match Codec.itemFromDto (Codec.itemToDto plan) with
    | Plan("p1", "Edit", steps) ->
        Assert.Equal("s1", steps.Head.Id)
        Assert.True(steps.Head.Status.IsCompleted)
    | other -> failwithf "plan: %A" other
    match Codec.ofDto (Codec.toDto (ThreadPromptQueued("t1", "next please"))) with
    | ThreadPromptQueued("t1", "next please") -> ()
    | other -> failwithf "queue: %A" other