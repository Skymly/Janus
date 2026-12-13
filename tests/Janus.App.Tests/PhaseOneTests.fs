module Janus.App.Tests.PhaseOneTests

open System
open Avalonia
open Avalonia.Automation
open Avalonia.Controls
open Avalonia.FuncUI.Types
open Avalonia.FuncUI.VirtualDom
open Avalonia.Input
open Avalonia.Interactivity
open Avalonia.Layout
open Avalonia.LogicalTree
open Avalonia.Themes.Fluent
open Avalonia.Threading
open Xunit
open Janus.Ahp
open Janus.App
open Janus.App.Shell
open Janus.App.ShellModel
open Janus.App.Tests.WalkthroughHarness
open Janus.Runtime

let private onUiThread (action: unit -> 'T) : 'T =
    if Dispatcher.UIThread.CheckAccess() then action () else Dispatcher.UIThread.Invoke(Func<'T>(action))

let private makeThread id title workspace mode turns =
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
      McpBindings = []
      ForgottenKinds = [] }

let private completedCommandTurn output =
    { Id = "turn-1"
      Status = Completed
      Error = None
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
    Assert.Equal("删除对话", Strings.menuDeleteThread)
    Assert.Equal("删除", Strings.menuDelete)
    Assert.Equal("置顶", Strings.menuPinThread false)
    Assert.Equal("取消归档", Strings.menuArchiveThread true)
    Assert.Contains("Fork", Strings.menuForkLastTurn)
    Assert.Equal("追加", ComposerBar.label ComposerBar.Steer)
    Assert.Equal("新对话", Strings.displayThreadTitle "Thread")
    Assert.Equal("用户标题", Strings.displayThreadTitle "用户标题")

[<Fact>]
let feedbackStateTracksIdsExpiryPersistentFailuresAndDismissal () =
    let first = FeedbackState.publish FeedbackState.Success Strings.threadCreated FeedbackState.empty
    let second = FeedbackState.publish FeedbackState.Success Strings.threadCreated first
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
    let later = FeedbackState.publish FeedbackState.Info Strings.threadCreated failed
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
        let created, _ = update NewThread initial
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
let windowShortcutsFollowOverlayChangesAndSkipKeysHandledByChildren () =
    task {
        use harness = new Harness("janus-phase-one-window-keys-", ScriptedTurnEngine())
        onUiThread (fun () ->
            let window = MainWindow(harness.Host, harness.Workspace)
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
        model <- fst (update NewThread model)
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
        let codingId = harness.Host.CreateThread("Coding", harness.Workspace)
        let coworkId = harness.Host.CreateThread("CoWork", "", "cowork")
        let initial, _ = init harness.Host harness.Workspace
        let coding = fst (update (SelectThread codingId) initial)
        let cowork = fst (update (SelectThread coworkId) coding)
        let palette = Theme.palette Theme.Dark
        onUiThread (fun () ->
            let messages = ResizeArray<Msg>()
            let thread model id = model.Client.Snapshot.TryThread id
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
        let threadId = harness.Host.CreateThread("Before rename", harness.Workspace)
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
            Assert.True(model.Client.SetThreadTitle(threadId, "After rename", &error), string error)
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
        let thread output = makeThread "thread-1" "Trace" harness.Workspace "coding" [ completedCommandTurn output ]
        let firstThread = thread "first output"
        let secondThread = thread "second output"
        let palette = Theme.palette Theme.Dark
        onUiThread (fun () ->
            let messages = ResizeArray<Msg>()
            let firstView = TraceView.view model palette messages.Add (Some firstThread)
            let root = VirtualDom.create firstView
            let copyButton () =
                descendantsOfType<Button> root
                |> Seq.find (fun button -> AutomationProperties.GetName(button) = "复制轨迹输出 · command-1")
            copyButton().RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            Assert.Equal<Msg list>([ CopyText "dotnet test\nfirst output" ], List.ofSeq messages)
            messages.Clear()
            let secondView = TraceView.view model palette messages.Add (Some secondThread)
            VirtualDom.update (root, firstView, secondView)
            copyButton().RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            Assert.Equal<Msg list>([ CopyText "dotnet test\nsecond output" ], List.ofSeq messages))
    }
