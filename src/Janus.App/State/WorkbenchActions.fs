module Janus.App.WorkbenchActions

open Elmish
open Janus.App.ShellModel


let mcpNameChanged text model =
    { model with Workbench.McpName = text; Workbench.McpReview = None }, Cmd.none


let mcpCommandChanged text model =
    { model with Workbench.McpCommand = text; Workbench.McpReview = None }, Cmd.none


let mcpArgsChanged text model =
    { model with Workbench.McpArgs = text; Workbench.McpReview = None }, Cmd.none


let togglePatch key model =
    let expanded =
        if List.contains key model.Workbench.ExpandedPatches then
            model.Workbench.ExpandedPatches |> List.filter (fun item -> item <> key)
        else
            key :: model.Workbench.ExpandedPatches
    { model with Workbench.ExpandedPatches = expanded }, Cmd.none


let expandAllPatches keys model =
    { model with Workbench.ExpandedPatches = keys |> List.distinct }, Cmd.none


let collapseAllPatches model =
    { model with Workbench.ExpandedPatches = [] }, Cmd.none


let dismissChangesetStrip threadId fingerprint model =
    { model with
        Workbench.DismissedChangesetFingerprints =
            Map.add threadId fingerprint model.Workbench.DismissedChangesetFingerprints },
    Cmd.none


/// Only the Host checks the recorded paths. A full workspace diff is still a manual action.
let fileCheck (thread: Janus.Ahp.Thread) =
    if thread.ActiveTurn.IsSome then None
    else
        thread.Turns |> List.tryLast |> Option.map (fun turn ->
            { ThreadId = thread.Id; Workspace = thread.Workspace; LastTurn = turn.Id; Updated = thread.UpdatedAtUtc })

let checkFiles (model:Model, cmd:Cmd<Msg>) =
    let snapshot = model.Client.Snapshot
    let thread = model.SelectedThreadId |> Option.bind snapshot.TryThread
    match thread |> Option.bind fileCheck with
    | None -> { model with Workbench.ExistingFiles = None }, cmd
    | Some key when (model.Workbench.ExistingFiles |> Option.map fst) = Some key -> model, cmd
    | Some key ->
        let next = { model with Workbench.ExistingFiles = Some(key,None) }
        if (snapshot.ChangesetsFor key.ThreadId).IsEmpty then next, cmd
        else
            let count = Cmd.ofEffect (fun dispatch ->
                task {
                    let! number =
                        System.Threading.Tasks.Task.Run(fun () ->
                            try (model.Client.ReviewWorkspace(key.ThreadId,true)).ExistingRecorded |> Option.ofNullable
                            with _ -> None)
                    dispatch (FilesCounted(key,number))
                } |> ignore)
            next, Cmd.batch [cmd; count]

let refreshReview id model =
    let revision = model.Revision
    { model with Workbench.Reviewing = Some(id,revision) },
    Cmd.ofEffect (fun dispatch ->
        task {
            let! review =
                System.Threading.Tasks.Task.Run(fun () ->
                    try model.Client.ReviewWorkspace id
                    with
                    | :? System.InvalidOperationException
                    | :? System.IO.IOException
                    | :? System.TimeoutException
                    | :? System.OperationCanceledException
                    | :? System.Net.WebSockets.WebSocketException -> Janus.Host.WorkspaceReview.Unavailable)
            dispatch (WorkspaceReviewed(id, revision, review))
        } |> ignore)

let reviewed id revision review model =
    if model.Workbench.Reviewing <> Some(id,revision) then model, Cmd.none
    else
        { model with
            Workbench.Reviewing = None
            Workbench.Review =
                if model.SelectedThreadId = Some id then Some(id, revision, review)
                else None }, Cmd.none
