module Janus.App.Shell

open System
open Avalonia.Controls
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Input
open Avalonia.Threading
open Elmish
open Janus.Ahp
open Janus.App.Design.Controls
open Janus.App.ShellModel
open Janus.App.ShellServices
open Janus.App.ShellLayout
open Janus.App.ConversationView
open Janus.App.ComposerView
open Janus.App.SidebarView
open Janus.App.WorkbenchView
open Janus.App.TitleBarView
open Janus.App.ConsoleView
open Janus.App.SettingsViewAdapter

let windowTitle = "Janus"

let private memoLastView<'Snapshot, 'Dispatch, 'Key when 'Snapshot : not struct and 'Dispatch : not struct and 'Key : equality> () =
    let mutable previous: ('Snapshot * 'Dispatch * 'Key * IView) option = None
    fun snapshot dispatch key render ->
        match previous with
        | Some (oldSnapshot, oldDispatch, oldKey, value)
            when obj.ReferenceEquals(oldSnapshot, snapshot)
                 && obj.ReferenceEquals(oldDispatch, dispatch)
                 && oldKey = key -> value
        | _ ->
            let value = render ()
            previous <- Some(snapshot, dispatch, key, value)
            value

let initWithSettings = ShellInit.initWithSettings
let initWithRailState = ShellInit.initWithRailState
let init = ShellInit.init

let update = ShellUpdate.update

let createView () =
    let memoConversation = memoLastView<Session, (Msg -> unit), _>()
    let memoRail = memoLastView<Session, (Msg -> unit), _>()
    fun (model: Model) dispatch ->
        let p = Theme.palette model.Preferences.ThemeMode
        let session = model.Client.Snapshot
        let selected =
            model.SelectedThreadId
            |> Option.bind session.TryThread
        let activeClockTick =
            selected
            |> Option.bind (fun t -> t.ActiveTurn)
            |> Option.map (fun _ -> model.RailUi.NowUtcMs)
        let conversationKey =
            (model.Chrome.CenterView, model.Timeline, model.SelectedThreadId, model.Workspace,
             model.Preferences.Mode, model.Preferences.ThemeMode, model.Preferences.EnterToSend, activeClockTick)
        let railKey =
            (model.RailUi, model.Chrome.CompactRailOpen, model.Chrome.RailWidth, model.SelectedThreadId,
             model.Workspace, model.Preferences.Mode, model.Preferences.ThemeMode)
        let conversation =
            memoConversation session dispatch conversationKey (fun () ->
                match model.Chrome.CenterView with
                | Chrome.Dialog -> ConversationView.conversation model p dispatch selected
                | Chrome.Trace -> TraceView.view model p dispatch selected)
        let pendingOverlay = ConversationView.pendingOverlay model p dispatch selected
        let composer = ComposerView.composer model p dispatch selected pendingOverlay
        let rail =
            memoRail session dispatch railKey (fun () ->
                SidebarView.rail model p dispatch session)
        let changeCount =
            selected |> Option.map (fun thread -> Inspector.distinctFileCount session thread.Id) |> Option.defaultValue 0
        let inspector = WorkbenchView.view model p dispatch session selected changeCount
        let header = TitleBarView.view model p dispatch selected changeCount
        let bottomSlot = ConsoleView.bottomSlot model p dispatch selected

        let center =
            DockPanel.create [
                DockPanel.children [
                    header
                    composer
                    conversation
                ]
            ]

        let chromeGrid =
            // Retain all three columns' controls so collapsing a pane doesn't recreate a PTY or WebView.
            let railWidth, panelWidth = Chrome.visibleWidths model.Chrome.WindowWidth model.Chrome
            let singleRail = model.Chrome.CompactRailOpen && Chrome.compactRail model.Chrome.WindowWidth
            let singleWorkspace = model.Chrome.WorkspaceOpen && Chrome.compactWorkspace model.Chrome.WindowWidth
            let railVisible = singleRail || railWidth > 0.
            let defs =
                if singleRail then "*,0,0,0,0"
                elif singleWorkspace then "0,0,0,0,*"
                else sprintf "%d,%d,*,%d,%d" (int railWidth) (if railVisible then 3 else 0) (if panelWidth > 0. then 3 else 0) (int panelWidth)
            Grid.create [
                Grid.columnDefinitions defs
                Grid.onSizeChanged (fun e -> if e.NewSize.Width > 0. then dispatch (WindowWidthChanged e.NewSize.Width))
                Grid.children [
                    Border.create [ Grid.column 0; Border.isVisible railVisible; Border.child rail ]
                    paneSplitter 1 0 Chrome.minRailWidth (SetRailWidth >> dispatch)
                    |> View.withAttrs [ Border.isVisible (railVisible && not singleRail) ]
                    Border.create [ Grid.column 2; Border.isVisible (not singleRail && not singleWorkspace); Border.child center ]
                    paneSplitter 3 4 Chrome.minWorkspaceWidth (SetWorkspaceWidth >> dispatch)
                    |> View.withAttrs [ Border.isVisible (model.Chrome.WorkspaceOpen && not singleWorkspace) ]
                    Border.create [ Grid.column 4; Border.isVisible model.Chrome.WorkspaceOpen; Border.child inspector ]
                ]
            ]

        let shell =
            DockPanel.create [
                DockPanel.background p.Background
                DockPanel.onSizeChanged (fun e ->
                    if e.NewSize.Height > 0. && e.PreviousSize.Height <> e.NewSize.Height then dispatch (ConsoleSpaceChanged e.NewSize.Height))
                DockPanel.fontFamily Theme.ui
                DockPanel.focusable true
                DockPanel.children [
                    Grid.create [
                        Grid.children [
                            DockPanel.create [
                                DockPanel.isVisible (not model.Overlay.SettingsOpen)
                                DockPanel.children [ bottomSlot |> iview; chromeGrid |> iview ]
                            ]
                            if model.Overlay.SettingsOpen then
                                SettingsPage.view (SettingsViewAdapter.state model) p (SettingsViewAdapter.dispatchAction dispatch) (SettingsViewAdapter.refreshAndCheckProviderModel model dispatch)
                        ]
                    ]
                ]
            ]

        Grid.create [
            Grid.focusable true
            Grid.onKeyDown (ShellKeyboard.handleKeyDown model dispatch,
                SubPatchOptions.OnChangeOf (model.Overlay.SettingsOpen, model.Overlay.CommandMenuOpen, model.SelectedThreadId))
            Grid.children [
                shell |> iview
                FeedbackView.view model.Feedback p dispatch
                if model.Overlay.CommandMenuOpen then
                    CommandPalette.view p model.Overlay.CommandQuery model.Overlay.CommandSelectedIndex (focusOnLoad false)
                        (CommandQueryChanged >> dispatch) (MoveCommandSelection >> dispatch)
                        (fun () -> dispatch CloseCommandMenu) (RunCommand >> dispatch) |> iview
            ]
        ]

let view model dispatch = (createView ()) model dispatch

let subscriptions (model: Model) : Sub<Msg> =
    let snapshotSub dispatch =
        let handler =
            EventHandler(fun _ _ -> Dispatcher.UIThread.Post(fun () -> dispatch Snapshot))
        model.Client.SnapshotChanged.AddHandler handler
        let onModel = EventHandler<Janus.Ahp.Action>(fun _ action ->
            match action with
            | ThreadModelSet _ -> Dispatcher.UIThread.Post(fun () -> dispatch RefreshModelCatalog)
            | _ -> ())
        model.Client.ActionApplied.AddHandler onModel
        { new IDisposable with
            member _.Dispose() =
                model.Client.SnapshotChanged.RemoveHandler handler
                model.Client.ActionApplied.RemoveHandler onModel }

    let clockSub dispatch =
        let timer = DispatcherTimer(Interval = TimeSpan.FromSeconds 30.)
        let handler = EventHandler(fun _ _ -> dispatch (TickClock (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())))
        timer.Tick.AddHandler handler
        timer.Start()
        { new IDisposable with
            member _.Dispose() =
                timer.Stop()
                timer.Tick.RemoveHandler handler }

    let activePulseSub dispatch =
        let timer = DispatcherTimer(Interval = TimeSpan.FromSeconds 1.)
        let handler = EventHandler(fun _ _ -> dispatch (TickClock (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())))
        timer.Tick.AddHandler handler
        timer.Start()
        { new IDisposable with
            member _.Dispose() =
                timer.Stop()
                timer.Tick.RemoveHandler handler }

    let hasActiveSelectedTurn =
        model.SelectedThreadId
        |> Option.bind model.Client.Snapshot.TryThread
        |> Option.map (fun thread ->
            thread.ActiveTurn.IsSome
            || (Inspector.subagents model.Client.Snapshot thread.Id |> List.exists (fun s -> s.Status = "Running")))
        |> Option.defaultValue false

    [ [ "snapshot" ], snapshotSub
      [ "rail-clock" ], clockSub
      if hasActiveSelectedTurn then
          [ "turn-pulse" ], activePulseSub
      match FeedbackState.activeTransient model.Feedback with
      | Some notice ->
          [ "feedback"; string notice.Id ], fun dispatch ->
              DispatcherTimer.RunOnce((fun () -> dispatch (ExpireFeedback notice.Id)), TimeSpan.FromSeconds 2.6)
      | None -> () ]
