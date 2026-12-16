module Janus.Ahp.ThreadGrants

open System

let empty : string list = []

let acceptedKinds (turns: Turn list) =
    turns
    |> List.collect (fun turn -> turn.Items)
    |> List.choose (function
        | Approval(_, _, kind, _, ApprovalStatus.AcceptedForSession) -> Some kind
        | _ -> None)
    |> List.distinct

let live (thread: Thread) =
    acceptedKinds thread.Turns
    |> List.filter (fun kind -> not (List.contains kind thread.ForgottenKinds))

let forget (forgotten: string list) kind =
    if String.IsNullOrWhiteSpace kind then forgotten
    elif List.contains kind forgotten then forgotten
    else forgotten @ [ kind ]

let remember (forgotten: string list) kind =
    forgotten |> List.filter ((<>) kind)

// Effective extras include only the active Turn. Never seed a new gate from these.
let effective (thread: Thread) =
    let temporary =
        thread.ActiveTurn
        |> Option.map (fun t ->
            t.Items |> List.choose (function
                | Approval(_, _, kind, _, ApprovalStatus.AcceptedForTurn) -> Some kind
                | _ -> None))
        |> Option.defaultValue []
    live thread @ (temporary |> List.filter (fun kind -> not (List.contains ("turn:" + kind) thread.ForgottenKinds)))
    |> List.distinct

let description (thread: Thread) kind =
    let durable = live thread |> List.contains kind
    let status = if durable then ApprovalStatus.AcceptedForSession else ApprovalStatus.AcceptedForTurn
    let scope = if durable then "本对话，含后续轮次" else "仅本轮"
    let source =
        thread.Turns |> List.rev |> List.tryPick (fun turn ->
            turn.Items |> List.rev |> List.tryPick (function
                | Approval(_, id, k, _, s) when kind = k && s = status -> Some id
                | _ -> None))
    sprintf "%s · %s · 人工批准 %s" kind scope (source |> Option.defaultValue "未知")
