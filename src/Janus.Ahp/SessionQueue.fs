module Janus.Ahp.SessionQueue

open System

let empty : string list = []

let enqueue (items: string list) text = items @ [ text ]

let head (items: string list) : string | null =
    match items with
    | [] -> null
    | text :: _ -> text

let drop (items: string list) =
    match items with
    | [] -> empty
    | _ :: rest -> rest

let clear = empty

let encode (items: string list) = List.toArray items

let decode (rows: string array) (legacy: string | null) =
    if rows.Length > 0 then
        Array.toList rows
    elif String.IsNullOrEmpty legacy then
        empty
    else
        [ string legacy ]
