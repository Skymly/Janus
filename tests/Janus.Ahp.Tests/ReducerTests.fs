module Janus.Ahp.Tests.ReducerTests

open Xunit
open Janus.Ahp

let private unwrap result =
    match result with
    | Ok value -> value
    | Error error -> failwithf "unexpected reduce error: %A" error

let private pendingWrite session =
    session
    |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "First", "ws")))
    |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "hello")))
    |> fun s ->
        unwrap (
            Reducer.reduce
                s
                (ItemUpserted("t1", "turn1", Approval("ap1", "ap1", "WriteFile", "write file", Pending))))

[<Fact>]
let openThreadStartTurnComplete () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "First", "ws")))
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
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "First", "ws")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "hello")))

    match Reducer.reduce session (TurnStarted("t1", "turn2", "again")) with
    | Error(TurnAlreadyActive "t1") -> ()
    | other -> failwithf "expected TurnAlreadyActive, got %A" other

    let replayed =
        Reducer.replay
            [ ThreadCreated("t1", "First", "ws")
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
            [ ThreadCreated("t1", "First", "ws")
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
