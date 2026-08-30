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
