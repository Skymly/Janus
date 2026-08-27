module Janus.App.ThreadLabel

open Janus.Ahp

let threadLabel (session: Session) (thread: Thread) =
    let baseLabel =
        match thread.ForkedFrom with
        | None -> thread.Title
        | Some sourceId ->
            let source =
                match session.TryThread sourceId with
                | Some sourceThread -> sourceThread.Title
                | None -> sourceId
            thread.Title + " (fork of " + source + ")"
    let withMode = baseLabel + " — " + thread.Mode
    match thread.QueuedText with
    | Some _ -> withMode + " (queued)"
    | None -> withMode
