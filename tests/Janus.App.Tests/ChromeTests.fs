module Janus.App.Tests.ChromeTests

open System
open System.IO
open Avalonia.Threading
open Avalonia.LogicalTree
open Avalonia.Interactivity
open Avalonia.FuncUI.VirtualDom
open Avalonia.Controls
open Avalonia.Automation
open Avalonia.Input
open Xunit
open Janus.Ahp
open Janus.App
open Janus.App.Shell
open Janus.App.ShellModel
open Janus.App.Tests.WalkthroughHarness
open Janus.Runtime

let private thread title mode =
    { Id = "t"
      Title = title
      Workspace = "ws"
      Mode = mode
      WorkMode = None
      ApprovalPolicy = None
      Model = None
      ThinkingLevel = None
      ContextWindowTokens = None
      FastMode = None
      Pinned = false
      Archived = false
      ForkedFrom = None
      Parent = None
      CreatedAtUtc = None
      UpdatedAtUtc = None
      Turns = []
      QueuedText = []
      Inputs = []
      McpBindings = []
      ForgottenKinds = [] }

[<Fact>]
let chromeDefaultsOpenRailWithWorkspaceAndBottomCollapsed () =
    let chrome = Chrome.defaults
    Assert.True(chrome.RailOpen)
    Assert.False(chrome.WorkspaceOpen)
    Assert.False(chrome.BottomOpen)
    Assert.Equal(248., chrome.RailWidth)
    Assert.Equal(400., chrome.WorkspaceWidth)

[<Fact>]
let chromeToggleAndClampStayOnThisWindow () =
    let closed = Chrome.defaults |> Chrome.toggleRail
    let workspaceOpened = Chrome.defaults |> Chrome.toggleWorkspace
    Assert.False(closed.RailOpen)
    Assert.True(workspaceOpened.WorkspaceOpen)
    Assert.False((workspaceOpened |> Chrome.toggleWorkspace).WorkspaceOpen)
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
        Assert.False(a.Chrome.WorkspaceOpen)
        Assert.False(a.Chrome.BottomOpen)
        Assert.Equal(Chrome.defaults.RailWidth, a.Chrome.RailWidth)
        a <- fst (update ToggleRail a)
        a <- fst (update (SetRailWidth 40.) a)
        a <- fst (update (SetWorkspaceWidth 40.) a)
        Assert.False(a.Chrome.RailOpen)
        Assert.False(a.Chrome.WorkspaceOpen)
        Assert.Equal(Chrome.minRailWidth, a.Chrome.RailWidth)
        Assert.Equal(Chrome.minWorkspaceWidth, a.Chrome.WorkspaceWidth)
        Assert.True(b.Chrome.RailOpen)
        Assert.False(b.Chrome.WorkspaceOpen)
        Assert.Equal(Chrome.defaults.RailWidth, b.Chrome.RailWidth)
        view a ignore |> ignore
        view b ignore |> ignore
        a <- fst (update NewSession a)
        let header = Chrome.header (a.SelectedSessionId |> Option.bind a.Client.Snapshot.TrySession)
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
        a <- fst (update NewSession a)
        let first = Option.get a.SelectedSessionId
        a <- fst (update (TitleDraftChanged "Alpha") a)
        a <- fst (update SetTitle a)
        a <- fst (update (ModeChanged "cowork") a)
        Assert.Equal("coding", (requireSession first a.Client).Mode)
        a <- fst (update (TitleDraftChanged "Beta") a)
        a <- fst (update NewSession a)
        let second = Option.get a.SelectedSessionId
        Assert.Equal("cowork", (requireSession second a.Client).Mode)
        a <- fst (update (RailFilterChanged "Alpha") a)
        let filtered = SessionRail.rows a.Client.Snapshot a.SelectedSessionId a.RailUi.RailFilter a.RailUi.ShowArchived
        Assert.Equal(1, filtered.Length)
        Assert.Equal("Alpha", filtered.Head.Title)
        Assert.Equal("", b.RailUi.RailFilter)
        Assert.True((SessionRail.rows b.Client.Snapshot b.SelectedSessionId b.RailUi.RailFilter b.RailUi.ShowArchived).Length >= 2)
        a <- fst (update (StartRename first) a)
        Assert.Equal(Some first, a.RailUi.RenamingId)
        a <- fst (update (TitleDraftChanged "Alpha renamed") a)
        a <- fst (update SetTitle a)
        Assert.Equal(None, a.RailUi.RenamingId)
        Assert.Equal("Alpha renamed", (requireSession first a.Client).Title)
        let header = Chrome.header (Some (requireSession first a.Client))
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
        a <- fst (update NewSession a)
        let threadId = Option.get a.SelectedSessionId
        a <- fst (update EditTitle a)
        Assert.True(a.RailUi.EditingTitle)
        a <- fst (update (TitleDraftChanged "Named") a)
        a <- fst (update SetTitle a)
        Assert.False(a.RailUi.EditingTitle)
        Assert.Equal("Named", (requireSession threadId a.Client).Title)
        Assert.Equal("Named", (Chrome.header (Some (requireSession threadId a.Client))).Title)
        a <- { a with Composer.Text = "first prompt" }
        a <- fst (update RestorePrompt a)
        Assert.Equal("first prompt", a.Composer.Text)
        a <- fst (update Send a)
        Assert.Equal("", a.Composer.Text)
        Assert.Equal("first prompt", a.Composer.PromptHistory.Head)
        a <- fst (update RestorePrompt a)
        Assert.Equal("first prompt", a.Composer.Text)
        Assert.Equal<string list>([], b.Composer.PromptHistory)
        Dispatcher.UIThread.Invoke(fun () ->
            let messagesA = ResizeArray<Msg>()
            let messagesB = ResizeArray<Msg>()
            let rootA = VirtualDom.create (view a messagesA.Add)
            let rootB = VirtualDom.create (view b messagesB.Add)
            let buttonNamed name (root: Avalonia.LogicalTree.ILogical) =
                root.GetLogicalDescendants()
                |> Seq.choose (function :? Button as button when AutomationProperties.GetName(button) = name -> Some button | _ -> None)
                |> Seq.tryExactlyOne
                |> Option.defaultWith (fun () -> failwith ("Missing button " + name))
            let headerA = buttonNamed "对话操作" rootA
            let headerB = buttonNamed "对话操作" rootB
            let composerA = buttonNamed "更多输入操作" rootA
            let composerB = buttonNamed "更多输入操作" rootB
            Assert.False(Object.ReferenceEquals(headerA, headerB))
            Assert.False(Object.ReferenceEquals(composerA, composerB))
            Assert.False(Object.ReferenceEquals(headerA.Flyout, headerB.Flyout))
            Assert.False(Object.ReferenceEquals(composerA.Flyout, composerB.Flyout))
            let menu = Assert.IsType<MenuFlyout>(headerA.Flyout)
            let delete = menu.Items |> Seq.choose (function :? MenuItem as item -> Some item | _ -> None) |> Seq.find (fun item -> string item.Header = Strings.menuDeleteSession)
            delete.RaiseEvent(RoutedEventArgs(MenuItem.ClickEvent))
            Assert.Equal<Msg list>([ Delete threadId ], List.ofSeq messagesA)
            Assert.Empty(messagesB)
            let overflow = Assert.IsType<MenuFlyout>(composerA.Flyout)
            Assert.Contains(overflow.Items |> Seq.choose (function :? MenuItem as item -> Some item | _ -> None), fun item -> (string item.Header).StartsWith("排队下一条")))
        |> ignore
    }

[<Fact>]
let workspaceTabIsPerWindowAndPatchesStayCollapsed () =
    task {
        use harness = new Harness("janus-tabs-", ScriptedTurnEngine())
        use other = harness.Host.Subscribe()
        let mutable a, _ = init harness.Host harness.Workspace
        let mutable b, _ = init other harness.Workspace
        Assert.Equal(Chrome.Files, a.Chrome.WorkspaceTab)
        a <- fst (update (SelectWorkspaceTab Chrome.Plan) a)
        Assert.Equal(Chrome.Plan, a.Chrome.WorkspaceTab)
        Assert.Equal(Chrome.Files, b.Chrome.WorkspaceTab)
        a <- fst (update (TogglePatch "n1:README.md") a)
        Assert.Equal<string list>([ "n1:README.md" ], a.Workbench.ExpandedPatches)
        Assert.Equal<string list>([], b.Workbench.ExpandedPatches)
        a <- fst (update NewSession a)
        a <- fst (update (SelectWorkspaceTab Chrome.Changes) a)
        view a ignore |> ignore
        view b ignore |> ignore
    }

[<Fact>]
let workspaceCommandsOpenTheirToolAndCollapseKeepsItSelected () =
    task {
        use harness = new Harness("janus-workspace-panel-", ScriptedTurnEngine())
        let model, _ = init harness.Host harness.Workspace
        for id, tool in [ "open-changes", Chrome.Changes; "open-plan", Chrome.Plan
                          "open-files", Chrome.Files; "open-browser", Chrome.Browser ] do
            let opened, _ = update (RunCommand id) model
            Assert.True(opened.Chrome.WorkspaceOpen)
            Assert.Equal(tool, opened.Chrome.WorkspaceTab)
            let collapsed, _ = update ToggleWorkspace opened
            Assert.False(collapsed.Chrome.WorkspaceOpen)
            Assert.Equal(tool, (fst (update ToggleWorkspace collapsed)).Chrome.WorkspaceTab)
        let terminalOpened, _ = update (RunCommand "open-terminal") model
        Assert.True(terminalOpened.Chrome.BottomOpen)
    }

[<Theory>]
[<InlineData("localhost:5173/docs", "http://localhost:5173/docs")>]
[<InlineData("example.org:8443", "https://example.org:8443/")>]
[<InlineData("https://localhost:443/", "https://localhost/")>]
[<InlineData("file:///C:/test.txt", "")>]
[<InlineData("javascript:alert(1)", "")>]
[<InlineData("", "")>]
let workspaceBrowserResolvesWebAddresses input expected =
    let result = WorkspaceToolsPane.parseAddress input |> Option.map (fun uri -> uri.AbsoluteUri)
    Assert.Equal(expected, defaultArg result "")

[<Fact>]
let workspaceFilesListDirectoriesFirstAndBoundTextPreviews () =
    task {
        use harness = new Harness("janus-workspace-files-", ScriptedTurnEngine())
        let root = harness.Workspace
        Directory.CreateDirectory(Path.Combine(root, "docs")) |> ignore
        match WorkspaceFiles.read root "." with
        | Ok (WorkspaceFiles.Directory entries) ->
            Assert.Equal<string[]>([|"docs"; "README.md"|], entries |> Array.map (fun entry -> entry.Name))
            Assert.True(entries[0].IsDirectory)
        | value -> failwithf "Unexpected listing %A" value
        let text = String.replicate (WorkspaceFiles.previewLimit - 1) "a"
        File.WriteAllText(Path.Combine(root, "split.txt"), text + "测")
        Assert.Equal(Ok (WorkspaceFiles.Text(text, true)), WorkspaceFiles.read root "split.txt")
        File.WriteAllText(Path.Combine(root, "wide.txt"), "预览", System.Text.Encoding.Unicode)
        Assert.Equal(Ok (WorkspaceFiles.Text("预览", false)), WorkspaceFiles.read root "wide.txt")
        File.WriteAllBytes(Path.Combine(root, "blob"), [|0uy; 1uy; 2uy|])
        Assert.Equal(Ok WorkspaceFiles.Binary, WorkspaceFiles.read root "blob")
        Assert.True(WorkspaceFiles.read root ".." |> Result.isError)
    }

[<Fact>]
let commandMenuFiltersAndNewSessionHitsExistingMsg () =
    task {
        Assert.Equal(22, CommandMenu.catalog.Length)
        Assert.True(CommandMenu.isSettings Key.OemComma KeyModifiers.Control)
        Assert.False(CommandMenu.isSettings Key.OemComma KeyModifiers.None)
        Assert.Equal("Ctrl+,", (CommandMenu.filtered "settings").Head.Keys)
        Assert.True(CommandMenu.isSearchSessions Key.F (KeyModifiers.Control ||| KeyModifiers.Shift))
        Assert.False(CommandMenu.isSearchSessions Key.F KeyModifiers.Control)
        Assert.Equal("Rename thread", (CommandMenu.filtered "rename").Head.Title)
        Assert.Equal("Ctrl+Alt+R", (CommandMenu.filtered "rename").Head.Keys)
        Assert.True(CommandMenu.isRename Key.R (KeyModifiers.Control ||| KeyModifiers.Alt))
        Assert.False(CommandMenu.isRename Key.R KeyModifiers.Control)
        Assert.Equal("New thread", (CommandMenu.filtered "new").Head.Title)
        Assert.Equal("open-browser", (CommandMenu.filtered "browser").Head.Id)
        use harness = new Harness("janus-cmd-", ScriptedTurnEngine())
        let mutable model, _ = init harness.Host harness.Workspace
        let before = harness.Host.Snapshot.Sessions.Length
        model <- fst (update ToggleCommandMenu model)
        Assert.True(model.Overlay.CommandMenuOpen)
        model <- fst (update (CommandQueryChanged "new") model)
        model <- fst (update (RunCommand "new-thread") model)
        Assert.False(model.Overlay.CommandMenuOpen)
        Assert.Equal(before + 1, harness.Host.Snapshot.Sessions.Length)
        model <- fst (update (RunCommand "toggle-bottom") model)
        Assert.True(model.Chrome.BottomOpen)
        model <- fst (update ToggleCommandMenu model)
        model <- fst (update CloseCommandMenu model)
        Assert.False(model.Overlay.CommandMenuOpen)
        model <- fst (update ToggleCommandMenu model)
        model <- fst (update (RunCommand "open-settings") model)
        Assert.True(model.Overlay.SettingsOpen)
        Assert.False(model.Overlay.CommandMenuOpen)
        model <- fst (update CloseSettings model)
        Assert.False(model.Overlay.SettingsOpen)
        view model ignore |> ignore
    }


[<Fact>]
let pinAndArchiveAreSharedWhileArchivedViewStaysPerWindow () =
    task {
        use harness = new Harness("janus-pin-", ScriptedTurnEngine())
        use other = harness.Host.Subscribe()
        let mutable a, _ = init harness.Host harness.Workspace
        let mutable b, _ = init other harness.Workspace
        a <- fst (update NewSession a)
        let first = Option.get a.SelectedSessionId
        a <- fst (update (TitleDraftChanged "Alpha") a)
        a <- fst (update SetTitle a)
        a <- fst (update (TitleDraftChanged "Beta") a)
        a <- fst (update NewSession a)
        let second = Option.get a.SelectedSessionId
        b <- fst (update Snapshot b)
        Assert.False(CommandMenu.isTogglePin Key.P KeyModifiers.Control)
        Assert.False(CommandMenu.isTogglePin Key.P (KeyModifiers.Control ||| KeyModifiers.Shift))
        Assert.True(CommandMenu.isTogglePin Key.P (KeyModifiers.Control ||| KeyModifiers.Alt))
        a <- fst (update (TogglePin second) a)
        let rows model = SessionRail.rows model.Client.Snapshot model.SelectedSessionId model.RailUi.RailFilter model.RailUi.ShowArchived
        Assert.Equal<string list>([ second; first ], rows b |> List.map (fun row -> row.Id))
        a <- fst (update (SetArchived(first, true)) a)
        b <- fst (update Snapshot b)
        Assert.True((requireSession first b.Client).Archived)
        Assert.True((requireSession second b.Client).Pinned)
        Assert.Equal<string list>([ second ], rows a |> List.map (fun row -> row.Id))
        Assert.Equal<string list>([ second ], rows b |> List.map (fun row -> row.Id))
        a <- fst (update ToggleArchivedView a)
        Assert.False(b.RailUi.ShowArchived)
        Assert.Equal<string list>([ first ], rows a |> List.map (fun row -> row.Id))
        a <- fst (update (SetArchived(first, false)) a)
        Assert.Empty(rows a)
        Assert.Equal<string list>([ second; first ], rows b |> List.map (fun row -> row.Id))
        view a ignore |> ignore
        view b ignore |> ignore
    }

[<Fact>]
let composerShowsTheSharedModelAndRetainsAnUnavailableChoice () =
    task {
        let mutable catalog = ProviderCatalog.Parse """{"providers":{"test":{"models":{"alpha":{},"beta":{}}}}}"""
        let providers = System.Func<ProviderResolution>(fun () ->
            ProviderResolution.Isolated(System.Collections.Generic.Dictionary<string, string | null>(), catalog))
        use harness = new Harness("janus-model-", ScriptedTurnEngine(), providers)
        use other = harness.Host.Subscribe()
        let mutable a, _ = init harness.Host harness.Workspace
        let mutable b, _ = init other harness.Workspace
        a <- fst (update NewSession a)
        let threadId = Option.get a.SelectedSessionId
        b <- fst (update (SelectSession threadId) b)

        let choice model =
            ComposerBar.modelChoices (requireSession threadId model.Client).Model model.Catalog.ModelCatalog |> fst

        Assert.Equal("默认", (choice a).ToString())
        a <- fst (update (SetModel(threadId, Some "test/beta")) a)
        b <- fst (update Snapshot b)
        Assert.Equal("test/beta", (choice b).ToString())

        catalog <- ProviderCatalog.Parse """{"providers":{"test":{"models":{"alpha":{}}}}}"""
        b <- fst (update RefreshModelCatalog b)
        Assert.Equal("test/beta（不可用）", (choice b).ToString())
        Assert.False((choice b).Available)
        b <- fst (update (ComposerChanged "retain this prompt") b)
        b <- fst (update Send b)
        Assert.Contains("test/beta", feedbackMessage b)
        Assert.Equal("retain this prompt", b.Composer.Text)
        Assert.Equal(Some "test/beta", (choice a).Id)
        view b ignore |> ignore
    }


[<Fact>]
let nextAndPrevSessionFollowVisibleSidebarRows () =
    task {
        use harness = new Harness("janus-cycle-", ScriptedTurnEngine())
        let mutable model, _ = init harness.Host harness.Workspace
        model <- fst (update NewSession model)
        let first = Option.get model.SelectedSessionId
        model <- fst (update (TitleDraftChanged "Red") model)
        model <- fst (update SetTitle model)
        model <- fst (update (TitleDraftChanged "Blue") model)
        model <- fst (update NewSession model)
        let second = Option.get model.SelectedSessionId
        model <- fst (update (TitleDraftChanged "Green") model)
        model <- fst (update NewSession model)
        let third = Option.get model.SelectedSessionId
        model <- fst (update (TogglePin second) model)
        model <- fst (update (SelectSession first) model)
        model <- fst (update NextSession model)
        Assert.Equal(Some second, model.SelectedSessionId)
        model <- fst (update (TogglePin second) model)
        model <- fst (update (RailFilterChanged "r") model)
        model <- fst (update (SelectSession first) model)
        model <- fst (update NextSession model)
        Assert.Equal(Some third, model.SelectedSessionId)
        model <- fst (update PrevSession model)
        Assert.Equal(Some first, model.SelectedSessionId)
        model <- fst (update (RailFilterChanged "") model)
        model <- fst (update (SetArchived(second, true)) model)
        model <- fst (update (SelectSession first) model)
        model <- fst (update NextSession model)
        Assert.Equal(Some third, model.SelectedSessionId)
        model <- fst (update ToggleArchivedView model)
        model <- fst (update NextSession model)
        Assert.Equal(Some second, model.SelectedSessionId)
        Assert.True(CommandMenu.isNextSession Key.Tab KeyModifiers.Control)
        Assert.True(CommandMenu.isPrevSession Key.Tab (KeyModifiers.Control ||| KeyModifiers.Shift))
        view model ignore |> ignore
    }

[<Fact>]
let renameCommandUsesStartRenameAndDoesNotCallHost () =
    task {
        use harness = new Harness("janus-rename-", ScriptedTurnEngine())
        let mutable model, _ = init harness.Host harness.Workspace
        model <- fst (update NewSession model)
        let threadId = Option.get model.SelectedSessionId
        model <- fst (update (TitleDraftChanged "Alpha") model)
        model <- fst (update SetTitle model)
        let rolloutPath = Path.Combine(harness.Root, "rollout.jsonl")
        let rollout = File.ReadAllBytes(rolloutPath)
        model <- fst (update ToggleCommandMenu model)
        model <- fst (update (CommandQueryChanged "rename") model)
        model <- fst (update (RunCommand "rename-thread") model)
        Assert.False(model.Overlay.CommandMenuOpen)
        Assert.Equal(Some threadId, model.RailUi.RenamingId)
        Assert.Equal("Alpha", (requireSession threadId model.Client).Title)
        Assert.True((rollout = File.ReadAllBytes(rolloutPath)))
        model <- fst (update CancelRename model)
        Assert.Equal(None, model.RailUi.RenamingId)
        model <- fst (update (StartRename threadId) model)
        Assert.Equal(Some threadId, model.RailUi.RenamingId)
        Assert.Equal("Alpha", model.RailUi.TitleDraft)
        view model ignore |> ignore
    }

[<Fact>]
let newSessionDoesNotInheritSelectedSessionTitle () =
    task {
        use harness = new Harness("janus-new-title-", ScriptedTurnEngine())
        let mutable model, _ = init harness.Host harness.Workspace
        model <- fst (update NewSession model)
        let firstId = Option.get model.SelectedSessionId
        model <- fst (update (TitleDraftChanged "写一个单文件html俄罗斯方块") model)
        model <- fst (update SetTitle model)
        Assert.Equal("写一个单文件html俄罗斯方块", (requireSession firstId model.Client).Title)

        // Re-init as on app startup / thread selection, where TitleDraft holds the selected thread's title.
        let mutable reopened, _ = init harness.Host harness.Workspace
        Assert.Equal("写一个单文件html俄罗斯方块", reopened.RailUi.TitleDraft)

        use peer = harness.Host.Subscribe()
        let mutable error = null
        Assert.True(peer.SetSessionTitle(firstId, "Changed remotely", &error), error)
        reopened <- fst (update Snapshot reopened)
        reopened <- fst (update NewSession reopened)
        let secondId = Option.get reopened.SelectedSessionId
        Assert.Equal("Thread", (requireSession secondId reopened.Client).Title)

        reopened <- fst (update (SelectSession firstId) reopened)
        reopened <- fst (update (NewSessionInWorkspace harness.Workspace) reopened)
        let thirdId = Option.get reopened.SelectedSessionId
        Assert.Equal("Thread", (requireSession thirdId reopened.Client).Title)

        reopened <- fst (update (SetWorkMode(thirdId, "ask")) reopened)
        reopened <- { reopened with Composer.Text = "Explain workspace structure" }
        reopened <- fst (update Send reopened)
        do! waitFor (System.TimeSpan.FromSeconds 5.0) (fun () -> isNull (harness.Host.FindActiveTurn thirdId))
        Assert.Equal("Explain workspace structure", (requireSession thirdId reopened.Client).Title)
    }
