module Janus.App.TurnRow

open Janus.Ahp

let text (turn: Turn) =
    let error =
        match turn.Error with
        | Some text -> " " + text
        | None -> ""
    sprintf "Turn %s (%A)%s" turn.Id turn.Status error
