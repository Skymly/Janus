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

[<Fact>]
let threadWorkModeRoundtripsActionThreadAndLegacyJson () =
    match Codec.ofDto (Codec.toDto (ThreadWorkModeSet("t1", Some "ask"))) with
    | ThreadWorkModeSet("t1", Some "ask") -> ()
    | other -> failwithf "action: %A" other

    match Codec.ofDto (Codec.toDto (ThreadWorkModeSet("t1", None))) with
    | ThreadWorkModeSet("t1", None) -> ()
    | other -> failwithf "clear action: %A" other

    let session =
        Reducer.replay
            [ ThreadCreated("t1", "Work", "ws", "coding")
              ThreadWorkModeSet("t1", Some "plan") ]
    let roundtripped = Codec.sessionFromDto (Codec.sessionToDto session)
    Assert.Equal(Some "plan", (Option.get (roundtripped.TryThread "t1")).WorkMode)

    let legacyDto =
        { Codec.emptySessionDto with
            Threads =
                [| { Id = "legacy"
                     Title = "Old"
                     Workspace = "ws"
                     Mode = "coding"
                     WorkMode = null
                     ApprovalPolicy = null
                     Model = null
                     ThinkingLevel = null
                     ContextWindowTokens = System.Nullable()
                     FastMode = System.Nullable()
                     Pinned = false
                     Archived = false
                     ForkedFrom = null
                     CreatedAtUtc = System.Nullable()
                     UpdatedAtUtc = System.Nullable()
                     QueuedText = ""
                     QueuedTexts = [||]
                     McpName = ""
                     McpCommand = ""
                     McpArgs = ""
                     McpBindings = [||]
                     ForgottenKinds = [||]
                     Turns = [||] } |] }
    let legacySession = Codec.sessionFromDto legacyDto
    Assert.Equal(None, (Option.get (legacySession.TryThread "legacy")).WorkMode)
    Assert.Equal(None, (Option.get (legacySession.TryThread "legacy")).ApprovalPolicy)
    Assert.Equal(None, (Option.get (legacySession.TryThread "legacy")).ThinkingLevel)
    Assert.Equal(None, (Option.get (legacySession.TryThread "legacy")).ContextWindowTokens)
    Assert.Equal(None, (Option.get (legacySession.TryThread "legacy")).FastMode)
    Assert.Equal(None, (Option.get (legacySession.TryThread "legacy")).CreatedAtUtc)
    Assert.Equal(None, (Option.get (legacySession.TryThread "legacy")).UpdatedAtUtc)

[<Fact>]
let threadApprovalPolicyAndEvaluatedStatusesRoundtripCodec () =
    match Codec.ofDto (Codec.toDto (ThreadApprovalPolicySet("t1", Some "assist"))) with
    | ThreadApprovalPolicySet("t1", Some "assist") -> ()
    | other -> failwithf "action: %A" other

    match Codec.ofDto (Codec.toDto (ThreadApprovalPolicySet("t1", None))) with
    | ThreadApprovalPolicySet("t1", None) -> ()
    | other -> failwithf "clear action: %A" other

    for status in [ ApprovalStatus.AutoApproved; ApprovalStatus.AssistApproved ] do
        let approval = Approval("ap1", "ap1", "WriteFile", "Write a.txt", status)
        match Codec.itemFromDto (Codec.itemToDto approval) with
        | Approval("ap1", "ap1", "WriteFile", "Write a.txt", decoded) -> Assert.Equal(status, decoded)
        | other -> failwithf "approval: %A" other

    let session =
        Reducer.replay
            [ ThreadCreated("t1", "Work", "ws", "coding")
              ThreadApprovalPolicySet("t1", Some "bypass") ]
    let roundtripped = Codec.sessionFromDto (Codec.sessionToDto session)
    Assert.Equal(Some "bypass", (Option.get (roundtripped.TryThread "t1")).ApprovalPolicy)

[<Fact>]
let threadModelOptionsRoundtripCodec () =
    match Codec.ofDto (Codec.toDto (ThreadModelOptionsSet("t1", Some "high", Some 500_000, Some true))) with
    | ThreadModelOptionsSet("t1", Some "high", Some 500_000, Some true) -> ()
    | other -> failwithf "action: %A" other

    match Codec.ofDto (Codec.toDto (ThreadModelOptionsSet("t1", None, None, None))) with
    | ThreadModelOptionsSet("t1", None, None, None) -> ()
    | other -> failwithf "clear action: %A" other

    let session =
        Reducer.replay
            [ ThreadCreated("t1", "Work", "ws", "coding")
              ThreadModelOptionsSet("t1", Some "xhigh", Some 500_000, Some true) ]
    let roundtripped = Codec.sessionFromDto (Codec.sessionToDto session)
    let thread = Option.get (roundtripped.TryThread "t1")
    Assert.Equal(Some "xhigh", thread.ThinkingLevel)
    Assert.Equal(Some 500_000, thread.ContextWindowTokens)
    Assert.Equal(Some true, thread.FastMode)

[<Fact>]
let timestampedActionsAndThreadDtoRoundtripCodec () =
    let dto = Codec.toDtoAt (System.Nullable 1700000000123L) (ThreadCreated("t1", "Work", "ws", "coding"))
    Assert.Equal(System.Nullable 1700000000123L, dto.TimestampUtc)
    Assert.Equal(System.Nullable(), (Codec.toDto (ThreadCreated("t1", "Work", "ws", "coding"))).TimestampUtc)

    let session =
        Reducer.replayStamped
            [ ThreadCreated("t1", "Work", "ws", "coding"), Some 1000L
              TurnStarted("t1", "turn1", "hello"), Some 2500L ]
    let roundtripped = Codec.sessionFromDto (Codec.sessionToDto session)
    let thread = Option.get (roundtripped.TryThread "t1")
    Assert.Equal(Some 1000L, thread.CreatedAtUtc)
    Assert.Equal(Some 2500L, thread.UpdatedAtUtc)