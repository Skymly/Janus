module Janus.App.Tests.PhaseOneTests

open System
open Avalonia
open Avalonia.Automation
open Avalonia.Controls
open Avalonia.FuncUI.Types
open Avalonia.FuncUI.VirtualDom
open Avalonia.Headless
open Avalonia.Input
open Avalonia.Interactivity
open Avalonia.Layout
open Avalonia.LogicalTree
open Avalonia.Styling
open Avalonia.Themes.Fluent
open Avalonia.Threading
open Avalonia.VisualTree
open Xunit
open Janus.Ahp
open Janus.App
open Janus.App.Shell
open Janus.App.ShellModel
open Janus.App.Tests.WalkthroughHarness
open Janus.Runtime

let private onUiThread (action: unit -> 'T) : 'T =
    if Dispatcher.UIThread.CheckAccess() then action () else Dispatcher.UIThread.Invoke(Func<'T>(action))

let private makeSession id title workspace mode turns =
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
      Pinned = false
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

let private completedCommandTurn output =
    { Id = "turn-1"
      Status = Completed
      Error = None
      Origin = None
      Usage = None
      Items = [ CommandExecution("command-1", "dotnet test", CommandStatus.Completed, output) ] }

let private descendantsOfType<'T when 'T :> Control> (root: Control) =
    root.GetLogicalDescendants() |> Seq.choose (function :? 'T as control -> Some control | _ -> None) |> Seq.toList

[<Fact>]
let stringsLocalizeHostStatusesAndPreserveUnknownDiagnosticsAndIds () =
    Assert.Equal("对话已创建", Strings.hostStatus "Thread created.")
    Assert.Equal("已开始新一轮", Strings.hostStatus "Turn started.")
    Assert.Equal("已加入下一轮队列", Strings.hostStatus "Queued next turn.")
    Assert.Equal("对话标题已更新", Strings.hostStatus "Title updated.")
    Assert.Equal("未找到对话。", Strings.hostStatus "Thread not found.")
    Assert.Equal("当前已有正在进行的轮次。", Strings.hostStatus "A turn is already in progress.")
    Assert.Equal("模型“missing/model”不在 Host 目录中。", Strings.hostStatus "Model 'missing/model' is unavailable in the Host catalog.")
    Assert.Equal("provider timeout after 30s", Strings.hostStatus "provider timeout after 30s")
    Assert.Equal("删除对话", Strings.menuDeleteSession)
    Assert.Equal("删除", Strings.menuDelete)
    Assert.Equal("置顶", Strings.menuPinSession false)
    Assert.Equal("取消归档", Strings.menuArchiveSession true)
    Assert.Contains("Fork", Strings.menuForkLastTurn)
    Assert.Equal("追加", ComposerBar.label ComposerBar.Steer)
    Assert.Equal("新对话", Strings.displaySessionTitle "Thread")
    Assert.Equal("用户标题", Strings.displaySessionTitle "用户标题")

[<Fact>]
let feedbackStateTracksIdsExpiryPersistentFailuresAndDismissal () =
    let first = FeedbackState.publish FeedbackState.Success Strings.sessionCreated FeedbackState.empty
    let second = FeedbackState.publish FeedbackState.Success Strings.sessionCreated first
    let firstId = first.Last.Value.Id
    let secondId = second.Last.Value.Id
    Assert.NotEqual(firstId, secondId)
    Assert.Equal("对话已创建", second.Last.Value.Message)
    Assert.Equal(1, second.Visible.Length)

    let expired = FeedbackState.expire firstId second
    Assert.Equal<FeedbackState.FeedbackNotice list>(second.Visible, expired.Visible)
    let expiredLatest = FeedbackState.expire secondId expired
    Assert.Empty(expiredLatest.Visible)

    let warning = FeedbackState.publish FeedbackState.Warning Strings.settingsSaveFailed FeedbackState.empty
    Assert.False(warning.Last.Value.Persistent)
    let saveWarning = FeedbackState.publishPersistent FeedbackState.Warning Strings.settingsSaveFailed FeedbackState.empty
    Assert.True(saveWarning.Last.Value.Persistent)

    let failed = FeedbackState.publish FeedbackState.Error (Strings.copyFailed "host") second
    let error = failed.Visible |> List.find (fun notice -> notice.Tone = FeedbackState.Error)
    Assert.True(error.Persistent)
    let later = FeedbackState.publish FeedbackState.Info Strings.sessionCreated failed
    Assert.Contains(later.Visible, fun notice -> notice.Id = error.Id)
    let transient = FeedbackState.activeTransient later |> Option.get
    let withoutTransient = FeedbackState.expire transient.Id later
    Assert.Contains(withoutTransient.Visible, fun notice -> notice.Id = error.Id)
    Assert.DoesNotContain(withoutTransient.Visible, fun notice -> notice.Id = transient.Id)
    let dismissed = FeedbackState.dismiss error.Id withoutTransient
    Assert.DoesNotContain(dismissed.Visible, fun notice -> notice.Id = error.Id)

[<Fact>]
let shellSubscriptionsExpireOnlyTheActiveTransientNotice () =
    task {
        use harness = new Harness("janus-phase-one-subscriptions-", ScriptedTurnEngine())
        let initial, _ = init harness.Host harness.Workspace
        let created, _ = update NewSession initial
        let notice = FeedbackState.activeTransient created.Feedback |> Option.get
        let keys = Shell.subscriptions created |> List.map fst
        Assert.Contains([ "feedback"; string notice.Id ], keys)
        let expired, _ = update (ExpireFeedback notice.Id) created
        let expiredKeys = Shell.subscriptions expired |> List.map fst
        Assert.DoesNotContain(expiredKeys, fun key -> key.Length = 2 && key.Head = "feedback")
        let failed, _ = update (ClipboardWritten (Error "clipboard busy")) created
        let failedKeys = Shell.subscriptions failed |> List.map fst
        Assert.Contains([ "feedback"; string notice.Id ], failedKeys)
        let failedOnly, _ = update (ExpireFeedback notice.Id) failed
        let persistentKeys = Shell.subscriptions failedOnly |> List.map fst
        Assert.DoesNotContain(persistentKeys, fun key -> key.Length = 2 && key.Head = "feedback")
    }

[<Fact>]
let keyboardRoutingCoversPanesBottomAndOverlayPriority () =
    task {
        use harness = new Harness("janus-phase-one-keyboard-", ScriptedTurnEngine())
        let initial, _ = init harness.Host harness.Workspace
        Assert.Equal(Some ToggleRail, ShellKeyboard.route initial Key.B KeyModifiers.Control)
        Assert.Equal(Some ToggleWorkspace, ShellKeyboard.route initial Key.B (KeyModifiers.Control ||| KeyModifiers.Alt))
        Assert.Equal(Some ToggleBottom, ShellKeyboard.route initial Key.J KeyModifiers.Control)
        Assert.Equal(Some ToggleBottom, ShellKeyboard.route initial Key.Oem3 KeyModifiers.Control)
        Assert.Equal(Some ToggleCommandMenu, ShellKeyboard.route initial Key.K KeyModifiers.Control)
        let palette = { initial with Overlay.CommandMenuOpen = true }
        Assert.Equal(Some CloseCommandMenu, ShellKeyboard.route palette Key.Escape KeyModifiers.None)
        let settings = { palette with Overlay.SettingsOpen = true }
        Assert.Equal(Some CloseSettings, ShellKeyboard.route settings Key.Escape KeyModifiers.None)
        Assert.Equal(None, ShellKeyboard.route settings Key.K KeyModifiers.Control)
    }

[<Fact>]
let workspacePickerSearchesSelectsAndAdds () =
    onUiThread (fun () ->
        let mutable selected = ""
        let mutable added = false
        let popup = ComposerSelectors.workspaceFlyout [ "root/Alpha"; "root/Beta" ] "root/Alpha" (fun path -> selected <- path) (fun () -> added <- true)
        let body = Assert.IsType<StackPanel>(popup.Content)
        let search = descendantsOfType<TextBox> body |> List.exactlyOne
        let row name = descendantsOfType<Button> body |> List.find (fun b -> AutomationProperties.GetName b = name)
        search.Text <- "beTA"
        Dispatcher.UIThread.RunJobs()
        Assert.False((row "Alpha").IsVisible)
        Assert.True((row "Beta").IsVisible)
        (row "Beta").RaiseEvent(RoutedEventArgs(Button.ClickEvent))
        Assert.Equal("root/Beta", selected)
        (row "添加工作区…").RaiseEvent(RoutedEventArgs(Button.ClickEvent))
        Assert.True(added))

[<Fact>]
let titleStaysReadOnlyUntilRenameMenuIsInvoked () =
    task {
        use harness = new Harness("janus-title-menu-", ScriptedTurnEngine())
        let id = harness.Host.CreateSession("Alpha", harness.Workspace)
        let initial, _ = init harness.Host harness.Workspace
        let shortcut = ShellKeyboard.route initial Key.R (KeyModifiers.Control ||| KeyModifiers.Alt)
        let menu, _ = update (Option.get shortcut) initial
        Assert.True(menu.Overlay.CommandMenuOpen)
        Assert.Equal("rename-thread", (Assert.Single(CommandMenu.filtered menu.Overlay.CommandQuery)).Id)
        Assert.False(menu.RailUi.EditingTitle)
        Assert.True(menu.RailUi.RenamingId.IsNone)
        onUiThread (fun () ->
            let messages = ResizeArray<Msg>()
            let root = VirtualDom.create (view initial messages.Add)
            let title = descendantsOfType<TextBlock> root |> List.find (fun b -> AutomationProperties.GetName b = "对话标题")
            Assert.Equal("Alpha", title.Text)
            Assert.False(title.GetLogicalAncestors() |> Seq.exists (fun parent -> parent :? Button))
            let actions = descendantsOfType<Button> root |> List.find (fun b -> AutomationProperties.GetName b = "对话操作")
            let flyout = Assert.IsType<MenuFlyout>(actions.Flyout)
            let rename = flyout.Items |> Seq.choose (function :? MenuItem as m -> Some m | _ -> None)
                                      |> Seq.find (fun m -> string m.Header = Strings.menuRenameSession)
            rename.RaiseEvent(RoutedEventArgs(MenuItem.ClickEvent))
            let editing, _ = update (Assert.Single messages) initial
            let editor = VirtualDom.create (view editing messages.Add)
            let field = descendantsOfType<TextBox> editor |> List.find (fun b -> AutomationProperties.GetName b = "编辑对话标题")
            Assert.Equal("Alpha", field.Text)
            Assert.Equal("Alpha", (requireSession id harness.Host).Title))
    }

[<Fact>]
let integratedTitleBarReservesCaptionSpaceAndRoutesPaneButtonClicks () =
    task {
        use harness = new Harness("janus-title-bar-", ScriptedTurnEngine())
        harness.Host.CreateSession("Thread", "", "cowork") |> ignore
        onUiThread (fun () ->
            let window = MainWindow(harness.Host, harness.Workspace, harness.Root)
            try
                window.Styles.Add(FluentTheme())
                Theme.applyResourceValues window.Resources Theme.Dark
                DesignStyles.register window.Styles
                // Our headless test host has no global animation clock.
                let noTransitions = Style(fun x -> x.OfType<Button>())
                noTransitions.Setters.Add(Setter(Button.TransitionsProperty, Animation.Transitions()))
                window.Styles.Add(noTransitions)
                window.Show()
                window.UpdateLayout()
                let button name =
                    descendantsOfType<Button> window
                    |> List.find (fun b -> AutomationProperties.GetName b = name)
                // The headless platform has no managed caption overlay or global input manager.
                // Route both phases through the hit control, including the outer drag region.
                use pointer = new Pointer(1, PointerType.Mouse, true)
                let press point =
                    window.UpdateLayout()
                    window.MouseMove(point)
                    let hit = Assert.IsAssignableFrom<Control>(window.InputHitTest(point))
                    let down = PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed)
                    let args = PointerPressedEventArgs(hit, pointer, window, point, 0UL, down, KeyModifiers.None)
                    hit.RaiseEvent(args)
                    Assert.True(args.Handled)
                    hit
                let click name =
                    let target = button name
                    let center = target.TranslatePoint(Point(target.Bounds.Width / 2., target.Bounds.Height / 2.), window).Value
                    let hit = press center
                    Assert.True(target.IsPressed, name)
                    let up = PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased)
                    hit.RaiseEvent(PointerReleasedEventArgs(hit, pointer, window, center, 1UL, up, KeyModifiers.None, MouseButton.Left))
                    window.UpdateLayout()
                let checkCaptionSpace name =
                    if OperatingSystem.IsWindows() then
                        let target = button name
                        let edge = target.TranslatePoint(Point(target.Bounds.Width, 0.), window).Value.X
                        // Leave room for minimize, maximize and close plus the gap.
                        Assert.Equal(153., Theme.windowsCaptionInset)
                        Assert.True(window.Bounds.Width - edge >= 141., name)
                let location name = (button name).TranslatePoint(Point(), window).Value
                let workspace = location "选择工作区"
                let mode = location "工作模式"
                Assert.True(workspace.X < mode.X)
                Assert.True(abs (workspace.Y - mode.Y) < 2.)
                Assert.True(mode.Y < (location "审批策略").Y)
                checkCaptionSpace "工作台"
                // The gap just before the toggle is still draggable.
                let toggle = button "对话侧栏"
                press (toggle.TranslatePoint(Point(-4., toggle.Bounds.Height / 2.), window).Value) |> ignore
                Assert.True((button "新对话").IsEffectivelyVisible)
                click "对话侧栏"
                Assert.False((button "新对话").IsEffectivelyVisible)
                click "对话侧栏"
                Assert.True((button "新对话").IsEffectivelyVisible)
                click "工作台"
                Assert.True((button "收起工作台").IsEffectivelyVisible)
                checkCaptionSpace "收起工作台"
                click "收起工作台"
                Assert.False((button "收起工作台").IsEffectivelyVisible)
                window.Width <- window.MinWidth
                window.MouseMove(Point())
                window.UpdateLayout()
                Assert.False((button "新对话").IsEffectivelyVisible)
                click "对话侧栏"
                Assert.True((button "新对话").IsEffectivelyVisible)
                for name in [ "搜索对话"; "对话视图选项"; "添加工作区" ] do
                    let item = button name
                    Assert.True(item.IsEffectivelyVisible)
                    Assert.True(item.TranslatePoint(Point(), window).Value.Y > (button "提供商").TranslatePoint(Point(), window).Value.Y)
            finally
                window.Close())
    }

[<Fact>]
let composerMenuConsumesNavigationAndConfirmationBeforeSending () =
    task {
        use harness = new Harness("janus-composer-keys-", ScriptedTurnEngine())
        let id = harness.Host.CreateSession("输入测试", harness.Workspace)
        onUiThread (fun () ->
            let window = MainWindow(harness.Host, harness.Workspace, harness.Root)
            try
                window.Show()
                let root = Assert.IsType<Grid>(window.Content)
                let input = descendantsOfType<TextBox> root |> List.find (fun box -> AutomationProperties.GetName(box) = "输入消息")
                let typeText (text: string) =
                    input.Focus() |> ignore
                    input.Text <- text
                    input.CaretIndex <- text.Length
                    Dispatcher.UIThread.RunJobs()
                let press key =
                    let args = KeyEventArgs(RoutedEvent = InputElement.KeyDownEvent, Key = key)
                    input.RaiseEvent args
                    Assert.True(args.Handled, string key)
                    Dispatcher.UIThread.RunJobs()
                let hasButton label = descendantsOfType<Button> root |> List.exists (fun b -> AutomationProperties.GetName(b) = label)
                typeText "/"
                Assert.True(hasButton "执行命令 · /new")
                press Key.Down
                let active () = descendantsOfType<Button> root |> List.filter (fun b -> b.Classes.Contains("nav-row-active")) |> List.map (AutomationProperties.GetName >> string)
                Assert.Contains("执行命令 · /skill", active ())
                press Key.Tab
                Assert.True(hasButton "取消选择 Skill", sprintf "text=%A index=%i active=%A" input.Text input.CaretIndex (active ()))
                Assert.Equal("/skill ", input.Text)
                press Key.Escape
                Assert.False(hasButton "取消选择 Skill")
                Assert.Equal("/skill ", input.Text)
                for unmatched in [ "/zzzz"; "$unknown" ] do
                    typeText unmatched
                    press Key.Enter
                    Assert.Equal(unmatched, input.Text)
                    Assert.Empty((requireSession id harness.Host).Turns)
                    Assert.False(hasButton "关闭命令列表")
                    Assert.False(hasButton "取消选择 Skill")
                typeText "/files"
                input.CaretIndex <- 4
                Dispatcher.UIThread.RunJobs()
                press Key.Enter
                Assert.Equal("", input.Text)
                Assert.True(hasButton "收起工作台")
                Assert.Empty((requireSession id harness.Host).Turns)
            finally
                window.Close())
    }

[<Fact>]
let windowShortcutsFollowOverlayChangesAndSkipKeysHandledByChildren () =
    task {
        use harness = new Harness("janus-phase-one-window-keys-", ScriptedTurnEngine())
        onUiThread (fun () ->
            let window = MainWindow(harness.Host, harness.Workspace, harness.Root)
            let press (source: InputElement) key modifiers =
                let args = KeyEventArgs(RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers)
                source.RaiseEvent args
                args.Handled
            try
                window.Styles.Add(FluentTheme())
                window.Show()
                let root = Assert.IsType<Grid>(window.Content)
                Assert.True(press window Key.OemComma KeyModifiers.Control)
                Assert.False(press window Key.K KeyModifiers.Control)

                let back =
                    descendantsOfType<Button> root
                    |> List.find (fun button -> AutomationProperties.GetName(button) = "返回对话")
                back.KeyDown.Add(fun args -> args.Handled <- true)
                Assert.True(press back Key.Escape KeyModifiers.None)
                Assert.True(press window Key.Escape KeyModifiers.None)

                // Two dispatches from the same Ctrl+K would immediately close the palette.
                Assert.True(press root Key.K KeyModifiers.Control)
                Assert.True(press window Key.Escape KeyModifiers.None)
                Assert.False(press window Key.Escape KeyModifiers.None)
            finally
                window.Close())
    }

[<Fact>]
let settingsChromeKeepsSingleBackButtonInRailAndClearsTopRightCaptionControls () =
    task {
        use harness = new Harness("janus-phase-one-settings-chrome-", ScriptedTurnEngine())
        onUiThread (fun () ->
            let window = MainWindow(harness.Host, harness.Workspace, harness.Root)
            use pointer = new Pointer(2, PointerType.Mouse, true)
            let press point =
                window.UpdateLayout()
                window.MouseMove(point)
                let hit = Assert.IsAssignableFrom<Control>(window.InputHitTest(point))
                let down = PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed)
                let args = PointerPressedEventArgs(hit, pointer, window, point, 0UL, down, KeyModifiers.None)
                hit.RaiseEvent(args)
                args.Handled
            try
                window.Styles.Add(FluentTheme())
                window.Show()
                let root = Assert.IsType<Grid>(window.Content)
                let openSettings = KeyEventArgs(RoutedEvent = InputElement.KeyDownEvent, Key = Key.OemComma, KeyModifiers = KeyModifiers.Control)
                window.RaiseEvent openSettings
                Assert.True(openSettings.Handled)
                window.UpdateLayout()

                let backButtons =
                    descendantsOfType<Button> root
                    |> List.filter (fun button -> button.IsEffectivelyVisible && AutomationProperties.GetName(button) = "返回对话")
                let back = Assert.Single(backButtons)
                let backRight = back.TranslatePoint(Point(back.Bounds.Width, 0.), window).Value.X
                Assert.True(backRight < 260., sprintf "Expected single 返回对话 button in left rail, got right edge %f" backRight)

                if OperatingSystem.IsWindows() then
                    let topBandButtons =
                        descendantsOfType<Button> root
                        |> List.filter (fun button ->
                            button.IsEffectivelyVisible
                            && button.TranslatePoint(Point(0., 0.), window).Value.Y < Theme.headerHeight)
                    for button in topBandButtons do
                        let rightEdge = button.TranslatePoint(Point(button.Bounds.Width, 0.), window).Value.X
                        Assert.True(window.Bounds.Width - rightEdge >= 141.,
                            sprintf "Settings header button '%s' overlaps caption area (rightEdge=%f, width=%f)"
                                (AutomationProperties.GetName button) rightEdge window.Bounds.Width)

                // Both left and right Settings header bands are draggable.
                Assert.True(press (Point(60., 20.)))
                Assert.True(press (Point(window.Bounds.Width / 2., 20.)))
            finally
                window.Close())
    }

[<Fact>]
let providerUsageDialogUsesThemedFocusAndSubtleSecondaryActions () =
    onUiThread (fun () ->
        let owner = Window()
        try
            owner.Show()
            let options = ProviderUsageOptions(ProviderUsageKind.Custom, "https://example.com/usage")
            ProviderUsageView.showConfigDialog owner "Test" null options (fun () -> null, null) (fun _ -> Ok "")
            let dialog = Assert.Single(owner.OwnedWindows)
            let url =
                descendantsOfType<TextBox> dialog
                |> List.find (fun box -> AutomationProperties.GetName(box) = "用量接口地址")
            dialog.Styles.Add(FluentTheme())
            Theme.applyResourceValues dialog.Resources Theme.Dark
            DesignStyles.register url.Styles
            dialog.UpdateLayout()

            let dark = Theme.palette Theme.Dark
            Assert.Same(dark.BorderSubtle, url.BorderBrush)
            Assert.True(url.Focus())
            Assert.Same(dark.Accent, url.BorderBrush)
            Theme.applyResourceValues dialog.Resources Theme.Light
            Assert.Same((Theme.palette Theme.Light).Accent, url.BorderBrush)

            let buttons = descendantsOfType<Button> dialog
            let query = buttons |> List.find (fun button -> AutomationProperties.GetName(button) = "测试用量查询")
            let cancel = buttons |> List.find (fun button -> string button.Content = "取消")
            Assert.Contains("btn-subtle", query.Classes)
            Assert.Contains("btn-subtle", cancel.Classes)
        finally
            owner.Close())

[<Fact>]
let mountedShellPreservesNativeWorkspaceAndBrowserIdentityAcrossChromeChanges () =
    task {
        use harness = new Harness("janus-phase-one-identity-", ScriptedTurnEngine())
        let mutable model, _ = init harness.Host harness.Workspace
        model <- fst (update NewSession model)
        model <- fst (update (SelectWorkspaceTab Chrome.Browser) model)
        onUiThread (fun () ->
            let mutable currentView = view model ignore
            let root = VirtualDom.create currentView
            let host () = descendantsOfType<WorkspaceToolsPane.Host> root |> Seq.exactlyOne
            let browser () = descendantsOfType<WorkspaceToolsPane.BrowserPane> root |> Seq.exactlyOne
            let originalHost = host ()
            let originalBrowser = browser ()
            let updateTo nextModel =
                let nextView = view nextModel ignore
                VirtualDom.update (root, currentView, nextView)
                currentView <- nextView
                model <- nextModel
                Assert.True(Object.ReferenceEquals(originalHost, host ()))
                Assert.True(Object.ReferenceEquals(originalBrowser, browser ()))
            updateTo (fst (update (OpenSettings SettingsContract.General) model))
            updateTo (fst (update CloseSettings model))
            updateTo (fst (update ToggleTheme model))
            updateTo (fst (update ToggleTheme model))
            for tab in [ Chrome.Changes; Chrome.Plan; Chrome.Files; Chrome.Browser ] do
                updateTo (fst (update (SelectWorkspaceTab tab) model))
            updateTo (fst (update ToggleWorkspace model))
            updateTo (fst (update ToggleWorkspace model))
            updateTo (fst (update (WindowWidthChanged 520.) model)))
    }

[<Fact>]
let feedbackIsTopCenteredAndOnlyInterceptsInputWhileVisible () =
    onUiThread (fun () ->
        let render state = FeedbackView.view state (Theme.palette Theme.Dark) ignore
        let empty = render FeedbackState.empty
        let visible = render (FeedbackState.publish FeedbackState.Success Strings.copied FeedbackState.empty)
        let slot = VirtualDom.create empty
        Assert.False(slot.IsHitTestVisible)

        VirtualDom.update (slot, empty, visible)
        Assert.Equal(HorizontalAlignment.Center, slot.HorizontalAlignment)
        Assert.Equal(VerticalAlignment.Top, slot.VerticalAlignment)
        Assert.Equal(Thickness(12., 56., 12., 0.), slot.Margin)
        Assert.True(slot.IsHitTestVisible)

        VirtualDom.update (slot, visible, empty)
        Assert.False(slot.IsHitTestVisible))

[<Fact>]
let feedbackSlotStaysMountedWhenEmptyAndDoesNotReplaceCommandPalette () =
    task {
        use harness = new Harness("janus-phase-one-feedback-slot-", ScriptedTurnEngine())
        let model, _ = init harness.Host harness.Workspace
        onUiThread (fun () ->
            let render = createView ()
            let stableDispatch = fun (_: Msg) -> ()
            let initialView = render model stableDispatch
            let root = VirtualDom.create initialView
            let feedbackSlot () =
                descendantsOfType<StackPanel> root
                |> List.find (fun panel -> AutomationProperties.GetName(panel) = "反馈通知")
            let paletteInput () =
                descendantsOfType<TextBox> root
                |> List.find (fun box -> string box.PlaceholderText = "搜索命令或快捷键…")
            Assert.Empty(feedbackSlot().Children)

            let withPalette = fst (update ToggleCommandMenu model)
            let paletteView = render withPalette stableDispatch
            VirtualDom.update (root, initialView, paletteView)
            let originalInput = paletteInput ()
            let originalSlot = feedbackSlot ()

            let posted = fst (update (ClipboardWritten (Ok ())) withPalette)
            let postedView = render posted stableDispatch
            VirtualDom.update (root, paletteView, postedView)
            Assert.True(Object.ReferenceEquals(originalInput, paletteInput ()))
            Assert.True(Object.ReferenceEquals(originalSlot, feedbackSlot ()))
            Assert.Contains(descendantsOfType<TextBlock> (feedbackSlot ()), fun text -> text.Text = Strings.copied)

            let notice = FeedbackState.activeTransient posted.Feedback |> Option.get
            let expired = fst (update (ExpireFeedback notice.Id) posted)
            let expiredView = render expired stableDispatch
            VirtualDom.update (root, postedView, expiredView)
            Assert.True(Object.ReferenceEquals(originalInput, paletteInput ()))
            Assert.True(Object.ReferenceEquals(originalSlot, feedbackSlot ()))
            Assert.Empty(feedbackSlot().Children))
    }

[<Fact>]
let mountedStarterCardUsesThePromptForTheNewlySelectedMode () =
    task {
        use harness = new Harness("janus-phase-one-starter-mode-", ScriptedTurnEngine())
        let codingId = harness.Host.CreateSession("Coding", harness.Workspace)
        let coworkId = harness.Host.CreateSession("CoWork", "", "cowork")
        let initial, _ = init harness.Host harness.Workspace
        let coding = fst (update (SelectSession codingId) initial)
        let cowork = fst (update (SelectSession coworkId) coding)
        let palette = Theme.palette Theme.Dark
        onUiThread (fun () ->
            let messages = ResizeArray<Msg>()
            let thread model id = model.Client.Snapshot.TrySession id
            let firstView = ConversationView.emptyState coding palette messages.Add (thread coding codingId)
            let root = VirtualDom.create firstView
            let starterCard () =
                descendantsOfType<Button> root
                |> List.find (fun button -> button.Width = 196. && button.Height = 90.)
            let originalCard = starterCard ()
            let secondView = ConversationView.emptyState cowork palette messages.Add (thread cowork coworkId)
            VirtualDom.update (root, firstView, secondView)
            Assert.True(Object.ReferenceEquals(originalCard, starterCard ()))
            (starterCard()).RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            Assert.Equal<Msg list>([ ComposerChanged "梳理工作区资料的主题。" ], List.ofSeq messages))
    }

[<Fact>]
let createViewRereadsHostSnapshotWithoutRevisionChange () =
    task {
        use harness = new Harness("janus-phase-one-view-snapshot-", ScriptedTurnEngine())
        let threadId = harness.Host.CreateSession("Before rename", harness.Workspace)
        let model, _ = init harness.Host harness.Workspace
        onUiThread (fun () ->
            let render = createView ()
            let stableDispatch = fun (_: Msg) -> ()
            let firstView = render model stableDispatch
            let root = VirtualDom.create firstView
            let railButton title =
                descendantsOfType<Button> root
                |> List.tryFind (fun button -> AutomationProperties.GetName(button) = "对话 · " + title)
            Assert.True((railButton "Before rename").IsSome)
            let mutable error = null
            Assert.True(model.Client.SetSessionTitle(threadId, "After rename", &error), string error)
            let secondView = render model stableDispatch
            VirtualDom.update (root, firstView, secondView)
            Assert.True((railButton "Before rename").IsNone)
            Assert.True((railButton "After rename").IsSome)

            let renamedRow = (railButton "After rename").Value
            let composerOnly = fst (update (ComposerChanged "draft") model)
            let thirdView = render composerOnly stableDispatch
            VirtualDom.update (root, secondView, thirdView)
            Assert.True(Object.ReferenceEquals(renamedRow, (railButton "After rename").Value)))
    }

[<Fact>]
let mountedTraceCopyUsesTheLatestPayloadForTheSameEntry () =
    task {
        use harness = new Harness("janus-phase-one-trace-copy-", ScriptedTurnEngine())
        let initial, _ = init harness.Host harness.Workspace
        let model, _ = update (SelectCenterView Chrome.Trace) initial
        let thread output = makeSession "thread-1" "Trace" harness.Workspace "coding" [ completedCommandTurn output ]
        let firstSession = thread "first output"
        let secondSession = thread "second output"
        let palette = Theme.palette Theme.Dark
        onUiThread (fun () ->
            let messages = ResizeArray<Msg>()
            let firstView = TraceView.view model palette messages.Add (Some firstSession)
            let root = VirtualDom.create firstView
            let window = Window(Width=800., Height=500., RequestedThemeVariant=Styling.ThemeVariant.Dark)
            try
                window.Styles.Add(FluentTheme())
                Theme.applyResourceValues window.Resources Theme.Dark
                window.Content <- root
                window.Show()
                window.UpdateLayout()
                let copyButton () =
                    let controls = root.GetVisualDescendants() |> Seq.toList
                    controls
                    |> Seq.choose (function :? Button as b -> Some b | _ -> None)
                    |> Seq.find (fun button -> AutomationProperties.GetName(button) = "复制轨迹输出 · command-1")
                copyButton().RaiseEvent(RoutedEventArgs(Button.ClickEvent))
                Assert.Equal<Msg list>([ CopyText "dotnet test\nfirst output" ], List.ofSeq messages)
                messages.Clear()
                let secondView = TraceView.view model palette messages.Add (Some secondSession)
                VirtualDom.update (root, firstView, secondView)
                window.UpdateLayout()
                copyButton().RaiseEvent(RoutedEventArgs(Button.ClickEvent))
                Assert.Equal<Msg list>([ CopyText "dotnet test\nsecond output" ], List.ofSeq messages)
                messages.Clear()
                let command = String.replicate 16 "long command and arguments "
                let turn = {completedCommandTurn "" with Items=[CommandExecution("command-1",command,CommandStatus.Completed,"result")]}
                let updated = makeSession "thread-1" "Trace" harness.Workspace "coding" [turn]
                let thirdView = TraceView.view model palette messages.Add (Some updated)
                VirtualDom.update (root, secondView, thirdView)
                window.UpdateLayout()
                let title =
                    root.GetVisualDescendants()
                    |> Seq.pick (function :? SelectableTextBlock as tb when tb.Text=command -> Some tb | _ -> None)
                let copy = copyButton()
                let right = title.TranslatePoint(Point(title.Bounds.Width,0.),copy).Value.X
                Assert.True(right <= 0., sprintf "Command crosses copy button by %.1f px" right)
                Assert.True(title.Bounds.Height > title.FontSize * 2.)
                copy.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
                Assert.Equal<Msg list>([ CopyText (command+"\nresult") ], List.ofSeq messages)
            finally window.Close())
    }

[<Fact>]
let replyActionsFollowTheNewSessionEvenWhenTurnIdsMatch () =
    task {
        use harness = new Harness("janus-actions-", ScriptedTurnEngine())
        let model, _ = init harness.Host harness.Workspace
        let messages = ResizeArray<Msg>()
        let draw id =
            let turn = { completedCommandTurn "" with Items = [UserMessage("u","request"); AgentMessage("m",id)] }
            let thread = makeSession id "title" harness.Workspace "coding" [turn]
            ConversationView.renderTurnSection model Theme.darkPalette messages.Add thread (Conversation.section thread turn)
        onUiThread (fun () ->
            let first = draw "first"
            let root = VirtualDom.create first
            VirtualDom.update(root,first,draw "second")
            for name in ["复制回复"; "从此处 Fork"; "重试当前轮次"] do
                let action =
                    descendantsOfType<Button> root
                    |> List.find (fun b -> AutomationProperties.GetName(b) = name)
                Assert.Contains("reply-last", action.Classes)
                Assert.False(action.Content :? string)
                action.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            Assert.Equal<Msg list>([CopyText "second"; Fork("second","turn-1"); RetryTurn("second","turn-1")],List.ofSeq messages))
    }

[<Fact>]
let compactComposerReservesBodyAndApprovalsWithoutChangingThePreferredTerminalHeight () =
    onUiThread (fun () ->
        let chrome = {Chrome.defaults with BottomOpen=true; WindowHeight=560.; ConsoleHeight=300.}
        let compact = Chrome.effectiveConsoleHeight chrome
        Assert.InRange(compact,120.,130.)
        Assert.Equal(300.,Chrome.effectiveConsoleHeight {chrome with WindowHeight=900.})
        let stack = ComposerView.ComposerLayout(Spacing=4.)
        let extras = ScrollViewer(Content=Border(Height=650.))
        stack.Children.Add extras
        stack.Children.Add(Border(Height=140.))
        stack.Children.Add(Border(Height=28.))
        let available = 560. - compact - 72.
        stack.Measure(Size(520.,available))
        Assert.InRange(extras.MaxHeight,80.,100.)
        Assert.True(available - stack.DesiredSize.Height >= 90.)
        stack.Measure(Size(520.,600.))
        Assert.True(extras.MaxHeight > 200.))

[<Fact>]
let traceEntriesKeepTurnOrderFullPayloadAndTheFirstMatchingHeader () =
    let turns =
        [for n in 1..4 ->
            {completedCommandTurn "" with
                Id = string n
                Items = [for i in 1..80 do
                             yield Reasoning("r"+string i,"explanation")
                             yield CommandExecution("c"+string i,"build",CommandStatus.Completed,string (n * i))]}]
    let thread = makeSession "id" "long" "" "coding" turns
    let rows = TraceView.entries thread CommandTrace
    Assert.Equal(320,rows.Length)
    Assert.Equal(4,rows |> Array.filter _.Header.IsSome |> Array.length)
    Assert.Equal("1:c1",rows[0].Key)
    Assert.Equal("3:c1",rows[160].Key)
    Assert.Equal("4:c80",rows[319].Key)
    Assert.Equal(CommandExecution("c80","build",CommandStatus.Completed,"320"),rows[319].Item)
    Assert.Equal(640,(TraceView.entries thread AllTrace).Length)

[<Fact>]
let readingAnchorSurvivesReflowAppendsAndRollback () =
    onUiThread (fun () ->
        let rows = StackPanel()
        let first = Border(Height=120.)
        let anchor = Border(Height=130.)
        let last = Border(Height=300.)
        for row in [first;anchor;last] do rows.Children.Add row
        let scroll = ScrollViewer(Content=rows)
        let window = Window(Width=400.,Height=180.,RequestedThemeVariant=Styling.ThemeVariant.Dark)
        try
            window.Styles.Add(FluentTheme())
            window.Content <- scroll
            window.Show()
            window.UpdateLayout()
            let offsets () = rows.Children |> Seq.mapi (fun i c -> string i,c)
            scroll.Offset <- Vector(0.,144.)
            window.UpdateLayout()
            let position = ConversationViewport.capture scroll (offsets())
            Assert.Equal(Some "1",position.Anchor)
            Assert.False(position.Following)
            first.Height <- 190.
            window.UpdateLayout()
            ConversationViewport.restore scroll position (offsets())
            window.UpdateLayout()
            Assert.Equal(214.,scroll.Offset.Y)
            rows.Children.Remove anchor |> ignore
            window.UpdateLayout()
            ConversationViewport.restore scroll position Seq.empty
            Assert.Equal(144.,scroll.Offset.Y)
            last.Height <- 650.
            window.UpdateLayout()
            ConversationViewport.restore scroll {position with Following=true} (offsets())
            window.UpdateLayout()
            Assert.True((ConversationViewport.capture scroll (offsets())).Following)
        finally window.Close())

[<Fact>]
let streamingUpdatesKeepRealizedTraceContainersAndUseFreshCommandPayloads () =
    onUiThread (fun () ->
        let messages = ResizeArray<Msg>()
        let send msg = messages.Add msg
        let list = TraceView.TraceList()
        let window = Window(Width=900.,Height=500.)
        try
            window.Styles.Add(FluentTheme())
            Theme.applyResourceValues window.Resources Theme.Dark
            let apply n =
                let thread =
                    makeSession "id" "title" "" "coding"
                        [{completedCommandTurn "" with
                            Items = [ for i in 1..n -> CommandExecution(string i,"list",CommandStatus.Completed,string i)]}]
                let entries = TraceView.entries thread AllTrace
                let value : TraceView.Projection = { Palette=Theme.darkPalette; Dispatch=send; Records=entries }
                list.SetValue(TraceView.TraceList.EntriesProperty,Some value) |> ignore
                window.UpdateLayout()
            window.Content <- list
            apply 120
            window.Show()
            window.UpdateLayout()
            list.ScrollIntoView 50
            window.UpdateLayout()
            let middle = list.ContainerFromIndex 50
            Assert.NotNull(middle)
            Assert.InRange(list.GetRealizedContainers() |> Seq.length,1,30)
            apply 121
            Assert.Equal(121,list.Items.Count)
            Assert.Same(middle,list.ContainerFromIndex 50)
            let button =
                (nonNull middle).GetVisualDescendants()
                |> Seq.pick (function :? Button as b when AutomationProperties.GetName b = "复制轨迹输出 · 51" -> Some b | _ -> None)
            button.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            Assert.Equal<Msg list>([CopyText "list\n51"],List.ofSeq messages)
        finally window.Close())

[<Fact>]
let userMessageSupportsHitTestedSelectionContextMenuAndQuickCopy () =
    task {
        use harness = new Harness("janus-user-msg-sel-", ScriptedTurnEngine())
        let threadId = harness.Host.CreateSession("Sel", harness.Workspace)
        let model, _ = init harness.Host harness.Workspace
        let _ = update Send { model with SelectedSessionId = Some threadId; Composer.Text = "hello world selectable message" }
        do! waitFor (TimeSpan.FromSeconds 5.) (fun () -> (requireSession threadId harness.Host).Turns.Length = 1)
        onUiThread (fun () ->
            let window = MainWindow(harness.Host, harness.Workspace, harness.Root)
            try
                window.Styles.Add(FluentTheme())
                Theme.applyResourceValues window.Resources Theme.Dark
                DesignStyles.register window.Styles
                // Our headless test host has no global animation clock.
                let noTransitions = Style(fun x -> x.OfType<Button>())
                noTransitions.Setters.Add(Setter(Button.TransitionsProperty, Animation.Transitions()))
                window.Styles.Add(noTransitions)
                window.Show()
                window.UpdateLayout()
                Dispatcher.UIThread.RunJobs()
                let tb =
                    window.GetVisualDescendants()
                    |> Seq.pick (function :? SelectableTextBlock as s when s.Text = "hello world selectable message" -> Some s | _ -> None)
                tb.ApplyStyling() |> ignore

                let brushColor (brush: Media.IBrush | null) =
                    Assert.IsAssignableFrom<Media.ISolidColorBrush>(brush).Color
                let copyBtn =
                    descendantsOfType<Button> window
                    |> List.find (fun b -> AutomationProperties.GetName b = "复制消息")
                let container =
                    tb.GetLogicalAncestors()
                    |> Seq.pick (function :? StackPanel as sp when sp.Classes.Contains "user-message" -> Some sp | _ -> None)
                Assert.Contains("btn-icon", copyBtn.Classes)
                Assert.Contains("user-message-action", copyBtn.Classes)
                Assert.False(copyBtn.Content :? string)
                Assert.Equal(26., copyBtn.Height)
                Assert.Equal(26., copyBtn.MinWidth)
                Assert.Equal(0.52, copyBtn.Opacity)
                (container.Classes :> IPseudoClasses).Set(":pointerover", true)
                Assert.Equal(1., copyBtn.Opacity)
                (container.Classes :> IPseudoClasses).Set(":pointerover", false)
                Assert.Equal(0.52, copyBtn.Opacity)
                (container.Classes :> IPseudoClasses).Set(":focus-within", true)
                Assert.Equal(1., copyBtn.Opacity)
                (container.Classes :> IPseudoClasses).Set(":focus-within", false)
                Assert.Equal(0.52, copyBtn.Opacity)

                // Transparent background ensures full padded bubble bounds are hit-testable, not just glyph boxes.
                Assert.Same(Media.Brushes.Transparent, tb.Background)
                Assert.Equal(Thickness(14., 10.), tb.Padding)
                Assert.True(tb.Focusable)
                Assert.Equal(Cursor.Parse("IBeam").ToString(), (nonNull tb.Cursor).ToString())
                let darkAccent = (Theme.palette Theme.Dark).Accent.Color
                let expectedDarkSel = Media.Color.FromArgb(102uy, darkAccent.R, darkAccent.G, darkAccent.B)
                Assert.Equal(expectedDarkSel, brushColor tb.SelectionBrush)
                Assert.Equal((Theme.palette Theme.Dark).TextPrimary.Color, brushColor tb.SelectionForegroundBrush)

                let border = Assert.IsType<Border>(tb.Parent)
                let origin = tb.TranslatePoint(Point(0., 0.), window).Value
                let padPt = Point(origin.X + 8., origin.Y + tb.Bounds.Height / 2.)
                window.MouseMove(padPt)
                Assert.Same(tb, window.InputHitTest(padPt))
                Assert.Same(tb, border.InputHitTest(Point(8., border.Bounds.Height / 2.)))

                // Theme updates dynamically update selection highlight brush.
                Theme.applyResourceValues window.Resources Theme.Light
                let lightAccent = (Theme.palette Theme.Light).Accent.Color
                let expectedLightSel = Media.Color.FromArgb(76uy, lightAccent.R, lightAccent.G, lightAccent.B)
                Assert.Equal(expectedLightSel, brushColor tb.SelectionBrush)
                Assert.Equal((Theme.palette Theme.Light).TextPrimary.Color, brushColor tb.SelectionForegroundBrush)

                // Verify Chinese context menu has Copy (disabled when no selection) and Select All.
                let flyout = Assert.IsType<MenuFlyout>(tb.ContextFlyout)
                let items = flyout.Items |> Seq.cast<MenuItem> |> Seq.toList
                Assert.Equal<string list>([ "复制"; "全选" ], items |> List.map (fun mi -> string mi.Header))
                flyout.ShowAt(tb)
                try
                    Assert.False(items[0].IsEnabled)
                    Assert.True(items[1].IsEnabled)
                    items[1].RaiseEvent(RoutedEventArgs(MenuItem.ClickEvent))
                    Assert.Equal("hello world selectable message", tb.SelectedText)
                    Assert.True(tb.CanCopy)
                finally
                    flyout.Hide()
                flyout.ShowAt(tb)
                try
                    Assert.True(items[0].IsEnabled)
                finally
                    flyout.Hide()

                // Pointer drag inside the SelectableTextBlock selects text and keeps focus.
                tb.ClearSelection()
                let startPt = Point(origin.X + 4., origin.Y + tb.Bounds.Height / 2.)
                let endPt = Point(origin.X + tb.Bounds.Width - 4., origin.Y + tb.Bounds.Height / 2.)
                window.MouseMove(startPt)
                let hitStart = Assert.IsAssignableFrom<Control>(window.InputHitTest(startPt))
                Assert.Same(tb, hitStart)
                use pointer = new Pointer(1, PointerType.Mouse, true)
                let down = PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed)
                hitStart.RaiseEvent(PointerPressedEventArgs(hitStart, pointer, window, startPt, 0UL, down, KeyModifiers.None, 1))
                window.MouseMove(endPt)
                let move = PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other)
                hitStart.RaiseEvent(PointerEventArgs(InputElement.PointerMovedEvent, hitStart, pointer, window, endPt, 1UL, move, KeyModifiers.None))
                let up = PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased)
                hitStart.RaiseEvent(PointerReleasedEventArgs(hitStart, pointer, window, endPt, 2UL, up, KeyModifiers.None, MouseButton.Left))
                Assert.True(tb.IsFocused)
                Assert.Equal("hello world selectable message", tb.SelectedText)
                Assert.True(tb.CanCopy)

                // Quick copy button sits directly below the user message bubble.
                Assert.True(copyBtn.TranslatePoint(Point(), window).Value.Y >= border.TranslatePoint(Point(0., border.Bounds.Height), window).Value.Y)
            finally
                window.Close())

        // Verify quick copy button closure updates when replacing the turn text with the same turn/item IDs.
        let messages = ResizeArray<Msg>()
        let draw text =
            let turn = { completedCommandTurn "" with Items = [ UserMessage("u", text); AgentMessage("m", "reply") ] }
            let thread = makeSession "t" "title" harness.Workspace "coding" [ turn ]
            ConversationView.renderTurnSection model Theme.darkPalette messages.Add thread (Conversation.section thread turn)
        onUiThread (fun () ->
            let first = draw "first prompt"
            let root = VirtualDom.create first
            VirtualDom.update (root, first, draw "second prompt")
            let btn =
                descendantsOfType<Button> root
                |> List.find (fun b -> AutomationProperties.GetName b = "复制消息")
            btn.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            Assert.Equal<Msg list>([ CopyText "second prompt" ], List.ofSeq messages))
    }
