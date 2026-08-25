module Janus.Ahp.Tests.ModeTests

open Xunit
open Janus.Ahp

let private unwrap result =
    match result with
    | Ok value -> value
    | Error error -> failwithf "unexpected reduce error: %A" error

[<Fact>]
let createdThreadKeepsModeAndForkInheritsIt () =
    let session =
        Session.empty
        |> fun s -> unwrap (Reducer.reduce s (ThreadCreated("t1", "Notes", "ws", "cowork")))
        |> fun s -> unwrap (Reducer.reduce s (TurnStarted("t1", "turn1", "hello")))
        |> fun s -> unwrap (Reducer.reduce s (ItemUpserted("t1", "turn1", AgentMessage("a1", "done"))))
        |> fun s -> unwrap (Reducer.reduce s (TurnCompleted("t1", "turn1")))

    let source = Option.get (session.TryThread "t1")
    Assert.Equal("cowork", source.Mode)

    let forked = unwrap (Reducer.reduce session (ThreadForked("t2", "t1", "turn1")))
    let child = Option.get (forked.TryThread "t2")
    Assert.Equal(source.Mode, child.Mode)
    Assert.Equal("cowork", child.Mode)

[<Fact>]
let missingModeOnOldThreadCreatedReplaysAsCoding () =
    let dto =
        { Codec.emptyDto with
            Type = "ThreadCreated"
            ThreadId = "old"
            Title = "Legacy"
            Workspace = "ws" }

    match Codec.ofDto dto with
    | ThreadCreated("old", "Legacy", "ws", "coding") -> ()
    | other -> failwithf "expected coding fallback, got %A" other

    let replayed = Reducer.replay [ Codec.ofDto dto ]
    let thread = Option.get (replayed.TryThread "old")
    Assert.Equal("coding", thread.Mode)

[<Fact>]
let codecAppendsModeWithoutRewritingOtherFields () =
    match Codec.ofDto (Codec.toDto (ThreadCreated("t1", "Notes", "ws", "cowork"))) with
    | ThreadCreated("t1", "Notes", "ws", "cowork") -> ()
    | other -> failwithf "expected cowork ThreadCreated, got %A" other

    let dto = Codec.toDto (ThreadCreated("t1", "Notes", "ws", "cowork"))
    Assert.Equal("ThreadCreated", dto.Type)
    Assert.Equal("t1", dto.ThreadId)
    Assert.Equal("Notes", dto.Title)
    Assert.Equal("ws", dto.Workspace)
    Assert.Equal("cowork", dto.Mode)
