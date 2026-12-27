module Janus.Ahp.Tests.ReducerTests

open Xunit
open Janus.Ahp

let private unwrap result =
    match result with
    | Ok value -> value
    | Error error -> failwithf "unexpected reduce error: %A" error

let private pendingWrite session =
    session
    |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "First", "ws", "coding")))
    |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "hello")))
    |> fun s ->
        unwrap (
            Reducer.reduce
                s
                (ItemUpserted("t1", "turn1", Approval("ap1", "ap1", "WriteFile", "write file", ApprovalStatus.Pending))))

let private twoCompletedTurns () =
    Session.empty
    |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "First", "ws", "coding")))
    |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "first")))
    |> fun s -> unwrap (Reducer.reduce s (ItemUpserted("t1", "turn1", AgentMessage("a1", "done first"))))
    |> fun s -> unwrap (Reducer.reduce s (TurnCompleted("t1", "turn1")))
    |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn2", "second")))
    |> fun s -> unwrap (Reducer.reduce s (ItemUpserted("t1", "turn2", AgentMessage("a2", "done second"))))
    |> fun s -> unwrap (Reducer.reduce s (TurnCompleted("t1", "turn2")))

let private itemShape item =
    match item with
    | UserMessage(_, text) -> "U:" + text
    | AgentMessage(_, text) -> "A:" + text
    | Reasoning(_, text) -> "R:" + text
    | CommandExecution(_, command, status, output) -> sprintf "C:%s:%A:%s" command status output
    | FileChange(_, path, patch, status) -> sprintf "F:%s:%s:%A" path patch status
    | Approval(_, _, kind, summary, status) -> sprintf "P:%s:%s:%A" kind summary status
    | ModelAttempt(_,phase,data,status,summary) -> sprintf "M:%s:%s:%A:%s" phase data status summary
    | ToolCall(_, server, name, arguments, status, output) -> sprintf "T:%s/%s:%A:%s:%s" server name status arguments output
    | Compaction(_, summary, compactedThroughTurnId) -> sprintf "K:%s:%s" compactedThroughTurnId summary
    | Plan(_, title, steps) ->
        let rendered =
            steps
            |> List.map (fun step -> sprintf "%s:%A" step.Label step.Status)
            |> String.concat ","
        sprintf "PL:%s:%s" title rendered

let private turnShapes (thread: Thread) =
    thread.Turns
    |> List.map (fun turn -> string turn.Status, List.map itemShape turn.Items)

let private allIds (thread: Thread) =
    thread.Id
    :: (thread.Turns
        |> List.collect (fun turn -> turn.Id :: List.map Item.id turn.Items))

[<Fact>]
let openThreadStartTurnComplete () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "First", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "hello")))
        |> fun s -> unwrap (Reducer.reduce s (ItemUpserted("t1", "turn1", AgentMessage("a1", "done"))))
        |> fun s -> unwrap (Reducer.reduce s (TurnCompleted("t1", "turn1")))

    let thread = Option.get (session.TryThread "t1")
    let turn = List.exactlyOne thread.Turns
    Assert.Equal(Completed, turn.Status)
    Assert.Equal(2, turn.Items.Length)
    Assert.True(thread.ActiveTurn.IsNone)

[<Fact>]
let rejectSecondForegroundTurn () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "First", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "hello")))

    match Reducer.reduce session (TurnStarted("t1", "turn2", "again")) with
    | Error(TurnAlreadyActive "t1") -> ()
    | other -> failwithf "expected TurnAlreadyActive, got %A" other

    let replayed =
        Reducer.replay
            [ ThreadCreated("t1", "First", "ws", "coding")
              TurnStarted("t1", "turn1", "hello")
              TurnStarted("t1", "turn2", "again") ]

    Assert.Equal(1, (Option.get (replayed.TryThread "t1")).Turns.Length)

[<Fact>]
let rejectApprovalAfterTurnCompletes () =
    let session =
        pendingWrite Session.empty
        |> fun s -> unwrap (Reducer.reduce s (TurnCompleted("t1", "turn1")))

    match Reducer.reduce session (ApprovalResolved("t1", "turn1", "ap1", Accept)) with
    | Error(TurnNotActive("t1", "turn1")) -> ()
    | other -> failwithf "expected TurnNotActive, got %A" other

[<Fact>]
let acceptForSessionMarksApprovalAndThreadGrant () =
    let session =
        pendingWrite Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ApprovalResolved("t1", "turn1", "ap1", AcceptForSession)))

    let thread = Option.get (session.TryThread "t1")
    match List.exactlyOne thread.Turns.Head.Items.Tail with
    | Approval(_, "ap1", "WriteFile", _, AcceptedForSession) -> ()
    | other -> failwithf "expected AcceptedForSession approval, got %A" other

    Assert.Equal<string list>([ "WriteFile" ], ThreadGrants.live thread)

    let replayed =
        Reducer.replay
            [ ThreadCreated("t1", "First", "ws", "coding")
              TurnStarted("t1", "turn1", "hello")
              ItemUpserted("t1", "turn1", Approval("ap1", "ap1", "WriteFile", "write file", ApprovalStatus.Pending))
              ApprovalResolved("t1", "turn1", "ap1", AcceptForSession) ]

    Assert.Equal<string list>([ "WriteFile" ], ThreadGrants.live (Option.get (replayed.TryThread "t1")))

[<Fact>]
let acceptOnceDoesNotGrantTheThread () =
    let session =
        pendingWrite Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ApprovalResolved("t1", "turn1", "ap1", Accept)))

    let thread = Option.get (session.TryThread "t1")
    match List.exactlyOne thread.Turns.Head.Items.Tail with
    | Approval(_, "ap1", "WriteFile", _, Accepted) -> ()
    | other -> failwithf "expected Accepted approval, got %A" other

    Assert.Empty(ThreadGrants.live thread)

[<Fact>]
let acceptForSessionOnCompletedTurnDoesNotGrant () =
    let session =
        pendingWrite Session.empty
        |> fun s -> unwrap (Reducer.reduce s (TurnCompleted("t1", "turn1")))

    let before = Option.get (session.TryThread "t1")
    match Reducer.reduce session (ApprovalResolved("t1", "turn1", "ap1", AcceptForSession)) with
    | Error(TurnNotActive("t1", "turn1")) -> ()
    | other -> failwithf "expected TurnNotActive, got %A" other

    let after = Option.get (session.TryThread "t1")
    Assert.Empty(ThreadGrants.live after)
    Assert.Equal(string before.Turns.Head.Items, string after.Turns.Head.Items)

[<Fact>]
let acceptForSessionOnAbortedTurnDoesNotGrant () =
    let session =
        pendingWrite Session.empty
        |> fun s -> unwrap (Reducer.reduce s (TurnAborted("t1", "turn1", "")))

    let before = Option.get (session.TryThread "t1")
    match Reducer.reduce session (ApprovalResolved("t1", "turn1", "ap1", AcceptForSession)) with
    | Error(TurnNotActive("t1", "turn1")) -> ()
    | other -> failwithf "expected TurnNotActive, got %A" other

    let after = Option.get (session.TryThread "t1")
    Assert.Empty(ThreadGrants.live after)
    Assert.Equal(string before.Turns.Head.Items, string after.Turns.Head.Items)
    Assert.True(after.Turns.Head.Status.IsAborted)

[<Fact>]
let codecRoundtripsAcceptForSessionAndOldAcceptedBool () =
    let action = ApprovalResolved("t1", "turn1", "ap1", AcceptForSession)
    let restored = Codec.ofDto (Codec.toDto action)
    match restored with
    | ApprovalResolved("t1", "turn1", "ap1", AcceptForSession) -> ()
    | other -> failwithf "expected AcceptForSession, got %A" other

    let legacy =
        { Codec.emptyDto with
            Type = "ApprovalResolved"
            ThreadId = "t1"
            TurnId = "turn1"
            ApprovalId = "ap1"
            Accepted = true
            Decision = "" }

    match Codec.ofDto legacy with
    | ApprovalResolved("t1", "turn1", "ap1", Accept) -> ()
    | other -> failwithf "expected legacy Accept, got %A" other

[<Fact>]
let forkCopiesPrefixWithNewIdsAndPointsAtSource () =
    let source = twoCompletedTurns ()
    let session = unwrap (Reducer.reduce source (ThreadForked("t2", "t1", "turn1")))

    let original = Option.get (session.TryThread "t1")
    let forked = Option.get (session.TryThread "t2")
    let expectedPrefix = (Option.get (source.TryThread "t1")).Turns |> List.take 1

    Assert.Equal(2, original.Turns.Length)
    Assert.Equal<(string * string list) list>(turnShapes (Option.get (source.TryThread "t1")), turnShapes original)
    Assert.Equal(Some "t1", forked.ForkedFrom)
    Assert.True(original.ForkedFrom.IsNone)
    Assert.Equal("First", forked.Title)
    Assert.Equal("ws", forked.Workspace)
    Assert.Equal(1, forked.Turns.Length)
    Assert.Equal<(string * string list) list>(expectedPrefix |> List.map (fun turn -> string turn.Status, List.map itemShape turn.Items), turnShapes forked)
    Assert.Empty(Set.intersect (Set.ofList (allIds original)) (Set.ofList (allIds forked)))

    let replayed =
        Reducer.replay
            [ ThreadCreated("t1", "First", "ws", "coding")
              TurnStarted("t1", "turn1", "first")
              ItemUpserted("t1", "turn1", AgentMessage("a1", "done first"))
              TurnCompleted("t1", "turn1")
              TurnStarted("t1", "turn2", "second")
              ItemUpserted("t1", "turn2", AgentMessage("a2", "done second"))
              TurnCompleted("t1", "turn2")
              ThreadForked("t2", "t1", "turn1") ]

    let replayedFork = Option.get (replayed.TryThread "t2")
    Assert.Equal(Some "t1", replayedFork.ForkedFrom)
    Assert.Equal<(string * string list) list>(turnShapes forked, turnShapes replayedFork)
    Assert.Empty(Set.intersect (Set.ofList (allIds (Option.get (replayed.TryThread "t1")))) (Set.ofList (allIds replayedFork)))


[<Fact>]
let forkFailsWhenSourceTurnMissingOrForegroundTurnActive () =
    let completed = twoCompletedTurns ()
    match Reducer.reduce completed (ThreadForked("t2", "t1", "missing")) with
    | Error(TurnNotFound("t1", "missing")) -> ()
    | other -> failwithf "expected TurnNotFound, got %A" other

    let active =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "First", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "hello")))

    match Reducer.reduce active (ThreadForked("t2", "t1", "turn1")) with
    | Error(TurnAlreadyActive "t1") -> ()
    | other -> failwithf "expected TurnAlreadyActive, got %A" other

[<Fact>]
let rollbackTruncatesLastCompletedTurnAndReplaysThePrefix () =
    let source = twoCompletedTurns ()
    let session = unwrap (Reducer.reduce source (ThreadRolledBack("t1", 1)))
    let thread = Option.get (session.TryThread "t1")
    let expected = (Option.get (source.TryThread "t1")).Turns |> List.take 1

    Assert.Equal(1, thread.Turns.Length)
    Assert.Equal<(string * string list) list>(
        expected |> List.map (fun turn -> string turn.Status, List.map itemShape turn.Items),
        turnShapes thread)
    Assert.Equal("turn1", thread.Turns.Head.Id)
    Assert.Equal("a1", Item.id thread.Turns.Head.Items.Tail.Head)

    let replayed =
        Reducer.replay
            [ ThreadCreated("t1", "First", "ws", "coding")
              TurnStarted("t1", "turn1", "first")
              ItemUpserted("t1", "turn1", AgentMessage("a1", "done first"))
              TurnCompleted("t1", "turn1")
              TurnStarted("t1", "turn2", "second")
              ItemUpserted("t1", "turn2", AgentMessage("a2", "done second"))
              TurnCompleted("t1", "turn2")
              ThreadRolledBack("t1", 1) ]

    let replayedThread = Option.get (replayed.TryThread "t1")
    Assert.Equal<(string * string list) list>(turnShapes thread, turnShapes replayedThread)
    Assert.Equal("turn1", replayedThread.Turns.Head.Id)

[<Fact>]
let rollbackFailsPastThreadStartOrWhileTurnInProgress () =
    let emptyThread = unwrap (Reducer.reduce Session.empty (ThreadCreated("t1", "First", "ws", "coding")))
    match Reducer.reduce emptyThread (ThreadRolledBack("t1", 1)) with
    | Error(CannotRollbackPastStart "t1") -> ()
    | other -> failwithf "expected CannotRollbackPastStart, got %A" other

    let oneTurn = twoCompletedTurns ()
    match Reducer.reduce oneTurn (ThreadRolledBack("t1", 3)) with
    | Error(CannotRollbackPastStart "t1") -> ()
    | other -> failwithf "expected CannotRollbackPastStart for n=3, got %A" other

    let active =
        twoCompletedTurns ()
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn3", "third")))

    match Reducer.reduce active (ThreadRolledBack("t1", 1)) with
    | Error(TurnAlreadyActive "t1") -> ()
    | other -> failwithf "expected TurnAlreadyActive, got %A" other

[<Fact>]
let codecRoundtripsThreadForkedAndThreadRolledBack () =
    match Codec.ofDto (Codec.toDto (ThreadForked("t2", "t1", "turn1"))) with
    | ThreadForked("t2", "t1", "turn1") -> ()
    | other -> failwithf "expected ThreadForked, got %A" other

    match Codec.ofDto (Codec.toDto (ThreadRolledBack("t1", 1))) with
    | ThreadRolledBack("t1", 1) -> ()
    | other -> failwithf "expected ThreadRolledBack, got %A" other

[<Fact>]
let planUpsertReplacesStepsOnSameId () =
    let first =
        Plan(
            "plan1",
            "Ship 0.4",
            [ PlanStep.create "s1" "write" PlanStepStatus.Pending
              PlanStep.create "s2" "diff" PlanStepStatus.Pending ])
    let second =
        Plan(
            "plan1",
            "Ship 0.4",
            [ PlanStep.create "s1" "write" PlanStepStatus.Completed
              PlanStep.create "s2" "diff" PlanStepStatus.InProgress ])
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "First", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "plan it")))
        |> fun s -> unwrap (Reducer.reduce s (ItemUpserted("t1", "turn1", first)))
        |> fun s -> unwrap (Reducer.reduce s (ItemUpserted("t1", "turn1", second)))

    let turn = (Option.get (session.TryThread "t1")).Turns.Head
    match turn.Items |> List.find (function Plan _ -> true | _ -> false) with
    | Plan("plan1", "Ship 0.4", steps) ->
        Assert.Equal(2, steps.Length)
        Assert.Equal(PlanStepStatus.Completed, steps.Head.Status)
        Assert.Equal(PlanStepStatus.InProgress, steps.Tail.Head.Status)
    | other -> failwithf "expected replaced Plan, got %A" other

    Assert.Equal(1, turn.Items |> List.filter (function Plan _ -> true | _ -> false) |> List.length)

[<Fact>]
let fileChangeBuildsTurnChangesetAndReplayKeepsIt () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "First", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "edit")))
        |> fun s ->
            unwrap (Reducer.reduce s (ItemUpserted("t1", "turn1", FileChange("f1", "README.md", "+ a", Applied))))
        |> fun s ->
            unwrap (Reducer.reduce s (ItemUpserted("t1", "turn1", FileChange("f2", "NOTES.md", "nope", FileChangeStatus.Declined))))
        |> fun s ->
            unwrap (Reducer.reduce s (ItemUpserted("t1", "turn1", FileChange("f3", "README.md", "+ b", Applied))))

    let changeset = List.exactlyOne session.Changesets
    Assert.Equal("t1", changeset.ThreadId)
    Assert.Equal("turn1", changeset.TurnId)
    Assert.Single(changeset.Files) |> ignore
    Assert.Equal("README.md", changeset.Files.Head.Path)
    Assert.Equal("+ b", changeset.Files.Head.Patch)
    Assert.Equal(Applied, changeset.Files.Head.Status)
    Assert.Contains(session.Threads.Head.Turns.Head.Items, function
        | FileChange(_, "NOTES.md", "nope", FileChangeStatus.Declined) -> true
        | _ -> false)
    Assert.Empty(session.Terminals)

    match Reducer.reduce session (ItemUpserted("t1", "turn1", FileChange("late", "X.md", "+", Applied))) with
    | Ok _ ->
        let completed = unwrap (Reducer.reduce session (TurnCompleted("t1", "turn1")))
        match Reducer.reduce completed (ItemUpserted("t1", "turn1", FileChange("late", "X.md", "+", Applied))) with
        | Error(TurnNotActive("t1", "turn1")) ->
            Assert.Equal(1, (List.exactlyOne completed.Changesets).Files.Length)
        | other -> failwithf "expected TurnNotActive, got %A" other
    | other -> failwithf "unexpected: %A" other

    let replayed =
        Reducer.replay
            [ ThreadCreated("t1", "First", "ws", "coding")
              TurnStarted("t1", "turn1", "edit")
              ItemUpserted("t1", "turn1", FileChange("f1", "README.md", "+ a", Applied))
              ItemUpserted("t1", "turn1", FileChange("f2", "NOTES.md", "nope", FileChangeStatus.Declined))
              ItemUpserted("t1", "turn1", FileChange("f3", "README.md", "+ b", Applied)) ]

    Assert.Equal<string list>(
        session.Changesets |> List.collect (fun cs -> cs.Files |> List.map (fun file -> file.Path + file.Patch + string file.Status)),
        replayed.Changesets |> List.collect (fun cs -> cs.Files |> List.map (fun file -> file.Path + file.Patch + string file.Status)))

[<Fact>]
let forkCopiesChangesetAndRollbackDropsIt () =
    let source =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "First", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "first")))
        |> fun s -> unwrap (Reducer.reduce s (ItemUpserted("t1", "turn1", FileChange("f1", "A.md", "+1", Applied))))
        |> fun s -> unwrap (Reducer.reduce s (TurnCompleted("t1", "turn1")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn2", "second")))
        |> fun s -> unwrap (Reducer.reduce s (ItemUpserted("t1", "turn2", FileChange("f2", "B.md", "+2", Applied))))
        |> fun s -> unwrap (Reducer.reduce s (TurnCompleted("t1", "turn2")))

    let forked = unwrap (Reducer.reduce source (ThreadForked("t2", "t1", "turn1")))
    Assert.Equal(2, source.Changesets.Length)
    Assert.Equal(2, (Option.get (forked.TryThread "t1") |> fun t -> t).Turns.Length)
    let copied = forked.ChangesetsFor "t2"
    Assert.Equal(1, copied.Length)
    Assert.Equal("t2:turn1", copied.Head.TurnId)
    Assert.Equal("A.md", copied.Head.Files.Head.Path)
    Assert.Equal(2, (forked.ChangesetsFor "t1").Length)

    let rolled = unwrap (Reducer.reduce source (ThreadRolledBack("t1", 1)))
    Assert.Equal(1, rolled.Changesets.Length)
    Assert.Equal("turn1", rolled.Changesets.Head.TurnId)

    let replayed =
        Reducer.replay
            [ ThreadCreated("t1", "First", "ws", "coding")
              TurnStarted("t1", "turn1", "first")
              ItemUpserted("t1", "turn1", FileChange("f1", "A.md", "+1", Applied))
              TurnCompleted("t1", "turn1")
              TurnStarted("t1", "turn2", "second")
              ItemUpserted("t1", "turn2", FileChange("f2", "B.md", "+2", Applied))
              TurnCompleted("t1", "turn2")
              ThreadRolledBack("t1", 1) ]

    Assert.Equal<string list>(
        rolled.Changesets |> List.map (fun cs -> cs.TurnId + cs.Files.Head.Path),
        replayed.Changesets |> List.map (fun cs -> cs.TurnId + cs.Files.Head.Path))

[<Fact>]
let codecRoundtripsPlanAndMissingStepsReplayEmpty () =
    let steps =
        [ PlanStep.create "s1" "write README" PlanStepStatus.Completed
          PlanStep.create "s2" "git diff" PlanStepStatus.Pending ]
    match Codec.ofDto (Codec.toDto (ItemUpserted("t1", "turn1", Plan("p1", "Do 0.4", steps)))) with
    | ItemUpserted("t1", "turn1", Plan("p1", "Do 0.4", decoded)) ->
        Assert.Equal(2, decoded.Length)
        Assert.Equal("write README", decoded.Head.Label)
        Assert.Equal(PlanStepStatus.Completed, decoded.Head.Status)
        Assert.Equal(PlanStepStatus.Pending, decoded.Tail.Head.Status)
    | other -> failwithf "expected Plan, got %A" other

    let dto = Codec.toDto (ItemUpserted("t1", "turn1", Plan("p1", "Do 0.4", steps)))
    let legacy = Codec.ofDto { dto with Steps = Unchecked.defaultof<string>; StepsJson = null }
    let replay = Reducer.replay [ ThreadCreated("t1","First","ws","coding"); TurnStarted("t1","turn1","run")
                                  legacy; TurnCompleted("t1","turn1") ]
    let turn = replay.Threads.Head.Turns.Head
    Assert.Equal(TurnStatus.Completed, turn.Status)
    match turn.Items.Tail with
    | [ Plan("p1", "Do 0.4", []) ] -> ()
    | items -> failwithf "Missing legacy plan %A" items
    Assert.Empty(replay.Changesets)
    Assert.Empty(replay.Terminals)

[<Fact>]
let toolCallUpsertsAndForkRemapsId () =
    let call = ToolCall("tc1", "env", "echo", "janus-0.5", CommandStatus.Completed, "janus-0.5")
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "First", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "echo")))
        |> fun s -> unwrap (Reducer.reduce s (ItemUpserted("t1", "turn1", call)))
        |> fun s -> unwrap (Reducer.reduce s (TurnCompleted("t1", "turn1")))

    match (Option.get (session.TryThread "t1")).Turns.Head.Items |> List.find (function ToolCall _ -> true | _ -> false) with
    | ToolCall("tc1", "env", "echo", "janus-0.5", CommandStatus.Completed, "janus-0.5") -> ()
    | other -> failwithf "expected ToolCall, got %A" other

    match Codec.ofDto (Codec.toDto (ItemUpserted("t1", "turn1", call))) with
    | ItemUpserted("t1", "turn1", ToolCall("tc1", "env", "echo", "janus-0.5", CommandStatus.Completed, "janus-0.5")) -> ()
    | other -> failwithf "codec failed: %A" other

    let forked = unwrap (Reducer.reduce session (ThreadForked("t2", "t1", "turn1")))
    match (Option.get (forked.TryThread "t2")).Turns.Head.Items |> List.find (function ToolCall _ -> true | _ -> false) with
    | ToolCall(id, "env", "echo", "janus-0.5", CommandStatus.Completed, "janus-0.5") ->
        Assert.Equal("t2:tc1", id)
    | other -> failwithf "expected remapped ToolCall, got %A" other

[<Fact>]
let compactionUpsertsCodecAndForkRemapsId () =
    let first = Compaction("k1", "kept janus-0.7", "turn1")
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "First", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "remember")))
        |> fun s -> unwrap (Reducer.reduce s (ItemUpserted("t1", "turn1", first)))
        |> fun s -> unwrap (Reducer.reduce s (ItemUpserted("t1", "turn1", Compaction("k1", "summary janus-0.7", "turn1"))))
        |> fun s -> unwrap (Reducer.reduce s (TurnCompleted("t1", "turn1")))

    match (Option.get (session.TryThread "t1")).Turns.Head.Items
          |> List.find (function Compaction _ -> true | _ -> false) with
    | Compaction("k1", "summary janus-0.7", "turn1") -> ()
    | other -> failwithf "expected upserted Compaction, got %A" other

    match Codec.ofDto (Codec.toDto (ItemUpserted("t1", "turn1", Compaction("k1", "summary janus-0.7", "turn1")))) with
    | ItemUpserted("t1", "turn1", Compaction("k1", "summary janus-0.7", "turn1")) -> ()
    | other -> failwithf "codec failed: %A" other

    let sourceCompaction =
        (Option.get (session.TryThread "t1")).Turns.Head.Items
        |> List.find (function Compaction _ -> true | _ -> false)
    let forked = unwrap (Reducer.reduce session (ThreadForked("t2", "t1", "turn1")))
    match (Option.get (forked.TryThread "t1")).Turns.Head.Items
          |> List.find (function Compaction _ -> true | _ -> false) with
    | item when item = sourceCompaction -> ()
    | other -> failwithf "source Compaction changed: %A" other

    match (Option.get (forked.TryThread "t2")).Turns.Head.Items
          |> List.find (function Compaction _ -> true | _ -> false) with
    | Compaction(id, "summary janus-0.7", through) ->
        Assert.Equal("t2:k1", id)
        Assert.Equal("t2:turn1", through)
    | other -> failwithf "expected remapped Compaction, got %A" other

[<Fact>]
let oldRolloutWithoutCompactionStillReplays () =
    let session =
        Reducer.replay
            [ ThreadCreated("t1", "First", "ws", "coding")
              TurnStarted("t1", "turn1", "hello")
              ItemUpserted("t1", "turn1", AgentMessage("a1", "done"))
              TurnCompleted("t1", "turn1") ]

    let items = (Option.get (session.TryThread "t1")).Turns.Head.Items
    Assert.Equal(2, items.Length)
    Assert.Empty(items |> List.choose (function Compaction _ -> Some 1 | _ -> None))

[<Fact>]
let queuePendingIsNotAnItem () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "First", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "hello")))
        |> fun s -> unwrap (Reducer.reduce s (ThreadPromptQueued("t1", "janus-0.8")))
    let thread = Option.get (session.TryThread "t1")
    Assert.Equal<string list>([ "janus-0.8" ], thread.QueuedText)
    Assert.Equal(1, thread.Turns.Length)
    match Codec.ofDto (Codec.toDto (ThreadPromptQueued("t1", "janus-0.8"))) with
    | ThreadPromptQueued("t1", "janus-0.8") -> ()
    | other -> failwithf "codec %A" other
    let two = unwrap (Reducer.reduce session (ThreadPromptQueued("t1", "again")))
    Assert.Equal<string list>([ "janus-0.8"; "again" ], (Option.get (two.TryThread "t1")).QueuedText)
    let consumed = unwrap (Reducer.reduce two (ThreadPromptConsumed "t1"))
    Assert.Equal<string list>([ "again" ], (Option.get (consumed.TryThread "t1")).QueuedText)
    let cleared = unwrap (Reducer.reduce two (ThreadPromptCleared "t1"))
    Assert.Equal<string list>([], (Option.get (cleared.TryThread "t1")).QueuedText)

[<Fact>]
let turnStartedRenamesDefaultThreadTitle () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "Thread", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "remember janus-0.11, do not write a file")))
    Assert.Equal("remember janus-0.11, do not write a file", (Option.get (session.TryThread "t1")).Title)

[<Fact>]
let turnStartedLeavesCustomTitleAlone () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "Mine", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "remember janus-0.11")))
    Assert.Equal("Mine", (Option.get (session.TryThread "t1")).Title)

[<Fact>]
let secondTurnStartedDoesNotRename () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "Thread", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "first prompt")))
        |> fun s -> unwrap (Reducer.reduce s (TurnCompleted("t1", "turn1")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn2", "second prompt")))
    Assert.Equal("first prompt", (Option.get (session.TryThread "t1")).Title)

[<Fact>]
let turnStartedStripsNewlinesAndTruncatesTo60 () =
    let prompt = "keep janus-0.11\n" + String.replicate 80 "x"
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "Thread", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", prompt)))
    let title = (Option.get (session.TryThread "t1")).Title
    Assert.DoesNotContain("\n", title)
    Assert.Equal(60, title.Length)
    Assert.StartsWith("keep janus-0.11", title)

[<Fact>]
let blankTitleIsTreatedAsDefault () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "  ", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "named")))
    Assert.Equal("named", (Option.get (session.TryThread "t1")).Title)

[<Fact>]
let turnFailedStoresErrorAndAllowsNextTurn () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "Thread", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "hello")))
        |> fun s -> unwrap (Reducer.reduce s (TurnFailed("t1", "turn1", "boom janus-0.12")))
    let turn = (Option.get (session.TryThread "t1")).Turns.Head
    Assert.Equal(TurnStatus.Failed, turn.Status)
    Assert.Equal(Some "boom janus-0.12", turn.Error)
    let next = unwrap (Reducer.reduce session (TurnStarted("t1", "turn2", "again")))
    Assert.Equal(2, (Option.get (next.TryThread "t1")).Turns.Length)
    match Codec.ofDto (Codec.toDto (TurnFailed("t1", "turn1", "boom janus-0.12"))) with
    | TurnFailed("t1", "turn1", "boom janus-0.12") -> ()
    | other -> failwithf "codec %A" other

[<Fact>]
let turnAbortedStoresErrorAndBlankHasNone () =
    let interrupted =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "Thread", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "hello")))
        |> fun s -> unwrap (Reducer.reduce s (TurnAborted("t1", "turn1", "interrupted")))
    let turn = (Option.get (interrupted.TryThread "t1")).Turns.Head
    Assert.Equal(TurnStatus.Aborted, turn.Status)
    Assert.Equal(Some "interrupted", turn.Error)
    let leftover =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "Thread", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "hello")))
        |> fun s -> unwrap (Reducer.reduce s (TurnAborted("t1", "turn1", "leftover")))
    Assert.Equal(Some "leftover", (Option.get (leftover.TryThread "t1")).Turns.Head.Error)
    let blank =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "Thread", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "hello")))
        |> fun s -> unwrap (Reducer.reduce s (TurnAborted("t1", "turn1", "")))
    Assert.Equal(None, (Option.get (blank.TryThread "t1")).Turns.Head.Error)
    let next = unwrap (Reducer.reduce interrupted (TurnStarted("t1", "turn2", "again")))
    Assert.Equal(2, (Option.get (next.TryThread "t1")).Turns.Length)
    match Codec.ofDto (Codec.toDto (TurnAborted("t1", "turn1", "interrupted"))) with
    | TurnAborted("t1", "turn1", "interrupted") -> ()
    | other -> failwithf "codec %A" other
    match Codec.ofDto { Codec.emptyDto with Type = "TurnAborted"; ThreadId = "t1"; TurnId = "turn1" } with
    | TurnAborted("t1", "turn1", "") -> ()
    | other -> failwithf "legacy %A" other

[<Fact>]
let turnCompletedHasNoError () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "Thread", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "hello")))
        |> fun s -> unwrap (Reducer.reduce s (TurnCompleted("t1", "turn1")))
    Assert.Equal(None, (Option.get (session.TryThread "t1")).Turns.Head.Error)

[<Fact>]
let focusedThreadIdIsNoneUntilFirstTurnStarted () =
    Assert.Equal(None, Session.empty.FocusedThreadId)
    let created =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "First", "ws", "coding")))
    Assert.Equal(None, created.FocusedThreadId)

[<Fact>]
let turnStartedSetsFocusedThreadId () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "First", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "hello")))
    Assert.Equal(Some "t1", session.FocusedThreadId)

[<Fact>]
let threadCreatedLeavesFocusedThreadId () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "First", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "hello")))
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t2", "Second", "ws", "coding")))
    Assert.Equal(Some "t1", session.FocusedThreadId)

[<Fact>]
let replayTurnStartedRestoresFocusedThreadId () =
    let session =
        Reducer.replay
            [ ThreadCreated("t1", "A", "ws", "coding")
              TurnStarted("t1", "turn1", "hello")
              TurnCompleted("t1", "turn1")
              ThreadCreated("t2", "B", "ws", "coding") ]
    Assert.Equal(Some "t1", session.FocusedThreadId)

[<Fact>]
let threadTitleSetWritesTitle () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "Thread", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (ThreadTitleSet("t1", "janus-0.21")))
    Assert.Equal("janus-0.21", (Option.get (session.TryThread "t1")).Title)

[<Fact>]
let threadTitleSetRejectsBlankAndLeavesTitle () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "Mine", "ws", "coding")))
    match Reducer.reduce session (ThreadTitleSet("t1", "  \n\t ")) with
    | Error(EmptyTitle "t1") ->
        Assert.Equal("Mine", (Option.get (session.TryThread "t1")).Title)
        Assert.Equal("Mine", (Option.get ((Reducer.apply session (ThreadTitleSet("t1", "   "))).TryThread "t1")).Title)
    | other -> failwithf "expected EmptyTitle, got %A" other

[<Fact>]
let threadTitleSetFlattensNewlinesWithoutClipping () =
    let title = "janus-0.21 keep\n" + String.replicate 70 "x"
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "Thread", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (ThreadTitleSet("t1", title)))
    let written = (Option.get (session.TryThread "t1")).Title
    Assert.DoesNotContain("\n", written)
    Assert.StartsWith("janus-0.21 keep", written)
    Assert.True(written.Length > 60)

[<Fact>]
let turnStartedDoesNotOverwriteSetTitle () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "Thread", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (ThreadTitleSet("t1", "janus-0.21")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "first prompt")))
        |> fun s -> unwrap (Reducer.reduce s (TurnCompleted("t1", "turn1")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn2", "second prompt")))
    Assert.Equal("janus-0.21", (Option.get (session.TryThread "t1")).Title)

[<Fact>]
let threadTitleSetRoundtripsCodec () =
    match Codec.ofDto (Codec.toDto (ThreadTitleSet("t1", "janus-0.21"))) with
    | ThreadTitleSet("t1", "janus-0.21") -> ()
    | other -> failwithf "codec %A" other

[<Fact>]
let threadTitleSetMissingThreadIsNotFound () =
    match Reducer.reduce Session.empty (ThreadTitleSet("missing", "janus-0.21")) with
    | Error(ThreadNotFound "missing") -> ()
    | other -> failwithf "expected ThreadNotFound, got %A" other

[<Fact>]
let threadDeletedDropsIdleThreadAndMovesFocus () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "A", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "hi")))
        |> fun s -> unwrap (Reducer.reduce s (TurnCompleted("t1", "turn1")))
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t2", "B", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (ThreadDeleted "t1"))
    Assert.True((session.TryThread "t1").IsNone)
    Assert.True((session.TryThread "t2").IsSome)
    Assert.Equal(Some "t2", session.FocusedThreadId)

[<Fact>]
let threadDeletedBusyIsTurnAlreadyActive () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "A", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "hi")))
    match Reducer.reduce session (ThreadDeleted "t1") with
    | Error(TurnAlreadyActive "t1") -> Assert.True((session.TryThread "t1").IsSome)
    | other -> failwithf "expected TurnAlreadyActive, got %A" other

[<Fact>]
let threadDeletedRoundtripsCodec () =
    match Codec.ofDto (Codec.toDto (ThreadDeleted "t1")) with
    | ThreadDeleted "t1" -> ()
    | other -> failwithf "codec %A" other


[<Fact>]
let threadMcpAttachedStoresBindingAndClears () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "A", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (ThreadMcpAttached("t1", "desk", "echo", "")))
    let thread = Option.get (session.TryThread "t1")
    Assert.Equal("desk", thread.McpBindings.Head.Name)
    Assert.Equal(ThreadMcp.definitionId "desk" "echo" "", thread.McpBindings.Head.DefinitionId)
    Assert.Equal(McpTrust.Pending, thread.McpBindings.Head.Trust)
    let two = unwrap (Reducer.reduce session (ThreadMcpAttached("t1", "desk2", "echo", "")))
    Assert.Equal(2, (Option.get (two.TryThread "t1")).McpBindings.Length)
    let cleared = unwrap (Reducer.reduce two (ThreadMcpCleared "t1"))
    Assert.Equal(0, (Option.get (cleared.TryThread "t1")).McpBindings.Length)

[<Fact>]
let threadMcpAttachedSameNameReplacesBinding () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "A", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (ThreadMcpAttached("t1", "desk", "echo", "")))
        |> fun s -> unwrap (Reducer.reduce s (ThreadMcpAttached("t1", "desk", "false", "x")))
    let bindings = (Option.get (session.TryThread "t1")).McpBindings
    Assert.Equal(1, bindings.Length)
    Assert.Equal("desk", bindings.Head.Name)
    Assert.Equal(ThreadMcp.definitionId "desk" "false" "x", bindings.Head.DefinitionId)
    Assert.Equal(McpTrust.Pending, bindings.Head.Trust)

[<Fact>]
let threadMcpAttachedRoundtripsCodec () =
    let dto = Codec.toDto (ThreadMcpAttached("t1", "desk", "echo", "a"))
    Assert.Equal("", dto.Command)
    Assert.Equal("", dto.Text)
    match Codec.ofDto dto with
    | ThreadMcpRegistered("t1", "desk", id) when id = ThreadMcp.definitionId "desk" "echo" "a" -> ()
    | other -> failwithf "codec %A" other

[<Fact>]
let threadMcpDetachedRemovesOneBinding () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "A", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (ThreadMcpAttached("t1", "desk", "echo", "")))
        |> fun s -> unwrap (Reducer.reduce s (ThreadMcpAttached("t1", "desk2", "echo", "")))
    let detached = unwrap (Reducer.reduce session (ThreadMcpDetached("t1", "desk2")))
    let leftover = (Option.get (detached.TryThread "t1")).McpBindings
    Assert.Equal(1, leftover.Length)
    Assert.Equal("desk", leftover.Head.Name)
    let missing = unwrap (Reducer.reduce detached (ThreadMcpDetached("t1", "nope")))
    Assert.Equal(1, (Option.get (missing.TryThread "t1")).McpBindings.Length)

[<Fact>]
let threadMcpDetachedRoundtripsCodec () =
    match Codec.ofDto (Codec.toDto (ThreadMcpDetached("t1", "desk2"))) with
    | ThreadMcpDetached("t1", "desk2") -> ()
    | other -> failwithf "codec %A" other

[<Fact>]
let threadMcpTrustIsVersionedAndNotInheritedByForkOrWorkspaceChange () =
    let id = ThreadMcp.definitionId "desk" "echo" "a"
    let initial = Reducer.replay [
        ThreadCreated("t1", "A", "ws", "coding")
        ThreadMcpRegistered("t1", "desk", id)
        ThreadMcpTrustChanged("t1", "desk", "stale", McpTrust.Trusted)
    ]
    Assert.Equal(McpTrust.Pending, (Option.get (initial.TryThread "t1")).McpBindings.Head.Trust)
    let trusted = unwrap (Reducer.reduce initial (ThreadMcpTrustChanged("t1", "desk", id, McpTrust.Trusted)))
    let same = unwrap (Reducer.reduce trusted (ThreadWorkspaceSet("t1", "ws")))
    Assert.Equal(McpTrust.Trusted, (Option.get (same.TryThread "t1")).McpBindings.Head.Trust)
    let moved = unwrap (Reducer.reduce same (ThreadWorkspaceSet("t1", "other")))
    Assert.Equal(McpTrust.Pending, (Option.get (moved.TryThread "t1")).McpBindings.Head.Trust)
    let complete = Reducer.replay [ ThreadCreated("t1", "A", "ws", "coding"); ThreadMcpRegistered("t1", "desk", id);
                                    ThreadMcpTrustChanged("t1", "desk", id, McpTrust.Trusted);
                                    TurnStarted("t1", "u", "hello"); TurnCompleted("t1", "u") ]
    let fork = unwrap (Reducer.reduce complete (ThreadForked("t2", "t1", "u")))
    Assert.Equal(McpTrust.Pending, (Option.get (fork.TryThread "t2")).McpBindings.Head.Trust)

[<Fact>]
let threadWorkspaceSetWritesPath () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "Thread", "ws-a", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (ThreadWorkspaceSet("t1", "ws-b")))
    Assert.Equal("ws-b", (Option.get (session.TryThread "t1")).Workspace)

[<Fact>]
let threadWorkspaceSetRejectsBusyThread () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "Thread", "ws-a", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "hi")))
    match Reducer.reduce session (ThreadWorkspaceSet("t1", "ws-b")) with
    | Error(TurnAlreadyActive "t1") -> Assert.Equal("ws-a", (Option.get (session.TryThread "t1")).Workspace)
    | other -> failwithf "expected TurnAlreadyActive, got %A" other

[<Fact>]
let threadWorkspaceSetRoundtripsCodec () =
    match Codec.ofDto (Codec.toDto (ThreadWorkspaceSet("t1", "ws-b"))) with
    | ThreadWorkspaceSet("t1", "ws-b") -> ()
    | other -> failwithf "codec %A" other

[<Fact>]
let threadWorkModeSetUpdatesIsIdempotentAndForkPreserves () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "Thread", "ws-a", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "hi")))
        |> fun s -> unwrap (Reducer.reduce s (TurnCompleted("t1", "turn1")))
        |> fun s -> unwrap (Reducer.reduce s (ThreadWorkModeSet("t1", Some "plan")))
    Assert.Equal(Some "plan", (Option.get (session.TryThread "t1")).WorkMode)
    let idempotent = unwrap (Reducer.reduce session (ThreadWorkModeSet("t1", Some "plan")))
    Assert.True(obj.ReferenceEquals(session, idempotent))
    let forked = unwrap (Reducer.reduce session (ThreadForked("t2", "t1", "turn1")))
    Assert.Equal(Some "plan", (Option.get (forked.TryThread "t2")).WorkMode)

[<Fact>]
let threadApprovalPolicySetUpdatesIsIdempotentAndForkPreserves () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "Thread", "ws-a", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "hi")))
        |> fun s -> unwrap (Reducer.reduce s (TurnCompleted("t1", "turn1")))
        |> fun s -> unwrap (Reducer.reduce s (ThreadApprovalPolicySet("t1", Some "auto")))
    Assert.Equal(Some "auto", (Option.get (session.TryThread "t1")).ApprovalPolicy)
    let idempotent = unwrap (Reducer.reduce session (ThreadApprovalPolicySet("t1", Some "auto")))
    Assert.True(obj.ReferenceEquals(session, idempotent))
    let forked = unwrap (Reducer.reduce session (ThreadForked("t2", "t1", "turn1")))
    Assert.Equal(Some "auto", (Option.get (forked.TryThread "t2")).ApprovalPolicy)

[<Fact>]
let threadModelOptionsSetUpdatesIsIdempotentAndForkPreserves () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "Thread", "ws-a", "coding")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "hi")))
        |> fun s -> unwrap (Reducer.reduce s (TurnCompleted("t1", "turn1")))
        |> fun s -> unwrap (Reducer.reduce s (ThreadModelOptionsSet("t1", Some "xhigh", Some 500_000, Some true)))
    let thread = Option.get (session.TryThread "t1")
    Assert.Equal(Some "xhigh", thread.ThinkingLevel)
    Assert.Equal(Some 500_000, thread.ContextWindowTokens)
    Assert.Equal(Some true, thread.FastMode)
    let idempotent = unwrap (Reducer.reduce session (ThreadModelOptionsSet("t1", Some "xhigh", Some 500_000, Some true)))
    Assert.True(obj.ReferenceEquals(session, idempotent))
    let forked = unwrap (Reducer.reduce session (ThreadForked("t2", "t1", "turn1")))
    let forkedThread = Option.get (forked.TryThread "t2")
    Assert.Equal(Some "xhigh", forkedThread.ThinkingLevel)
    Assert.Equal(Some 500_000, forkedThread.ContextWindowTokens)
    Assert.Equal(Some true, forkedThread.FastMode)

[<Fact>]
let reduceAtAndReplayStampedTrackCreatedAndUpdatedTimestamps () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduceAt (Some 1000L) s (ThreadCreated("t1", "First", "ws", "coding")))
        |> fun s -> unwrap (Reducer.reduceAt (Some 2000L) s (TurnStarted("t1", "turn1", "hi")))
        |> fun s -> unwrap (Reducer.reduceAt (Some 3000L) s (TurnCompleted("t1", "turn1")))
        |> fun s -> unwrap (Reducer.reduceAt (Some 4000L) s (ThreadPinnedSet("t1", true)))
        |> fun s -> unwrap (Reducer.reduceAt (Some 4500L) s (ThreadArchivedSet("t1", true)))
    let t1 = Option.get (session.TryThread "t1")
    Assert.Equal(Some 1000L, t1.CreatedAtUtc)
    Assert.Equal(Some 3000L, t1.UpdatedAtUtc)

    let titled = unwrap (Reducer.reduceAt (Some 5000L) session (ThreadTitleSet("t1", "Renamed")))
    Assert.Equal(Some 1000L, (Option.get (titled.TryThread "t1")).CreatedAtUtc)
    Assert.Equal(Some 5000L, (Option.get (titled.TryThread "t1")).UpdatedAtUtc)

    let forked = unwrap (Reducer.reduceAt (Some 6000L) titled (ThreadForked("t2", "t1", "turn1")))
    let t2 = Option.get (forked.TryThread "t2")
    Assert.Equal(Some 6000L, t2.CreatedAtUtc)
    Assert.Equal(Some 6000L, t2.UpdatedAtUtc)

    let replayed =
        Reducer.replayStamped
            [ ThreadCreated("t1", "First", "ws", "coding"), Some 100L
              TurnStarted("t1", "turn1", "hi"), Some 200L
              ThreadPinnedSet("t1", true), Some 999L ]
    let rt1 = Option.get (replayed.TryThread "t1")
    Assert.Equal(Some 100L, rt1.CreatedAtUtc)
    Assert.Equal(Some 200L, rt1.UpdatedAtUtc)

[<Fact>]
let pelicanTemporaryGrantNeverRevivesRevokedAuthorization () =
    let apply s a = unwrap (Reducer.reduce s a)
    let s = apply (pendingWrite Session.empty) (ApprovalResolved("t1","turn1","ap1", AcceptForSession))
    let s = apply s (TurnCompleted("t1","turn1"))
    let forked = apply s (ThreadForked("fresh","t1","turn1"))
    Assert.Equal<string list>(["WriteFile"], ThreadGrants.effective (Option.get (forked.TryThread "t1")))
    Assert.Empty(ThreadGrants.effective (Option.get (forked.TryThread "fresh")))
    let again = apply forked (TurnStarted("fresh","turn2","next"))
    let rolled = apply (apply again (TurnCompleted("fresh","turn2"))) (ThreadRolledBack("fresh",1))
    Assert.Empty(ThreadGrants.effective (Option.get (rolled.TryThread "fresh")))
    let s = apply s (ThreadGrantRevoked("t1","WriteFile"))
    let s = apply s (TurnStarted("t1","turn2","again"))
    let s = apply s (ItemUpserted("t1","turn2",Approval("x","x","WriteFile","ok",ApprovalStatus.Pending)))
    let s = apply s (ApprovalResolved("t1","turn2","x", AcceptForTurn))
    let thread = Option.get (s.TryThread "t1")
    Assert.Empty(ThreadGrants.live thread)
    Assert.Equal<string list>(["WriteFile"], ThreadGrants.effective thread)
    let s = apply s (TurnFailed("t1","turn2","failure"))
    Assert.Empty(ThreadGrants.effective (Option.get (s.TryThread "t1")))
    let s = apply s (ThreadRolledBack("t1",1))
    let s = apply s (ThreadForked("fork","t1","turn1"))
    for t in s.Threads do Assert.Empty(ThreadGrants.effective t)
