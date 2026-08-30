module Janus.App.Shell

open System
open System.IO
open Avalonia.Controls
open Avalonia.FuncUI.DSL
open Avalonia.Layout
open Avalonia.Media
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
      Revision: int }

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
      Composer = "Add janus-0.1 to the end of README.md, then run git diff."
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
      Revision = 0 },
    Cmd.none

let private newThreadTitle (draft: string) =
    let cleaned = draft.Replace("\r", "").Replace("\n", "").Trim()
    if String.IsNullOrWhiteSpace cleaned then "Thread" else cleaned

let private firstUserText (turn: Turn) =
    turn.Items
    |> List.tryPick (function
        | UserMessage(_, text) -> Some text
        | _ -> None)

let update (msg: Msg) (model: Model) =

    match msg with
    | Snapshot -> { model with Revision = model.Revision + 1 }, Cmd.none
    | WorkspaceChanged path -> { model with Workspace = path }, Cmd.none
    | ComposerChanged text -> { model with Composer = text }, Cmd.none
    | SelectThread id ->
        let title =
            match model.Client.FindThread id with
            | null -> ""
            | thread -> thread.Title
        { model with SelectedThreadId = Some id; TitleDraft = title }, Cmd.none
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
            { model with Status = status; Revision = if ok then model.Revision + 1 else model.Revision }, Cmd.none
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
                { model with Composer = ""; Status = "Steered."; Revision = model.Revision + 1 }, Cmd.none
            else
                let status = if isNull error then "Could not steer." else string error
                { model with Status = status }, Cmd.none
        | Some threadId ->
            let mutable error = null
            if model.Client.TryStartTurn(threadId, model.Composer, &error) then
                { model with Composer = ""; Status = "Turn started."; Revision = model.Revision + 1 }, Cmd.none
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

let view (model: Model) dispatch =
    let threads = model.Client.Snapshot.Threads
    let selected =
        model.SelectedThreadId
        |> Option.bind model.Client.Snapshot.TryThread

    let sendingDisabled = selected.IsNone

    DockPanel.create [
        DockPanel.children [
            TextBlock.create [
                DockPanel.dock Dock.Bottom
                TextBlock.margin 8.
                TextBlock.text (
                    let queued =
                        match selected with
                        | Some thread when not (String.IsNullOrEmpty thread.QueuedTextOrNull) -> "  queued: " + thread.QueuedTextOrNull
                        | _ -> ""
                    sprintf "%s%s  (rev %d)" model.Status queued model.Revision)
            ]
            StackPanel.create [
                DockPanel.dock Dock.Bottom
                StackPanel.orientation Orientation.Horizontal
                StackPanel.margin 8.
                StackPanel.spacing 8.
                StackPanel.children [
                    TextBox.create [
                        TextBox.width 640.
                        TextBox.watermark "Ask Janus to edit the workspace"
                        TextBox.text model.Composer
                        TextBox.isEnabled (not sendingDisabled)
                        TextBox.onTextChanged (ComposerChanged >> dispatch)
                    ]
                    Button.create [
                        Button.content "Send"
                        Button.isEnabled (not sendingDisabled)
                        Button.onClick (fun _ -> dispatch Send)
                    ]
                    Button.create [
                        Button.content "Queue"
                        Button.isEnabled (
                            match selected with
                            | Some thread -> thread.ActiveTurn.IsSome && not (String.IsNullOrWhiteSpace model.Composer)
                            | None -> false)
                        Button.onClick (fun _ -> dispatch Queue)
                    ]
                    Button.create [
                        Button.content "Clear Queue"
                        Button.isEnabled selected.IsSome
                        Button.onClick (fun _ -> dispatch ClearQueue)
                    ]
                    Button.create [
                        Button.content "Drop Queue"
                        Button.isEnabled selected.IsSome
                        Button.onClick (fun _ -> dispatch DropQueue)
                    ]
                    Button.create [
                        Button.content "Stop Turn"
                        Button.isEnabled (
                            match selected with
                            | Some thread -> thread.ActiveTurn.IsSome
                            | None -> false)
                        Button.onClick (fun _ -> dispatch StopTurn)
                    ]
                    Button.create [
                        Button.content "Cancel"
                        Button.isEnabled (
                            match selected with
                            | Some thread -> thread.ActiveTurn.IsSome
                            | None -> false)
                        Button.onClick (fun _ ->
                            match model.SelectedThreadId with
                            | Some threadId -> dispatch (Cancel threadId)
                            | None -> ())
                    ]
                ]
            ]
            StackPanel.create [
                DockPanel.dock Dock.Left
                StackPanel.width 260.
                StackPanel.margin 8.
                StackPanel.spacing 8.
                StackPanel.children [
                    TextBlock.create [ TextBlock.text "Workspace" ]
                    TextBox.create [
                        TextBox.text model.Workspace
                        TextBox.onTextChanged (WorkspaceChanged >> dispatch)
                    ]
                    TextBlock.create [ TextBlock.text ("Mode: " + model.Mode) ]
                    StackPanel.create [
                        StackPanel.orientation Orientation.Horizontal
                        StackPanel.spacing 8.
                        StackPanel.children [
                            Button.create [
                                Button.content "Coding"
                                Button.onClick (fun _ -> dispatch (ModeChanged "coding"))
                            ]
                            Button.create [
                                Button.content "CoWork"
                                Button.onClick (fun _ -> dispatch (ModeChanged "cowork"))
                            ]
                            Button.create [
                                Button.content "External"
                                Button.onClick (fun _ -> dispatch (ModeChanged "external"))
                            ]
                        ]
                    ]
                    Button.create [
                        Button.content "New thread"
                        Button.onClick (fun _ -> dispatch NewThread)
                    ]
                    yield!
                        threads
                        |> List.map (fun thread ->
                            Button.create [
                                Button.content (ThreadLabel.threadLabel model.Client.Snapshot thread)
                                Button.onClick (fun _ -> dispatch (SelectThread thread.Id))
                            ]
                            :> Avalonia.FuncUI.Types.IView)
                ]
            ]
            ScrollViewer.create [
                ScrollViewer.content (
                    StackPanel.create [
                        StackPanel.margin 12.
                        StackPanel.spacing 10.
                        StackPanel.children [
                            match selected with
                            | None -> TextBlock.create [ TextBlock.text "Create a thread to begin." ]
                            | Some thread ->
                                let busy = thread.ActiveTurn.IsSome
                                TextBlock.create [
                                    TextBlock.fontSize 18.
                                    TextBlock.text (ThreadLabel.threadLabel model.Client.Snapshot thread + " — " + thread.Workspace)
                                ]
                                StackPanel.create [
                                    StackPanel.orientation Orientation.Horizontal
                                    StackPanel.spacing 8.
                                    StackPanel.children [
                                        TextBox.create [
                                            TextBox.width 320.
                                            TextBox.text model.TitleDraft
                                            TextBox.onTextChanged (TitleDraftChanged >> dispatch)
                                        ]
                                        Button.create [
                                            Button.content "Set title"
                                            Button.onClick (fun _ -> dispatch SetTitle)
                                        ]
                                        Button.create [
                                            Button.content "Set workspace"
                                            Button.isEnabled (not busy)
                                            Button.onClick (fun _ -> dispatch SetWorkspace)
                                        ]
                                        Button.create [
                                            Button.content "Delete"
                                            Button.isEnabled (not busy)
                                            Button.onClick (fun _ -> dispatch (Delete thread.Id))
                                        ]
                                    ]
                                ]
                                StackPanel.create [
                                    StackPanel.orientation Orientation.Horizontal
                                    StackPanel.spacing 8.
                                    StackPanel.children [
                                        TextBox.create [
                                            TextBox.width 120.
                                            TextBox.text model.McpName
                                            TextBox.watermark "MCP name"
                                            TextBox.onTextChanged (McpNameChanged >> dispatch)
                                        ]
                                        TextBox.create [
                                            TextBox.width 160.
                                            TextBox.text model.McpCommand
                                            TextBox.watermark "MCP command"
                                            TextBox.onTextChanged (McpCommandChanged >> dispatch)
                                        ]
                                        TextBox.create [
                                            TextBox.width 160.
                                            TextBox.text model.McpArgs
                                            TextBox.watermark "MCP args"
                                            TextBox.onTextChanged (McpArgsChanged >> dispatch)
                                        ]
                                        Button.create [
                                            Button.content "Attach MCP"
                                            Button.onClick (fun _ -> dispatch Attach)
                                        ]
                                        Button.create [
                                            Button.content "Clear MCP"
                                            Button.onClick (fun _ -> dispatch ClearMcp)
                                        ]
                                        Button.create [
                                            Button.content "Detach MCP"
                                            Button.onClick (fun _ -> dispatch Detach)
                                        ]
                                    ]
                                ]

                                TextBlock.create [
                                    TextBlock.fontWeight FontWeight.Bold
                                    TextBlock.text "Changesets"
                                ]
                                for changeset in model.Client.Snapshot.ChangesetsFor thread.Id do
                                    let files =
                                        changeset.Files
                                        |> List.map (fun file -> file.Path)
                                        |> String.concat ", "
                                    TextBlock.create [
                                        TextBlock.textWrapping TextWrapping.Wrap
                                        TextBlock.text (sprintf "Turn %s: %s" changeset.TurnId files)
                                    ]
                                StackPanel.create [
                                    StackPanel.orientation Orientation.Horizontal
                                    StackPanel.spacing 8.
                                    StackPanel.children [
                                        match
                                            thread.Turns
                                            |> List.tryFindBack (fun turn -> turn.Status = Completed)
                                        with
                                        | Some lastCompleted ->
                                            Button.create [
                                                Button.content "Fork thread"
                                                Button.isEnabled (not busy)
                                                Button.onClick (fun _ ->
                                                    dispatch (Fork(thread.Id, lastCompleted.Id)))
                                            ]
                                        | None -> ()
                                        Button.create [
                                            Button.content "Rollback last turn"
                                            Button.isEnabled (not busy && not thread.Turns.IsEmpty)
                                            Button.onClick (fun _ -> dispatch (Rollback thread.Id))
                                        ]
                                        Button.create [
                                            Button.content "Rollback 2 turns"
                                            Button.isEnabled (not busy)
                                            Button.onClick (fun _ -> dispatch (RollbackTwo thread.Id))
                                        ]
                                        Button.create [
                                            Button.content "Compact"
                                            Button.isEnabled (not busy && not thread.Turns.IsEmpty)
                                            Button.onClick (fun _ -> dispatch (Compact thread.Id))
                                        ]
                                        Button.create [
                                            Button.content "Forget grant"
                                            Button.isEnabled (not (List.isEmpty (ThreadGrants.live thread)))
                                            Button.onClick (fun _ -> dispatch ForgetGrant)
                                        ]
                                    ]
                                ]
                                for turn in thread.Turns do
                                    StackPanel.create [
                                        StackPanel.orientation Orientation.Horizontal
                                        StackPanel.spacing 8.
                                        StackPanel.children [
                                            TextBlock.create [
                                                TextBlock.fontWeight FontWeight.Bold
                                                TextBlock.verticalAlignment VerticalAlignment.Center
                                                TextBlock.text (TurnRow.text turn)

                                            ]
                                            Button.create [
                                                Button.content "Fork"
                                                Button.isEnabled (not busy && turn.Status = Completed)
                                                Button.onClick (fun _ -> dispatch (Fork(thread.Id, turn.Id)))
                                            ]
                                            match List.tryLast thread.Turns with
                                            | Some last when last.Id = turn.Id && (turn.Status = Failed || turn.Status = Aborted || turn.Status = Completed) ->
                                                Button.create [
                                                    Button.content "Retry"
                                                    Button.isEnabled (not busy && (firstUserText turn).IsSome)
                                                    Button.onClick (fun _ -> dispatch (Retry thread.Id))
                                                ]
                                            | _ -> ()
                                        ]
                                    ]
                                    for item in turn.Items do
                                        TextBlock.create [
                                            TextBlock.textWrapping TextWrapping.Wrap
                                            TextBlock.text (Item.text item)
                                        ]
                                        match item, thread.ActiveTurn with
                                        | Approval(_, approvalId, _, _, ApprovalStatus.Pending), Some current when current.Id = turn.Id ->
                                            StackPanel.create [
                                                StackPanel.orientation Orientation.Horizontal
                                                StackPanel.spacing 8.
                                                StackPanel.children [
                                                    Button.create [
                                                        Button.content "Accept"
                                                        Button.onClick (fun _ ->
                                                            dispatch (Approve(thread.Id, approvalId, true)))
                                                    ]
                                                    Button.create [
                                                        Button.content "Decline"
                                                        Button.onClick (fun _ ->
                                                            dispatch (Approve(thread.Id, approvalId, false)))
                                                    ]
                                                    Button.create [
                                                        Button.content "Accept for thread"
                                                        Button.onClick (fun _ ->
                                                            dispatch (AcceptForThread(thread.Id, approvalId)))
                                                    ]
                                                ]
                                            ]
                                        | _ -> ()
                        ]
                    ]
                )
            ]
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

