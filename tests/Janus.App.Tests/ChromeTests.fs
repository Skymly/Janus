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
    Assert.Equal("", empty.Workspace)
    let shown = Chrome.header (Some (thread "Alpha" "coding"))
    Assert.False(shown.Empty)
    Assert.Equal("Alpha", shown.Title)
    Assert.Equal("coding", shown.Mode)
    Assert.Equal("ws", shown.Workspace)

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

[<Fact>]
let railFilterIsPerWindowAndRenameUsesSetTitle () =
    task {
        use harness = new Harness("janus-rail-", ScriptedTurnEngine())
        use other = harness.Host.Subscribe()
        let mutable a, _ = init harness.Host harness.Workspace
        let mutable b, _ = init other harness.Workspace
        a <- fst (update NewThread a)
        let first = Option.get a.SelectedThreadId
        a <- { a with TitleDraft = "Alpha" }
        a <- fst (update SetTitle a)
        a <- fst (update (ModeChanged "cowork") a)
        Assert.Equal("coding", (requireThread first a.Client).Mode)
        a <- { a with TitleDraft = "Beta" }
        a <- fst (update NewThread a)
        let second = Option.get a.SelectedThreadId
        Assert.Equal("cowork", (requireThread second a.Client).Mode)
        a <- fst (update (RailFilterChanged "Alpha") a)
        let filtered = ThreadRail.rows a.Client.Snapshot a.SelectedThreadId a.RailFilter
        Assert.Equal(1, filtered.Length)
        Assert.Equal("Alpha", filtered.Head.Title)
        Assert.Equal("", b.RailFilter)
        Assert.True((ThreadRail.rows b.Client.Snapshot b.SelectedThreadId b.RailFilter).Length >= 2)
        a <- fst (update (StartRename first) a)
        Assert.Equal(Some first, a.RenamingId)
        a <- { a with TitleDraft = "Alpha renamed" }
        a <- fst (update SetTitle a)
        Assert.Equal(None, a.RenamingId)
        Assert.Equal("Alpha renamed", (requireThread first a.Client).Title)
        let header = Chrome.header (Some (requireThread first a.Client))
        Assert.Equal("Alpha renamed", header.Title)
        view a ignore |> ignore
        view b ignore |> ignore
    }

[<Fact>]
let headerEditAndComposerOverflowStayOnThisWindow () =
    task {
        use harness = new Harness("janus-header-", ScriptedTurnEngine())
        use other = harness.Host.Subscribe()
        let mutable a, _ = init harness.Host harness.Workspace
        let mutable b, _ = init other harness.Workspace
        a <- fst (update NewThread a)
        let threadId = Option.get a.SelectedThreadId
        a <- fst (update EditTitle a)
        Assert.True(a.EditingTitle)
        a <- { a with TitleDraft = "Named" }
        a <- fst (update SetTitle a)
        Assert.False(a.EditingTitle)
        Assert.Equal("Named", (requireThread threadId a.Client).Title)
        Assert.Equal("Named", (Chrome.header (Some (requireThread threadId a.Client))).Title)
        a <- { a with Composer = "first prompt" }
        a <- fst (update RestorePrompt a)
        Assert.Equal("first prompt", a.Composer)
        a <- fst (update Send a)
        Assert.Equal("", a.Composer)
        Assert.Equal("first prompt", a.PromptHistory.Head)
        a <- fst (update RestorePrompt a)
        Assert.Equal("first prompt", a.Composer)
        Assert.Equal<string list>([], b.PromptHistory)
        a <- fst (update ToggleComposerMenu a)
        Assert.True(a.ComposerMenuOpen)
        Assert.False(b.ComposerMenuOpen)
        a <- fst (update ToggleHeaderMenu a)
        Assert.True(a.HeaderMenuOpen)
        Assert.False(a.ComposerMenuOpen)
        view a ignore |> ignore
        view b ignore |> ignore
    }

[<Fact>]
let workspaceTabIsPerWindowAndPatchesStayCollapsed () =
    task {
        use harness = new Harness("janus-tabs-", ScriptedTurnEngine())
        use other = harness.Host.Subscribe()
        let mutable a, _ = init harness.Host harness.Workspace
        let mutable b, _ = init other harness.Workspace
        Assert.Equal(Chrome.Changes, a.Chrome.WorkspaceTab)
        a <- fst (update (SelectWorkspaceTab Chrome.Plan) a)
        Assert.Equal(Chrome.Plan, a.Chrome.WorkspaceTab)
        Assert.Equal(Chrome.Changes, b.Chrome.WorkspaceTab)
        a <- fst (update (TogglePatch "n1:README.md") a)
        Assert.Equal<string list>([ "n1:README.md" ], a.ExpandedPatches)
        Assert.Equal<string list>([], b.ExpandedPatches)
        a <- fst (update NewThread a)
        a <- fst (update (SelectWorkspaceTab Chrome.Thread) a)
        view a ignore |> ignore
        view b ignore |> ignore
    }

[<Fact>]
let commandMenuFiltersAndNewThreadHitsExistingMsg () =
    task {
        Assert.Equal(8, CommandMenu.catalog.Length)
        Assert.Equal("New thread", (CommandMenu.filtered "new").Head.Title)
        Assert.True(CommandMenu.filtered "browser" |> List.isEmpty)
        use harness = new Harness("janus-cmd-", ScriptedTurnEngine())
        let mutable model, _ = init harness.Host harness.Workspace
        let before = harness.Host.Snapshot.Threads.Length
        model <- fst (update ToggleCommandMenu model)
        Assert.True(model.CommandMenuOpen)
        model <- fst (update (CommandQueryChanged "new") model)
        model <- fst (update (RunCommand "new-thread") model)
        Assert.False(model.CommandMenuOpen)
        Assert.Equal(before + 1, harness.Host.Snapshot.Threads.Length)
        model <- fst (update (RunCommand "toggle-bottom") model)
        Assert.True(model.Chrome.BottomOpen)
        model <- fst (update ToggleCommandMenu model)
        model <- fst (update CloseCommandMenu model)
        Assert.False(model.CommandMenuOpen)
        view model ignore |> ignore
    }

