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
    Assert.Equal(ThreadMcp.definitionId "desk2" "echo" "a", twice[1].DefinitionId)
    Assert.Equal(McpTrust.Pending, twice[1].Trust)

[<Fact>]
let decodePrefersRowsOverLegacyTriple () =
    let rows =
        [| ThreadMcp.binding "desk" "echo" ""
           ThreadMcp.binding "desk2" "echo" "" |]
    let decoded = ThreadMcp.decode rows "old" "legacy" "x"
    Assert.Equal(2, decoded.Length)
    Assert.Equal("desk", decoded.Head.Name)

[<Fact>]
let decodeFallsBackToLegacyTriple () =
    let decoded = ThreadMcp.decode [||] "desk" "echo" "args"
    Assert.Equal(1, decoded.Length)
    Assert.Equal("desk", decoded.Head.Name)
    Assert.Equal(ThreadMcp.definitionId "desk" "echo" "args", decoded.Head.DefinitionId)
    Assert.Equal(McpTrust.Pending, decoded.Head.Trust)

[<Fact>]
let decodeEmptyWhenNoRowsAndNoCommand () =
    Assert.Empty(ThreadMcp.decode [||] "desk" "" "")

[<Fact>]
let definitionIdEncodesFieldsWithoutAmbiguity () =
    Assert.NotEqual<string>(ThreadMcp.definitionId "ab" "c" "", ThreadMcp.definitionId "a" "bc" "")
    Assert.Equal(64, (ThreadMcp.definitionId "desk" "echo" "x").Length)

[<Fact>]
let detachRemovesMatchingNameAndLeavesOthers () =
    let two = ThreadMcp.attach ThreadMcp.empty "desk" "echo" ""
              |> fun once -> ThreadMcp.attach once "desk2" "echo" "a"
    let leftover = ThreadMcp.detach two "desk2"
    Assert.Equal(1, leftover.Length)
    Assert.Equal("desk", leftover.Head.Name)
    Assert.Equal(2, (ThreadMcp.detach two "missing").Length)
    Assert.Empty(ThreadMcp.detach leftover "desk")
