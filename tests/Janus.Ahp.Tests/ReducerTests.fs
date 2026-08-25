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
                (ItemUpserted("t1", "turn1", Approval("ap1", "ap1", "WriteFile", "write file", Pending))))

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

    Assert.Equal<string list>([ "WriteFile" ], thread.GrantedKinds)

    let replayed =
        Reducer.replay
            [ ThreadCreated("t1", "First", "ws", "coding")
              TurnStarted("t1", "turn1", "hello")
              ItemUpserted("t1", "turn1", Approval("ap1", "ap1", "WriteFile", "write file", Pending))
              ApprovalResolved("t1", "turn1", "ap1", AcceptForSession) ]

    Assert.Equal<string list>([ "WriteFile" ], (Option.get (replayed.TryThread "t1")).GrantedKinds)

[<Fact>]
let acceptOnceDoesNotGrantTheThread () =
    let session =
        pendingWrite Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ApprovalResolved("t1", "turn1", "ap1", Accept)))

    let thread = Option.get (session.TryThread "t1")
    match List.exactlyOne thread.Turns.Head.Items.Tail with
    | Approval(_, "ap1", "WriteFile", _, Accepted) -> ()
    | other -> failwithf "expected Accepted approval, got %A" other

    Assert.Empty(thread.GrantedKinds)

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
    Assert.Empty(after.GrantedKinds)
    Assert.Equal(string before.Turns.Head.Items, string after.Turns.Head.Items)

[<Fact>]
let acceptForSessionOnAbortedTurnDoesNotGrant () =
    let session =
        pendingWrite Session.empty
        |> fun s -> unwrap (Reducer.reduce s (TurnAborted("t1", "turn1")))

    let before = Option.get (session.TryThread "t1")
    match Reducer.reduce session (ApprovalResolved("t1", "turn1", "ap1", AcceptForSession)) with
    | Error(TurnNotActive("t1", "turn1")) -> ()
    | other -> failwithf "expected TurnNotActive, got %A" other

    let after = Option.get (session.TryThread "t1")
    Assert.Empty(after.GrantedKinds)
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
