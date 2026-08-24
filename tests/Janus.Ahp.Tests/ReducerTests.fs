module Janus.Ahp.Tests.ReducerTests

open Xunit
open Janus.Ahp

let private unwrap result =
    match result with
    | Ok value -> value
    | Error error -> failwithf "unexpected reduce error: %A" error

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
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "First", "ws")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "hello")))
        |> fun s ->
            unwrap (
                Reducer.reduce
                    s
                    (ItemUpserted("t1", "turn1", Approval("ap1", "ap1", "write", "write file", Pending))))
        |> fun s -> unwrap (Reducer.reduce s (TurnCompleted("t1", "turn1")))

    match Reducer.reduce session (ApprovalResolved("t1", "turn1", "ap1", true)) with
    | Error(TurnNotActive("t1", "turn1")) -> ()
    | other -> failwithf "expected TurnNotActive, got %A" other
