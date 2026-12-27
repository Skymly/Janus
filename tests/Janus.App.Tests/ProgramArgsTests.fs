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
let missingPathCreatesWorkspaceUnderSuppliedAppDataAndPreservesExistingReadme () =
    let root = Directory.CreateTempSubdirectory("janus-args-")
    try
        let expected = Path.Combine(root.FullName, "Janus", "workspace")
        let fake, workspace = ProgramArgs.parseIn root.FullName [| "--fake" |]
        Assert.True(fake)
        Assert.Equal(expected, workspace)
        let readme = Path.Combine(workspace, "README.md")
        Assert.Equal("Janus 0.1 workspace" + Environment.NewLine, File.ReadAllText readme)
        File.WriteAllText(readme, "existing")
        ProgramArgs.parseIn root.FullName [||] |> ignore
        Assert.Equal("existing", File.ReadAllText readme)
    finally
        root.Delete(true)
