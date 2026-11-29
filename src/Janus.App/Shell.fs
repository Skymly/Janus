module Janus.App.Shell

open System
open System.IO
open Avalonia
open Avalonia.Controls
open Avalonia.FuncUI.DSL
open Avalonia.Layout
open Avalonia.Input
open Avalonia.Media
open Avalonia.Controls.Primitives
open Avalonia.Threading
open Elmish
open Janus.Ahp
open Janus.Host

let windowTitle = "Janus"

type Model =
    { Client: IAhpClient
      Workspace: string
      Composer: string
      Mode: string
      SelectedThreadId: string option
      TitleDraft: string
      McpName: string
      McpCommand: string
      McpArgs: string
      Status: string
      Revision: int
      Chrome: Chrome.State
      RailFilter: string
      RenamingId: string option
      EditingTitle: bool
      PromptHistory: string list
      HeaderMenuOpen: bool
      ComposerMenuOpen: bool
      ExpandedPatches: string list
      CommandMenuOpen: bool
      CommandQuery: string
      ModelCatalog: string list
      ShowArchived: bool }

type Msg =
    | Snapshot
    | WorkspaceChanged of string
    | ComposerChanged of string
    | ModeChanged of string
    | SelectThread of string
    | TitleDraftChanged of string
    | SetTitle
    | SetModel of threadId: string * modelId: string option
    | RefreshModelCatalog
    | SetWorkspace
    | McpNameChanged of string
    | McpCommandChanged of string
    | McpArgsChanged of string
    | Attach
    | ClearMcp
    | Detach
    | Delete of threadId: string
    | NewThread
    | Send
    | Queue
    | ClearQueue
    | DropQueue
    | StopTurn
    | ForgetGrant
    | Cancel of threadId: string
    | Approve of threadId: string * approvalId: string * accepted: bool
    | AcceptForThread of threadId: string * approvalId: string
    | Fork of threadId: string * turnId: string
    | Rollback of threadId: string
    | RollbackTwo of threadId: string
    | Retry of threadId: string
    | Compact of threadId: string
    | ToggleRail
    | ToggleWorkspace
    | SetRailWidth of float
    | SetWorkspaceWidth of float
    | RailFilterChanged of string
    | StartRename of threadId: string
    | CancelRename
    | EditTitle
    | ToggleHeaderMenu
    | ToggleComposerMenu
    | RestorePrompt
    | SelectWorkspaceTab of Chrome.WorkspaceTab
    | TogglePatch of string
    | ToggleCommandMenu
    | CloseCommandMenu
    | CommandQueryChanged of string
    | RunCommand of string
    | NextThread
    | PrevThread
    | JumpThread of int
    | ToggleBottom
    | TogglePin of threadId: string
    | SetPinned of threadId: string * pinned: bool
    | SetArchived of threadId: string * archived: bool
    | ToggleArchivedView

let private readModelCatalog (client: IAhpClient) fallback =
    let mutable ids = Array.empty<string>
    let mutable error = null
    if client.TryListModels(&ids, &error) then Array.toList ids else fallback

let init (client: IAhpClient) workspace =
    let threads = client.Snapshot.Threads
    let selected =
        match client.Snapshot.FocusedThreadId with
        | Some id when threads |> List.exists (fun thread -> thread.Id = id) -> Some id
        | _ ->
            threads
            |> List.tryLast
            |> Option.map (fun thread -> thread.Id)

    { Client = client
      Workspace = workspace
      Composer = ""
      Mode = "coding"
      SelectedThreadId = selected
      TitleDraft =
        match selected with
        | Some id ->
            match client.FindThread id with
            | null -> "Thread"
            | thread -> thread.Title
        | None -> ""
      McpName = ""
      McpCommand = ""
      McpArgs = ""
      Status = "Ready"
      Revision = 0
      Chrome = Chrome.defaults
      RailFilter = ""
      RenamingId = None
      EditingTitle = false
      PromptHistory = []
      HeaderMenuOpen = false
      ComposerMenuOpen = false
      ExpandedPatches = []
      CommandMenuOpen = false
      CommandQuery = ""
      ModelCatalog = readModelCatalog client []
      ShowArchived = false },
    Cmd.none

let private newThreadTitle (draft: string) =
    let cleaned = draft.Replace("\r", "").Replace("\n", "").Trim()
    if String.IsNullOrWhiteSpace cleaned then "Thread" else cleaned

let private firstUserText (turn: Turn) =
    turn.Items
    |> List.tryPick (function
        | UserMessage(_, text) -> Some text
        | _ -> None)

let rec update (msg: Msg) (model: Model) =

    match msg with
    | Snapshot -> { model with Revision = model.Revision + 1 }, Cmd.none
    | WorkspaceChanged path -> { model with Workspace = path }, Cmd.none
    | ComposerChanged text -> { model with Composer = text }, Cmd.none
    | SelectThread id ->
        let title =
            match model.Client.FindThread id with
            | null -> ""
            | thread -> thread.Title
        { model with SelectedThreadId = Some id; TitleDraft = title; RenamingId = None; EditingTitle = false; HeaderMenuOpen = false }, Cmd.none
    | TitleDraftChanged text -> { model with TitleDraft = text }, Cmd.none
    | McpNameChanged text -> { model with McpName = text }, Cmd.none
    | McpCommandChanged text -> { model with McpCommand = text }, Cmd.none
    | McpArgsChanged text -> { model with McpArgs = text }, Cmd.none
    | Attach ->
        match model.SelectedThreadId with
        | None -> { model with Status = "Create a thread first." }, Cmd.none
        | Some threadId ->
            let ok, status = HostCommand.attachMcp model.Client threadId model.McpName model.McpCommand model.McpArgs
            { model with Status = status; Revision = if ok then model.Revision + 1 else model.Revision }, Cmd.none
    | ClearMcp ->
        match model.SelectedThreadId with
        | None -> { model with Status = "Create a thread first." }, Cmd.none
        | Some threadId ->
            let ok, status = HostCommand.clearMcp model.Client threadId
            { model with Status = status; Revision = if ok then model.Revision + 1 else model.Revision }, Cmd.none
    | Detach ->
        match model.SelectedThreadId with
        | None -> { model with Status = "Create a thread first." }, Cmd.none
        | Some threadId ->
            let ok, status = HostCommand.detachMcp model.Client threadId model.McpName
            { model with Status = status; Revision = if ok then model.Revision + 1 else model.Revision }, Cmd.none
    | SetTitle ->
        match model.SelectedThreadId with
        | None -> { model with Status = "Create a thread first." }, Cmd.none
        | Some threadId ->
            let ok, status = HostCommand.setTitle model.Client threadId model.TitleDraft
            { model with
                Status = status
                Revision = if ok then model.Revision + 1 else model.Revision
                RenamingId = if ok then None else model.RenamingId
                EditingTitle = if ok then false else model.EditingTitle }, Cmd.none
    | SetModel(threadId, modelId) ->
        let ok, status = HostCommand.setModel model.Client threadId modelId
        { model with
            Status = status
            ModelCatalog = readModelCatalog model.Client model.ModelCatalog
            Revision = if ok then model.Revision + 1 else model.Revision }, Cmd.none
    | RefreshModelCatalog ->
        { model with ModelCatalog = readModelCatalog model.Client model.ModelCatalog }, Cmd.none
    | SetWorkspace ->
        match model.SelectedThreadId with
        | None -> { model with Status = "Create a thread first." }, Cmd.none
        | Some threadId ->
            let ok, status = HostCommand.setWorkspace model.Client threadId model.Workspace
            { model with Status = status; Revision = if ok then model.Revision + 1 else model.Revision }, Cmd.none
    | Delete threadId ->
        let ok, status = HostCommand.delete model.Client threadId
        if ok then
            let threads = model.Client.Snapshot.Threads
            let selected =
                match model.Client.Snapshot.FocusedThreadId with
                | Some id when threads |> List.exists (fun thread -> thread.Id = id) -> Some id
                | _ -> threads |> List.tryLast |> Option.map (fun thread -> thread.Id)
            let title =
                match selected with
                | Some id ->
                    match model.Client.FindThread id with
                    | null -> ""
                    | thread -> thread.Title
                | None -> ""
            { model with
                SelectedThreadId = selected
                TitleDraft = title
                Status = status
                Revision = model.Revision + 1 }, Cmd.none
        else
            { model with Status = status }, Cmd.none
    | ModeChanged mode -> { model with Mode = mode }, Cmd.none
    | NewThread when model.Mode = "cowork" ->
        let title = newThreadTitle model.TitleDraft
        let id = model.Client.CreateThread(title, "", "cowork")
        { model with SelectedThreadId = Some id; TitleDraft = title; Status = "Thread created."; Revision = model.Revision + 1 }, Cmd.none
    | NewThread ->
        let mode = if String.IsNullOrWhiteSpace model.Mode then "coding" else model.Mode
        let mutable accepted = ""
        let mutable error = null
        if WorkspacePath.TryAccept(mode, model.Workspace, &accepted, &error) then
            let title = newThreadTitle model.TitleDraft
            let id = model.Client.CreateThread(title, accepted, mode)
            { model with SelectedThreadId = Some id; TitleDraft = title; Status = "Thread created."; Revision = model.Revision + 1 }, Cmd.none
        else
            let status = if isNull error then WorkspacePath.MissingFolder else string error
            { model with Status = status }, Cmd.none
    | Send ->
        match model.SelectedThreadId with
        | None -> { model with Status = "Create a thread first." }, Cmd.none
        | Some _ when String.IsNullOrWhiteSpace model.Composer ->
            { model with Status = "Write a prompt first." }, Cmd.none
        | Some threadId when model.Client.IsTurnActive threadId ->
            let mutable error = null
            if model.Client.Steer(threadId, model.Composer, &error) then
                { model with
                    Composer = ""
                    PromptHistory = ComposerBar.remember model.Composer model.PromptHistory
                    Status = "Steered."
                    Revision = model.Revision + 1 }, Cmd.none
            else
                let status = if isNull error then "Could not steer." else string error
                { model with Status = status }, Cmd.none
        | Some threadId ->
            let mutable error = null
            if model.Client.TryStartTurn(threadId, model.Composer, &error) then
                { model with
                    Composer = ""
                    PromptHistory = ComposerBar.remember model.Composer model.PromptHistory
                    Status = "Turn started."
                    Revision = model.Revision + 1 }, Cmd.none
            else
                let status = if isNull error then "Could not start turn." else string error
                { model with
                    Status = status
                    ModelCatalog = readModelCatalog model.Client model.ModelCatalog }, Cmd.none
    | Queue ->
        match model.SelectedThreadId with
        | None -> { model with Status = "Create a thread first." }, Cmd.none
        | Some _ when String.IsNullOrWhiteSpace model.Composer ->
            { model with Status = "Write a prompt first." }, Cmd.none
        | Some threadId ->
            let mutable error = null
            if model.Client.QueueTurn(threadId, model.Composer, &error) then
                { model with Composer = ""; Status = "Queued next turn."; Revision = model.Revision + 1 }, Cmd.none
            else
                let status = if isNull error then "Could not queue." else string error
                { model with Status = status }, Cmd.none
    | ClearQueue ->
        match model.SelectedThreadId with
        | None -> { model with Status = "Create a thread first." }, Cmd.none
        | Some threadId ->
            let ok, status = HostCommand.clearQueue model.Client threadId
            { model with Status = status; Revision = if ok then model.Revision + 1 else model.Revision }, Cmd.none
    | DropQueue ->
        match model.SelectedThreadId with
        | None -> { model with Status = "Create a thread first." }, Cmd.none
        | Some threadId ->
            let ok, status = HostCommand.dropQueue model.Client threadId
            { model with Status = status; Revision = if ok then model.Revision + 1 else model.Revision }, Cmd.none
    | StopTurn ->
        match model.SelectedThreadId with
        | None -> { model with Status = "Create a thread first." }, Cmd.none
        | Some threadId ->
            let ok, status = HostCommand.stopTurn model.Client threadId
            { model with Status = status; Revision = if ok then model.Revision + 1 else model.Revision }, Cmd.none
    | ForgetGrant ->
        match model.SelectedThreadId with
        | None -> { model with Status = "Create a thread first." }, Cmd.none
        | Some threadId ->
            let ok, status = HostCommand.forgetGrant model.Client threadId
            { model with Status = status; Revision = if ok then model.Revision + 1 else model.Revision }, Cmd.none
    | Cancel threadId ->
        let mutable error = null
        if model.Client.Interrupt(threadId, &error) then
            { model with Status = "Turn interrupted."; Revision = model.Revision + 1 }, Cmd.none
        else
            let status = if isNull error then "Could not interrupt." else string error
            { model with Status = status }, Cmd.none
    | Approve(threadId, approvalId, accepted) ->
        let ok = model.Client.ResolveApproval(threadId, approvalId, accepted)
        let status = if ok then "Approval sent." else "discard approval " + approvalId
        { model with Status = status; Revision = model.Revision + 1 }, Cmd.none
    | AcceptForThread(threadId, approvalId) ->
        let ok = model.Client.ResolveApproval(threadId, approvalId, Janus.Runtime.ApprovalDecision.AcceptForSession)
        let status = if ok then "Approval sent." else "discard approval " + approvalId
        { model with Status = status; Revision = model.Revision + 1 }, Cmd.none
    | Fork(threadId, turnId) ->
        let mutable error = null
        match model.Client.ForkThread(threadId, turnId, &error) with
        | null ->
            let status = if isNull error then "Could not fork." else string error
            { model with Status = status }, Cmd.none
        | forkedId ->
            { model with
                SelectedThreadId = Some forkedId
                Status = "Thread forked."
                Revision = model.Revision + 1 },
            Cmd.none
    | Rollback threadId ->
        let mutable error = null
        if model.Client.RollbackThread(threadId, 1, &error) then
            { model with Status = "Rolled back."; Revision = model.Revision + 1 }, Cmd.none
        else
            let status = if isNull error then "Could not rollback." else string error
            { model with Status = status }, Cmd.none
    | RollbackTwo threadId ->
        let ok, status = HostCommand.rollbackTwo model.Client threadId
        { model with Status = status; Revision = if ok then model.Revision + 1 else model.Revision }, Cmd.none
    | Retry threadId ->
        match model.Client.FindThread threadId with
        | null -> { model with Status = "Thread missing." }, Cmd.none
        | thread when thread.ActiveTurn.IsSome ->
            { model with Status = "A turn is already in progress." }, Cmd.none
        | thread ->
            match List.tryLast thread.Turns with
            | Some turn when (turn.Status = Failed || turn.Status = Aborted || turn.Status = Completed) ->
                match firstUserText turn with
                | None -> { model with Status = "Nothing to retry." }, Cmd.none
                | Some text ->
                    let ok, status = HostCommand.startTurn model.Client threadId text
                    { model with Status = status; Revision = if ok then model.Revision + 1 else model.Revision }, Cmd.none
            | _ -> { model with Status = "Nothing to retry." }, Cmd.none
    | Compact threadId ->
        let ok, status = HostCommand.compact model.Client threadId
        { model with Status = status; Revision = if ok then model.Revision + 1 else model.Revision }, Cmd.none
    | ToggleRail ->
        { model with Chrome = Chrome.toggleRail model.Chrome }, Cmd.none
    | ToggleWorkspace ->
        { model with Chrome = Chrome.toggleWorkspace model.Chrome }, Cmd.none
    | SetRailWidth width ->
        { model with Chrome = Chrome.setRailWidth width model.Chrome }, Cmd.none
    | SetWorkspaceWidth width ->
        { model with Chrome = Chrome.setWorkspaceWidth width model.Chrome }, Cmd.none
    | RailFilterChanged text -> { model with RailFilter = text }, Cmd.none
    | StartRename threadId ->
        let title =
            match model.Client.FindThread threadId with
            | null -> ""
            | thread -> thread.Title
        { model with SelectedThreadId = Some threadId; TitleDraft = title; RenamingId = Some threadId }, Cmd.none
    | CancelRename ->
        let title =
            match model.SelectedThreadId with
            | None -> ""
            | Some id ->
                match model.Client.FindThread id with
                | null -> ""
                | thread -> thread.Title
        { model with RenamingId = None; EditingTitle = false; TitleDraft = title }, Cmd.none
    | EditTitle ->
        match model.SelectedThreadId with
        | None -> { model with Status = "Create a thread first." }, Cmd.none
        | Some id ->
            let title =
                match model.Client.FindThread id with
                | null -> model.TitleDraft
                | thread -> thread.Title
            { model with EditingTitle = true; TitleDraft = title; HeaderMenuOpen = false }, Cmd.none
    | ToggleHeaderMenu ->
        { model with HeaderMenuOpen = not model.HeaderMenuOpen; ComposerMenuOpen = false }, Cmd.none
    | ToggleComposerMenu ->
        { model with ComposerMenuOpen = not model.ComposerMenuOpen; HeaderMenuOpen = false }, Cmd.none
    | RestorePrompt ->
        match ComposerBar.restore model.Composer model.PromptHistory with
        | Some text -> { model with Composer = text }, Cmd.none
        | None -> model, Cmd.none
    | SelectWorkspaceTab tab ->
        { model with Chrome = { model.Chrome with WorkspaceTab = tab } }, Cmd.none
    | TogglePatch key ->
        let expanded =
            if List.contains key model.ExpandedPatches then
                model.ExpandedPatches |> List.filter (fun item -> item <> key)
            else
                key :: model.ExpandedPatches
        { model with ExpandedPatches = expanded }, Cmd.none
    | ToggleCommandMenu ->
        { model with
            CommandMenuOpen = not model.CommandMenuOpen
            CommandQuery = ""
            HeaderMenuOpen = false
            ComposerMenuOpen = false }, Cmd.none
    | CloseCommandMenu ->
        { model with CommandMenuOpen = false; CommandQuery = "" }, Cmd.none
    | CommandQueryChanged text -> { model with CommandQuery = text }, Cmd.none
    | ToggleBottom ->
        { model with Chrome = Chrome.toggleBottom model.Chrome }, Cmd.none
    | NextThread ->
        let rows = ThreadRail.rows model.Client.Snapshot model.SelectedThreadId model.RailFilter model.ShowArchived
        match ThreadRail.neighbor rows model.SelectedThreadId 1 with
        | Some id -> update (SelectThread id) model
        | None -> model, Cmd.none
    | PrevThread ->
        let rows = ThreadRail.rows model.Client.Snapshot model.SelectedThreadId model.RailFilter model.ShowArchived
        match ThreadRail.neighbor rows model.SelectedThreadId -1 with
        | Some id -> update (SelectThread id) model
        | None -> model, Cmd.none
    | TogglePin threadId ->
        match model.Client.Snapshot.TryThread threadId with
        | Some thread -> update (SetPinned(threadId, not thread.Pinned)) model
        | None -> { model with Status = "Thread not found." }, Cmd.none
    | SetPinned(threadId, pinned) ->
        let ok, status = HostCommand.setPinned model.Client threadId pinned
        { model with Status = status; Revision = if ok then model.Revision + 1 else model.Revision }, Cmd.none
    | SetArchived(threadId, archived) ->
        let ok, status = HostCommand.setArchived model.Client threadId archived
        { model with Status = status; Revision = if ok then model.Revision + 1 else model.Revision }, Cmd.none
    | ToggleArchivedView ->
        { model with ShowArchived = not model.ShowArchived }, Cmd.none
    | JumpThread index ->
        let rows = ThreadRail.rows model.Client.Snapshot model.SelectedThreadId model.RailFilter model.ShowArchived
        if index >= 0 && index < rows.Length then update (SelectThread rows[index].Id) model
        else model, Cmd.none
    | RunCommand id ->
        let closed = { model with CommandMenuOpen = false; CommandQuery = "" }
        match id with
        | "new-thread" -> update NewThread closed
        | "rename-thread" ->
            match closed.SelectedThreadId with
            | Some threadId -> update (StartRename threadId) closed
            | None -> { closed with Status = "Create a thread first." }, Cmd.none
        | "toggle-rail" -> update ToggleRail closed
        | "toggle-workspace" -> update ToggleWorkspace closed
        | "toggle-bottom" -> update ToggleBottom closed
        | "fork-last" ->
            match closed.SelectedThreadId |> Option.bind closed.Client.Snapshot.TryThread with
            | Some thread ->
                match Inspector.lastCompleted thread with
                | Some last -> update (Fork(thread.Id, last.Id)) closed
                | None -> { closed with Status = "Nothing to fork." }, Cmd.none
            | None -> { closed with Status = "Create a thread first." }, Cmd.none
        | "rollback-last" ->
            match closed.SelectedThreadId with
            | Some threadId -> update (Rollback threadId) closed
            | None -> { closed with Status = "Create a thread first." }, Cmd.none
        | "compact" ->
            match closed.SelectedThreadId with
            | Some threadId -> update (Compact threadId) closed
            | None -> { closed with Status = "Create a thread first." }, Cmd.none
        | "focus-composer" -> closed, Cmd.none
        | _ -> closed, Cmd.none



let private iview (value: Avalonia.FuncUI.Types.IView) = value

let private gridOf (control: Control) =
    let rec walk (current: Control) =
        match current.Parent with
        | :? Grid as grid -> Some grid
        | :? Control as parent -> walk parent
        | _ -> None
    walk control

let private paneSplitter column readColumn minimum onWidth =
    let applyWidth (grid: Grid) width =
        if readColumn >= 0 && readColumn < grid.ColumnDefinitions.Count && width > 0. then
            let clamped = if width < minimum then minimum else width
            grid.ColumnDefinitions[readColumn].Width <- GridLength(clamped)
            clamped
        else
            0.
    Border.create [
        Grid.column column
        Border.width 4.
        Border.minWidth 4.
        Border.background Theme.panel
        Border.onPointerPressed (fun args ->
            match args.Source with
            | :? IInputElement as source ->
                args.Pointer.Capture(source)
                args.Handled <- true
            | _ -> ())
        Border.onPointerMoved (fun args ->
            if isNull args.Pointer.Captured then
                ()
            else
                match args.Source with
                | :? Control as source ->
                    match gridOf source with
                    | Some grid ->
                        let x = args.GetPosition(grid).X
                        let width =
                            if readColumn = 0 then x
                            else grid.Bounds.Width - x
                        applyWidth grid width |> ignore
                    | None -> ()
                | _ -> ())
        Border.onPointerReleased (fun args ->
            match args.Source with
            | :? Control as source ->
                match gridOf source with
                | Some grid when readColumn >= 0 && readColumn < grid.ColumnDefinitions.Count ->
                    let width = grid.ColumnDefinitions[readColumn].ActualWidth
                    if width > 0. then onWidth width
                | _ -> ()
            | _ -> ()
            args.Pointer.Capture(null)
            args.Handled <- true)
    ]

let private itemDispatch threadId dispatch block =
    ItemView.view
        block
        (fun id -> dispatch (Approve(threadId, id, true)))
        (fun id -> dispatch (Approve(threadId, id, false)))
        (fun id -> dispatch (AcceptForThread(threadId, id)))
    |> iview

let private emptyState dispatch title hint (action: (string * Msg) option) =
    StackPanel.create [
        StackPanel.spacing 12.
        StackPanel.margin (Thickness(0., 28., 0., 12.))
        StackPanel.children (
            [ TextBlock.create [
                  TextBlock.text "JANUS  /  WORKSPACE"
                  TextBlock.foreground Theme.accent
                  TextBlock.fontSize 11.
                  TextBlock.fontWeight FontWeight.SemiBold
              ]
              |> iview
              TextBlock.create [
                  TextBlock.text title
                  TextBlock.foreground Theme.text
                  TextBlock.fontFamily Theme.display
                  TextBlock.fontSize 32.
                  TextBlock.textWrapping TextWrapping.Wrap
              ]
              |> iview
              TextBlock.create [
                  TextBlock.text hint
                  TextBlock.foreground Theme.muted
                  TextBlock.fontSize 14.
                  TextBlock.maxWidth 560.
                  TextBlock.horizontalAlignment HorizontalAlignment.Left
                  TextBlock.textWrapping TextWrapping.Wrap
              ]
              |> iview ]
            @ (match action with
               | Some(label, message) ->
                   [ Button.create [
                         Button.content label
                         Button.classes [ "evergreen" ]
                         Button.horizontalAlignment HorizontalAlignment.Left
                         Button.padding (Thickness(14., 8.))
                         Button.onClick (fun _ -> dispatch message)
                     ]
                     |> iview ]
               | None -> [])
        )
    ]
    |> iview

let private conversationChildren dispatch (thread: Thread option) =
    match thread with
    | None ->
        [ emptyState dispatch
            "What are we working on?"
            "Create a thread, then write the first prompt in the composer below."
            (Some("New thread", NewThread)) ]
    | Some t when t.Turns.IsEmpty ->
        [ emptyState dispatch
            "What are we working on?"
            "Write a prompt below; Enter sends it and Shift+Enter adds a line."
            None ]
    | Some t ->
        let sections = Conversation.sections t
        let pending =
            sections
            |> List.collect (fun section -> section.Blocks)
            |> List.filter (fun block -> block.Pending)
        let pendingViews =
            if List.isEmpty pending then
                []
            else
                pending |> List.map (itemDispatch t.Id dispatch)
        let turnCards =
            sections
            |> List.collect (fun section ->
                let actionViews =
                    [ if section.CanFork then
                          Button.create [
                              Button.content "Fork"
                              Button.padding (Thickness(8., 4.))
                              Button.onClick (fun _ -> dispatch (Fork(t.Id, section.Turn.Id)))
                          ]
                          |> iview
                      if section.CanRetry then
                          Button.create [
                              Button.content "Retry"
                              Button.padding (Thickness(8., 4.))
                              Button.onClick (fun _ -> dispatch (Retry t.Id))
                          ]
                          |> iview ]
                let header =
                    DockPanel.create [
                        DockPanel.margin (Thickness(0., 8., 0., 2.))
                        DockPanel.children [
                            StackPanel.create [
                                DockPanel.dock Dock.Right
                                StackPanel.orientation Orientation.Horizontal
                                StackPanel.spacing 4.
                                StackPanel.children actionViews
                            ]
                            TextBlock.create [
                                TextBlock.text section.Headline
                                TextBlock.fontSize 12.
                                TextBlock.fontWeight FontWeight.SemiBold
                                TextBlock.foreground Theme.muted
                                TextBlock.textWrapping TextWrapping.Wrap
                                TextBlock.verticalAlignment VerticalAlignment.Center
                            ]
                        ]
                    ]
                    |> iview
                header
                :: (section.Blocks
                    |> List.filter (fun block -> not block.Pending)
                    |> List.map (itemDispatch t.Id dispatch)))
        pendingViews @ turnCards

let private inspectorChildren model dispatch (thread: Thread) =
    let busy = thread.ActiveTurn.IsSome
    let session = model.Client.Snapshot
    let files = Inspector.files session thread.Id
    let bindings = Inspector.mcpSummary thread
    let planRows = Inspector.plans thread
    let fileViews =
        if files.IsEmpty then
            [ TextBlock.create [
                  TextBlock.text "No file changes yet."
                  TextBlock.foreground Theme.muted
              ]
              |> iview ]
        else
            files
            |> List.map (fun file ->
                let key = Inspector.fileKey file
                let expanded = List.contains key model.ExpandedPatches
                Border.create [
                    Border.background Theme.card
                    Border.cornerRadius 8.
                    Border.padding 8.
                    Border.child (
                        StackPanel.create [
                            StackPanel.spacing 4.
                            StackPanel.children [
                                Button.create [
                                    Button.content (file.Path + " · " + file.Status)
                                    Button.horizontalAlignment HorizontalAlignment.Stretch
                                    Button.horizontalContentAlignment HorizontalAlignment.Left
                                    Button.onClick (fun _ -> dispatch (TogglePatch key))
                                ]
                                TextBlock.create [
                                    TextBlock.text file.Patch
                                    TextBlock.isVisible expanded
                                    TextBlock.foreground Theme.muted
                                    TextBlock.fontFamily Theme.mono
                                    TextBlock.fontSize 11.
                                    TextBlock.textWrapping TextWrapping.Wrap
                                ]
                            ]
                        ]
                    )
                ]
                |> iview)
    let planViews =
        if planRows.IsEmpty then
            [ TextBlock.create [
                  TextBlock.text "No plan yet."
                  TextBlock.foreground Theme.muted
              ]
              |> iview ]
        else
            planRows
            |> List.map (fun plan ->
                Border.create [
                    Border.background Theme.card
                    Border.cornerRadius 8.
                    Border.padding 8.
                    Border.child (
                        StackPanel.create [
                            StackPanel.spacing 4.
                            StackPanel.children (
                                [ TextBlock.create [
                                      TextBlock.text plan.Title
                                      TextBlock.foreground Theme.text
                                      TextBlock.fontWeight FontWeight.Medium
                                  ]
                                  |> iview ]
                                @ (plan.Steps
                                   |> List.map (fun step ->
                                       TextBlock.create [
                                           TextBlock.text step
                                           TextBlock.foreground Theme.muted
                                           TextBlock.fontSize 12.
                                       ]
                                       |> iview))
                            )
                        ]
                    )
                ]
                |> iview)
    let mcpViews =
        if bindings.IsEmpty then
            [ TextBlock.create [
                  TextBlock.text "None attached."
                  TextBlock.foreground Theme.muted
              ]
              |> iview ]
        else
            bindings
            |> List.map (fun line ->
                TextBlock.create [
                    TextBlock.text line
                    TextBlock.foreground Theme.text
                    TextBlock.textWrapping TextWrapping.Wrap
                ]
                |> iview)
    let tabBar =
        StackPanel.create [
            StackPanel.orientation Orientation.Horizontal
            StackPanel.spacing 4.
            StackPanel.children (
                Chrome.tabs
                |> List.map (fun tab ->
                    Button.create [
                        Button.content (Chrome.tabLabel tab)
                        Button.fontSize 12.
                        Button.padding (Thickness(8., 4.))
                        Button.borderThickness 0.
                        Button.background (if model.Chrome.WorkspaceTab = tab then (Theme.selected :> IBrush) else (Brushes.Transparent :> IBrush))
                        Button.onClick (fun _ -> dispatch (SelectWorkspaceTab tab))
                    ]
                    |> iview)
            )
        ]
        |> iview
    let changes =
        [ TextBlock.create [
              TextBlock.text "Changes"
              TextBlock.fontWeight FontWeight.SemiBold
              TextBlock.foreground Theme.text
          ]
          |> iview ]
        @ fileViews
    let planTab =
        [ TextBlock.create [
              TextBlock.text "Plan"
              TextBlock.fontWeight FontWeight.SemiBold
              TextBlock.foreground Theme.text
          ]
          |> iview ]
        @ planViews
    let threadTab =
        [ TextBlock.create [
              TextBlock.text "Workspace"
              TextBlock.foreground Theme.muted
              TextBlock.fontSize 12.
          ]
          |> iview
          TextBox.create [
              TextBox.text model.Workspace
              TextBox.onTextChanged (WorkspaceChanged >> dispatch)
          ]
          |> iview
          Button.create [
              Button.content "Set workspace"
              Button.isEnabled (not busy)
              Button.onClick (fun _ -> dispatch SetWorkspace)
          ]
          |> iview
          TextBlock.create [
              TextBlock.text "MCP"
              TextBlock.fontWeight FontWeight.SemiBold
              TextBlock.foreground Theme.text
              TextBlock.margin (Thickness(0., 8., 0., 0.))
          ]
          |> iview ]
        @ mcpViews
        @ [ TextBox.create [
                TextBox.text model.McpName
                TextBox.placeHolderText "MCP name"
                TextBox.onTextChanged (McpNameChanged >> dispatch)
            ]
            |> iview
            TextBox.create [
                TextBox.text model.McpCommand
                TextBox.placeHolderText "MCP command"
                TextBox.onTextChanged (McpCommandChanged >> dispatch)
            ]
            |> iview
            TextBox.create [
                TextBox.text model.McpArgs
                TextBox.placeHolderText "MCP args"
                TextBox.onTextChanged (McpArgsChanged >> dispatch)
            ]
            |> iview
            Button.create [
                Button.content "Attach MCP"
                Button.onClick (fun _ -> dispatch Attach)
            ]
            |> iview
            Button.create [
                Button.content "Detach MCP"
                Button.onClick (fun _ -> dispatch Detach)
            ]
            |> iview
            Button.create [
                Button.content "Clear MCP"
                Button.onClick (fun _ -> dispatch ClearMcp)
            ]
            |> iview
            Button.create [
                Button.content "Forget grant"
                Button.isEnabled (not (List.isEmpty (ThreadGrants.live thread)))
                Button.onClick (fun _ -> dispatch ForgetGrant)
            ]
            |> iview ]
    let body =
        match model.Chrome.WorkspaceTab with
        | Chrome.Changes -> changes
        | Chrome.Plan -> planTab
        | Chrome.Thread -> threadTab
    tabBar :: body

let private threadRowMenu (row: ThreadRail.Row) dispatch =
    ContextMenu.create [
        ContextMenu.viewItems [
            MenuItem.create [
                MenuItem.header (ThreadRail.pinLabel row.Pinned)
                MenuItem.onClick (fun _ -> dispatch (SetPinned(row.Id, not row.Pinned)))
            ]
            MenuItem.create [
                MenuItem.header (ThreadRail.archiveLabel row.Archived)
                MenuItem.onClick (fun _ -> dispatch (SetArchived(row.Id, not row.Archived)))
            ]
            MenuItem.create [
                MenuItem.header "Rename"
                MenuItem.onClick (fun _ -> dispatch (StartRename row.Id))
            ]
            MenuItem.create [
                MenuItem.header "Delete"
                MenuItem.isEnabled (ThreadRail.canDelete row)
                MenuItem.onClick (fun _ -> dispatch (Delete row.Id))
            ]
        ]
    ]

let private railRows model session selectedId dispatch =
    ThreadRail.rows session selectedId model.RailFilter model.ShowArchived
    |> List.map (fun row ->
        if model.RenamingId = Some row.Id then
            TextBox.create [
                TextBox.text model.TitleDraft
                TextBox.onTextChanged (TitleDraftChanged >> dispatch)
                TextBox.onKeyDown (fun args ->
                    if args.Key = Key.Enter && args.KeyModifiers = KeyModifiers.None then
                        args.Handled <- true
                        dispatch SetTitle
                    elif args.Key = Key.Escape then
                        args.Handled <- true
                        dispatch CancelRename)
            ]
            |> iview
        else
            Button.create [
                Button.horizontalAlignment HorizontalAlignment.Stretch
                Button.horizontalContentAlignment HorizontalAlignment.Stretch
                Button.background (if row.Selected then (Theme.selected :> IBrush) else (Brushes.Transparent :> IBrush))
                Button.borderThickness 0.
                Button.cornerRadius 7.
                Button.padding (Thickness(10., 7.))
                Control.tip row.Title
                Button.onClick (fun _ -> dispatch (SelectThread row.Id))
                Button.contextMenu (threadRowMenu row dispatch)
                Button.content (
                    StackPanel.create [
                        StackPanel.spacing 2.
                        StackPanel.children [
                            TextBlock.create [
                                TextBlock.text row.Title
                                TextBlock.foreground Theme.text
                                TextBlock.fontSize 14.
                                TextBlock.fontWeight (if row.Selected then FontWeight.SemiBold else FontWeight.Normal)
                                TextBlock.textWrapping TextWrapping.NoWrap
                                TextBlock.textTrimming TextTrimming.CharacterEllipsis
                                TextBlock.maxLines 1
                            ]
                            TextBlock.create [
                                TextBlock.text (
                                    let parts =
                                        [ ThreadRail.modeLabel row.Mode
                                          ThreadRail.badge row
                                          ThreadRail.markText row ]
                                        |> List.filter (fun part -> part <> "")
                                    String.concat " · " parts)
                                TextBlock.foreground Theme.muted
                                TextBlock.fontSize 11.
                                TextBlock.textWrapping TextWrapping.NoWrap
                                TextBlock.textTrimming TextTrimming.CharacterEllipsis
                                TextBlock.maxLines 1
                            ]
                        ]
                    ]
                )
            ]
            |> iview)

let view (model: Model) dispatch =
    let session = model.Client.Snapshot
    let selected =
        model.SelectedThreadId
        |> Option.bind session.TryThread
    let primary = ComposerBar.primary selected
    let queued = ComposerBar.queued selected
    let openProviderSetup () =
        ProviderSetup.tryShow (fun qualifiedId ->
            dispatch RefreshModelCatalog
            let mutable ids: string[] = [||]
            let mutable listError = null
            model.Client.TryListModels(&ids, &listError) && (ids |> Array.exists ((=) qualifiedId)))

    let modelPicker =
        match selected with
        | Some thread when thread.Mode <> "external" ->
            let current, choices = ComposerBar.modelChoices thread.Model model.ModelCatalog
            let menuItems =
                choices
                |> List.map (fun choice ->
                    MenuItem.create [
                        MenuItem.header (string choice)
                        MenuItem.isEnabled (choice.Available && choice.Id <> current.Id)
                        MenuItem.onClick (
                            (fun _ -> dispatch (SetModel(thread.Id, choice.Id))),
                            SubPatchOptions.OnChangeOf (thread.Id, choice.Id))
                    ] |> iview)
            [ StackPanel.create [
                DockPanel.dock Dock.Left
                StackPanel.orientation Orientation.Horizontal
                StackPanel.spacing 6.
                StackPanel.maxWidth 190.
                StackPanel.children [
                    TextBlock.create [
                        TextBlock.text "模型"
                        TextBlock.foreground Theme.muted
                        TextBlock.fontSize 12.
                        TextBlock.verticalAlignment VerticalAlignment.Center
                    ]
                    Button.create [
                        Button.padding (Thickness(8., 4.))
                        Control.tip (string current)
                        Button.content (
                            TextBlock.create [
                                TextBlock.text (string current + " ▾")
                                TextBlock.maxWidth 136.
                                TextBlock.maxLines 1
                                TextBlock.textWrapping TextWrapping.NoWrap
                                TextBlock.textTrimming TextTrimming.CharacterEllipsis
                            ])
                        Button.onClick (fun _ -> dispatch RefreshModelCatalog)
                        Button.flyout (
                            MenuFlyout.create [
                                MenuFlyout.viewItems (
                                    menuItems
                                    @ [ MenuItem.create [
                                            MenuItem.header "管理提供商…"
                                            MenuItem.onClick (fun _ -> openProviderSetup ())
                                        ] |> iview ]
                                )
                            ])
                    ]
                ]
              ] |> iview ]
        | _ -> []

    let conversation =
        ScrollViewer.create [
            ScrollViewer.horizontalScrollBarVisibility Primitives.ScrollBarVisibility.Disabled
            ScrollViewer.background Theme.background
            ScrollViewer.content (
                StackPanel.create [
                    StackPanel.horizontalAlignment HorizontalAlignment.Stretch
                    StackPanel.maxWidth 800.
                    StackPanel.margin (Thickness(24., 18., 24., 20.))
                    StackPanel.spacing 9.
                    StackPanel.children (conversationChildren dispatch selected)
                ]
            )
        ]

    let composer =
        let queueRow =
            DockPanel.create [
                DockPanel.lastChildFill true
                DockPanel.isVisible (not queued.IsEmpty)
                DockPanel.children [
                    StackPanel.create [
                        DockPanel.dock Dock.Right
                        StackPanel.orientation Orientation.Horizontal
                        StackPanel.spacing 6.
                        StackPanel.children [
                            Button.create [
                                Button.content "Drop"
                                Button.padding (Thickness(6., 2.))
                                Control.tip "Drop the next queued prompt"
                                Button.onClick (fun _ -> dispatch DropQueue)
                            ]
                            Button.create [
                                Button.content "Clear"
                                Button.padding (Thickness(6., 2.))
                                Control.tip "Clear the queued prompts"
                                Button.onClick (fun _ -> dispatch ClearQueue)
                            ]
                        ]
                    ]
                    TextBlock.create [
                        TextBlock.text (
                            match queued with
                            | head :: rest ->
                                let extra = if rest.IsEmpty then "" else sprintf " +%d" rest.Length
                                "Queued: " + head + extra
                            | [] -> "")
                        TextBlock.foreground Theme.muted
                        TextBlock.fontSize 12.
                        TextBlock.textWrapping TextWrapping.NoWrap
                        TextBlock.textTrimming TextTrimming.CharacterEllipsis
                        TextBlock.verticalAlignment VerticalAlignment.Center
                    ]
                ]
            ]
            |> iview
        let input =
            TextBox.create [
                TextBox.classes [ "composerInput" ]
                TextBox.placeHolderText "Ask Janus to edit the workspace"
                TextBox.text model.Composer
                TextBox.minHeight 50.
                TextBox.maxHeight 148.
                TextBox.padding (Thickness(3., 6.))
                TextBox.background Brushes.Transparent
                TextBox.borderThickness 0.
                TextBox.acceptsReturn true
                TextBox.textWrapping TextWrapping.Wrap
                TextBox.isEnabled (ComposerBar.sendEnabled primary)
                TextBox.onTextChanged (ComposerChanged >> dispatch)
                TextBox.onKeyDown (fun args ->
                    if args.Key = Input.Key.Enter && args.KeyModifiers &&& Input.KeyModifiers.Shift = Input.KeyModifiers.None then
                        args.Handled <- true
                        dispatch Send
                    elif args.Key = Input.Key.Up && args.KeyModifiers = Input.KeyModifiers.None && String.IsNullOrWhiteSpace model.Composer then
                        args.Handled <- true
                        dispatch RestorePrompt)
            ]
            |> iview
        let menuRow =
            WrapPanel.create [
                WrapPanel.orientation Orientation.Horizontal
                WrapPanel.margin (Thickness(0., 2., 0., 0.))
                WrapPanel.isVisible model.ComposerMenuOpen
                WrapPanel.children [
                    Button.create [
                        Button.content "Queue"
                        Button.margin (Thickness(0., 0., 6., 6.))
                        Button.isEnabled (ComposerBar.canQueue selected model.Composer)
                        Button.onClick (fun _ ->
                            dispatch ToggleComposerMenu
                            dispatch Queue)
                    ]
                    Button.create [
                        Button.content "Stop turn"
                        Button.margin (Thickness(0., 0., 6., 6.))
                        Button.isEnabled (ComposerBar.canStop selected)
                        Button.onClick (fun _ ->
                            dispatch ToggleComposerMenu
                            dispatch StopTurn)
                    ]
                    Button.create [
                        Button.content "Cancel"
                        Button.margin (Thickness(0., 0., 0., 6.))
                        Button.isEnabled (ComposerBar.canStop selected)
                        Button.onClick (fun _ ->
                            dispatch ToggleComposerMenu
                            match model.SelectedThreadId with
                            | Some threadId -> dispatch (Cancel threadId)
                            | None -> ())
                    ]
                ]
            ]
            |> iview
        let footer =
            DockPanel.create [
                DockPanel.lastChildFill false
                DockPanel.margin (Thickness(0., 4., 0., 0.))
                DockPanel.children (
                    [ StackPanel.create [
                          DockPanel.dock Dock.Right
                          StackPanel.orientation Orientation.Horizontal
                          StackPanel.spacing 6.
                          StackPanel.children [
                              Button.create [
                                  Button.content (ComposerBar.label primary)
                                  Button.classes [ "evergreen" ]
                                  Button.minWidth 76.
                                  Button.padding (Thickness(14., 7.))
                                  Button.isEnabled (ComposerBar.sendEnabled primary)
                                  Button.onClick (fun _ -> dispatch Send)
                              ]
                              Button.create [
                                  Button.content "⋯"
                                  Button.padding (Thickness(9., 5.))
                                  Control.tip "Composer actions"
                                  Button.onClick (fun _ -> dispatch ToggleComposerMenu)
                              ]
                          ]
                      ]
                      |> iview ]
                    @ modelPicker)
            ]
            |> iview
        let statusText = model.Status
        let statusLine =
            TextBlock.create [
                TextBlock.margin (Thickness(0., 2., 0., 0.))
                TextBlock.foreground Theme.muted
                TextBlock.fontSize 11.
                TextBlock.text statusText
                TextBlock.maxLines 2
                TextBlock.textWrapping TextWrapping.Wrap
                TextBlock.textTrimming TextTrimming.CharacterEllipsis
                Control.tip statusText
                TextBlock.isVisible (model.Status <> "Ready" && not (String.IsNullOrWhiteSpace model.Status))
            ]
            |> iview
        Border.create [
            DockPanel.dock Dock.Bottom
            Border.horizontalAlignment HorizontalAlignment.Stretch
            Border.maxWidth 800.
            Border.margin (Thickness(22., 8., 22., 16.))
            Border.classes [ "composerFrame" ]
            Border.background Theme.card
            Border.borderThickness (Thickness 1.)
            Border.cornerRadius 12.
            Border.padding (Thickness(12., 10.))
            Border.child (
                StackPanel.create [
                    StackPanel.spacing 6.
                    StackPanel.children [ queueRow; input; menuRow; footer; statusLine ]
                ]
            )
        ]

    let rail =
        Border.create [
            Border.background Theme.panel
            Border.borderBrush Theme.line
            Border.borderThickness (Thickness(0., 0., 1., 0.))
            Border.child (
                DockPanel.create [
                    DockPanel.margin 12.
                    DockPanel.children [
                        StackPanel.create [
                            DockPanel.dock Dock.Top
                            StackPanel.spacing 10.
                            StackPanel.children [
                                StackPanel.create [
                                    StackPanel.orientation Orientation.Horizontal
                                    StackPanel.spacing 8.
                                    StackPanel.children [
                                        Border.create [
                                            Border.width 8.
                                            Border.height 8.
                                            Border.cornerRadius 4.
                                            Border.background Theme.accent
                                            Border.verticalAlignment VerticalAlignment.Center
                                        ]
                                        TextBlock.create [
                                            TextBlock.text "Janus"
                                            TextBlock.foreground Theme.text
                                            TextBlock.fontFamily Theme.display
                                            TextBlock.fontSize 25.
                                            TextBlock.verticalAlignment VerticalAlignment.Center
                                        ]
                                    ]
                                ]
                                Button.create [
                                    Button.content "New thread"
                                    Button.classes [ "evergreen" ]
                                    Button.horizontalAlignment HorizontalAlignment.Stretch
                                    Button.padding (Thickness(10., 8.))
                                    Button.onClick (fun _ -> dispatch NewThread)
                                ]
                                DockPanel.create [
                                    DockPanel.children [
                                        TextBlock.create [
                                            DockPanel.dock Dock.Left
                                            TextBlock.width 36.
                                            TextBlock.text Chrome.modeShell
                                            TextBlock.foreground Theme.muted
                                            TextBlock.fontSize 12.
                                            TextBlock.verticalAlignment VerticalAlignment.Center
                                        ]
                                        ComboBox.create [
                                            ComboBox.horizontalAlignment HorizontalAlignment.Stretch
                                            ComboBox.dataItems ThreadRail.modeIds
                                            ComboBox.selectedItem model.Mode
                                            ComboBox.onSelectedItemChanged (fun item ->
                                                match item with
                                                | :? string as mode -> dispatch (ModeChanged mode)
                                                | _ -> ())
                                        ]
                                    ]
                                ]
                                TextBox.create [
                                    TextBox.placeHolderText "Filter threads"
                                    TextBox.minHeight 30.
                                    TextBox.text model.RailFilter
                                    TextBox.onTextChanged (RailFilterChanged >> dispatch)
                                ]
                                DockPanel.create [
                                    DockPanel.margin (Thickness(0., 2., 0., 0.))
                                    DockPanel.children [
                                        Button.create [
                                            DockPanel.dock Dock.Right
                                            Button.content (ThreadRail.archivedViewLabel model.ShowArchived)
                                            Button.fontSize 11.
                                            Button.padding (Thickness(6., 2.))
                                            Control.tip "Switch between active and archived threads"
                                            Button.onClick (fun _ -> dispatch ToggleArchivedView)
                                        ]
                                        TextBlock.create [
                                            TextBlock.text "Threads"
                                            TextBlock.foreground Theme.muted
                                            TextBlock.fontSize 11.
                                            TextBlock.fontWeight FontWeight.SemiBold
                                            TextBlock.verticalAlignment VerticalAlignment.Center
                                        ]
                                    ]
                                ]
                            ]
                        ]
                        Button.create [
                            DockPanel.dock Dock.Bottom
                            Button.content "模型提供商…"
                            Button.horizontalAlignment HorizontalAlignment.Stretch
                            Button.horizontalContentAlignment HorizontalAlignment.Left
                            Button.padding (Thickness(4., 6.))
                            Button.margin (Thickness(0., 8., 0., 0.))
                            Control.tip "Configure first-party provider credentials"
                            Button.onClick (fun _ -> openProviderSetup ())
                        ]
                        ScrollViewer.create [
                            ScrollViewer.horizontalScrollBarVisibility Primitives.ScrollBarVisibility.Disabled
                            ScrollViewer.content (
                                StackPanel.create [
                                    StackPanel.spacing 2.
                                    StackPanel.margin (Thickness(0., 8., 0., 0.))
                                    StackPanel.children (railRows model session model.SelectedThreadId dispatch)
                                ]
                            )
                        ]
                    ]
                ]
            )
        ]

    let inspector =
        Border.create [
            Border.background Theme.panel
            Border.borderBrush Theme.line
            Border.borderThickness (Thickness(1., 0., 0., 0.))
            Border.child (
                ScrollViewer.create [
                    ScrollViewer.content (
                        StackPanel.create [
                            StackPanel.margin 12.
                            StackPanel.spacing 10.
                            StackPanel.children (
                                match selected with
                                | None -> []
                                | Some thread -> inspectorChildren model dispatch thread)
                        ]
                    )
                ]
            )
        ]

    let headerInfo = Chrome.header selected
    let menuButton (label: string) (enabled: bool) (message: Msg) =
        Button.create [
            Button.content label
            Button.fontSize 12.
            Button.padding (Thickness(8., 4.))
            Button.margin (Thickness(0., 0., 4., 4.))
            Button.isEnabled enabled
            Button.onClick (fun _ ->
                dispatch ToggleHeaderMenu
                dispatch message)
        ]
        |> iview

    let hiddenHotkeys =
        [ Button.create [
              Button.width 0.
              Button.height 0.
              Button.opacity 0.
              Button.isHitTestVisible false
              Button.focusable false
              Button.hotKey CommandMenu.commandGesture
              Button.onClick (fun _ -> dispatch ToggleCommandMenu)
          ]
          |> iview
          Button.create [
              Button.width 0.
              Button.height 0.
              Button.opacity 0.
              Button.isHitTestVisible false
              Button.focusable false
              Button.hotKey CommandMenu.paletteGesture
              Button.onClick (fun _ -> dispatch ToggleCommandMenu)
          ]
          |> iview
          Button.create [
              Button.width 0.
              Button.height 0.
              Button.opacity 0.
              Button.isHitTestVisible false
              Button.focusable false
              Button.hotKey CommandMenu.newThreadGesture
              Button.onClick (fun _ -> dispatch NewThread)
          ]
          |> iview
          Button.create [
              Button.width 0.
              Button.height 0.
              Button.opacity 0.
              Button.isHitTestVisible false
              Button.focusable false
              Button.hotKey CommandMenu.bottomGesture
              Button.onClick (fun _ -> dispatch ToggleBottom)
          ]
          |> iview ]

    let headerActions =
        StackPanel.create [
            DockPanel.dock Dock.Right
            StackPanel.orientation Orientation.Horizontal
            StackPanel.spacing 4.
            StackPanel.children (
                hiddenHotkeys
                @ [ Button.create [
                        Button.content "☰"
                        Button.fontSize 15.
                        Button.padding (Thickness(8., 4.))
                        Button.background (if model.Chrome.RailOpen then (Theme.selected :> IBrush) else (Brushes.Transparent :> IBrush))
                        Control.tip "Threads (Ctrl+B)"
                        Button.hotKey Chrome.railGesture
                        Button.onClick (fun _ -> dispatch ToggleRail)
                    ]
                    |> iview
                    Button.create [
                        Button.content "Workspace"
                        Button.fontSize 12.
                        Button.padding (Thickness(8., 4.))
                        Button.background (if model.Chrome.WorkspaceOpen then (Theme.selected :> IBrush) else (Brushes.Transparent :> IBrush))
                        Control.tip "Workspace inspector (Ctrl+Alt+B)"
                        Button.hotKey Chrome.workspaceGesture
                        Button.onClick (fun _ -> dispatch ToggleWorkspace)
                    ]
                    |> iview
                    Button.create [
                        Button.content "⋯"
                        Button.fontSize 14.
                        Button.padding (Thickness(8., 3.))
                        Button.isEnabled selected.IsSome
                        Control.tip (if selected.IsSome then "Thread actions" else "Select a thread for actions")
                        Button.onClick (fun _ -> dispatch ToggleHeaderMenu)
                    ]
                    |> iview ])
        ]
        |> iview

    let titleContent =
        if headerInfo.Empty then
            TextBlock.create [
                TextBlock.text "No thread selected"
                TextBlock.foreground Theme.muted
                TextBlock.fontFamily Theme.display
                TextBlock.fontSize 21.
                TextBlock.verticalAlignment VerticalAlignment.Center
            ]
            |> iview
        else
            let titleEditor =
                if model.EditingTitle then
                    TextBox.create [
                        TextBox.text model.TitleDraft
                        TextBox.fontSize 20.
                        TextBox.padding (Thickness(4., 2.))
                        TextBox.onTextChanged (TitleDraftChanged >> dispatch)
                        TextBox.onKeyDown (fun args ->
                            if args.Key = Key.Enter && args.KeyModifiers = KeyModifiers.None then
                                args.Handled <- true
                                dispatch SetTitle
                            elif args.Key = Key.Escape then
                                args.Handled <- true
                                dispatch CancelRename)
                    ]
                    |> iview
                else
                    Button.create [
                        Button.horizontalAlignment HorizontalAlignment.Stretch
                        Button.horizontalContentAlignment HorizontalAlignment.Left
                        Button.background Brushes.Transparent
                        Button.borderThickness 0.
                        Button.padding (Thickness(0., 0., 0., 1.))
                        Control.tip (headerInfo.Title + " — click to rename")
                        Button.content (
                            TextBlock.create [
                                TextBlock.text headerInfo.Title
                                TextBlock.foreground Theme.text
                                TextBlock.fontFamily Theme.display
                                TextBlock.fontSize 22.
                                TextBlock.maxLines 1
                                TextBlock.textWrapping TextWrapping.NoWrap
                                TextBlock.textTrimming TextTrimming.CharacterEllipsis
                            ])
                        Button.onClick (fun _ -> dispatch EditTitle)
                    ]
                    |> iview
            let threadMenu =
                WrapPanel.create [
                    WrapPanel.orientation Orientation.Horizontal
                    WrapPanel.margin (Thickness(0., 6., 0., 0.))
                    WrapPanel.isVisible model.HeaderMenuOpen
                    WrapPanel.children (
                        match selected with
                        | None -> []
                        | Some thread ->
                            let busy = thread.ActiveTurn.IsSome
                            let fork =
                                match Inspector.lastCompleted thread with
                                | Some lastCompleted ->
                                    [ menuButton "Fork last completed" (not busy) (Fork(thread.Id, lastCompleted.Id)) ]
                                | None -> []
                            fork
                            @ [ menuButton "Rollback last" (not busy && not thread.Turns.IsEmpty) (Rollback thread.Id)
                                menuButton "Rollback two" (not busy && thread.Turns.Length >= 2) (RollbackTwo thread.Id)
                                menuButton "Compact" (not busy && not thread.Turns.IsEmpty) (Compact thread.Id)
                                menuButton "Forget grant" (not (List.isEmpty (ThreadGrants.live thread))) ForgetGrant
                                menuButton "Set workspace" (not busy) SetWorkspace
                                Button.create [
                                    Button.content "Delete"
                                    Button.classes [ "danger" ]
                                    Button.fontSize 12.
                                    Button.padding (Thickness(8., 4.))
                                    Button.margin (Thickness(0., 0., 0., 4.))
                                    Button.isEnabled (not busy)
                                    Button.onClick (fun _ ->
                                        dispatch ToggleHeaderMenu
                                        dispatch (Delete thread.Id))
                                ]
                                |> iview ])
                ]
                |> iview
            StackPanel.create [
                StackPanel.spacing 2.
                StackPanel.children [
                    titleEditor
                    Grid.create [
                        Grid.columnDefinitions "Auto,*"
                        Grid.children [
                            TextBlock.create [
                                Grid.column 0
                                TextBlock.text (Chrome.modeShell + " · " + ThreadRail.modeLabel headerInfo.Mode)
                                TextBlock.foreground Theme.muted
                                TextBlock.fontSize 12.
                                TextBlock.margin (Thickness(0., 0., 8., 0.))
                                TextBlock.textWrapping TextWrapping.NoWrap
                            ]
                            TextBlock.create [
                                Grid.column 1
                                TextBlock.text headerInfo.Workspace
                                TextBlock.foreground Theme.muted
                                TextBlock.fontSize 12.
                                TextBlock.maxLines 1
                                TextBlock.textWrapping TextWrapping.NoWrap
                                TextBlock.textTrimming TextTrimming.CharacterEllipsis
                                Control.tip headerInfo.Workspace
                            ]
                        ]
                    ]
                    threadMenu
                ]
            ]
            |> iview

    let header =
        Border.create [
            DockPanel.dock Dock.Top
            Border.background Theme.panel
            Border.borderBrush Theme.line
            Border.borderThickness (Thickness(0., 0., 0., 1.))
            Border.padding (Thickness(18., 9., 18., 8.))
            Border.child (
                DockPanel.create [
                    DockPanel.children [
                        headerActions
                        titleContent
                    ]
                ]
            )
        ]

    let bottomSlot =
        Border.create [
            DockPanel.dock Dock.Bottom
            Border.height (if model.Chrome.BottomOpen then 120. else 0.)
            Border.clipToBounds true
            Border.background Theme.panel
            Border.borderBrush Theme.line
            Border.borderThickness (Thickness(0., 1., 0., 0.))
            Border.child (
                TextBlock.create [
                    TextBlock.text "Bottom panel"
                    TextBlock.foreground Theme.muted
                    TextBlock.margin (Thickness 8.)
                    TextBlock.isVisible model.Chrome.BottomOpen
                ]
            )
        ]

    let center =
        DockPanel.create [
            DockPanel.children [
                header
                composer
                conversation
            ]
        ]

    let chromeGrid =
        let railOpen = model.Chrome.RailOpen
        let workspaceOpen = model.Chrome.WorkspaceOpen
        let railCols = string (int (System.Math.Round model.Chrome.RailWidth)) + ", 4"
        let workspaceCols = "4, " + string (int (System.Math.Round model.Chrome.WorkspaceWidth))
        let railChild column =
            Border.create [
                Grid.column column
                Border.child rail
            ]
            |> iview
        let workspaceChild column =
            Border.create [
                Grid.column column
                Border.child inspector
            ]
            |> iview
        let centerChild column =
            Border.create [
                Grid.column column
                Border.child center
            ]
            |> iview
        let defs, kids =
            match railOpen, workspaceOpen with
            | true, true ->
                railCols + ", *, " + workspaceCols,
                [
                    railChild 0
                    paneSplitter 1 0 Chrome.minRailWidth (SetRailWidth >> dispatch) |> iview
                    centerChild 2
                    paneSplitter 3 4 Chrome.minWorkspaceWidth (SetWorkspaceWidth >> dispatch) |> iview
                    workspaceChild 4
                ]
            | true, false ->
                railCols + ", *",
                [
                    railChild 0
                    paneSplitter 1 0 Chrome.minRailWidth (SetRailWidth >> dispatch) |> iview
                    centerChild 2
                ]
            | false, true ->
                "*, " + workspaceCols,
                [
                    centerChild 0
                    paneSplitter 1 2 Chrome.minWorkspaceWidth (SetWorkspaceWidth >> dispatch) |> iview
                    workspaceChild 2
                ]
            | false, false ->
                "*",
                [ centerChild 0 ]
        Grid.create [
            Grid.columnDefinitions defs
            Grid.children kids
        ]

    let shell =
        DockPanel.create [
        DockPanel.background Theme.background
        DockPanel.fontFamily Theme.ui
        DockPanel.focusable true
        DockPanel.onKeyDown (fun args ->
            if model.CommandMenuOpen && CommandMenu.isEscape args.Key then
                args.Handled <- true
                dispatch CloseCommandMenu
            elif CommandMenu.isCommandMenu args.Key args.KeyModifiers then
                args.Handled <- true
                dispatch ToggleCommandMenu
            elif CommandMenu.isNewThread args.Key args.KeyModifiers then
                args.Handled <- true
                dispatch NewThread
            elif CommandMenu.isPrevThread args.Key args.KeyModifiers then
                args.Handled <- true
                dispatch PrevThread
            elif CommandMenu.isNextThread args.Key args.KeyModifiers then
                args.Handled <- true
                dispatch NextThread
            elif CommandMenu.isToggleBottom args.Key args.KeyModifiers then
                args.Handled <- true
                dispatch ToggleBottom
            elif CommandMenu.isTogglePin args.Key args.KeyModifiers then
                args.Handled <- true
                match model.SelectedThreadId with
                | Some threadId -> dispatch (TogglePin threadId)
                | None -> ()
            elif CommandMenu.isRename args.Key args.KeyModifiers then
                args.Handled <- true
                match model.SelectedThreadId with
                | Some threadId -> dispatch (StartRename threadId)
                | None -> ()
            else
                match CommandMenu.jumpIndex args.Key args.KeyModifiers with
                | Some index ->
                    args.Handled <- true
                    dispatch (JumpThread index)
                | None -> ())
        DockPanel.children [
            bottomSlot
            chromeGrid
        ]
    ]

    let commandPalette =
        Border.create [
            Border.isVisible model.CommandMenuOpen
            Border.horizontalAlignment HorizontalAlignment.Center
            Border.verticalAlignment VerticalAlignment.Top
            Border.margin (Thickness(0., 48., 0., 0.))
            Border.background Theme.panel
            Border.borderBrush Theme.line
            Border.borderThickness (Thickness 1.)
            Border.padding 12.
            Border.minWidth 360.
            Border.child (
                StackPanel.create [
                    StackPanel.spacing 8.
                    StackPanel.children (
                        [ TextBox.create [
                              TextBox.placeHolderText "Run a command"
                              TextBox.text model.CommandQuery
                              TextBox.onTextChanged (CommandQueryChanged >> dispatch)
                              TextBox.onKeyDown (fun args ->
                                  if args.Key = Key.Escape then
                                      args.Handled <- true
                                      dispatch CloseCommandMenu
                                  elif args.Key = Key.Enter then
                                      args.Handled <- true
                                      match CommandMenu.filtered model.CommandQuery with
                                      | head :: _ -> dispatch (RunCommand head.Id)
                                      | [] -> ())
                          ]
                          |> iview ]
                        @ (CommandMenu.filtered model.CommandQuery
                           |> List.map (fun item ->
                               Button.create [
                                   Button.content (
                                       if item.Keys = "" then item.Title
                                       else item.Title + "  " + item.Keys)
                                   Button.horizontalAlignment HorizontalAlignment.Stretch
                                   Button.horizontalContentAlignment HorizontalAlignment.Left
                                   Button.onClick (fun _ -> dispatch (RunCommand item.Id))
                               ]
                               |> iview))
                    )
                ]
            )
        ]

    Grid.create [
        Grid.children [
            shell |> iview
            commandPalette |> iview
        ]
    ]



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

    [ [ "snapshot" ], snapshotSub ]
