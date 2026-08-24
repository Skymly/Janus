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

type Model =
    { Host: JanusHost
      Workspace: string
      Composer: string
      SelectedThreadId: string option
      Status: string
      Revision: int }

type Msg =
    | Snapshot
    | WorkspaceChanged of string
    | ComposerChanged of string
    | SelectThread of string
    | NewThread
    | Send
    | Approve of threadId: string * approvalId: string * accepted: bool

let init (host: JanusHost) workspace =
    let selected =
        host.Snapshot.Threads
        |> List.tryLast
        |> Option.map (fun thread -> thread.Id)

    { Host = host
      Workspace = workspace
      Composer = "Add janus-0.1 to the end of README.md, then run git diff."
      SelectedThreadId = selected
      Status = "Ready"
      Revision = 0 },
    Cmd.none

let update (msg: Msg) (model: Model) =
    match msg with
    | Snapshot -> { model with Revision = model.Revision + 1 }, Cmd.none
    | WorkspaceChanged path -> { model with Workspace = path }, Cmd.none
    | ComposerChanged text -> { model with Composer = text }, Cmd.none
    | SelectThread id -> { model with SelectedThreadId = Some id }, Cmd.none
    | NewThread ->
        if String.IsNullOrWhiteSpace model.Workspace || not (Directory.Exists model.Workspace) then
            { model with Status = "Choose an existing workspace folder first." }, Cmd.none
        else
            let id = model.Host.CreateThread("Thread", model.Workspace)
            { model with SelectedThreadId = Some id; Status = "Thread created."; Revision = model.Revision + 1 }, Cmd.none
    | Send ->
        match model.SelectedThreadId with
        | None -> { model with Status = "Create a thread first." }, Cmd.none
        | Some _ when String.IsNullOrWhiteSpace model.Composer ->
            { model with Status = "Write a prompt first." }, Cmd.none
        | Some threadId when model.Host.IsTurnActive threadId ->
            { model with Status = "A turn is already in progress." }, Cmd.none
        | Some threadId ->
            let mutable error = null
            if model.Host.TryStartTurn(threadId, model.Composer, &error) then
                { model with Composer = ""; Status = "Turn started."; Revision = model.Revision + 1 }, Cmd.none
            else
                let status = if isNull error then "Could not start turn." else string error
                { model with Status = status }, Cmd.none
    | Approve(threadId, approvalId, accepted) ->
        let ok = model.Host.ResolveApproval(threadId, approvalId, accepted)
        let status = if ok then "Approval sent." else "discard approval " + approvalId
        { model with Status = status; Revision = model.Revision + 1 }, Cmd.none

let private itemText item =
    match item with
    | UserMessage(_, text) -> "User: " + text
    | AgentMessage(_, text) -> "Agent: " + text
    | Reasoning(_, text) -> "Reasoning: " + text
    | CommandExecution(_, command, status, output) ->
        sprintf "Command [%A]: %s%s%s" status command Environment.NewLine output
    | FileChange(_, path, patch, status) ->
        sprintf "File [%A]: %s%s%s" status path Environment.NewLine patch
    | Approval(_, _, kind, summary, status) -> sprintf "Approval [%A] %s: %s" status kind summary

let view (model: Model) dispatch =
    let threads = model.Host.Snapshot.Threads
    let selected =
        model.SelectedThreadId
        |> Option.bind model.Host.Snapshot.TryThread

    let sendingDisabled =
        match selected with
        | Some thread -> thread.ActiveTurn.IsSome
        | None -> true

    DockPanel.create [
        DockPanel.children [
            TextBlock.create [
                DockPanel.dock Dock.Bottom
                TextBlock.margin 8.
                TextBlock.text (sprintf "%s  (rev %d)" model.Status model.Revision)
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
                    Button.create [
                        Button.content "New thread"
                        Button.onClick (fun _ -> dispatch NewThread)
                    ]
                    yield!
                        threads
                        |> List.map (fun thread ->
                            Button.create [
                                Button.content thread.Title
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
                                TextBlock.create [
                                    TextBlock.fontSize 18.
                                    TextBlock.text (thread.Title + " — " + thread.Workspace)
                                ]
                                for turn in thread.Turns do
                                    TextBlock.create [
                                        TextBlock.fontWeight FontWeight.Bold
                                        TextBlock.text (sprintf "Turn %s (%A)" turn.Id turn.Status)
                                    ]
                                    for item in turn.Items do
                                        TextBlock.create [
                                            TextBlock.textWrapping TextWrapping.Wrap
                                            TextBlock.text (itemText item)
                                        ]
                                        match item, thread.ActiveTurn with
                                        | Approval(_, approvalId, _, _, Pending), Some current when current.Id = turn.Id ->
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
        model.Host.SnapshotChanged.AddHandler handler
        { new IDisposable with
            member _.Dispose() = model.Host.SnapshotChanged.RemoveHandler handler }

    [ [ "snapshot" ], snapshotSub ]
