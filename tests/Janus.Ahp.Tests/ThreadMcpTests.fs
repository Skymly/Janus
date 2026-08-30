module Janus.Ahp.Tests.ThreadMcpTests

open Xunit
open Janus.Ahp

[<Fact>]
let attachAppendsBindings () =
    let once = ThreadMcp.attach ThreadMcp.empty "desk" "echo" ""
    let twice = ThreadMcp.attach once "desk2" "echo" "a"
    Assert.Equal(2, twice.Length)
    Assert.Equal("desk", twice.Head.Name)
    Assert.Equal("desk2", twice[1].Name)
    Assert.Equal("a", twice[1].Args)

[<Fact>]
let decodePrefersRowsOverLegacyTriple () =
    let rows =
        [| { Name = "desk"; Command = "echo"; Args = "" }
           { Name = "desk2"; Command = "echo"; Args = "" } |]
    let decoded = ThreadMcp.decode rows "old" "legacy" "x"
    Assert.Equal(2, decoded.Length)
    Assert.Equal("desk", decoded.Head.Name)

[<Fact>]
let decodeFallsBackToLegacyTriple () =
    let decoded = ThreadMcp.decode [||] "desk" "echo" "args"
    Assert.Equal(1, decoded.Length)
    Assert.Equal("desk", decoded.Head.Name)
    Assert.Equal("echo", decoded.Head.Command)
    Assert.Equal("args", decoded.Head.Args)

[<Fact>]
let decodeEmptyWhenNoRowsAndNoCommand () =
    Assert.Empty(ThreadMcp.decode [||] "desk" "" "")

[<Fact>]
let legacyHeadReadsFirstBinding () =
    let bindings = ThreadMcp.attach ThreadMcp.empty "desk" "echo" "x"
    let name, command, args = ThreadMcp.legacyHead bindings
    Assert.Equal("desk", name)
    Assert.Equal("echo", command)
    Assert.Equal("x", args)
    Assert.Equal(("", "", ""), ThreadMcp.legacyHead ThreadMcp.empty)

[<Fact>]
let detachRemovesMatchingNameAndLeavesOthers () =
    let two = ThreadMcp.attach ThreadMcp.empty "desk" "echo" ""
              |> fun once -> ThreadMcp.attach once "desk2" "echo" "a"
    let leftover = ThreadMcp.detach two "desk2"
    Assert.Equal(1, leftover.Length)
    Assert.Equal("desk", leftover.Head.Name)
    Assert.Equal(2, (ThreadMcp.detach two "missing").Length)
    Assert.Empty(ThreadMcp.detach leftover "desk")
