module Janus.App.Tests.UiEnhancementTests

open System
open System.IO
open Avalonia.Automation
open Avalonia.Controls
open Avalonia.FuncUI.VirtualDom
open Avalonia.Input
open Avalonia.Interactivity
open Avalonia.LogicalTree
open Avalonia.Threading
open Xunit
open Janus.Ahp
open Janus.App
open Janus.App.Shell
open Janus.App.ShellModel
open Janus.App.Tests.WalkthroughHarness
open Janus.Runtime

[<Fact>]
let monitorLinksObservedFailureToInstalledWikiWithoutReplayingTheTurn () =
    task {
        let engine =
            { new ITurnEngine with
                member _.RunAsync(request, _, _, _) =
                    System.Linq.AsyncEnumerable.ToAsyncEnumerable<RuntimeEvent>(
                        [ TurnFailedEvent(request.SessionId, request.TurnId, "private-marker") :> RuntimeEvent ]) }
        use harness = new Harness("janus-monitor-", engine)
        let id = harness.Host.CreateSession("运行检查", harness.Workspace)
        let mutable error = null
        Assert.True(harness.Host.TryStartTurn(id, "private-marker", &error))
        do! waitFor (TimeSpan.FromSeconds 5.) (fun () -> not (harness.Host.IsTurnActive id))
        let initial, _ = init harness.Host harness.Workspace
        let monitor, _ = update (OpenSettings SettingsContract.Monitor) initial
        Assert.Equal("Failed", (Assert.Single monitor.Support.Agents).State)
        let detail, _ = update (SupportAction (Support.Inspect id)) monitor
        let evidence = detail.Support.Evidence |> List.find (fun d -> d.Area = "recent-errors")
        Assert.Contains("TURN_FAILED", String.concat " " evidence.Facts)
        let wikiId = evidence.WikiId |> Option.ofObj |> Option.get
        let linked, _ = update (SupportAction (Support.OpenArticle(wikiId, Some "查看证据"))) detail
        let article = linked.Support.Article.Value
        Assert.Equal(WikiCatalog.Current.Manifest.ProductVersion, article.Version)
        Assert.Contains("Unknown", article.Text)
        let visible =
            Dispatcher.UIThread.Invoke(Func<string list>(fun () ->
                let root = VirtualDom.create (view linked ignore)
                root.GetLogicalDescendants()
                |> Seq.choose (function :? TextBlock as block -> Option.ofObj block.Text | _ -> None)
                |> Seq.toList))
        Assert.Contains("官方 Wiki 说明", visible)
        Assert.Contains("当前运行证据", visible)
        Assert.Single((requireSession id harness.Host).Turns) |> ignore
    }

[<Fact>]
let modelsSettingsListsEachHostModel () =
    task {
        let mutable catalog = ProviderCatalog.Parse """{"providers":{"test":{"models":{"alpha":{}}}}}"""
        let providers = Func<ProviderResolution>(fun () ->
            ProviderResolution.Isolated(Collections.Generic.Dictionary<string, string | null>(), catalog))
        use harness = new Harness("janus-settings-model-list-", ScriptedTurnEngine(), providers)
        let initial, _ = init harness.Host harness.Workspace
        let opened, _ = update (OpenSettings SettingsContract.Models) initial
        let visibleText model =
            Dispatcher.UIThread.Invoke(Func<string list>(fun () ->
                let root = VirtualDom.create (view model ignore)
                root.GetLogicalDescendants()
                |> Seq.choose (function :? TextBlock as block -> Option.ofObj block.Text | _ -> None)
                |> Seq.toList))
        Assert.Contains("test/alpha", visibleText opened)
        catalog <- ProviderCatalog.Parse """{"providers":{"other":{"models":{"beta":{}}}}}"""
        let refreshed, _ = update RefreshModelCatalog opened
        let rows = visibleText refreshed
        Assert.Contains("other/beta", rows)
        Assert.DoesNotContain("test/alpha", rows)
        catalog <- ProviderCatalog.Empty
        let empty, _ = update RefreshModelCatalog refreshed
        Assert.Contains("当前 Host 没有可用模型", visibleText empty)
    }

[<Fact>]
let visionMenuOnlyOffersModelsWithImageInput () =
    task {
        let catalog = ProviderCatalog.Parse """{"providers":{"local":{"baseUrl":"http://localhost:1234/v1","models":{"text":{},"eyes":{"imageInput":true}}}}}"""
        let providers = Func<ProviderResolution>(fun () -> ProviderResolution((fun _ -> null), catalog))
        use harness = new Harness("janus-vision-picker-", ScriptedTurnEngine(), providers)
        let initial, _ = init harness.Host harness.Workspace
        let opened, _ = update (OpenSettings SettingsContract.Models) initial
        Dispatcher.UIThread.Invoke(fun () ->
            let root = VirtualDom.create (view opened ignore)
            let choices label =
                let button =
                    root.GetLogicalDescendants()
                    |> Seq.pick (function :? Button as b when AutomationProperties.GetName(b) = label -> Some b | _ -> None)
                let menu = Assert.IsType<MenuFlyout>(button.Flyout)
                menu.Items |> Seq.cast<MenuItem> |> Seq.map (fun i -> string i.Header) |> Seq.toList
            Assert.Contains("local/text", choices "上下文压缩：跟随主模型")
            Assert.Equal<string list>(["跟随当前模型"; "关闭"; "local/eyes"], choices "独立视觉检查：跟随当前模型"))
    }

[<Fact>]
let providerImageInputOptInIsSavedAndDoesNotFollowAnotherDestination () =
    let path = Path.GetTempFileName()
    try
        File.WriteAllText(path, """{"providers":{"local":{"baseUrl":"http://localhost:1234/v1","models":{"eyes":{"maxOutputTokens":512}}}}}""")
        Dispatcher.UIThread.Invoke(fun () ->
            let edit action =
                let owner = Window()
                let mutable cleanup = ignore
                try
                    let resolution = ProviderResolution((fun _ -> null), ProviderCatalog.Load(path), CatalogPath = path)
                    let target = ProviderEditor.CustomProvider("local", None, None, Some resolution.Catalog.Providers["local"])
                    let mutable saved = false
                    let callbacks : ProviderEditor.FormCallbacks =
                        { OnBack = ignore; OnSaved = (fun _ -> saved <- true); OnSelectTarget = ignore; OnSwitchPreset = ignore }
                    let form = ProviderEditor.buildFormView owner path resolution target false callbacks (fun dispose -> cleanup <- dispose)
                    let controls = form.GetLogicalDescendants() |> Seq.toList
                    let checkbox =
                        controls |> List.choose (function :? CheckBox as c when AutomationProperties.GetName c = "图像输入：eyes" -> Some c | _ -> None)
                        |> Assert.Single
                    let field label =
                        controls |> List.pick (function :? TextBox as t when AutomationProperties.GetName t = label -> Some t | _ -> None)
                    action checkbox field
                    let save = controls |> List.pick (function :? Button as b when string b.Content = "保存" -> Some b | _ -> None)
                    save.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
                    Assert.True(saved)
                finally
                    cleanup ()
                    owner.Close()
            edit (fun checkbox _ ->
                Assert.NotEqual(Nullable true, checkbox.IsChecked)
                checkbox.IsChecked <- Nullable true)
            let model = ProviderCatalog.Load(path).Providers["local"].Models["eyes"]
            let caps = Assert.IsType<ModelCapabilityOverrides>(model.Capabilities)
            Assert.Equal(Nullable true, caps.ImageInput)
            Assert.Equal(Nullable 512, caps.MaxOutputTokens)
            edit (fun checkbox field ->
                Assert.Equal(Nullable true, checkbox.IsChecked)
                (field "实际请求模型").Text <- "different"
                Assert.NotEqual(Nullable true, checkbox.IsChecked)
                checkbox.IsChecked <- Nullable true
                (field "API 请求地址").Text <- "http://localhost:5678/v1"
                Assert.NotEqual(Nullable true, checkbox.IsChecked))
            let updated = ProviderCatalog.Load(path).Providers["local"].Models["different"]
            Assert.NotEqual(Nullable true, Assert.IsType<ModelCapabilityOverrides>(updated.Capabilities).ImageInput))
    finally File.Delete path

[<Fact>]
let modelSettingsMenuSavesAndClearsAnAuxiliaryModel () =
    task {
        let path = Path.GetTempFileName()
        try
            File.WriteAllText(path, """{"providers":{"local":{"baseUrl":"http://localhost:1234/v1","models":{"alpha":{}}}}}""")
            let providers = Func<ProviderResolution>(fun () ->
                ProviderResolution((fun _ -> null), ProviderCatalog.Load(path), CatalogPath = path))
            use harness = new Harness("janus-settings-model-picker-", ScriptedTurnEngine(), providers)
            let initial, _ = init harness.Host harness.Workspace
            let opened, _ = update (OpenSettings SettingsContract.Models) initial
            let choose model current choice =
                let messages = ResizeArray<Msg>()
                Dispatcher.UIThread.Invoke(fun () ->
                    let root = VirtualDom.create (view model messages.Add)
                    let button =
                        root.GetLogicalDescendants()
                        |> Seq.choose (function :? Button as b -> Some b | _ -> None)
                        |> Seq.find (fun b -> AutomationProperties.GetName(b) = "上下文压缩：" + current)
                    let menu = Assert.IsType<MenuFlyout>(button.Flyout)
                    let item = menu.Items |> Seq.cast<MenuItem> |> Seq.find (fun i -> (string i.Header).Trim() = choice)
                    item.RaiseEvent(RoutedEventArgs(MenuItem.ClickEvent)))
                fst (update (Assert.Single messages) model)
            let selected = choose opened "跟随主模型" "local/alpha"
            Assert.Equal("local/alpha", ProviderCatalog.Load(path).ModelRoutes.Compaction)
            let cleared = choose selected "local/alpha" "跟随主模型"
            Assert.Null(ProviderCatalog.Load(path).ModelRoutes.Compaction)
            Assert.True(cleared.Catalog.ModelSettingsError.IsNone)
        finally
            File.Delete path
    }

let private makeSession id title workspace mode turns pinned =
    { Id = id
      Title = title
      Workspace = workspace
      Mode = mode
      WorkMode = None
      ApprovalPolicy = None
      Model = None
      ThinkingLevel = None
      ContextWindowTokens = None
      FastMode = None
      Pinned = pinned
      Archived = false
      ForkedFrom = None
      Parent = None
      CreatedAtUtc = None
      UpdatedAtUtc = None
      Turns = turns
      QueuedText = []
      Inputs = []
      McpBindings = []
      ForgottenKinds = [] }

[<Fact>]
let markdownParserHandlesHeadingsListsCodeAndInlines () =
    let inlines = MarkdownView.parseInlines "Hello **world** and `code` with *italics* and [docs](https://example.com)"
    Assert.Equal<MarkdownView.InlineSpan list>(
        [ MarkdownView.Text "Hello "
          MarkdownView.Bold "world"
          MarkdownView.Text " and "
          MarkdownView.Code "code"
          MarkdownView.Text " with "
          MarkdownView.Italic "italics"
          MarkdownView.Text " and "
          MarkdownView.Link("docs", "https://example.com") ],
        inlines)

    let doc = """# Summary

Paragraph line one.

- First item
- Second item

1. Step one
2. Step two

> Quoted note

```fsharp
let x = 42
```

---"""
    let blocks = MarkdownView.parseBlocks doc
    Assert.True(blocks.Length >= 7)
    match blocks[0] with
    | MarkdownView.Heading(1, [ MarkdownView.Text "Summary" ]) -> ()
    | other -> failwithf "Unexpected heading: %A" other
    match blocks[2] with
    | MarkdownView.BulletList items -> Assert.Equal(2, items.Length)
    | other -> failwithf "Unexpected bullet list: %A" other
    match blocks[3] with
    | MarkdownView.OrderedList items -> Assert.Equal(2, items.Length)
    | other -> failwithf "Unexpected ordered list: %A" other
    match blocks[4] with
    | MarkdownView.BlockQuote [ MarkdownView.Text "Quoted note" ] -> ()
    | other -> failwithf "Unexpected blockquote: %A" other
    match blocks[5] with
    | MarkdownView.CodeBlock("fsharp", "let x = 42") -> ()
    | other -> failwithf "Unexpected code block: %A" other
    Assert.Equal(MarkdownView.Rule, blocks[6])

[<Fact>]
let markdownParserHandlesUnclosedStreamingFence () =
    let partial = "Intro\n```csharp\nConsole.WriteLine(1);"
    let blocks = MarkdownView.parseBlocks partial
    Assert.Equal(2, blocks.Length)
    match blocks[1] with
    | MarkdownView.CodeBlock("csharp", "Console.WriteLine(1);") -> ()
    | other -> failwithf "Unexpected streaming code block: %A" other

[<Fact>]
let diffParserCountsAdditionsAndRemovalsExcludingHeaders () =
    let patch = """--- a/README.md
+++ b/README.md
@@ -1,3 +1,4 @@
 line1
-old line
+new line 1
+new line 2"""
    let parsed = DiffView.parse patch
    Assert.Equal(7, parsed.Length)
    let stats = DiffView.stats patch
    Assert.Equal(2, stats.Added)
    Assert.Equal(1, stats.Removed)
    Assert.Equal("+2 -1", DiffView.formatStats stats)
    Assert.Equal("", DiffView.formatStats { Added = 0; Removed = 0; Partial = false })

[<Fact>]
let sessionRailGroupsByWorkspaceAndFiltersByMode () =
    Assert.Equal("Janus", SessionRail.workspaceName @"C:\Code\Skymly\Janus\" "coding")
    Assert.Equal("CoWork", SessionRail.workspaceName "" "cowork")
    Assert.Equal("默认", SessionRail.workspaceName "" "coding")

    let t1 = makeSession "1" "Fix bug" @"C:\Code\Alpha" "coding" [] false
    let t2 = makeSession "2" "Pinned task" @"C:\Code\Beta" "cowork" [] true
    let t3 = makeSession "3" "Add test" @"C:\Code\Alpha\" "coding" [] false
    let hostState = { HostState.empty with Sessions = [ t1; t2; t3 ] }

    let allRows = SessionRail.rows hostState (Some "1") "" false
    let pinned, groups = SessionRail.groupByWorkspace allRows
    Assert.Single(pinned) |> ignore
    Assert.Equal("2", pinned.Head.Id)
    Assert.Single(groups) |> ignore
    Assert.Equal("Alpha", groups.Head.Name)
    Assert.Equal<string list>([ "1"; "3" ], groups.Head.Rows |> List.map (fun r -> r.Id))

    let coworkOnly = SessionRail.filterByMode (Some "cowork") allRows
    Assert.Single(coworkOnly) |> ignore
    Assert.Equal("2", coworkOnly.Head.Id)

[<Fact>]
let inspectorPlanDetailsAndConsoleEntriesExtractTurnArtifacts () =
    let turn =
        { Id = "turn1"
          Status = Completed
          Error = None
          Origin = None
          Usage = None
          Items =
            [ CommandExecution("c1", "dotnet test", CommandStatus.Completed, "Passed 10")
              ToolCall("tc1", "fs", "read", """{"path":"README.md","options":{"recursive":true}}""", CommandStatus.Completed, "hello")
              Plan("p1", "Ship UI", [ PlanStep.create "s1" "Theme" Janus.Ahp.PlanStepStatus.Completed; PlanStep.create "s2" "Tests" Janus.Ahp.PlanStepStatus.InProgress ]) ] }
    let t = makeSession "1" "UI" @"C:\Code\Janus" "coding" [ turn ] false
    let plans = Inspector.planDetails t
    Assert.Single(plans) |> ignore
    Assert.Equal(1, plans.Head.CompletedCount)
    Assert.Equal(2, plans.Head.TotalCount)

    let console = Inspector.consoleEntries t
    Assert.Equal(2, console.Length)
    Assert.Equal("Command", console[0].Kind)
    Assert.Equal("Tool", console[1].Kind)
    Assert.Equal("""{"path":"README.md","options":{"recursive":true}}""", console[1].Arguments)

[<Fact>]
let shellEnhancementsRenderInDarkAndLightThemesWithoutWindow () =
    task {
        use harness = new Harness("janus-ui-", ScriptedTurnEngine())
        let mutable model, _ = init harness.Host harness.Workspace
        Assert.Equal(Theme.Dark, model.Preferences.ThemeMode)
        Assert.True(model.RailUi.Rail.GroupByWorkspace)

        model <- fst (update ToggleTheme model)
        Assert.Equal(Theme.Light, model.Preferences.ThemeMode)
        model <- fst (update ToggleTheme model)
        Assert.Equal(Theme.Dark, model.Preferences.ThemeMode)

        model <- fst (update NewSession model)
        let threadId = Option.get model.SelectedSessionId

        model <- { model with Composer.Text = "Add janus-0.1 to README and show git diff." }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId harness.Host)
        model <- fst (update (Approve(threadId, pendingId "Write" threadId harness.Host, true)) model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" threadId harness.Host)
        model <- fst (update (Approve(threadId, pendingId "RunCommand" threadId harness.Host, true)) model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (harness.Host.FindActiveTurn threadId))

        model <- fst (update ToggleWorkspace model)
        model <- fst (update ToggleBottom model)
        model <- fst (update ToggleCommandMenu model)
        model <- fst (update (MoveCommandSelection 2) model)
        Assert.Equal(2, model.Overlay.CommandSelectedIndex)

        model <- fst (update (SelectWorkspaceTab Chrome.Changes) model)
        view model ignore |> ignore
        model <- fst (update (SelectWorkspaceTab Chrome.Plan) model)
        view model ignore |> ignore
        model <- fst (update (SelectWorkspaceTab Chrome.Files) model)
        view model ignore |> ignore
        model <- fst (update (SelectCenterView Chrome.Trace) model)
        view model ignore |> ignore
        model <- fst (update ToggleTheme model)
        view model ignore |> ignore
    }

[<Fact>]
let draftWorkspaceSurvivesModeChangesAndSidebarAddDoesNotRetargetDraft () =
    task {
        use harness = new Harness("janus-project-picker-", ScriptedTurnEngine())
        let initial, _ = init harness.Host harness.Workspace
        let apply msg model = fst (update msg model)
        let blank = initial |> apply NewSession |> apply (ComposerChanged "draft")
        let id = blank.SelectedSessionId.Value
        let project = Directory.CreateDirectory(Path.Combine(harness.Root, "Alpha")).FullName
        let other = Directory.CreateDirectory(Path.Combine(harness.Root, "Zoo")).FullName
        let saved = blank |> apply (AddWorkspaceFolder other) |> apply (RailFilterChanged "zOo")
        let groups model = (ShellQueries.workspaceLayout model (ShellQueries.filteredRows model)).Workspaces
        Assert.Equal(other, (Assert.Single(groups saved)).FullPath)
        Assert.Equal(harness.Workspace, (requireSession id harness.Host).Workspace)
        let changed = saved |> apply (RailFilterChanged "") |> apply (ChooseDraftWorkspace(id, project, true))
        Assert.Contains(project, changed.RailUi.Rail.SavedWorkspaces)
        let cowork = changed |> apply (SetWorkMode(id, "cowork"))
        Assert.Equal(project, (requireSession id harness.Host).Workspace)
        let ask = cowork |> apply (SetWorkMode(id, "ask"))
        Assert.Equal(project, (requireSession id harness.Host).Workspace)
        Assert.Equal("draft", ask.Composer.Text)
        let sorted = ask |> apply (SetWorkspaceSort (Some SessionRail.TitleAsc))
        Assert.Equal("Alpha", (groups sorted).Head.Name)
        let another = sorted |> apply NewSession
        let stale = another |> apply (ChooseDraftWorkspace(id, other, false))
        Assert.Equal(project, (requireSession stale.SelectedSessionId.Value harness.Host).Workspace)
    }

[<Fact>]
let switchingBusyCoWorkToAskPublishesOnlyReadOnlyDestination () =
    task {
        use harness = new Harness("janus-busy-cowork-", ScriptedTurnEngine())
        let id = harness.Host.CreateSession("Busy", harness.Workspace, "cowork")
        let initial, _ = init harness.Host harness.Workspace
        let busy = fst (update Send { initial with Composer.Text = "work" })
        do! waitFor (TimeSpan.FromSeconds 5.) (fun () -> (requireSession id harness.Host).ActiveTurn.IsSome)
        let observed = ResizeArray<string option>()
        harness.Host.SnapshotChanged.Add(fun _ ->
            for thread in harness.Host.Snapshot.Sessions do
                if thread.Id <> id then observed.Add thread.WorkMode)
        let ask = fst (update (SetWorkMode(id, "ask")) { busy with Composer.Text = "draft" })
        Assert.NotEqual(Some id, ask.SelectedSessionId)
        Assert.Equal("draft", ask.Composer.Text)
        Assert.NotEmpty(observed)
        Assert.All(observed, fun mode -> Assert.Equal(Some "ask", mode))
        Assert.Equal("cowork", (requireSession id harness.Host).Mode)
        Assert.Single((requireSession id harness.Host).Turns) |> ignore
    }

[<Fact>]
let composerModeMenuKeepsDraftAndOnlyCreatesForCrossModeHistory () =
    task {
        use harness = new Harness("janus-composer-mode-", ScriptedTurnEngine())
        let initial, _ = init harness.Host harness.Workspace
        let blank = fst (update (NewSessionInWorkspace "mode:cowork") initial)
        let id = blank.SelectedSessionId.Value
        let choose model label =
            let messages = ResizeArray<Msg>()
            Dispatcher.UIThread.Invoke(fun () ->
                let root = VirtualDom.create (view model messages.Add)
                let button =
                    root.GetLogicalDescendants()
                    |> Seq.choose (function :? Button as b -> Some b | _ -> None)
                    |> Seq.find (fun b -> AutomationProperties.GetName b = "工作模式")
                let menu = Assert.IsType<MenuFlyout>(button.Flyout)
                let items = menu.Items |> Seq.cast<MenuItem> |> Seq.toList
                Assert.Equal(4, items.Length)
                Assert.Single(items |> List.filter (fun item -> item.IsChecked)) |> ignore
                let item = items |> List.find (fun i -> string i.Header = label)
                item.RaiseEvent(RoutedEventArgs(MenuItem.ClickEvent)))
            fst (update (Assert.Single messages) model)
        let draft = fst (update (ComposerChanged "draft") blank)
        let ask = choose draft "Ask"
        Assert.Equal(Some id, ask.SelectedSessionId)
        Assert.Equal("draft", ask.Composer.Text)
        Assert.Equal(harness.Workspace, (requireSession id harness.Host).Workspace)
        Assert.Equal(Some "ask", (requireSession id harness.Host).WorkMode)
        let cowork = choose ask "CoWork"
        Assert.Equal("cowork", (requireSession id harness.Host).Mode)
        Assert.True((requireSession id harness.Host).WorkMode.IsNone)
        let plan = choose cowork "Plan"
        Assert.Single(harness.Host.Snapshot.Sessions) |> ignore
        let sent = fst (update Send plan)
        do! waitFor (TimeSpan.FromSeconds 5.) (fun () -> isNull (harness.Host.FindActiveTurn id))
        let code = choose sent "Code"
        Assert.Equal(Some id, code.SelectedSessionId)
        let next = choose (fst (update (ComposerChanged "next draft") code)) "CoWork（新对话）"
        Assert.NotEqual(Some id, next.SelectedSessionId)
        Assert.Equal("next draft", next.Composer.Text)
        Assert.Equal(initial.Preferences.Mode, next.Preferences.Mode)
        Assert.Equal("cowork", (requireSession next.SelectedSessionId.Value harness.Host).Mode)
        Assert.Equal(Some "code", (requireSession id harness.Host).WorkMode)
        Assert.Single((requireSession id harness.Host).Turns) |> ignore
        Assert.Equal(2, harness.Host.Snapshot.Sessions.Length)
    }

[<Fact>]
let composerBarAndShellManageCodingWorkModesAndImplementPlan () =
    task {
        let baseSession = makeSession "t1" "Work" "ws" "coding" [] false
        Assert.Equal("code", (ComposerBar.effectiveWorkMode baseSession).Id)
        Assert.Equal("plan", (ComposerBar.nextWorkMode "code").Id)
        Assert.Equal("ask", (ComposerBar.nextWorkMode "plan").Id)
        Assert.Equal("code", (ComposerBar.nextWorkMode "ask").Id)
        Assert.Contains("read-only", ComposerBar.placeholder (Some { baseSession with WorkMode = Some "ask" }))
        Assert.Contains("plan", ComposerBar.placeholder (Some { baseSession with WorkMode = Some "plan" }))
        Assert.False(ComposerBar.canImplementPlan (Some baseSession))

        use harness = new Harness("janus-wm-ui-", ScriptedTurnEngine())
        let mutable model, _ = init harness.Host harness.Workspace
        model <- fst (update NewSession model)
        let threadId = Option.get model.SelectedSessionId

        model <- fst (update CycleWorkMode model)
        Assert.Equal(Some "plan", (requireSession threadId harness.Host).WorkMode)
        Assert.Equal("工作模式已更新", feedbackMessage model)

        model <- { model with Composer.Text = "Draft plan first." }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (harness.Host.FindActiveTurn threadId))
        Assert.True(ComposerBar.canImplementPlan (Some (requireSession threadId harness.Host)))

        model <- fst (update (ImplementPlan threadId) model)
        Assert.Equal(Some "code", (requireSession threadId harness.Host).WorkMode)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId harness.Host)
        model <- fst (update (Approve(threadId, pendingId "Write" threadId harness.Host, true)) model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" threadId harness.Host)
        model <- fst (update (Approve(threadId, pendingId "RunCommand" threadId harness.Host, true)) model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (harness.Host.FindActiveTurn threadId))
        Assert.True(System.IO.File.Exists(System.IO.Path.Combine(harness.Workspace, "README.md")))

        model <- fst (update (SetWorkMode(threadId, "ask")) model)
        Assert.Equal(Some "ask", (requireSession threadId harness.Host).WorkMode)
    }

[<Fact>]
let approvalPolicyPickerAndItemViewHandleAllPolicies () =
    task {
        let baseSession = makeSession "t1" "Work" "ws" "coding" [] false
        Assert.Equal("default", (ComposerBar.effectiveApprovalPolicy baseSession).Id)
        Assert.Equal("auto", (ComposerBar.effectiveApprovalPolicy { baseSession with ApprovalPolicy = Some "AUTO" }).Id)
        Assert.True((ComposerBar.effectiveApprovalPolicy { baseSession with ApprovalPolicy = Some "bypass" }).IsElevated)

        let autoBlock = ItemView.block (Approval("ap1", "ap1", "WriteFile", "Write a.txt", ApprovalStatus.AutoApproved)) true
        Assert.False(autoBlock.Pending)
        let assistBlock = ItemView.block (Approval("ap2", "ap2", "RunCommand", "git diff", ApprovalStatus.AssistApproved)) true
        Assert.False(assistBlock.Pending)
        ItemView.view autoBlock ignore ignore ignore |> ignore
        ItemView.view assistBlock ignore ignore ignore |> ignore

        use harness = new Harness("janus-ap-ui-", ScriptedTurnEngine())
        let mutable model, _ = init harness.Host harness.Workspace
        model <- fst (update NewSession model)
        let threadId = Option.get model.SelectedSessionId

        model <- fst (update (SetApprovalPolicy(threadId, "auto")) model)
        Assert.Equal(Some "auto", (requireSession threadId harness.Host).ApprovalPolicy)
        Assert.Equal("审批策略已更新", feedbackMessage model)

        let path = System.IO.Path.Combine(harness.Workspace, "README.md")
        let before = System.IO.File.ReadAllText(path)
        model <- { model with Composer.Text = "Edit via auto policy." }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 8.0) (fun () ->
            let turns = (requireSession threadId harness.Host).Turns
            turns.Length = 1 && turns.Head.Status = Janus.Ahp.TurnStatus.Completed)
        let turn = (requireSession threadId harness.Host).Turns.Head
        Assert.Contains(turn.Items, function Janus.Ahp.Approval(_,_,_,_,Janus.Ahp.ApprovalStatus.AutoApproved) -> true | _ -> false)
        Assert.Contains(turn.Items, function Janus.Ahp.FileChange(_, "README.md", _, Janus.Ahp.FileChangeStatus.Applied) -> true | _ -> false)
        Assert.Equal(before + System.Environment.NewLine + "janus-0.1" + System.Environment.NewLine, System.IO.File.ReadAllText(path))
        view model ignore |> ignore
    }

[<Fact>]
let modelCapabilityControlsClampAndUpdateSessionOptions () =
    task {
        let grokDesc =
            Janus.Runtime.ModelDescriptor(
                "xai/grok-4.7",
                "Grok 4.7",
                "xai",
                Janus.Runtime.ModelCapabilityRegistry.Resolve("xai", "grok-4.7"))
        let gptMiniDesc =
            Janus.Runtime.ModelDescriptor(
                "openai/gpt-5.4-mini",
                "gpt-5.4-mini",
                "openai",
                Janus.Runtime.ModelCapabilityRegistry.Resolve("openai", "gpt-5.4-mini"))
        let hy3Desc =
            Janus.Runtime.ModelDescriptor(
                "opencode-go/hy3",
                "hy3",
                "opencode-go",
                Janus.Runtime.ModelCapabilityRegistry.Resolve("opencode-go", "hy3"))
        let descriptors = [ grokDesc; gptMiniDesc; hy3Desc ]

        let baseSession = makeSession "t1" "Work" "ws" "coding" [] false
        let grokSession =
            { baseSession with
                Model = Some "xai/grok-4.7"
                ThinkingLevel = Some "xhigh"
                ContextWindowTokens = Some 500_000
                FastMode = Some true }
        let grokState = ComposerBar.modelControlState grokSession descriptors
        Assert.Equal<string list>([ "low"; "medium"; "high"; "xhigh" ], grokState.ThinkingLevels)
        Assert.Equal(Some "xhigh", grokState.EffectiveThinking)
        Assert.Equal(2, grokState.ContextOptions.Length)
        Assert.Equal(Some 500_000, grokState.EffectiveContext |> Option.map (fun o -> o.Tokens))
        Assert.True(grokState.FastSupported)
        Assert.True(grokState.EffectiveFast)

        let miniState = ComposerBar.modelControlState { grokSession with Model = Some "openai/gpt-5.4-mini" } descriptors
        Assert.Equal(Some "high", miniState.EffectiveThinking)
        Assert.Equal(1, miniState.ContextOptions.Length)
        Assert.Equal(Some 400_000, miniState.EffectiveContext |> Option.map (fun o -> o.Tokens))
        Assert.True(miniState.FastSupported)

        let hy3State = ComposerBar.modelControlState { grokSession with Model = Some "opencode-go/hy3" } descriptors
        Assert.Equal<string list>([ "none"; "low"; "high" ], hy3State.ThinkingLevels)
        Assert.Equal(Some "high", hy3State.EffectiveThinking)
        Assert.Equal(1, hy3State.ContextOptions.Length)
        Assert.Equal(Some 256_000, hy3State.EffectiveContext |> Option.map (fun o -> o.Tokens))
        Assert.False(hy3State.FastSupported)
        Assert.False(hy3State.EffectiveFast)

        let unknownState = ComposerBar.modelControlState { grokSession with Model = Some "custom/unknown" } descriptors
        Assert.Empty(unknownState.ThinkingLevels)
        Assert.Equal(None, unknownState.EffectiveThinking)
        Assert.Empty(unknownState.ContextOptions)
        Assert.Equal(None, unknownState.EffectiveContext)
        Assert.False(unknownState.FastSupported)
        Assert.False(unknownState.EffectiveFast)

        use harness = new Harness("janus-mopts-ui-", ScriptedTurnEngine())
        let mutable model, _ = init harness.Host harness.Workspace
        model <- fst (update NewSession model)
        model <- { model with Catalog.ModelDescriptors = descriptors }
        let threadId = Option.get model.SelectedSessionId

        model <- fst (update (SetThinkingLevel(threadId, "high")) model)
        Assert.Equal(Some "high", (requireSession threadId harness.Host).ThinkingLevel)
        model <- fst (update (SetContextWindow(threadId, 500_000)) model)
        Assert.Equal(Some 500_000, (requireSession threadId harness.Host).ContextWindowTokens)
        model <- fst (update (ToggleFastMode threadId) model)
        Assert.Equal(Some true, (requireSession threadId harness.Host).FastMode)
        model <- fst (update (ResetThinkingLevel threadId) model)
        let reset = requireSession threadId harness.Host
        Assert.Equal(None, reset.ThinkingLevel)
        Assert.Equal(Some 500_000, reset.ContextWindowTokens)
        Assert.Equal(Some true, reset.FastMode)
        view model ignore |> ignore
    }

[<Fact>]
let sessionRailRelativeTimeQuerySortAndLayoutWork () =
    let nowMs = 1_700_000_000_000L
    Assert.Equal("", SessionRail.formatRelativeTime nowMs None)
    Assert.Equal("<1m", SessionRail.formatRelativeTime nowMs (Some (nowMs - 15_000L)))
    Assert.Equal("5m", SessionRail.formatRelativeTime nowMs (Some (nowMs - 5L * 60_000L)))
    Assert.Equal("3h", SessionRail.formatRelativeTime nowMs (Some (nowMs - 3L * 3_600_000L)))
    Assert.Equal("4d", SessionRail.formatRelativeTime nowMs (Some (nowMs - 4L * 86_400_000L)))
    Assert.Equal("2mo", SessionRail.formatRelativeTime nowMs (Some (nowMs - 65L * 86_400_000L)))
    Assert.Equal("2y", SessionRail.formatRelativeTime nowMs (Some (nowMs - 750L * 86_400_000L)))

    let runningTurn =
        { Id = "turn-run"
          Status = InProgress
          Items =
            [ UserMessage("u1", "Investigate database lock")
              Approval("ap1", "ap1", "WriteFile", "Write schema.sql", ApprovalStatus.Pending) ]
          Error = None
          Origin = None
          Usage = None }
    let t1 =
        { makeSession "t1" "Zebra task" @"C:\Code\Alpha" "coding" [ runningTurn ] false with
            CreatedAtUtc = Some 100L
            UpdatedAtUtc = Some 500L }
    let t2 =
        { makeSession "t2" "Beta task" @"C:\Code\Beta" "cowork" [] false with
            CreatedAtUtc = Some 300L
            UpdatedAtUtc = Some 300L }
    let t3 =
        { makeSession "t3" "Middle pinned" @"C:\Code\Alpha" "coding" [] true with
            CreatedAtUtc = Some 200L
            UpdatedAtUtc = Some 200L }
    let hostState = { HostState.empty with Sessions = [ t1; t2; t3 ] }

    let byUpdated = SessionRail.query hostState (Some "t1") "" false None SessionRail.AllStatus SessionRail.UpdatedDesc
    Assert.Equal<string list>([ "t3"; "t1"; "t2" ], byUpdated |> List.map (fun r -> r.Id))

    let byCreated = SessionRail.query hostState None "" false None SessionRail.AllStatus SessionRail.CreatedDesc
    Assert.Equal<string list>([ "t3"; "t2"; "t1" ], byCreated |> List.map (fun r -> r.Id))

    let byTitle = SessionRail.query hostState None "" false None SessionRail.AllStatus SessionRail.TitleAsc
    Assert.Equal<string list>([ "t3"; "t2"; "t1" ], byTitle |> List.map (fun r -> r.Id))

    let runningOnly = SessionRail.query hostState None "" false None SessionRail.RunningOnly SessionRail.UpdatedDesc
    Assert.Equal<string list>([ "t1" ], runningOnly |> List.map (fun r -> r.Id))

    let approvalOnly = SessionRail.query hostState None "" false None SessionRail.PendingApprovalOnly SessionRail.UpdatedDesc
    Assert.Equal<string list>([ "t1" ], approvalOnly |> List.map (fun r -> r.Id))

    // Search matches title, leaf workspace name, and user prompt text, without matching parent path "Code".
    Assert.Single(SessionRail.query hostState None "database lock" false None SessionRail.AllStatus SessionRail.UpdatedDesc) |> ignore
    Assert.Equal(2, (SessionRail.query hostState None "Alpha" false None SessionRail.AllStatus SessionRail.UpdatedDesc).Length)
    Assert.Empty(SessionRail.query hostState None "C:\\Code" false None SessionRail.AllStatus SessionRail.UpdatedDesc)

    let alphaKey = SessionRail.workspaceKey @"C:\Code\Alpha" "coding"
    let betaKey = SessionRail.workspaceKey @"C:\Code\Beta" "cowork"
    let layout =
        SessionRail.buildWorkspaceLayout
            byUpdated
            [ @"C:\Code\EmptyRepo" ]
            (Set.singleton alphaKey)
            (Set.singleton betaKey)
            false
            false
            2
            (Set.singleton alphaKey)
    Assert.Single(layout.PinnedWorkspaces) |> ignore
    Assert.Equal("Alpha", layout.PinnedWorkspaces.Head.Name)
    Assert.Equal<string list>([ "t3"; "t1" ], layout.PinnedWorkspaces.Head.Rows |> List.map (fun r -> r.Id))
    Assert.Empty(layout.PinnedRows)
    Assert.Single(layout.Workspaces) |> ignore
    Assert.True(layout.Workspaces.Head.IsEmpty)
    Assert.Equal("EmptyRepo", layout.Workspaces.Head.Name)
    Assert.Equal<string list>([ "t1"; "t3" ], layout.RecentRows |> List.map (fun r -> r.Id))

[<Fact>]
let railStatePersistsAndHandlesCorruptFiles () =
    let dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "janus-rail-state-" + Guid.NewGuid().ToString("N"))
    let filePath = System.IO.Path.Combine(dir, "ui-rail.json")
    try
        Assert.Equal(RailState.defaults, RailState.load filePath)

        System.IO.Directory.CreateDirectory(dir) |> ignore
        System.IO.File.WriteAllText(filePath, """{"compactView":true,"groupByWorkspace":false}""")
        let legacy = RailState.load filePath
        Assert.True(legacy.CompactView)
        Assert.False(legacy.GroupByWorkspace)
        Assert.Equal<Set<SessionRail.RowProperty>>(RailState.defaults.VisibleProperties, legacy.VisibleProperties)
        Assert.True(legacy.ShowForks)

        let custom : RailState.Persisted =
            { RailState.defaults with
                SavedWorkspaces = [ @"C:\Code\One"; @"C:\Code\Two" ]
                HiddenWorkspaces = Set.ofList [ @"c:\code\hidden" ]
                PinnedWorkspaces = Set.ofList [ @"c:\code\one" ]
                CollapsedWorkspaces = Set.ofList [ @"c:\code\two" ]
                GroupByWorkspace = false
                SortOrder = SessionRail.TitleAsc
                CompactView = false
                WorkspaceOrder = [ @"c:\code\two"; @"c:\code\one" ]
                VisibleProperties = Set.empty
                ShowForks = false
                ShowRecentSection = true }
        RailState.save filePath custom
        let loaded = RailState.load filePath
        Assert.Equal(custom, loaded)

        System.IO.File.WriteAllText(filePath, """{"visibleProperties":["mode","future-property"]}""")
        Assert.Equal<Set<SessionRail.RowProperty>>(Set.singleton SessionRail.Mode, (RailState.load filePath).VisibleProperties)

        System.IO.File.WriteAllText(filePath, "{ not valid json")
        Assert.Equal(RailState.defaults, RailState.load filePath)
    finally
        if System.IO.Directory.Exists dir then
            System.IO.Directory.Delete(dir, true)

[<Fact>]
let userPreferencesPersistAndRejectUnknownValues () =
    let dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "janus-ui-settings-" + Guid.NewGuid().ToString("N"))
    let path = System.IO.Path.Combine(dir, "ui-settings.json")
    try
        Assert.Equal(UserPreferences.defaults, UserPreferences.load path)
        Assert.False(UserPreferences.save "" UserPreferences.defaults)

        let saved : UserPreferences.Persisted =
            { Theme = Theme.Light
              DefaultMode = "cowork"
              EnterToSend = false }
        Assert.True(UserPreferences.save path saved)
        Assert.Equal(saved, UserPreferences.load path)

        System.IO.File.WriteAllText(path, """{"theme":"light"}""")
        let partial = UserPreferences.load path
        Assert.Equal(Theme.Light, partial.Theme)
        Assert.Equal("coding", partial.DefaultMode)
        Assert.True(partial.EnterToSend)

        System.IO.File.WriteAllText(path, """{"theme":"unknown","defaultMode":"unrecognized","enterToSend":false}""")
        let unknown = UserPreferences.load path
        Assert.Equal(Theme.Dark, unknown.Theme)
        Assert.Equal("coding", unknown.DefaultMode)
        Assert.False(unknown.EnterToSend)

        System.IO.File.WriteAllText(path, "{ not valid json")
        Assert.Equal(UserPreferences.defaults, UserPreferences.load path)
    finally
        if System.IO.Directory.Exists dir then
            System.IO.Directory.Delete(dir, true)

[<Fact>]
let settingsPageSavesPreferencesAndRestoresThemForNewSessions () =
    task {
        let dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "janus-settings-shell-" + Guid.NewGuid().ToString("N"))
        let path = System.IO.Path.Combine(dir, "ui-settings.json")
        try
            use harness = new Harness("janus-settings-ui-", ScriptedTurnEngine())
            let mutable model, _ =
                initWithSettings harness.Host harness.Workspace RailState.defaults None UserPreferences.defaults (Some path)
            model <- fst (update NewSession model)
            let existingSessionId = Option.get model.SelectedSessionId

            model <- fst (update (OpenSettings SettingsContract.Providers) model)
            Assert.True(model.Overlay.SettingsOpen)
            Assert.Equal(SettingsContract.Providers, model.Overlay.SettingsSection)
            for section in [ SettingsContract.General; SettingsContract.Sidebar; SettingsContract.Models; SettingsContract.Providers; SettingsContract.Customizations; SettingsContract.Shortcuts ] do
                model <- fst (update (OpenSettings section) model)
                view model ignore |> ignore
            model <- fst (update (SetTheme Theme.Light) model)
            model <- fst (update (ModeChanged "cowork") model)
            model <- fst (update (SetEnterToSend false) model)
            Assert.Equal(Theme.Light, model.Preferences.ThemeMode)
            Assert.False(model.Preferences.EnterToSend)
            Assert.Equal("cowork", model.Preferences.Mode)
            Assert.Equal("coding", (requireSession existingSessionId harness.Host).Mode)
            Assert.Equal(
                { UserPreferences.defaults with Theme = Theme.Light; DefaultMode = "cowork"; EnterToSend = false },
                UserPreferences.load path)

            model <- fst (update CloseSettings model)
            Assert.False(model.Overlay.SettingsOpen)
            let mutable restored, _ =
                initWithSettings harness.Host harness.Workspace RailState.defaults None (UserPreferences.load path) (Some path)
            Assert.Equal(Theme.Light, restored.Preferences.ThemeMode)
            Assert.False(restored.Preferences.EnterToSend)
            Assert.Equal("cowork", restored.Preferences.Mode)

            restored <- fst (update NewSession restored)
            let threadId = Option.get restored.SelectedSessionId
            Assert.Equal("cowork", (requireSession threadId harness.Host).Mode)
            restored <- fst (update (OpenSettings SettingsContract.General) restored)
            restored <- fst (update (SelectSession threadId) restored)
            Assert.False(restored.Overlay.SettingsOpen)
            view restored ignore |> ignore
        finally
            Theme.applyToApplication Theme.Dark
            if System.IO.Directory.Exists dir then
                System.IO.Directory.Delete(dir, true)
    }

[<Fact>]
let composerKeyboardUsesSelectedSendPreferenceWithoutLosingQueue () =
    Assert.Contains("Ctrl+Shift+Enter", ComposerBar.steerHint false)
    Assert.Contains("Ctrl+Enter", ComposerBar.steerHint true)
    Assert.Equal(Some ComposerBar.Submit, ComposerBar.keyAction true false Key.Enter KeyModifiers.None)
    Assert.Equal(None, ComposerBar.keyAction true false Key.Enter KeyModifiers.Shift)
    Assert.Equal(Some ComposerBar.Submit, ComposerBar.keyAction true false Key.Enter KeyModifiers.Control)
    Assert.Equal(Some ComposerBar.QueueNext, ComposerBar.keyAction true true Key.Enter KeyModifiers.Control)
    Assert.Equal(None, ComposerBar.keyAction false false Key.Enter KeyModifiers.None)
    Assert.Equal(None, ComposerBar.keyAction false false Key.Enter KeyModifiers.Shift)
    Assert.Equal(Some ComposerBar.Submit, ComposerBar.keyAction false true Key.Enter KeyModifiers.Control)
    Assert.Equal(
        Some ComposerBar.QueueNext,
        ComposerBar.keyAction false true Key.Enter (KeyModifiers.Control ||| KeyModifiers.Shift))

[<Fact>]
let shellRailWorkspaceActionsFiltersAndViewModesWork () =
    task {
        let dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "janus-shell-rail-" + Guid.NewGuid().ToString("N"))
        let railPath = System.IO.Path.Combine(dir, "ui-rail.json")
        try
            use harness = new Harness("janus-rail-e2e-", ScriptedTurnEngine())
            let mutable model, _ = initWithRailState harness.Host harness.Workspace RailState.defaults (Some railPath)
            let extraWs = System.IO.Path.Combine(harness.Root, "ExtraRepo")
            System.IO.Directory.CreateDirectory extraWs |> ignore

            model <- fst (update (AddWorkspaceFolder extraWs) model)
            Assert.Contains(extraWs, model.RailUi.Rail.SavedWorkspaces)
            let extraKey = SessionRail.workspaceKey extraWs "coding"

            model <- fst (update (TogglePinWorkspace extraKey) model)
            Assert.True(Set.contains extraKey model.RailUi.Rail.PinnedWorkspaces)

            model <- fst (update (NewSessionInWorkspace extraWs) model)
            let extraSessionId = Option.get model.SelectedSessionId

            model <- fst (update (NewSessionInWorkspace harness.Workspace) model)
            let busyId = Option.get model.SelectedSessionId
            model <- { model with Composer.Text = "Add janus-0.1 to README and show git diff." }
            model <- fst (update Send model)
            do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" busyId harness.Host)

            let mainKey = SessionRail.workspaceKey harness.Workspace "coding"
            model <- fst (update (ArchiveWorkspace(mainKey, true)) model)
            Assert.False((requireSession busyId harness.Host).Archived)

            model <- fst (update (ArchiveWorkspace(extraKey, true)) model)
            Assert.True((requireSession extraSessionId harness.Host).Archived)

            model <- fst (update (RemoveWorkspaceGroup extraKey) model)
            Assert.True(Set.contains extraKey model.RailUi.Rail.HiddenWorkspaces)
            Assert.False(Set.contains extraKey model.RailUi.Rail.PinnedWorkspaces)

            model <- fst (update RestoreHiddenWorkspaces model)
            Assert.Empty(model.RailUi.Rail.HiddenWorkspaces)

            // Render in Compact/Detailed, Grouped/Flat, Recent On/Off, Dark/Light
            model <- fst (update (SetSortOrder SessionRail.CreatedDesc) model)
            model <- fst (update (SetStatusFilter SessionRail.PendingApprovalOnly) model)
            view model ignore |> ignore
            model <- fst (update ResetRailFilters model)
            Assert.Equal(SessionRail.AllStatus, model.RailUi.StatusFilter)
            Assert.False(model.RailUi.ShowArchived)

            model <- fst (update ToggleRecentSection model)
            view model ignore |> ignore
            model <- fst (update ToggleCompactRail model)
            view model ignore |> ignore
            model <- fst (update ToggleGroupByWorkspace model)
            view model ignore |> ignore
            model <- fst (update ToggleTheme model)
            view model ignore |> ignore

            let persisted = RailState.load railPath
            Assert.Equal(SessionRail.CreatedDesc, persisted.SortOrder)
            Assert.True(persisted.ShowRecentSection)
            Assert.Equal(not RailState.defaults.CompactView, persisted.CompactView)
            Assert.False(persisted.GroupByWorkspace)
        finally
            if System.IO.Directory.Exists dir then
                System.IO.Directory.Delete(dir, true)
    }

[<Fact>]
let railPropertiesAndTimeRangesHandleForksAndMissingTimestamps () =
    let parent = makeSession "p" "原始对话" "ws" "coding" [] false
    let child = { parent with Id = "c"; ForkedFrom = Some "p"; CreatedAtUtc = Some 100L; QueuedText = [ "next" ] }
    let hostState = { HostState.empty with Sessions = [ parent; child ] }
    let row = SessionRail.row hostState None child
    Assert.Equal<string list>(
        [ "1 分钟前"; "已排队"; "Fork 自 原始对话" ],
        SessionRail.rowDetails 60_100L false (set [ SessionRail.LastUpdated; SessionRail.ForkOrigin; SessionRail.Status ]) row
        |> List.map (fun detail -> detail.Value))
    Assert.Empty(SessionRail.rowDetails 60_100L true Set.empty row)
    Assert.Empty(SessionRail.rowDetails 60_100L true (set [ SessionRail.LastUpdated; SessionRail.ForkOrigin ]) (SessionRail.row hostState None parent))
    Assert.Equal<string list>([ "c" ], SessionRail.filterByStatus SessionRail.QueuedOnly [row] |> List.map (fun item -> item.Id))
    Assert.True(SessionRail.withinTimeRange 86_400_100L SessionRail.LastDay (SessionRail.updatedTime row))
    Assert.False(SessionRail.withinTimeRange 86_400_101L SessionRail.LastDay (SessionRail.updatedTime row))
    Assert.False(SessionRail.withinTimeRange 100L SessionRail.LastWeek None)
    Assert.True(SessionRail.withinTimeRange 100L SessionRail.AnyTime None)

[<Fact>]
let railShortcutsFollowWorkspaceOrderVisibilityAndRecentWithoutDuplicates () =
    task {
        use harness = new Harness("janus-rail-order-", ScriptedTurnEngine())
        let other = System.IO.Directory.CreateDirectory(System.IO.Path.Combine(harness.Root, "Zoo")).FullName
        let first = harness.Host.CreateSession("Review", harness.Workspace)
        let second = harness.Host.CreateSession("Review", other)
        let alphaKey = SessionRail.workspaceKey harness.Workspace "coding"
        let zooKey = SessionRail.workspaceKey other "coding"
        let model, _ = init harness.Host harness.Workspace
        let apply msg model = fst (update msg model)
        let at i model = (apply (JumpSession i) { model with SelectedSessionId = None }).SelectedSessionId
        let reordered = model |> apply (MoveWorkspace(zooKey, alphaKey)) |> apply ToggleRecentSection
        Assert.Equal(Some second, at 0 reordered)
        Assert.Equal(Some first, at 1 reordered)
        Assert.Equal(None, at 2 reordered)

        let collapsed = reordered |> apply (ToggleWorkspaceGroup zooKey)
        Assert.Equal(Some first, at 0 collapsed)
        Assert.Equal(Some second, at 1 collapsed)
        let hidden = collapsed |> apply (ToggleWorkspaceVisibility zooKey)
        Assert.Equal(None, at 1 hidden)
        let filtered =
            reordered |> apply (SetWorkspaceFilter (Some zooKey)) |> apply (SetStatusFilter SessionRail.IdleOnly)
            |> apply (SetUpdatedFilter SessionRail.LastDay) |> apply (RailFilterChanged "review")
        Assert.Equal(Some second, at 0 filtered)
        Assert.Equal(None, at 1 filtered)
        Assert.Equal(None, at 0 (apply (SetModeFilter (Some "cowork")) filtered))

        let reset = filtered |> apply (AddWorkspaceFolder other) |> apply (TogglePinWorkspace zooKey) |> apply ResetRailView
        Assert.Equal([other], reset.RailUi.Rail.SavedWorkspaces)
        Assert.Equal<Set<string>>(Set.singleton zooKey, reset.RailUi.Rail.PinnedWorkspaces)
        Assert.Empty(reset.RailUi.Rail.WorkspaceOrder)
        Assert.Equal(None, reset.RailUi.WorkspaceFilter)
        Assert.False((requireSession second harness.Host).Archived)
    }

[<Fact>]
let providerPresetsAndEditorModelHelpersBehaveLikeCcSwitch () =
    let openCode = ProviderPresets.search "opencode" None
    let preset = Assert.Single(openCode)
    Assert.Equal("opencode", preset.Id)
    Assert.Equal(2, preset.Variants.Length)
    Assert.Equal(Some "opencode-go", preset.Variants[0].PilotId)
    Assert.Equal(None, preset.Variants[1].PilotId)
    Assert.True(preset.Variants[0].Models.Length >= 5)

    let pilotMatch = ProviderPresets.findByPilotId "opencode-go"
    Assert.True(pilotMatch.IsSome)

    let counts = ProviderPresets.countByCategory null
    Assert.Equal(ProviderPresets.categories.Length, counts.Length)
    Assert.True((counts |> List.sumBy snd) = ProviderPresets.all.Length)

    let occupied = System.Collections.Generic.HashSet<string>([ "opencode-zen" ], StringComparer.OrdinalIgnoreCase)
    Assert.Equal("opencode-zen-2", ProviderPresets.suggestProviderId "OpenCode Zen" occupied)

    Assert.Equal("未设置", ProviderEditor.formatReasoningLevelsLabel [||] None false)
    Assert.Equal("不可配置", ProviderEditor.formatReasoningLevelsLabel [| "low" |] None true)
    Assert.Equal("low, high, max · 默认 high", ProviderEditor.formatReasoningLevelsLabel [| "low"; "high"; "max" |] (Some "high") false)

    let discoveredGlm =
        ProviderModel(
            "glm-5.3",
            "GLM 5.3 Remote",
            ModelCapabilityOverrides(
                ThinkingLevels = [| "low"; "high"; "max" |],
                DefaultContextWindowTokens = Nullable 1_000_000,
                ContextWindows = [| ContextWindowOption(1_000_000, "1M") |]))
    let resolved = ProviderEditor.resolveRowMetadata "opencode-go" "https://opencode.ai/inference/go/openai/v1" (Map.ofList [ "glm-5.3", discoveredGlm ]) preset.Variants[0].Models "glm-5.3"
    Assert.Equal("GLM 5.3 Remote", resolved.Name)
    let resolvedCaps = match resolved.Capabilities with Null -> failwith "Expected capabilities" | NonNull caps -> caps
    Assert.Equal<string seq>([| "low"; "high"; "max" |], match resolvedCaps.ThinkingLevels with Null -> [||] | NonNull arr -> arr)
    Assert.Equal(Nullable 1_000_000, resolvedCaps.DefaultContextWindowTokens)

    let current =
        [ ProviderModel("glm-5.3", "Custom GLM Name", null)
          ProviderModel("hy3", "Hy3", null) ]
    let fetched =
        [| discoveredGlm
           ProviderModel("kimi-k3.1-pro", "Kimi K3.1 Pro", null) |]
    let updated = ProviderEditor.applyPickerSelection current fetched (set [ "glm-5.3"; "kimi-k3.1-pro" ])
    Assert.Equal<string list>([ "glm-5.3"; "kimi-k3.1-pro" ], updated |> List.map (fun m -> m.Id))
    Assert.Equal("Custom GLM Name", updated[0].Name)
    let updatedCaps = match updated[0].Capabilities with Null -> failwith "Expected capabilities" | NonNull caps -> caps
    Assert.Equal<string seq>([| "low"; "high"; "max" |], match updatedCaps.ThinkingLevels with Null -> [||] | NonNull arr -> arr)
    Assert.Equal("Kimi K3.1 Pro", updated[1].Name)

[<Fact>]
let openCodeGoPickerUsesNoCredentialsForPublicListAndForgetsCachedListsOnKeyChange () =
    Dispatcher.UIThread.Invoke(fun () ->
        let owner = Window()
        let mutable cleanup = ignore
        try
            owner.Show()
            let resolution = ProviderResolution((fun _ -> null), ProviderCatalog.Empty, SavedPilotKey = (fun _ -> "fixture"))
            let calls = ResizeArray<string option>()
            let discover (url: string | null, key: string | null, headers: Collections.Generic.IReadOnlyDictionary<string, string> | null, _) =
                Assert.Equal("https://opencode.ai/inference/go/openai/v1", url)
                Assert.Null(headers)
                calls.Add(Option.ofObj key)
                let models = Array.init (if isNull key then 34 else 6) (fun i -> ProviderModel($"m{i}", null))
                Threading.Tasks.Task.FromResult(ProviderModelDiscoveryResult(true, "ok", models))
            let callbacks : ProviderEditor.FormCallbacks =
                { OnBack = ignore; OnSaved = ignore; OnSelectTarget = ignore; OnSwitchPreset = ignore }
            let target = ProviderEditor.BuiltInPilot("opencode-go", None, None)
            let form = ProviderEditor.buildFormViewWithDiscovery discover owner "" resolution target false callbacks (fun dispose -> cleanup <- dispose)
            let button (root: Control) label =
                root.GetLogicalDescendants()
                |> Seq.pick (function :? Button as b when string b.Content = label && b.IsVisible -> Some b | _ -> None)
            let click root label = (button root label).RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            click form "获取模型列表"
            click (Assert.Single owner.OwnedWindows) "取消"
            button form "工作区目录 (6)" |> ignore
            click form "查看公开目录"
            let dialog = Assert.Single owner.OwnedWindows
            click dialog "刷新列表"
            click dialog "取消"
            button form "公开目录 (34)" |> ignore
            click form "查看工作区目录"
            click (Assert.Single owner.OwnedWindows) "取消"
            let key = form.GetLogicalDescendants() |> Seq.pick (function :? TextBox as t when AutomationProperties.GetName t = "API Key" -> Some t | _ -> None)
            key.Text <- "changed"
            click form "获取模型列表"
            Assert.Equal<string option list>([Some "fixture"; None; None; Some "fixture"; Some "changed"], List.ofSeq calls)
        finally
            cleanup ()
            owner.Close())

[<Fact>]
let openCodeGoPickerSeparatesRemoteLocalVisibleAndSelectedCounts () =
    Dispatcher.UIThread.Invoke(fun () ->
        let owner = Window()
        try
            owner.Show()
            let fetched =
                [| for id in [ "deepseek-v4.1-flash"; "iceman-contributor-free"; "hy4-flash"
                               "beam-contributor"; "muse-ember-1.1"; "subq-savant-1.5" ] -> ProviderModel(id, null) |]
            let configured = [ "deepseek-v4.1-flash"; "muse-ember-1.1"; "subq-savant-1.5"; "hy3" ]
            ProviderEditor.showModelPicker owner "https://opencode.ai/inference/go/openai/v1" ProviderEditor.GoWorkspace (fun _ -> failwith "unexpected fetch")
                fetched configured [] "opencode-go" |> ignore
            let dialog = Assert.Single(owner.OwnedWindows)
            let controls () = dialog.GetLogicalDescendants() |> Seq.toList
            let checkCounts expected visible =
                let labels = controls () |> List.choose (function :? TextBlock as t -> Option.ofObj t.Text | _ -> None)
                Assert.Contains(string expected, labels)
                let ids = controls () |> List.choose (function :? CheckBox as c -> Option.ofObj (AutomationProperties.GetName c) | _ -> None)
                Assert.Equal(visible, ids |> List.filter (String.IsNullOrEmpty >> not) |> List.length)
            checkCounts "工作区目录 6 · 仅本地 1 · 显示 7 · 已选 4" 7
            let only = controls () |> List.pick (function :? CheckBox as c when string c.Content = "仅看已选" -> Some c | _ -> None)
            only.IsChecked <- Nullable true
            checkCounts "工作区目录 6 · 仅本地 1 · 显示 4 · 已选 4" 4
            let local = controls () |> List.pick (function :? CheckBox as c when AutomationProperties.GetName c = "hy3" -> Some c | _ -> None)
            local.IsChecked <- Nullable false
            checkCounts "工作区目录 6 · 仅本地 1 · 显示 3 · 已选 3" 3
        finally owner.Close())

[<Fact>]
let inlineUsageFormattingShowsBalancesRemainingQuotasResetCountdownsAndErrors () =
    let now = DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero)
    Assert.Equal(Some "18天12h", ProviderUsageView.formatResetCountdown now (now.AddDays(18.).AddHours(12.)))
    Assert.Equal(Some "2h15m", ProviderUsageView.formatResetCountdown now (now.AddHours(2.).AddMinutes(15.)))
    Assert.Equal(Some "5m", ProviderUsageView.formatResetCountdown now (now.AddMinutes(4.2)))
    Assert.Equal(None, ProviderUsageView.formatResetCountdown now (now.AddMinutes(-1.)))

    let openCodeOpts = ProviderUsageOptions(ProviderUsageKind.OpenCodeGoUsage)
    let openCodeResult =
        ProviderUsageResult(
            true,
            "已更新用量。",
            [| ProviderUsageRow("5 小时", "30% 已用", "有可用额度", Nullable(now.AddHours(2.).AddMinutes(10.)))
               ProviderUsageRow("本周", "0% 已用", "有可用额度", Nullable(now.AddDays(3.).AddHours(4.)))
               ProviderUsageRow("本月", "95% 已用", "有可用额度", Nullable(now.AddDays(18.).AddHours(12.))) |])
    let goSummary = ProviderUsageView.formatInlineUsage now openCodeOpts openCodeResult
    Assert.False(goSummary.IsError)
    Assert.Equal(2, goSummary.Lines.Length)
    Assert.Equal("5 小时剩余 70%", goSummary.Lines[0].Segments |> List.map (fun s -> s.Text) |> String.concat "")
    Assert.Equal(ProviderUsageView.Healthy, goSummary.Lines[0].Segments[1].Tone)
    Assert.Equal(Some "⏱ 2h10m", goSummary.Lines[0].ResetHint)
    Assert.Equal("每周 100% · 每月 5%", goSummary.Lines[1].Segments |> List.map (fun s -> s.Text) |> String.concat "")
    Assert.Equal(ProviderUsageView.Healthy, goSummary.Lines[1].Segments[1].Tone)
    Assert.Equal(ProviderUsageView.Danger, goSummary.Lines[1].Segments[3].Tone)
    Assert.Equal(Some "⏱ 18天12h", goSummary.Lines[1].ResetHint)
    Assert.Contains("剩余 70%", goSummary.Tooltip)
    Assert.Contains("重置时间", goSummary.Tooltip)

    let deepSeekOpts = ProviderUsageOptions(ProviderUsageKind.DeepSeekBalance)
    let deepSeekResult =
        ProviderUsageResult(
            true,
            "DeepSeek 账户可调用 API。",
            [| ProviderUsageRow("可用余额", "5.95 CNY")
               ProviderUsageRow("赠送余额", "0.00 CNY") |])
    let dsSummary = ProviderUsageView.formatInlineUsage now deepSeekOpts deepSeekResult
    Assert.Single(dsSummary.Lines) |> ignore
    Assert.Equal("余额 5.95 CNY", dsSummary.Lines[0].Segments |> List.map (fun s -> s.Text) |> String.concat "")
    Assert.Equal(ProviderUsageView.Healthy, dsSummary.Lines[0].Segments[1].Tone)
    Assert.Contains("赠送余额: 0.00 CNY", dsSummary.Tooltip)

    let routerOpts = ProviderUsageOptions(ProviderUsageKind.OpenRouterCredits)
    let routerResult =
        ProviderUsageResult(
            true,
            "已更新用量。",
            [| ProviderUsageRow("剩余额度", "74.75 USD")
               ProviderUsageRow("累计购买", "100.00 USD") |])
    let orSummary = ProviderUsageView.formatInlineUsage now routerOpts routerResult
    Assert.Equal("余额 74.75 USD", orSummary.Lines[0].Segments |> List.map (fun s -> s.Text) |> String.concat "")
    Assert.Contains("累计购买: 100.00 USD", orSummary.Tooltip)

    let failedSummary =
        ProviderUsageView.formatInlineUsage now deepSeekOpts (ProviderUsageResult(false, "用量接口返回 HTTP 404。", [||]))
    Assert.True(failedSummary.IsError)
    Assert.Equal("额度查询失败", failedSummary.Lines[0].Segments[0].Text)
    Assert.Equal(ProviderUsageView.Danger, failedSummary.Lines[0].Segments[0].Tone)
    Assert.Equal("用量接口返回 HTTP 404。", failedSummary.Lines[1].Segments[0].Text)
    Assert.Equal(ProviderUsageView.Muted, failedSummary.Lines[1].Segments[0].Tone)

    let customOpts =
        ProviderUsageOptions(
            ProviderUsageKind.Custom,
            "https://usage.example/api",
            Fields = [| ProviderUsageField("Credits", "/credits", "USD") |])
    let customSummary =
        ProviderUsageView.formatInlineUsage
            now
            customOpts
            (ProviderUsageResult(true, "已更新用量。", [| ProviderUsageRow("Credits", "12.5 USD") |]))
    Assert.Equal("Credits 12.5 USD", customSummary.Lines[0].Segments |> List.map (fun s -> s.Text) |> String.concat "")

[<Fact>]
let cloudAndGatewayPresetsCanBeAddedWithoutFetchingModels () =
    let ids =
        [ "bailing"; "inception"; "arcee"; "upstage"; "kilo-gateway"; "poe"; "aimlapi"; "nano-gpt"; "llmgateway"; "abacus"
          "synthetic"; "nearai"; "io-net"; "prime"; "amazon-bedrock"; "huawei-maas"; "qiniu-ai"; "digitalocean"; "coreweave"; "vultr" ]
    let endpoints = Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase)
    for id in ids do
        let preset = ProviderPresets.all |> List.find (fun p -> p.Id = id)
        let variant = preset.Variants.Head
        Assert.True(endpoints.Add(variant.BaseUrl), sprintf "Duplicate endpoint for %s" id)
        Assert.False(ProviderEditor.hasUrlPlaceholder variant.BaseUrl)
        for url in [ variant.BaseUrl; variant.Website; variant.KeyUrl ] do
            Assert.Equal("https", Uri(url).Scheme)
        Assert.NotEmpty(variant.EnvNames)
        Assert.NotEmpty(variant.Models)
        let models = Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase)
        for model in variant.Models do
            Assert.False(String.IsNullOrWhiteSpace model.Id)
            Assert.True(models.Add(model.Id), sprintf "Duplicate model for %s" id)

[<Fact>]
let kiloGatewayPresetSavesAndResolvesTheFullUpstreamModelId () =
    let preset = ProviderPresets.search "KiloGateway" (Some ProviderPresets.thirdPartyCategory) |> Assert.Single
    Assert.Equal(preset.Id, (ProviderPresets.search "Kilo Code" None |> Assert.Single).Id)
    let variant = preset.Variants.Head
    let path = Path.GetTempFileName()
    try
        File.WriteAllText(path, "{}")
        Dispatcher.UIThread.Invoke(fun () ->
            let owner = Window()
            let mutable cleanup = ignore
            try
                let resolution = ProviderResolution((fun _ -> null), ProviderCatalog.Load(path), CatalogPath = path)
                let target = ProviderEditor.CustomProvider(variant.SuggestedId, Some preset, Some variant.Key, None)
                let mutable saved = None
                let callbacks : ProviderEditor.FormCallbacks =
                    { OnBack = ignore; OnSaved = (fun change -> saved <- change.ModelId); OnSelectTarget = ignore; OnSwitchPreset = ignore }
                let form = ProviderEditor.buildFormView owner path resolution target true callbacks (fun dispose -> cleanup <- dispose)
                let controls = form.GetLogicalDescendants() |> Seq.toList
                let combo = controls |> List.pick (function :? ComboBox as c when AutomationProperties.GetName c = "默认使用模型" -> Some c | _ -> None)
                combo.SelectedItem <- "anthropic/claude-sonnet-4.6"
                let add = controls |> List.pick (function :? Button as b when string b.Content = "添加" -> Some b | _ -> None)
                add.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
                Assert.Equal(Some "kilo-gateway/anthropic/claude-sonnet-4.6", saved)
            finally
                cleanup ()
                owner.Close())

        let catalog = ProviderCatalog.Load(path)
        let env name : string | null = if name = "KILO_API_KEY" then "fixture" else null
        let resolution = ProviderResolution(env, catalog)
        match ChatClientFactory.TryResolveCatalogModel(resolution, "kilo-gateway/anthropic/claude-sonnet-4.6") with
        | true, NonNull settings, _ ->
            Assert.Equal("https://ai-gateway.kilo.ai/api/v1", settings.BaseUrl)
            Assert.Equal("anthropic/claude-sonnet-4.6", settings.Model)
            Assert.Equal("fixture", settings.ApiKey)
        | _, _, error -> failwithf "Unable to resolve KiloGateway: %s" error
    finally File.Delete path

[<Fact>]
let expandedOpenCodeProviderPresetsAndEditorConfigHelpersAreValid () =
    Assert.True(ProviderPresets.all.Length >= 80)
    let presetIds = ProviderPresets.all |> List.map (fun p -> p.Id.ToLowerInvariant())
    Assert.Equal(presetIds.Length, (presetIds |> List.distinct).Length)
    for preset in ProviderPresets.all do
        Assert.Contains(preset.Category, ProviderPresets.categories)
        Assert.False(String.IsNullOrWhiteSpace preset.BadgeText)
        Assert.NotEmpty(preset.Variants)
        let variantKeys = preset.Variants |> List.map (fun v -> v.Key.ToLowerInvariant())
        Assert.Equal(variantKeys.Length, (variantKeys |> List.distinct).Length)
        for v in preset.Variants do
            Assert.False(String.IsNullOrWhiteSpace v.BaseUrl)
            if not (ProviderEditor.hasUrlPlaceholder v.BaseUrl) then
                Assert.True(ProviderModelDiscovery.TryGetEndpoint(v.BaseUrl, ref null), sprintf "Invalid preset base URL: %s (%s)" v.BaseUrl preset.Id)

    for expectedId in [ "anthropic"; "google"; "mistral"; "cohere"; "perplexity"; "qianfan"; "cerebras"; "deepinfra"; "huggingface"; "vercel"; "nebius"; "novita"; "baseten"; "chutes"; "venice"; "sambanova"; "hyperbolic"; "302ai"; "zenmux"; "requesty"; "helicone"; "friendli"; "ppio"; "infini-ai"; "azure"; "cloudflare"; "google-vertex"; "scaleway"; "ovhcloud"; "gitee-ai"; "litellm"; "sglang"; "localai" ] do
        Assert.True(ProviderPresets.all |> List.exists (fun p -> p.Id = expectedId), sprintf "Missing expected preset '%s'" expectedId)

    let anthropic = ProviderPresets.search "claude" None |> List.find (fun p -> p.Id = "anthropic")
    Assert.Equal("https://api.anthropic.com/v1", anthropic.Variants.Head.BaseUrl)
    let gemini = ProviderPresets.search "gemini" None |> List.find (fun p -> p.Id = "google")
    Assert.Equal("https://generativelanguage.googleapis.com/v1beta/openai", gemini.Variants.Head.BaseUrl)
    let ollama = ProviderPresets.all |> List.find (fun p -> p.Id = "ollama")
    Assert.Equal(2, ollama.Variants.Length)
    let qwen = ProviderPresets.all |> List.find (fun p -> p.Id = "qwencloud")
    Assert.Equal(4, qwen.Variants.Length)
    let volc = ProviderPresets.all |> List.find (fun p -> p.Id = "volcengine")
    Assert.Equal(3, volc.Variants.Length)
    let router = ProviderPresets.all |> List.find (fun p -> p.Id = "openrouter")
    Assert.Equal(2, router.Variants.Length)

    Assert.True(ProviderEditor.hasUrlPlaceholder "https://<resource>.openai.azure.com/openai/v1")
    Assert.False(ProviderEditor.hasUrlPlaceholder "https://api.anthropic.com/v1")

    match ProviderEditor.parseHeadersText "HTTP-Referer: https://janus.local\nX-Title: Janus\nX-Token: {env:MY_TOKEN}" with
    | Ok (Some map) ->
        Assert.Equal(3, map.Count)
        Assert.Equal("https://janus.local", map["HTTP-Referer"])
        Assert.Equal("{env:MY_TOKEN}", map["X-Token"])
        Assert.Contains("HTTP-Referer: https://janus.local", ProviderEditor.formatHeadersText map)
    | other -> failwithf "Expected parsed headers, got %A" other

    Assert.Equal(Ok None, ProviderEditor.parseHeadersText "  \n  ")
    match ProviderEditor.parseHeadersText "Host: forbidden.example" with
    | Error _ -> ()
    | Ok _ -> failwith "Expected forbidden Host header to be rejected"
    match ProviderEditor.parseHeadersText "MalformedLineWithoutColon" with
    | Error _ -> ()
    | Ok _ -> failwith "Expected malformed header line to be rejected"

    Assert.Equal(Ok(Nullable 120_000), ProviderEditor.parseTimeoutSeconds "120")
    Assert.Equal(Ok(Nullable 1_500), ProviderEditor.parseTimeoutSeconds "1.5")
    Assert.Equal(Ok(Nullable()), ProviderEditor.parseTimeoutSeconds "")
    Assert.Equal("120", ProviderEditor.formatTimeoutSeconds (Nullable 120_000))
    match ProviderEditor.parseTimeoutSeconds "0" with
    | Error _ -> ()
    | Ok _ -> failwith "Expected zero timeout to be rejected"
    match ProviderEditor.parseTimeoutSeconds "9999" with
    | Error _ -> ()
    | Ok _ -> failwith "Expected excessive timeout to be rejected"

[<Fact>]
let workspaceNavigationPreservesRootsAndRejectsDriveRelativePaths () =
    let root = Path.GetPathRoot(Path.GetTempPath()) |> nonNull
    Assert.Equal(root,SessionRail.normalizeWorkspacePath root)
    Assert.Equal(".",WorkspaceFiles.parentLocation "README.md")
    Assert.Equal("docs",WorkspaceFiles.parentLocation "docs/README.md")
    if OperatingSystem.IsWindows() then
        let mutable accepted, error = "", ""
        Assert.False(Janus.Host.WorkspacePath.TryAccept("coding",root.Substring(0,2),&accepted,&error))

[<Fact>]
let workspaceReviewSurvivesUnrelatedEventsAndRejectsStaleResults () =
    task {
        use harness = new Harness("janus-review-scope-", ScriptedTurnEngine())
        let id = harness.Host.CreateSession("A", harness.Workspace)
        let model = fst (init harness.Host harness.Workspace) |> fun state -> fst (update (SelectSession id) state)
        let pending = fst (update (RefreshWorkspaceReview id) model)
        let _,token = pending.Workbench.Reviewing.Value
        let other = Directory.CreateDirectory(Path.Combine(harness.Workspace,"other")).FullName
        harness.Host.CreateSession("B",other) |> ignore
        let changed = fst (update Snapshot pending)
        let response = WorkspaceReviewed(id,token,harness.Host.ReviewWorkspace(id))
        let completed = fst (update response changed)
        let live = fst (update Snapshot completed)
        Assert.True((WorkbenchActions.currentReview live id).IsSome)
        let sending = fst (update Send { live with Composer.Text = "work" })
        do! waitFor (TimeSpan.FromSeconds 5.) (fun () -> (nonNull (harness.Host.FindSession id)).Turns.Length > 0)
        Assert.True((WorkbenchActions.currentReview sending id).IsNone)
        let stale = fst (update response changed)
        Assert.True(stale.Workbench.Review.IsNone)
    }

[<Fact>]
let credentialHintsDescribeStorageWithoutDisplayingTheValue () =
    let legacy = ProviderEditor.credentialHint null "plain-example"
    Assert.Contains("明文",legacy)
    Assert.DoesNotContain("plain-example",legacy)
    Assert.DoesNotContain("DPAPI",legacy)
    Assert.Contains("环境变量",ProviderEditor.credentialHint null "{env:TEST_EXAMPLE}")
    Assert.Contains("DPAPI",ProviderEditor.credentialHint "ref" null)

[<Fact>]
let providerEditorKeepsSecondDefaultAndCombinesReasoningChoices () =
    let path = Path.GetTempFileName()
    try
        File.WriteAllText(path, """{"providers":{"local":{"baseUrl":"http://localhost:1234/v1","model":"second","models":{"first":{},"second":{}}}}}""")
        Dispatcher.UIThread.Invoke(fun () ->
            let owner = Window()
            let mutable cleanup = ignore
            try
                let resolution = ProviderResolution((fun _ -> null), ProviderCatalog.Load(path), CatalogPath = path)
                let target = ProviderEditor.CustomProvider("local", None, None, Some resolution.Catalog.Providers["local"])
                let mutable saved = false
                let callbacks : ProviderEditor.FormCallbacks =
                    { OnBack = ignore; OnSaved = (fun _ -> saved <- true); OnSelectTarget = ignore; OnSwitchPreset = ignore }
                let form = ProviderEditor.buildFormView owner path resolution target false callbacks (fun dispose -> cleanup <- dispose)
                owner.Styles.Add(Avalonia.Themes.Fluent.FluentTheme())
                let anchor = Border()
                owner.Content <- anchor
                owner.Show()
                owner.UpdateLayout()
                Dispatcher.UIThread.RunJobs()
                let controls = form.GetLogicalDescendants() |> Seq.toList
                let combo = controls |> List.pick (function :? ComboBox as c when AutomationProperties.GetName c = "默认使用模型" -> Some c | _ -> None)
                Assert.Equal("second",string combo.SelectedItem)
                let btn = controls |> List.pick (function :? Button as b when AutomationProperties.GetName b = "思考等级" -> Some b | _ -> None)
                let flyout = Assert.IsType<Flyout>(btn.Flyout)
                flyout.ShowAt(anchor)
                let body = Assert.IsType<StackPanel>(flyout.Content)
                let select name =
                    let cb = body.GetLogicalDescendants() |> Seq.pick (function :? CheckBox as c when string c.Content = name -> Some c | _ -> None)
                    cb.IsChecked <- Nullable true
                select "low"
                select "high"
                let choices = body.GetLogicalDescendants() |> Seq.pick (function :? ComboBox as c -> Some c | _ -> None)
                Assert.Equal(3,choices.ItemCount)
                choices.SelectedIndex <- 1
                flyout.Hide()
                let save = controls |> List.pick (function :? Button as b when string b.Content = "保存" -> Some b | _ -> None)
                save.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
                Assert.True(saved)
                let config = ProviderCatalog.Load(path).Providers["local"]
                Assert.Equal("second", config.DefaultModel)
                let caps = config.Models["first"].Capabilities |> nonNull
                Assert.Equal<string list>(["low";"high"],caps.ThinkingLevels |> nonNull |> Seq.toList)
                Assert.Equal("low",caps.DefaultThinkingLevel)
            finally
                cleanup ()
                owner.Close())
    finally File.Delete path

[<Fact>]
let tripleSignsInHunksCountAndTruncatedTotalsAreQualified () =
    let patch = "--- a/x\n+++ b/x\n@@ -1 +1 @@\n--- value\n+++ value\n... (diff truncated)\n"
    let stats = DiffView.stats patch
    Assert.Equal(1, stats.Added)
    Assert.Equal(1, stats.Removed)
    Assert.Contains("截断", DiffView.formatStats stats)

[<Fact>]
let modelNameAloneDoesNotConfirmHostCatalogSource () =
    let file = Path.Combine(Path.GetTempPath(), "a", "providers.json")
    let other = Path.Combine(Path.GetTempPath(), "b", "providers.json")
    let host = Janus.Host.HostModels([|"demo/same"|], [||], null, CatalogPath = file)
    Assert.True(SettingsViewAdapter.hostUsesCatalog file host (Some "demo/same"))
    Assert.False(SettingsViewAdapter.hostUsesCatalog other host (Some "demo/same"))
    Assert.False(SettingsViewAdapter.hostUsesCatalog file host (Some "demo/absent"))

[<Fact>]
let moveAfterAutomaticWorkspaceSortUsesDisplayedNeighbors () =
    task {
        use harness = new Harness("janus-ordered-rail-", ScriptedTurnEngine())
        let model, _ = init harness.Host harness.Workspace
        let paths = [ for name in ["a"; "b"; "c"] -> Directory.CreateDirectory(Path.Combine(harness.Root, name)).FullName ]
        let keys = paths |> List.map (fun path -> SessionRail.workspaceKey path "coding")
        let rail = { model.RailUi.Rail with SavedWorkspaces = paths; WorkspaceOrder = [keys[2];keys[0];keys[1]]; WorkspaceSort = Some SessionRail.TitleAsc }
        let sorted = { model with RailUi.Rail = rail }
        let moved = fst (update (MoveWorkspace(keys[2],keys[1])) sorted)
        let groups = (ShellQueries.workspaceLayout moved []).Workspaces
        Assert.Equal<string list>([keys[0];keys[2];keys[1]],groups |> List.map _.Key)
    }
