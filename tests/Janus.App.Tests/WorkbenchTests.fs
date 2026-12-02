module Janus.App.Tests.WorkbenchTests

open Avalonia.Controls
open Avalonia.FuncUI.VirtualDom
open Avalonia.LogicalTree
open Avalonia.Threading
open Janus.App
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
            let mutable selected = Chrome.Home
            let context : WorkspaceToolsPane.Context = { Workspaces = Map.ofList [ "", "." ]; CurrentId = ""; Tool = None }
            let panel = WorkspacePanel.view p Chrome.Plan context true 0 (fun tab -> selected <- tab) ignore (fun () -> [])
            let root = VirtualDom.create panel
            let tabs = root.GetLogicalDescendants() |> Seq.choose (function :? Button as b when b.Classes.Contains("tabButton") -> Some b | _ -> None) |> Seq.toList
            Assert.Equal(6, tabs.Length)
            tabs[2].RaiseEvent(Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent))
            Assert.Equal(Chrome.Files, selected))

[<Fact>]
let viewportAndConsoleRespectReadingSpace () =
    Assert.True(ConversationViewport.nearBottom 1000. 400. 590.)
    Assert.False(ConversationViewport.nearBottom 1000. 400. 380.)
    Assert.Equal(100., Chrome.consoleHeight 800. -10.)
    Assert.Equal(252., Chrome.consoleHeight 560. 999.)
    Assert.Equal(400., Chrome.consoleHeight 1200. 999.)

[<Fact>]
let settingsNoticesAndCommandSearchUseVisibleSemantics () =
    Assert.Equal(Some SettingsPage.Success, SettingsPage.noticeTone "设置已应用")
    Assert.Equal(Some SettingsPage.Warning, SettingsPage.noticeTone "设置已应用，但保存失败")
    Assert.Equal(None, SettingsPage.noticeTone "Ready")
    Assert.Contains(CommandMenu.filtered "控制台", fun item -> item.Id = "toggle-bottom")

[<Fact>]
let compactChromeLeavesTheComposerAFullWidthSurface () =
    task {
        use harness = new WalkthroughHarness.Harness("janus-narrow-", Janus.Runtime.ScriptedTurnEngine())
        let initial, _ = Shell.init harness.Host harness.Workspace
        let apply msg state = Shell.update msg state |> fst
        let narrow = initial |> apply (Shell.WindowWidthChanged 540.)
        Assert.True(Chrome.compactWorkspace narrow.WindowWidth)
        Assert.False(narrow.CompactRailOpen)
        let search = narrow |> apply Shell.ToggleSearch
        Assert.True(search.CompactRailOpen && search.SearchOpen)
        let commandSearch = narrow |> apply (Shell.RunCommand "filter-threads")
        Assert.True(commandSearch.SearchOpen && commandSearch.CompactRailOpen)
        let panel = search |> apply (Shell.SelectWorkspaceTab Chrome.Files)
        Assert.False(panel.CompactRailOpen)
        Assert.True(panel.Chrome.WorkspaceOpen)
        let wide = panel |> apply (Shell.WindowWidthChanged 1440.)
        let railWidth, panelWidth = Chrome.visibleWidths wide.WindowWidth wide.Chrome
        Assert.True(railWidth >= Chrome.minRailWidth && panelWidth >= Chrome.minWorkspaceWidth)
        Assert.True(wide.WindowWidth - railWidth - panelWidth - 6. >= Chrome.minConversationWidth)
    }
