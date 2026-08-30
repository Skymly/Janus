module Janus.Ahp.Tests.ThreadQueueTests

open Xunit
open Janus.Ahp

[<Fact>]
let enqueueAppendsAndHeadReadsFirst () =
    let once = ThreadQueue.enqueue ThreadQueue.empty "first"
    let twice = ThreadQueue.enqueue once "second"
    Assert.Equal(2, twice.Length)
    Assert.Equal("first", ThreadQueue.head twice)
    Assert.Null(ThreadQueue.head ThreadQueue.empty)

[<Fact>]
let dropRemovesHeadAndLeavesRest () =
    let two = ThreadQueue.enqueue ThreadQueue.empty "first" |> fun once -> ThreadQueue.enqueue once "second"
    let leftover = ThreadQueue.drop two
    Assert.Equal<string list>([ "second" ], leftover)
    Assert.Empty(ThreadQueue.drop leftover)
    Assert.Empty(ThreadQueue.drop ThreadQueue.empty)

[<Fact>]
let clearEmptiesList () =
    let two = ThreadQueue.enqueue ThreadQueue.empty "first"
    Assert.Empty(ThreadQueue.clear)

[<Fact>]
let decodePrefersRowsOverLegacyHead () =
    let decoded = ThreadQueue.decode [| "first"; "second" |] "legacy"
    Assert.Equal<string list>([ "first"; "second" ], decoded)

[<Fact>]
let decodeFallsBackToLegacyHead () =
    Assert.Equal<string list>([ "legacy" ], ThreadQueue.decode [||] "legacy")
    Assert.Empty(ThreadQueue.decode [||] "")
