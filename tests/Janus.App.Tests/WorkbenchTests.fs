module Janus.App.Tests.WorkbenchTests

open Avalonia.Automation
open Avalonia.Controls
open Avalonia.FuncUI.VirtualDom
open Avalonia.LogicalTree
open Avalonia.Threading
open Janus.App
open Janus.App.ShellModel
open Xunit

[<Fact>]
let markdownKeepsTaskStateIndentationAndInlineMarkup () =
    let blocks = MarkdownView.parseBlocks "- [x] done\n  1. ~~old~~\n  - [ ] new"
    match blocks with
    | [ MarkdownView.ListItems [ a; b; c ] ] ->
        Assert.Equal(MarkdownView.Task true, a.Marker)
        Assert.Equal(2, b.Indent)
        Assert.Equal(MarkdownView.Number 1, b.Marker)
        Assert.Equal<MarkdownView.InlineSpan list>([ MarkdownView.Strike "old" ], b.Content)
        Assert.Equal(MarkdownView.Task false, c.Marker)
    | _ -> failwithf "Unexpected list %A" blocks

[<Fact>]
let markdownTablesNeedAMatchingDelimiterAndRespectCodeFences () =
    let source = "| A | B |\n| :--- | ---: |\n| one | two\\|three |"
    match MarkdownView.parseBlocks source with
    | [ MarkdownView.Table(headers, [ row ]) ] ->
        Assert.Equal(2, headers.Length)
        Assert.Equal<MarkdownView.InlineSpan list>([ MarkdownView.Text "two|three" ], row[1])
    | other -> failwithf "Unexpected table %A" other
    Assert.True(match MarkdownView.parseBlocks "a|b\n---|---|---" with [ MarkdownView.Paragraph _ ] -> true | _ -> false)
    Assert.True(match MarkdownView.parseBlocks ("```\n" + source) with [ MarkdownView.CodeBlock _ ] -> true | _ -> false)

[<Theory>]
[<InlineData("https://example.org/abc", true)>]
[<InlineData("http://localhost:8080", true)>]
[<InlineData("file:///C:/tmp", false)>]
[<InlineData("javascript:void(0)", false)>]
[<InlineData("/relative", false)>]
let markdownOnlyActivatesAbsoluteWebLinks url allowed =
    Assert.Equal(allowed, (MarkdownView.safeLink url).IsSome)

[<Fact>]
let bothThemesRenderRichMarkdownAndDirectWorkspaceTabs () =
    Dispatcher.UIThread.Invoke(fun () ->
        for mode in [ Theme.Dark; Theme.Light ] do
            let p = Theme.palette mode
            let content = MarkdownView.render p ignore "~~old~~ and `code`\n\n| A | B |\n| --- | --- |\n| 1 | 2 |\n- [x] Done"
            let tree = VirtualDom.create content
            Assert.Contains(tree.GetLogicalDescendants(), fun control -> control :? CheckBox)
            let mutable selected = Chrome.Files
            let context : WorkspaceToolsPane.Context = { Workspaces = Map.ofList [ "", "." ]; CurrentId = ""; FileRequest = None; Tool = None }
            let panel = WorkspacePanel.view p Chrome.Plan context true 0 (fun tab -> selected <- tab) ignore (fun () -> [])
            let root = VirtualDom.create panel
            let tabButton label =
                root.GetLogicalDescendants()
                |> Seq.choose (function :? Button as b when AutomationProperties.GetName(b) = label -> Some b | _ -> None)
                |> Seq.tryExactlyOne
            let names = [ "切换到变更"; "切换到文件"; "切换到计划"; "切换到浏览器" ]
            let actualTabNames =
                root.GetLogicalDescendants()
                |> Seq.choose (function :? Button as button -> Option.ofObj (AutomationProperties.GetName button) | _ -> None)
                |> Seq.filter (fun name -> name.StartsWith("切换到"))
                |> List.ofSeq
            Assert.Equal<string list>(names |> List.sort, actualTabNames |> List.sort)
            for name in names do Assert.True((tabButton name).IsSome, name)
            (tabButton "切换到文件").Value.RaiseEvent(Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent))
            Assert.Equal(Chrome.Files, selected))

[<Fact>]
let viewportAndConsoleRespectReadingSpace () =
    Assert.True(ConversationViewport.nearBottom 1000. 400. 590.)
    Assert.False(ConversationViewport.nearBottom 1000. 400. 380.)
    Assert.Equal(120., Chrome.consoleHeight 800. -10.)
    Assert.Equal(252., Chrome.consoleHeight 560. 999.)
    Assert.Equal(420., Chrome.consoleHeight 1200. 999.)

[<Fact>]
let feedbackNoticesAndCommandSearchUseVisibleSemantics () =
    let published = FeedbackState.publish FeedbackState.Success Strings.settingsApplied FeedbackState.empty
    Assert.Equal(FeedbackState.Success, published.Last.Value.Tone)
    Assert.Equal(Strings.settingsApplied, published.Last.Value.Message)
    let warning = FeedbackState.publishPersistent FeedbackState.Warning Strings.settingsSaveFailed FeedbackState.empty
    Assert.True(warning.Last.Value.Persistent)
    Assert.Contains(CommandMenu.filtered "终端", fun item -> item.Id = "toggle-bottom")
    Assert.Contains(CommandMenu.filtered "轨迹", fun item -> item.Id = "open-trace")
    Assert.Contains(CommandMenu.filtered "工作台", fun item -> item.Id = "toggle-workspace")

[<Fact>]
let compactChromeLeavesTheComposerAFullWidthSurface () =
    task {
        use harness = new WalkthroughHarness.Harness("janus-narrow-", Janus.Runtime.ScriptedTurnEngine())
        let initial, _ = Shell.init harness.Host harness.Workspace
        let apply msg state = Shell.update msg state |> fst
        let narrow = initial |> apply (WindowWidthChanged 540.)
        Assert.True(Chrome.compactWorkspace narrow.Chrome.WindowWidth)
        Assert.False(narrow.Chrome.CompactRailOpen)
        let search = narrow |> apply ToggleSearch
        Assert.True(search.Chrome.CompactRailOpen && search.RailUi.SearchOpen)
        let commandSearch = narrow |> apply (RunCommand "filter-threads")
        Assert.True(commandSearch.RailUi.SearchOpen && commandSearch.Chrome.CompactRailOpen)
        let panel = search |> apply (SelectWorkspaceTab Chrome.Files)
        Assert.False(panel.Chrome.CompactRailOpen)
        Assert.True(panel.Chrome.WorkspaceOpen)
        let wide = panel |> apply (WindowWidthChanged 1440.)
        let railWidth, panelWidth = Chrome.visibleWidths wide.Chrome.WindowWidth wide.Chrome
        Assert.True(railWidth >= Chrome.minRailWidth && panelWidth >= Chrome.minWorkspaceWidth)
        Assert.True(wide.Chrome.WindowWidth - railWidth - panelWidth - 6. >= Chrome.minConversationWidth)
    }
