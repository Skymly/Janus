module Janus.App.ComposerBar

open System
open Janus.Ahp

type Primary =
    | Send
    | Steer
    | Disabled

type ModelChoice =
    { Id: string option
      Available: bool }

    override this.ToString() =
        match this.Id with
        | None -> "默认"
        | Some id when this.Available -> id
        | Some id -> id + "（不可用）"

let modelChoices current catalog =
    let defaultChoice = { Id = None; Available = true }
    let available = catalog |> List.map (fun id -> { Id = Some id; Available = true })
    match current with
    | None -> defaultChoice, defaultChoice :: available
    | Some id ->
        match available |> List.tryFind (fun choice -> choice.Id = current) with
        | Some choice -> choice, defaultChoice :: available
        | None ->
            let unavailable = { Id = Some id; Available = false }
            unavailable, defaultChoice :: unavailable :: available

let primary (thread: Thread option) =
    match thread with
    | None -> Disabled
    | Some t when t.ActiveTurn.IsSome -> Steer
    | Some _ -> Send

let label primary =
    match primary with
    | Steer -> "追加"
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

let remember (prompt: string) (history: string list) =
    let cleaned = prompt.Replace("\r", "").Trim()
    if cleaned = "" then history
    else cleaned :: List.truncate 9 history

let restore (composer: string) (history: string list) =
    if String.IsNullOrWhiteSpace composer then List.tryHead history
    else None

