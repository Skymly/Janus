module Janus.App.SessionLabel

open Janus.Ahp

let forkSource (hostState: HostState) (session: Session) =
    session.ForkedFrom |> Option.map (fun id ->
        match hostState.TrySession id with
        | Some source -> source.Title
        | None -> id)

let labelWithSource (session: Session) source =
    let baseLabel =
        match source with
        | None -> Strings.displaySessionTitle session.Title
        | Some title -> Strings.displaySessionTitle session.Title + "（Fork 自 " + title + "）"
    let withMode = baseLabel + " — " + session.Mode
    match session.QueuedText with
    | [] -> withMode
    | _ -> withMode + " (queued)"

let sessionLabel hostState session = labelWithSource session (forkSource hostState session)
