module Janus.Ahp.Tests.SessionQueueTests

open Xunit
open Janus.Ahp

[<Fact>]
let enqueueAppendsAndHeadReadsFirst () =
    let once = SessionQueue.enqueue SessionQueue.empty "first"
    let twice = SessionQueue.enqueue once "second"
    Assert.Equal(2, twice.Length)
    Assert.Equal("first", SessionQueue.head twice)
    Assert.Null(SessionQueue.head SessionQueue.empty)

[<Fact>]
let dropRemovesHeadAndLeavesRest () =
    let two = SessionQueue.enqueue SessionQueue.empty "first" |> fun once -> SessionQueue.enqueue once "second"
    let leftover = SessionQueue.drop two
    Assert.Equal<string list>([ "second" ], leftover)
    Assert.Empty(SessionQueue.drop leftover)
    Assert.Empty(SessionQueue.drop SessionQueue.empty)

[<Fact>]
let clearEmptiesList () =
    let two = SessionQueue.enqueue SessionQueue.empty "first"
    Assert.Empty(SessionQueue.clear)

[<Fact>]
let decodePrefersRowsOverLegacyHead () =
    let decoded = SessionQueue.decode [| "first"; "second" |] "legacy"
    Assert.Equal<string list>([ "first"; "second" ], decoded)

[<Fact>]
let decodeFallsBackToLegacyHead () =
    Assert.Equal<string list>([ "legacy" ], SessionQueue.decode [||] "legacy")
    Assert.Empty(SessionQueue.decode [||] "")
