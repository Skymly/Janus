module Janus.App.Tests.ChromeTests

open Avalonia.Input
open Xunit
open Janus.Ahp
open Janus.App
open Janus.App.Shell
open Janus.App.Tests.WalkthroughHarness
open Janus.Runtime

let private thread title mode =
    { Id = "t"
      Title = title
      Workspace = "ws"
      Mode = mode
      ForkedFrom = None
      Turns = []
      QueuedText = []
      McpBindings = []
      ForgottenKinds = [] }

[<Fact>]
let chromeDefaultsOpenRailAndWorkspaceWithCollapsedBottom () =
    let chrome = Chrome.defaults
    Assert.True(chrome.RailOpen)
    Assert.True(chrome.WorkspaceOpen)
    Assert.False(chrome.BottomOpen)
    Assert.Equal(260., chrome.RailWidth)
    Assert.Equal(280., chrome.WorkspaceWidth)

[<Fact>]
let chromeToggleAndClampStayOnThisWindow () =
    let closed = Chrome.defaults |> Chrome.toggleRail |> Chrome.toggleWorkspace
    Assert.False(closed.RailOpen)
    Assert.False(closed.WorkspaceOpen)
    Assert.Equal(Chrome.minRailWidth, (Chrome.setRailWidth 10. Chrome.defaults).RailWidth)
    Assert.Equal(Chrome.minWorkspaceWidth, (Chrome.setWorkspaceWidth 10. Chrome.defaults).WorkspaceWidth)
    Assert.Equal(320., (Chrome.setRailWidth 320. Chrome.defaults).RailWidth)
    Assert.True(Chrome.isToggleRail Key.B KeyModifiers.Control)
    Assert.True(Chrome.isToggleWorkspace Key.B (KeyModifiers.Control ||| KeyModifiers.Alt))
    Assert.False(Chrome.isToggleRail Key.B (KeyModifiers.Control ||| KeyModifiers.Alt))
    Assert.False(Chrome.isToggleWorkspace Key.B KeyModifiers.Control)

[<Fact>]
let headerShowsTitleAndModeOrEmpty () =
    let empty = Chrome.header None
    Assert.True(empty.Empty)
    Assert.Equal("", empty.Title)
    let shown = Chrome.header (Some (thread "Alpha" "coding"))
    Assert.False(shown.Empty)
    Assert.Equal("Alpha", shown.Title)
    Assert.Equal("coding", shown.Mode)

[<Fact>]
let shellChromeIsPerWindowAndViewRendersClosedPanes () =
    task {
        use harness = new Harness("janus-chrome-", ScriptedTurnEngine())
        use other = harness.Host.Subscribe()
        let mutable a, _ = init harness.Host harness.Workspace
        let mutable b, _ = init other harness.Workspace
        Assert.True(a.Chrome.RailOpen)
        Assert.True(a.Chrome.WorkspaceOpen)
        Assert.False(a.Chrome.BottomOpen)
        Assert.Equal(Chrome.defaults.RailWidth, a.Chrome.RailWidth)
        a <- fst (update ToggleRail a)
        a <- fst (update ToggleWorkspace a)
        a <- fst (update (SetRailWidth 40.) a)
        a <- fst (update (SetWorkspaceWidth 40.) a)
        Assert.False(a.Chrome.RailOpen)
        Assert.False(a.Chrome.WorkspaceOpen)
        Assert.Equal(Chrome.minRailWidth, a.Chrome.RailWidth)
        Assert.Equal(Chrome.minWorkspaceWidth, a.Chrome.WorkspaceWidth)
        Assert.True(b.Chrome.RailOpen)
        Assert.True(b.Chrome.WorkspaceOpen)
        Assert.Equal(Chrome.defaults.RailWidth, b.Chrome.RailWidth)
        view a ignore |> ignore
        view b ignore |> ignore
        a <- fst (update NewThread a)
        let header = Chrome.header (a.SelectedThreadId |> Option.bind a.Client.Snapshot.TryThread)
        Assert.False(header.Empty)
        Assert.Equal("coding", header.Mode)
        view a ignore |> ignore
        a <- fst (update ToggleRail a)
        a <- fst (update ToggleWorkspace a)
        view a ignore |> ignore
    }
