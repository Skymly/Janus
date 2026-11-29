module Janus.App.TurnRow

open Janus.Ahp

let text (turn: Turn) =
    let error =
        match turn.Error with
        | Some text -> " " + text
        | None -> ""
    sprintf "Turn %s (%A)%s" turn.Id turn.Status error

let headline (turn: Turn) =
    let error =
        match turn.Error with
        | Some text -> " — " + text
        | None -> ""
    match turn.Status with
    | InProgress -> "In progress"
    | Completed -> "Completed"
    | Failed -> "Failed" + error
    | Aborted when turn.Error = Some "leftover" -> "Stopped — Host restarted before the turn finished"
    | Aborted -> "Stopped" + error
