module Janus.Ahp.Tests.CodecTests

open Xunit
open Janus.Ahp

[<Fact>]
let sessionMcpLegacyAndRedactedCodecCompatibility () =
    let legacy =
        { Codec.emptyDto with Type = "ThreadMcpAttached"; ThreadId = "t"; Title = "desk"; Command = "old-command"; Text = "secret-args" }
    match Codec.ofDto legacy with
    | SessionMcpAttached("t", "desk", "old-command", "secret-args") -> ()
    | other -> failwithf "legacy: %A" other
    let id = SessionMcp.definitionId "desk" "old-command" "secret-args"
    let sanitized = Codec.toDto (Codec.ofDto legacy)
    Assert.Equal("ThreadMcpRegistered", sanitized.Type)
    Assert.Equal(id, sanitized.DefinitionId)
    Assert.Equal("", sanitized.Command)
    Assert.Equal("", sanitized.Text)
    for trust in [ McpTrust.Pending; McpTrust.Trusted; McpTrust.Missing ] do
        match Codec.ofDto (Codec.toDto (SessionMcpTrustChanged("t", "desk", id, trust))) with
        | SessionMcpTrustChanged("t", "desk", actualId, actual) ->
            Assert.Equal(id, actualId)
            Assert.Equal(trust, actual)
        | other -> failwithf "trust: %A" other
    let unknown = { Codec.toDto (SessionMcpTrustChanged("t", "desk", id, McpTrust.Trusted)) with Status = "unknown" }
    match Codec.ofDto unknown with
    | SessionMcpTrustChanged(_, _, _, McpTrust.Pending) -> ()
    | other -> failwithf "unknown trust: %A" other

    let baseSession = Reducer.replay [ SessionCreated("t", "T", "ws", "coding") ] |> Codec.hostStateToDto
    let old = baseSession.Threads[0]
    let triple = { old with McpName = "desk"; McpCommand = "old-command"; McpArgs = "secret-args" }
    let decode dto = Codec.hostStateFromDto { baseSession with Threads = [| dto |] }
    let fromTriple = decode triple
    Assert.Equal(id, (Option.get (fromTriple.TrySession "t")).McpBindings.Head.DefinitionId)
    let row = { Name = "desk"; DefinitionId = null; Trust = null; Command = "old-command"; Args = "secret-args" } : Codec.ThreadMcpBindingDto
    let fromRows = decode { old with McpBindings = [| row |] }
    Assert.Equal(McpTrust.Pending, (Option.get (fromRows.TrySession "t")).McpBindings.Head.Trust)
    let json = System.Text.Json.JsonSerializer.Serialize(Codec.hostStateToDto fromRows)
    Assert.DoesNotContain("old-command", json)
    Assert.DoesNotContain("secret-args", json)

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
            [ PlanStep.create "s1" "Write" PlanStepStatus.Completed ])
    match Codec.itemFromDto (Codec.itemToDto call) with
    | ToolCall("tc1", "env", "echo", "hi", CommandStatus.Completed, "hi") -> ()
    | other -> failwithf "tool: %A" other
    match Codec.itemFromDto (Codec.itemToDto plan) with
    | Plan("p1", "Edit", steps) ->
        Assert.Equal("s1", steps.Head.Id)
        Assert.True(steps.Head.Status.IsCompleted)
    | other -> failwithf "plan: %A" other
    match Codec.ofDto (Codec.toDto (SessionPromptQueued("t1", "next please"))) with
    | SessionPromptQueued("t1", "next please") -> ()
    | other -> failwithf "queue: %A" other

[<Fact>]
let sessionWorkModeRoundtripsActionSessionAndLegacyJson () =
    match Codec.ofDto (Codec.toDto (SessionWorkModeSet("t1", Some "ask"))) with
    | SessionWorkModeSet("t1", Some "ask") -> ()
    | other -> failwithf "action: %A" other

    match Codec.ofDto (Codec.toDto (SessionWorkModeSet("t1", None))) with
    | SessionWorkModeSet("t1", None) -> ()
    | other -> failwithf "clear action: %A" other

    let hostState =
        Reducer.replay
            [ SessionCreated("t1", "Work", "ws", "coding")
              SessionWorkModeSet("t1", Some "plan") ]
    let roundtripped = Codec.hostStateFromDto (Codec.hostStateToDto hostState)
    Assert.Equal(Some "plan", (Option.get (roundtripped.TrySession "t1")).WorkMode)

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
                     Parent = null
                     CreatedAtUtc = System.Nullable()
                     UpdatedAtUtc = System.Nullable()
                     QueuedText = ""
                     QueuedTexts = [||]
                     Inputs = [||]
                     McpName = ""
                     McpCommand = ""
                     McpArgs = ""
                     McpBindings = [||]
                     ForgottenKinds = [||]
                     UsageOutsidePage = null
                     Turns = [||] } |] }
    for rows in [ [||]; Unchecked.defaultof<Codec.ThreadInputDto array> ] do
        let legacy = { legacyDto.Threads[0] with Inputs=rows; QueuedText="next" }
        let restored = Codec.hostStateFromDto { legacyDto with Threads=[|legacy|] }
        let input = Assert.Single(restored.Sessions.Head.Inputs)
        Assert.Equal("next", input.Text)
        Assert.Equal(SessionInputStatus.Pending, input.Status)
        Assert.Equal(SessionInputKind.Queue, input.Kind)
    let legacySession = Codec.hostStateFromDto legacyDto
    Assert.Equal(None, (Option.get (legacySession.TrySession "legacy")).WorkMode)
    Assert.Equal(None, (Option.get (legacySession.TrySession "legacy")).ApprovalPolicy)
    Assert.Equal(None, (Option.get (legacySession.TrySession "legacy")).ThinkingLevel)
    Assert.Equal(None, (Option.get (legacySession.TrySession "legacy")).ContextWindowTokens)
    Assert.Equal(None, (Option.get (legacySession.TrySession "legacy")).FastMode)
    Assert.Equal(None, (Option.get (legacySession.TrySession "legacy")).CreatedAtUtc)
    Assert.Equal(None, (Option.get (legacySession.TrySession "legacy")).UpdatedAtUtc)

[<Fact>]
let sessionApprovalPolicyAndEvaluatedStatusesRoundtripCodec () =
    match Codec.ofDto (Codec.toDto (SessionApprovalPolicySet("t1", Some "assist"))) with
    | SessionApprovalPolicySet("t1", Some "assist") -> ()
    | other -> failwithf "action: %A" other

    match Codec.ofDto (Codec.toDto (SessionApprovalPolicySet("t1", None))) with
    | SessionApprovalPolicySet("t1", None) -> ()
    | other -> failwithf "clear action: %A" other

    for status in [ ApprovalStatus.AutoApproved; ApprovalStatus.AssistApproved ] do
        let approval = Approval("ap1", "ap1", "WriteFile", "Write a.txt", status)
        match Codec.itemFromDto (Codec.itemToDto approval) with
        | Approval("ap1", "ap1", "WriteFile", "Write a.txt", decoded) -> Assert.Equal(status, decoded)
        | other -> failwithf "approval: %A" other

    let hostState =
        Reducer.replay
            [ SessionCreated("t1", "Work", "ws", "coding")
              SessionApprovalPolicySet("t1", Some "bypass") ]
    let roundtripped = Codec.hostStateFromDto (Codec.hostStateToDto hostState)
    Assert.Equal(Some "bypass", (Option.get (roundtripped.TrySession "t1")).ApprovalPolicy)

[<Fact>]
let sessionModelOptionsRoundtripCodec () =
    match Codec.ofDto (Codec.toDto (SessionModelOptionsSet("t1", Some "high", Some 500_000, Some true))) with
    | SessionModelOptionsSet("t1", Some "high", Some 500_000, Some true) -> ()
    | other -> failwithf "action: %A" other

    match Codec.ofDto (Codec.toDto (SessionModelOptionsSet("t1", None, None, None))) with
    | SessionModelOptionsSet("t1", None, None, None) -> ()
    | other -> failwithf "clear action: %A" other

    let hostState =
        Reducer.replay
            [ SessionCreated("t1", "Work", "ws", "coding")
              SessionModelOptionsSet("t1", Some "xhigh", Some 500_000, Some true) ]
    let roundtripped = Codec.hostStateFromDto (Codec.hostStateToDto hostState)
    let thread = Option.get (roundtripped.TrySession "t1")
    Assert.Equal(Some "xhigh", thread.ThinkingLevel)
    Assert.Equal(Some 500_000, thread.ContextWindowTokens)
    Assert.Equal(Some true, thread.FastMode)

[<Fact>]
let timestampedActionsAndSessionDtoRoundtripCodec () =
    let dto = Codec.toDtoAt (System.Nullable 1700000000123L) (SessionCreated("t1", "Work", "ws", "coding"))
    Assert.Equal(System.Nullable 1700000000123L, dto.TimestampUtc)
    Assert.Equal(System.Nullable(), (Codec.toDto (SessionCreated("t1", "Work", "ws", "coding"))).TimestampUtc)

    let hostState =
        Reducer.replayStamped
            [ SessionCreated("t1", "Work", "ws", "coding"), Some 1000L
              TurnStarted("t1", "turn1", "hello"), Some 2500L ]
    let roundtripped = Codec.hostStateFromDto (Codec.hostStateToDto hostState)
    let thread = Option.get (roundtripped.TrySession "t1")
    Assert.Equal(Some 1000L, thread.CreatedAtUtc)
    Assert.Equal(Some 2500L, thread.UpdatedAtUtc)

[<Fact>]
let richPlanStepsRoundtripAndFallbackToLegacyTsv () =
    let steps =
        [ { Id = "t1"
            Label = "盘点现有脚本"
            Status = PlanStepStatus.Completed
            BlockedBy = []
            Owner = Some "explorer-1"
            Note = Some "发现 12 个程序集" }
          { Id = "t2"
            Label = "生成逻辑类存根"
            Status = PlanStepStatus.InProgress
            BlockedBy = [ "t1" ]
            Owner = Some "worker-1"
            Note = None }
          { Id = "t3"
            Label = "配置层重写"
            Status = PlanStepStatus.Blocked
            BlockedBy = [ "t2" ]
            Owner = None
            Note = Some "等待存根完成" }
          { Id = "t4"
            Label = "编译验证"
            Status = PlanStepStatus.Failed
            BlockedBy = [ "t2"; "t3" ]
            Owner = None
            Note = Some "CS0246" } ]

    let action = ItemUpserted("t1", "turn1", Plan("p1", "任务", steps))
    let dto = Codec.toDto action
    Assert.False(System.String.IsNullOrWhiteSpace dto.StepsJson)
    match Codec.ofDto dto with
    | ItemUpserted("t1", "turn1", Plan("p1", "任务", decoded)) ->
        Assert.Equal(4, decoded.Length)
        Assert.Equal(Some "explorer-1", decoded[0].Owner)
        Assert.Equal(Some "发现 12 个程序集", decoded[0].Note)
        Assert.Equal<string list>([ "t1" ], decoded[1].BlockedBy)
        Assert.Equal(PlanStepStatus.Blocked, decoded[2].Status)
        Assert.Equal(PlanStepStatus.Failed, decoded[3].Status)
        Assert.Equal<string list>([ "t2"; "t3" ], decoded[3].BlockedBy)
    | other -> failwithf "expected rich Plan, got %A" other

    let legacyDto = { dto with StepsJson = null }
    match Codec.ofDto legacyDto with
    | ItemUpserted("t1", "turn1", Plan("p1", "任务", legacyDecoded)) ->
        Assert.Equal(4, legacyDecoded.Length)
        Assert.Equal(PlanStepStatus.Blocked, legacyDecoded[2].Status)
        Assert.Equal(PlanStepStatus.Failed, legacyDecoded[3].Status)
        Assert.Empty(legacyDecoded[1].BlockedBy)
        Assert.Equal(None, legacyDecoded[0].Owner)
    | other -> failwithf "expected legacy Plan, got %A" other

[<Fact>]
let turnUsageRoundtripsActionSnapshotAndLegacyNull () =
    let usage =
        { InputTokens = 12_500L
          OutputTokens = 1_800L
          CachedInputTokens = 9_000L
          ContextTokens = 10_200L
          ElapsedMs = 4_320L
          Iterations = 4
          Metrics = Some { Model = "demo"; Provider = "local"; Thinking = "max"; Window = 1000000; GrowthStep = 3; Growth = 55555L
                           Timing = { ApprovalMs = 2300L; ModelMs = 1100L; ToolMs = 520L } } }
    match Codec.ofDto (Codec.toDto (TurnUsageUpdated("t1", "turn1", usage))) with
    | TurnUsageUpdated("t1", "turn1", decoded) -> Assert.Equal(usage, decoded)
    | other -> failwithf "expected TurnUsageUpdated, got %A" other

    let hostState =
        Reducer.replay
            [ SessionCreated("t1", "Work", "ws", "coding")
              TurnStarted("t1", "turn1", "go")
              TurnUsageUpdated("t1", "turn1", usage)
              TurnCompleted("t1", "turn1") ]
    let roundtripped = Codec.hostStateFromDto (Codec.hostStateToDto hostState)
    let turn = (Option.get (roundtripped.TrySession "t1")).Turns.Head
    Assert.Equal(Some usage, turn.Usage)

    let snapDto = Codec.hostStateToDto hostState
    let legacyTurn = { snapDto.Threads[0].Turns[0] with Usage = null }
    let legacySession = { snapDto.Threads[0] with Turns = [| legacyTurn |] }
    let legacySession = Codec.hostStateFromDto { snapDto with Threads = [| legacySession |] }
    Assert.Equal(None, (Option.get (legacySession.TrySession "t1")).Turns.Head.Usage)

[<Fact>]
let subagentSessionRefRoundtripsKeepsParentFocusAndDeletesWithParent () =
    let parentRef =
        { ParentSessionId = "p1"
          ParentTurnId = "turn1"
          TaskId = Some "t2"
          Role = "explorer" }
    let created = SubagentSessionCreated("sub1", "Subagent · explorer", "ws", "coding", parentRef)
    match Codec.ofDto (Codec.toDto created) with
    | SubagentSessionCreated("sub1", "Subagent · explorer", "ws", "coding", decodedRef) ->
        Assert.Equal(parentRef, decodedRef)
    | other -> failwithf "expected SubagentThreadCreated, got %A" other

    let hostState =
        Reducer.replay
            [ SessionCreated("p1", "Parent", "ws", "coding")
              TurnStarted("p1", "turn1", "orchestrate")
              created
              TurnStarted("sub1", "sub-turn1", "inspect")
              TurnCompleted("sub1", "sub-turn1")
              TurnCompleted("p1", "turn1") ]
    Assert.Equal(Some "p1", hostState.FocusedSessionId)
    let roundtripped = Codec.hostStateFromDto (Codec.hostStateToDto hostState)
    Assert.Equal(Some parentRef, (Option.get (roundtripped.TrySession "sub1")).Parent)
    Assert.Equal(1, (roundtripped.SubagentsFor "p1").Length)

    let afterDelete =
        match Reducer.reduce roundtripped (SessionDeleted "p1") with
        | Ok next -> next
        | Error err -> failwithf "delete failed: %A" err
    Assert.Empty(afterDelete.Sessions)


[<Fact>]
let planIdsWithSeparatorsKeepLabelAndStatus () =
    for id in ["a\tb"; "a\nb"; "a\rb"] do
        let step = PlanStep.create id "keep this" PlanStepStatus.Completed
        let action = ItemUpserted("t","u",Plan("plan","title",[step]))
        Assert.Equal<Janus.Ahp.Action>(action, Codec.ofDto (Codec.toDto action))
