module Janus.App.WorkbenchActions

open Elmish
open Avalonia.Controls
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


let dismissChangesetStrip sessionId fingerprint model =
    { model with
        Workbench.DismissedChangesetFingerprints =
            Map.add sessionId fingerprint model.Workbench.DismissedChangesetFingerprints },
    Cmd.none


/// Only the Host checks the recorded paths. A full workspace diff is still a manual action.
let fileCheck (snapshot: Janus.Ahp.HostState) (session: Janus.Ahp.Session) =
    let contributors = snapshot.ContributorsFor session.Id
    if session.Turns.IsEmpty || contributors |> List.exists (fun t -> t.ActiveTurn.IsSome) then None
    else
        Some { SessionId = session.Id; Workspace = session.Workspace
               Contributors = contributors |> List.map (fun t -> t.Id, t.Turns |> List.tryLast |> Option.map _.Id, t.UpdatedAtUtc) }

let checkFiles (model:Model, cmd:Cmd<Msg>) =
    let snapshot = model.Client.Snapshot
    let session = model.SelectedSessionId |> Option.bind snapshot.TrySession
    match session |> Option.bind (fileCheck snapshot) with
    | None -> { model with Workbench.ExistingFiles = None }, cmd
    | Some key when (model.Workbench.ExistingFiles |> Option.map fst) = Some key -> model, cmd
    | Some key ->
        let next = { model with Workbench.ExistingFiles = Some(key,None) }
        if (snapshot.RecordedChangesFor key.SessionId).IsEmpty then next, cmd
        else
            let count = Cmd.ofEffect (fun dispatch ->
                task {
                    let! number =
                        System.Threading.Tasks.Task.Run(fun () ->
                            try (model.Client.ReviewWorkspace(key.SessionId,true)).ExistingRecorded |> Option.ofNullable
                            with _ -> None)
                    dispatch (FilesCounted(key,number))
                } |> ignore)
            next, Cmd.batch [cmd; count]

// Disk checks follow the selected workspace and its contributing Turns.
let reviewScope (snapshot: Janus.Ahp.HostState) id =
    snapshot.TrySession id |> Option.map (fun session ->
        let workspace = SessionRail.workspaceKey session.Workspace session.Mode
        let related =
            snapshot.Sessions
            |> List.filter (fun t -> not t.Turns.IsEmpty && SessionRail.workspaceKey t.Workspace t.Mode = workspace)
        { SessionId = id
          Workspace = session.Workspace
          LatestTurns =
              snapshot.ContributorsFor id @ related
              |> List.distinctBy _.Id
              |> List.map (fun t -> t.Id, List.tryLast t.Turns)
              |> List.sortBy fst })

let currentReview (model: Model) id =
    model.Workbench.Review
    |> Option.bind (fun (scope,review) ->
        if scope.SessionId = id && Some scope = reviewScope model.Client.Snapshot id then Some review else None)

let refreshReview id model =
    let revision = System.Guid.NewGuid()
    let pending = reviewScope model.Client.Snapshot id |> Option.map (fun scope -> scope,revision)
    { model with Workbench.Reviewing = pending },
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
    match model.Workbench.Reviewing with
    | Some(scope,request) when scope.SessionId = id && request = revision ->
        { model with
            Workbench.Reviewing = None
            Workbench.Review =
                if model.SelectedSessionId = Some id && Some scope = reviewScope model.Client.Snapshot id then
                    Some(scope,review)
                else None }, Cmd.none
    | _ -> model, Cmd.none

let openFrame id turn artifact model =
    if model.SelectedSessionId <> Some id then model, Cmd.none
    else
        model, Cmd.ofEffect (fun dispatch ->
            task {
                let! png = System.Threading.Tasks.Task.Run(fun () ->
                    try model.Client.ReadFrame(id, turn, artifact) |> Option.ofObj
                    with _ -> None)
                dispatch (FrameLoaded(id, turn, png))
            } |> ignore)

let frameLoaded id turn png model =
    let present = model.Client.Snapshot.TrySession id |> Option.exists (fun t -> t.Turns |> List.exists (fun v -> v.Id = turn))
    if model.SelectedSessionId <> Some id || not present then model, Cmd.none
    else
        match png, ShellServices.activeMainWindow () with
        | Some bytes, Some owner ->
            model, Cmd.ofEffect (fun _ ->
                use input = new System.IO.MemoryStream(bytes, false)
                let bitmap = new Avalonia.Media.Imaging.Bitmap(input)
                let image = Image(Source = bitmap, Stretch = Avalonia.Media.Stretch.Uniform)
                let dialog = Window(Title = "验收原图 · 历史采集", Content = image,
                                    Width = min 960. owner.Width, Height = min 720. owner.Height,
                                    WindowStartupLocation = WindowStartupLocation.CenterOwner)
                Design.Controls.bindBrush dialog Window.BackgroundProperty "CanvasBg" |> ignore
                dialog.Closed.Add(fun _ -> bitmap.Dispose())
                dialog.ShowDialog<unit>(owner) |> ignore)
        | _ -> ShellQueries.notifyFailure "无法打开验收原图。请在原对话中查看；图片可能已过期、缺失或校验失败。" model, Cmd.none
