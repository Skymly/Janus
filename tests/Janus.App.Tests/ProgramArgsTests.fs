module Janus.App.Tests.ProgramArgsTests

open Xunit
open Janus.App

[<Fact>]
let fakeFlagDoesNotBecomeWorkspace () =
    let fake, workspace = ProgramArgs.parse [| "--fake"; "C:\\work" |]
    Assert.True(fake)
    Assert.Equal("C:\\work", workspace)
