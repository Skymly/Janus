module Janus.Ahp.Tests.SessionMcpTests

open Xunit
open Janus.Ahp

[<Fact>]
let attachAppendsBindings () =
    let once = SessionMcp.attach SessionMcp.empty "desk" "echo" ""
    let twice = SessionMcp.attach once "desk2" "echo" "a"
    Assert.Equal(2, twice.Length)
    Assert.Equal("desk", twice.Head.Name)
    Assert.Equal("desk2", twice[1].Name)
    Assert.Equal(SessionMcp.definitionId "desk2" "echo" "a", twice[1].DefinitionId)
    Assert.Equal(McpTrust.Pending, twice[1].Trust)

[<Fact>]
let decodePrefersRowsOverLegacyTriple () =
    let rows =
        [| SessionMcp.binding "desk" "echo" ""
           SessionMcp.binding "desk2" "echo" "" |]
    let decoded = SessionMcp.decode rows "old" "legacy" "x"
    Assert.Equal(2, decoded.Length)
    Assert.Equal("desk", decoded.Head.Name)

[<Fact>]
let decodeFallsBackToLegacyTriple () =
    let decoded = SessionMcp.decode [||] "desk" "echo" "args"
    Assert.Equal(1, decoded.Length)
    Assert.Equal("desk", decoded.Head.Name)
    Assert.Equal(SessionMcp.definitionId "desk" "echo" "args", decoded.Head.DefinitionId)
    Assert.Equal(McpTrust.Pending, decoded.Head.Trust)

[<Fact>]
let decodeEmptyWhenNoRowsAndNoCommand () =
    Assert.Empty(SessionMcp.decode [||] "desk" "" "")

[<Fact>]
let definitionIdEncodesFieldsWithoutAmbiguity () =
    Assert.NotEqual<string>(SessionMcp.definitionId "ab" "c" "", SessionMcp.definitionId "a" "bc" "")
    Assert.Equal(64, (SessionMcp.definitionId "desk" "echo" "x").Length)

[<Fact>]
let detachRemovesMatchingNameAndLeavesOthers () =
    let two = SessionMcp.attach SessionMcp.empty "desk" "echo" ""
              |> fun once -> SessionMcp.attach once "desk2" "echo" "a"
    let leftover = SessionMcp.detach two "desk2"
    Assert.Equal(1, leftover.Length)
    Assert.Equal("desk", leftover.Head.Name)
    Assert.Equal(2, (SessionMcp.detach two "missing").Length)
    Assert.Empty(SessionMcp.detach leftover "desk")
