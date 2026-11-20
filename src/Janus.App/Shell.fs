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
      Marks: ThreadRail.Marks }

type Msg =
    | Snapshot
    | WorkspaceChanged of string
    | ComposerChanged of string
    | ModeChanged of string
    | SelectThread of string
    | TitleDraftChanged of string
    | SetTitle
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
    | ToggleArchive of threadId: string
    | ToggleArchivedView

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
      Marks = ThreadRail.emptyMarks },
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
                Revision = model.Revision + 1
                Marks = ThreadRail.forget threadId model.Marks }, Cmd.none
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
                { model with Status = status }, Cmd.none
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
        let rows = ThreadRail.rows model.Client.Snapshot model.SelectedThreadId model.RailFilter model.Marks
        match ThreadRail.neighbor rows model.SelectedThreadId 1 with
        | Some id -> update (SelectThread id) model
        | None -> model, Cmd.none
    | PrevThread ->
        let rows = ThreadRail.rows model.Client.Snapshot model.SelectedThreadId model.RailFilter model.Marks
        match ThreadRail.neighbor rows model.SelectedThreadId -1 with
        | Some id -> update (SelectThread id) model
        | None -> model, Cmd.none
    | TogglePin threadId ->
        { model with Marks = ThreadRail.togglePin threadId model.Marks }, Cmd.none
    | ToggleArchive threadId ->
        { model with Marks = ThreadRail.toggleArchive threadId model.Marks }, Cmd.none
    | ToggleArchivedView ->
        { model with Marks = { model.Marks with ShowArchived = not model.Marks.ShowArchived } }, Cmd.none
    | JumpThread index ->
        let rows = ThreadRail.rows model.Client.Snapshot model.SelectedThreadId model.RailFilter model.Marks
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
        Border.background Theme.line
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

let private conversationChildren dispatch (thread: Thread option) =
    match thread with
    | None ->
        [ TextBlock.create [
              TextBlock.text "Create a thread to begin."
              TextBlock.foreground Theme.muted
              TextBlock.fontSize 16.
              TextBlock.margin (Thickness(0., 24., 0., 0.))
          ]
          |> iview ]
    | Some t when t.Turns.IsEmpty ->
        [ TextBlock.create [
              TextBlock.text "No turns yet. Write a prompt below to start."
              TextBlock.foreground Theme.muted
              TextBlock.fontSize 16.
              TextBlock.margin (Thickness(0., 24., 0., 0.))
          ]
          |> iview ]
    | Some t ->
        let pendingHeader =
            if Conversation.pending t |> List.isEmpty then
                []
            else
                [ TextBlock.create [
                      TextBlock.text "Needs approval"
                      TextBlock.foreground Theme.approvalLine
                      TextBlock.fontWeight FontWeight.SemiBold
                  ]
                  |> iview ]
        let pendingCards =
            Conversation.pending t |> List.map (itemDispatch t.Id dispatch)
        let turnCards =
            Conversation.sections t
            |> List.collect (fun section ->
                let header =
                    DockPanel.create [
                        DockPanel.children [
                            StackPanel.create [
                                DockPanel.dock Dock.Right
                                StackPanel.orientation Orientation.Horizontal
                                StackPanel.spacing 8.
                                StackPanel.children [
                                    Button.create [
                                        Button.content "Fork"
                                        Button.isEnabled section.CanFork
                                        Button.onClick (fun _ ->
                                            dispatch (Fork(t.Id, section.Turn.Id)))
                                    ]
                                    Button.create [
                                        Button.content "Retry"
                                        Button.isVisible section.CanRetry
                                        Button.isEnabled section.CanRetry
                                        Button.onClick (fun _ -> dispatch (Retry t.Id))
                                    ]
                                ]
                            ]
                            TextBlock.create [
                                TextBlock.text section.Headline
                                TextBlock.fontWeight FontWeight.SemiBold
                                TextBlock.foreground Theme.muted
                                TextBlock.verticalAlignment VerticalAlignment.Center
                            ]
                        ]
                    ]
                    |> iview
                header :: (section.Blocks |> List.map (itemDispatch t.Id dispatch)))
        pendingHeader @ pendingCards @ turnCards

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
                        Button.background (if model.Chrome.WorkspaceTab = tab then Theme.selected else Theme.card)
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

let private threadRowMenu (marks: ThreadRail.Marks) (row: ThreadRail.Row) dispatch =
    ContextMenu.create [
        ContextMenu.viewItems [
            MenuItem.create [
                MenuItem.header (ThreadRail.pinLabel (ThreadRail.isPinned marks row.Id))
                MenuItem.onClick (fun _ -> dispatch (TogglePin row.Id))
            ]
            MenuItem.create [
                MenuItem.header (ThreadRail.archiveLabel (ThreadRail.isArchived marks row.Id))
                MenuItem.onClick (fun _ -> dispatch (ToggleArchive row.Id))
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
    ThreadRail.rows session selectedId model.RailFilter model.Marks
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
                Button.horizontalContentAlignment HorizontalAlignment.Left
                Button.background (if row.Selected then Theme.selected else Theme.card)
                Button.onClick (fun _ -> dispatch (SelectThread row.Id))
                Button.contextMenu (threadRowMenu model.Marks row dispatch)
                Button.content (
                    StackPanel.create [
                        StackPanel.spacing 2.
                        StackPanel.children [
                            TextBlock.create [
                                TextBlock.text row.Title
                                TextBlock.foreground Theme.text
                                TextBlock.textWrapping TextWrapping.NoWrap
                            ]
                            TextBlock.create [
                                TextBlock.text (
                                    let parts =
                                        [ ThreadRail.modeLabel row.Mode
                                          ThreadRail.badge row
                                          ThreadRail.markText model.Marks row.Id ]
                                        |> List.filter (fun part -> part <> "")
                                    String.concat " · " parts)
                                TextBlock.foreground Theme.muted
                                TextBlock.fontSize 11.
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

    let conversation =
        ScrollViewer.create [
            ScrollViewer.horizontalScrollBarVisibility Primitives.ScrollBarVisibility.Disabled
            ScrollViewer.background Theme.background
            ScrollViewer.content (
                StackPanel.create [
                    StackPanel.margin (Thickness 16.)
                    StackPanel.spacing 14.
                    StackPanel.children (conversationChildren dispatch selected)
                ]
            )
        ]

    let composer =
        Border.create [
            DockPanel.dock Dock.Bottom
            Border.background Theme.panel
            Border.borderBrush Theme.line
            Border.borderThickness (Thickness(0., 1., 0., 0.))
            Border.padding (Thickness 12.)
            Border.child (
                StackPanel.create [
                    StackPanel.spacing 8.
                    StackPanel.children [
                        StackPanel.create [
                            StackPanel.orientation Orientation.Horizontal
                            StackPanel.spacing 8.
                            StackPanel.isVisible (not queued.IsEmpty)
                            StackPanel.children [
                                TextBlock.create [
                                    TextBlock.text (
                                        match queued with
                                        | head :: rest ->
                                            let extra =
                                                if rest.IsEmpty then ""
                                                else sprintf " +%d" rest.Length
                                            "Queued: " + head + extra
                                        | [] -> "")
                                    TextBlock.foreground Theme.muted
                                    TextBlock.textWrapping TextWrapping.Wrap
                                    TextBlock.verticalAlignment VerticalAlignment.Center
                                ]
                                Button.create [
                                    Button.content "Drop Queue"
                                    Button.onClick (fun _ -> dispatch DropQueue)
                                ]
                                Button.create [
                                    Button.content "Clear Queue"
                                    Button.onClick (fun _ -> dispatch ClearQueue)
                                ]
                            ]
                        ]
                        StackPanel.create [
                            StackPanel.orientation Orientation.Horizontal
                            StackPanel.spacing 8.
                            StackPanel.isVisible model.ComposerMenuOpen
                            StackPanel.children [
                                Button.create [
                                    Button.content "Queue"
                                    Button.isEnabled (ComposerBar.canQueue selected model.Composer)
                                    Button.onClick (fun _ ->
                                        dispatch ToggleComposerMenu
                                        dispatch Queue)
                                ]
                                Button.create [
                                    Button.content "Stop Turn"
                                    Button.isEnabled (ComposerBar.canStop selected)
                                    Button.onClick (fun _ ->
                                        dispatch ToggleComposerMenu
                                        dispatch StopTurn)
                                ]
                                Button.create [
                                    Button.content "Cancel"
                                    Button.isEnabled (ComposerBar.canStop selected)
                                    Button.onClick (fun _ ->
                                        dispatch ToggleComposerMenu
                                        match model.SelectedThreadId with
                                        | Some threadId -> dispatch (Cancel threadId)
                                        | None -> ())
                                ]
                            ]
                        ]
                        DockPanel.create [
                            DockPanel.children [
                                StackPanel.create [
                                    DockPanel.dock Dock.Right
                                    StackPanel.orientation Orientation.Horizontal
                                    StackPanel.spacing 8.
                                    StackPanel.margin (Thickness(8., 0., 0., 0.))
                                    StackPanel.children [
                                        Button.create [
                                            Button.content (ComposerBar.label primary)
                                            Button.isEnabled (ComposerBar.sendEnabled primary)
                                            Button.onClick (fun _ -> dispatch Send)
                                        ]
                                        Button.create [
                                            Button.content "..."
                                            Button.onClick (fun _ -> dispatch ToggleComposerMenu)
                                        ]
                                    ]
                                ]
                                TextBox.create [
                                    TextBox.placeHolderText "Ask Janus to edit the workspace"
                                    TextBox.text model.Composer
                                    TextBox.minHeight 64.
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
                            ]
                        ]
                    ]
                ]
            )
        ]

    let status =
        TextBlock.create [
            DockPanel.dock Dock.Bottom
            TextBlock.margin (Thickness(12., 4., 12., 8.))
            TextBlock.foreground Theme.muted
            TextBlock.fontSize 11.
            TextBlock.text (
                let queuedText =
                    match selected with
                    | Some thread when not (String.IsNullOrEmpty thread.QueuedTextOrNull) ->
                        "  queued: " + thread.QueuedTextOrNull
                    | _ -> ""
                sprintf "%s%s  (rev %d)" model.Status queuedText model.Revision)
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
                            StackPanel.spacing 8.
                            StackPanel.children [
                                TextBlock.create [
                                    TextBlock.text Chrome.modeShell
                                    TextBlock.foreground Theme.muted
                                    TextBlock.fontSize 11.
                                ]
                                DockPanel.create [
                                    DockPanel.children [
                                        ComboBox.create [
                                            DockPanel.dock Dock.Right
                                            ComboBox.width 110.
                                            ComboBox.dataItems ThreadRail.modeIds
                                            ComboBox.selectedItem model.Mode
                                            ComboBox.onSelectedItemChanged (fun item ->
                                                match item with
                                                | :? string as mode -> dispatch (ModeChanged mode)
                                                | _ -> ())
                                        ]
                                        Button.create [
                                            Button.content "New thread"
                                            Button.horizontalAlignment HorizontalAlignment.Stretch
                                            Button.onClick (fun _ -> dispatch NewThread)
                                        ]
                                    ]
                                ]
                                TextBox.create [
                                    TextBox.placeHolderText "Filter threads"
                                    TextBox.text model.RailFilter
                                    TextBox.onTextChanged (RailFilterChanged >> dispatch)
                                ]
                                Button.create [
                                    Button.content (ThreadRail.archivedViewLabel model.Marks.ShowArchived)
                                    Button.horizontalAlignment HorizontalAlignment.Stretch
                                    Button.onClick (fun _ -> dispatch ToggleArchivedView)
                                ]
                            ]
                        ]
                        ScrollViewer.create [
                            ScrollViewer.content (
                                StackPanel.create [
                                    StackPanel.spacing 4.
                                    StackPanel.margin (Thickness(0., 12., 0., 0.))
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
    let header =
        Border.create [
            DockPanel.dock Dock.Top
            Border.background Theme.panel
            Border.borderBrush Theme.line
            Border.borderThickness (Thickness(0., 0., 0., 1.))
            Border.padding (Thickness(16., 10., 16., 10.))
            Border.child (
                DockPanel.create [
                    DockPanel.children [
                        StackPanel.create [
                            DockPanel.dock Dock.Right
                            StackPanel.orientation Orientation.Horizontal
                            StackPanel.spacing 8.
                            StackPanel.children [
                                Button.create [
                                    Button.width 0.
                                    Button.height 0.
                                    Button.opacity 0.
                                    Button.isHitTestVisible false
                                    Button.hotKey Chrome.railGesture
                                    Button.onClick (fun _ -> dispatch ToggleRail)
                                ]
                                Button.create [
                                    Button.width 0.
                                    Button.height 0.
                                    Button.opacity 0.
                                    Button.isHitTestVisible false
                                    Button.hotKey Chrome.workspaceGesture
                                    Button.onClick (fun _ -> dispatch ToggleWorkspace)
                                ]
                                Button.create [
                                    Button.width 0.
                                    Button.height 0.
                                    Button.opacity 0.
                                    Button.isHitTestVisible false
                                    Button.hotKey CommandMenu.commandGesture
                                    Button.onClick (fun _ -> dispatch ToggleCommandMenu)
                                ]
                                Button.create [
                                    Button.width 0.
                                    Button.height 0.
                                    Button.opacity 0.
                                    Button.isHitTestVisible false
                                    Button.hotKey CommandMenu.paletteGesture
                                    Button.onClick (fun _ -> dispatch ToggleCommandMenu)
                                ]
                                Button.create [
                                    Button.width 0.
                                    Button.height 0.
                                    Button.opacity 0.
                                    Button.isHitTestVisible false
                                    Button.hotKey CommandMenu.newThreadGesture
                                    Button.onClick (fun _ -> dispatch NewThread)
                                ]
                                Button.create [
                                    Button.width 0.
                                    Button.height 0.
                                    Button.opacity 0.
                                    Button.isHitTestVisible false
                                    Button.hotKey CommandMenu.bottomGesture
                                    Button.onClick (fun _ -> dispatch ToggleBottom)
                                ]
                            ]
                        ]
                        if headerInfo.Empty then
                            TextBlock.create [
                                TextBlock.text "No thread selected"
                                TextBlock.foreground Theme.muted
                            ]
                        else
                            StackPanel.create [
                                StackPanel.spacing 4.
                                StackPanel.children [
                                    DockPanel.create [
                                        DockPanel.children [
                                            Button.create [
                                                DockPanel.dock Dock.Right
                                                Button.content "..."
                                                Button.onClick (fun _ -> dispatch ToggleHeaderMenu)
                                            ]
                                            if model.EditingTitle then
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
                                            else
                                                Button.create [
                                                    Button.content headerInfo.Title
                                                    Button.horizontalContentAlignment HorizontalAlignment.Left
                                                    Button.fontSize 16.
                                                    Button.fontWeight FontWeight.SemiBold
                                                    Button.onClick (fun _ -> dispatch EditTitle)
                                                ]
                                        ]
                                    ]
                                    TextBlock.create [
                                        TextBlock.text (Chrome.headerLine headerInfo (ThreadRail.modeLabel headerInfo.Mode))
                                        TextBlock.foreground Theme.muted
                                        TextBlock.fontSize 12.
                                        TextBlock.textWrapping TextWrapping.NoWrap
                                    ]
                                    StackPanel.create [
                                        StackPanel.spacing 4.
                                        StackPanel.isVisible model.HeaderMenuOpen
                                        StackPanel.children (
                                            match selected with
                                            | None -> []
                                            | Some thread ->
                                                let busy = thread.ActiveTurn.IsSome
                                                let fork =
                                                    match Inspector.lastCompleted thread with
                                                    | Some lastCompleted ->
                                                        [ Button.create [
                                                              Button.content "Fork last completed"
                                                              Button.isEnabled (not busy)
                                                              Button.onClick (fun _ ->
                                                                  dispatch ToggleHeaderMenu
                                                                  dispatch (Fork(thread.Id, lastCompleted.Id)))
                                                          ]
                                                          |> iview ]
                                                    | None -> []
                                                fork
                                                @ [ Button.create [
                                                        Button.content "Rollback last"
                                                        Button.isEnabled (not busy && not thread.Turns.IsEmpty)
                                                        Button.onClick (fun _ ->
                                                            dispatch ToggleHeaderMenu
                                                            dispatch (Rollback thread.Id))
                                                    ]
                                                    |> iview
                                                    Button.create [
                                                        Button.content "Rollback two"
                                                        Button.isEnabled (not busy && thread.Turns.Length >= 2)
                                                        Button.onClick (fun _ ->
                                                            dispatch ToggleHeaderMenu
                                                            dispatch (RollbackTwo thread.Id))
                                                    ]
                                                    |> iview
                                                    Button.create [
                                                        Button.content "Compact"
                                                        Button.isEnabled (not busy && not thread.Turns.IsEmpty)
                                                        Button.onClick (fun _ ->
                                                            dispatch ToggleHeaderMenu
                                                            dispatch (Compact thread.Id))
                                                    ]
                                                    |> iview
                                                    Button.create [
                                                        Button.content "Forget grant"
                                                        Button.isEnabled (not (List.isEmpty (ThreadGrants.live thread)))
                                                        Button.onClick (fun _ ->
                                                            dispatch ToggleHeaderMenu
                                                            dispatch ForgetGrant)
                                                    ]
                                                    |> iview
                                                    Button.create [
                                                        Button.content "Set workspace"
                                                        Button.isEnabled (not busy)
                                                        Button.onClick (fun _ ->
                                                            dispatch ToggleHeaderMenu
                                                            dispatch SetWorkspace)
                                                    ]
                                                    |> iview
                                                    Button.create [
                                                        Button.content "Delete"
                                                        Button.isEnabled (not busy)
                                                        Button.onClick (fun _ ->
                                                            dispatch ToggleHeaderMenu
                                                            dispatch (Delete thread.Id))
                                                    ]
                                                    |> iview ]
                                        )
                                    ]
                                ]
                            ]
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
                status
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
            elif Chrome.isToggleWorkspace args.Key args.KeyModifiers then
                args.Handled <- true
                dispatch ToggleWorkspace
            elif Chrome.isToggleRail args.Key args.KeyModifiers then
                args.Handled <- true
                dispatch ToggleRail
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
        { new IDisposable with
            member _.Dispose() = model.Client.SnapshotChanged.RemoveHandler handler }

    [ [ "snapshot" ], snapshotSub ]
