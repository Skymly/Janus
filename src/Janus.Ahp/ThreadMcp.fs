module Janus.Ahp.ThreadMcp

open System

let empty : ThreadMcpBinding list = []

let attach (bindings: ThreadMcpBinding list) name command arguments =
    (bindings |> List.filter (fun binding -> binding.Name <> name))
    @ [ { Name = name; Command = command; Args = arguments } ]

let detach (bindings: ThreadMcpBinding list) name =
    bindings |> List.filter (fun binding -> binding.Name <> name)

let clear = empty

let private orEmpty (value: string | null) =
    match value with
    | null -> ""
    | text -> text

let binding name command args : ThreadMcpBinding =
    { Name = orEmpty name
      Command = orEmpty command
      Args = orEmpty args }

let decode (rows: ThreadMcpBinding array) mcpName mcpCommand mcpArgs =
    if rows.Length > 0 then
        Array.toList rows
    elif String.IsNullOrWhiteSpace mcpCommand then
        empty
    else
        [ binding mcpName mcpCommand mcpArgs ]

let encode (bindings: ThreadMcpBinding list) =
    List.toArray bindings

let legacyHead (bindings: ThreadMcpBinding list) =
    match bindings with
    | [] -> "", "", ""
    | head :: _ -> head.Name, head.Command, head.Args
