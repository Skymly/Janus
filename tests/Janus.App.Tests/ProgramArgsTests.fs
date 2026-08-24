module Janus.App.Tests.ProgramArgsTests

open System
open System.IO
open Xunit
open Janus.App

[<Fact>]
let fakeFlagDoesNotBecomeWorkspace () =
    let fake, workspace = ProgramArgs.parse [| "--fake"; "C:\\work" |]
    Assert.True(fake)
    Assert.Equal("C:\\work", workspace)

[<Fact>]
let missingPathUsesAppDataWorkspace () =
    let fake, workspace = ProgramArgs.parse [| "--fake" |]
    Assert.True(fake)
    Assert.Contains(Path.Combine("Janus", "workspace"), workspace)
    Assert.True(Directory.Exists workspace)
    Assert.True(File.Exists(Path.Combine(workspace, "README.md")))
