module Janus.App.ComposerBar

open System
open Janus.Ahp

type Primary =
    | Send
    | Steer
    | Disabled

let primary (thread: Thread option) =
    match thread with
    | None -> Disabled
    | Some t when t.ActiveTurn.IsSome -> Steer
    | Some _ -> Send

let label primary =
    match primary with
    | Steer -> "Steer"
    | _ -> "Send"

let sendEnabled primary =
    match primary with
    | Disabled -> false
    | _ -> true

let canQueue (thread: Thread option) composer =
    match thread with
    | Some t -> t.ActiveTurn.IsSome && not (String.IsNullOrWhiteSpace composer)
    | None -> false

let canStop (thread: Thread option) =
    match thread with
    | Some t -> t.ActiveTurn.IsSome
    | None -> false

let queued (thread: Thread option) =
    match thread with
    | Some t -> t.QueuedText
    | None -> []
