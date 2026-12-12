module Janus.App.ThreadLabel

open Janus.Ahp

let forkSource (session: Session) (thread: Thread) =
    thread.ForkedFrom |> Option.map (fun id ->
        match session.TryThread id with
        | Some source -> source.Title
        | None -> id)

let labelWithSource (thread: Thread) source =
    let baseLabel =
        match source with
        | None -> Strings.displayThreadTitle thread.Title
        | Some title -> Strings.displayThreadTitle thread.Title + "（Fork 自 " + title + "）"
    let withMode = baseLabel + " — " + thread.Mode
    match thread.QueuedText with
    | [] -> withMode
    | _ -> withMode + " (queued)"

let threadLabel session thread = labelWithSource thread (forkSource session thread)
