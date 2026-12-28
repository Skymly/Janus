module Janus.Ahp.SessionMcp

open System
open System.Security.Cryptography
open System.Text.Json

let empty : SessionMcpBinding list = []

let private orEmpty (value: string | null) =
    match value with
    | null -> ""
    | text -> text

let definitionId name command arguments =
    JsonSerializer.SerializeToUtf8Bytes<string array>([| orEmpty name; orEmpty command; orEmpty arguments |])
    |> SHA256.HashData
    |> Convert.ToHexStringLower

let register (bindings: SessionMcpBinding list) name id =
    (bindings |> List.filter (fun binding -> binding.Name <> name))
    @ [ { Name = orEmpty name; DefinitionId = orEmpty id; Trust = McpTrust.Pending } ]

let attach bindings name command arguments =
    register bindings name (definitionId name command arguments)

let setTrust (bindings: SessionMcpBinding list) name id trust =
    bindings |> List.map (fun binding ->
        if binding.Name = name && binding.DefinitionId = id then { binding with Trust = trust }
        else binding)

let untrust (bindings: SessionMcpBinding list) =
    bindings |> List.map (fun binding ->
        if binding.Trust = McpTrust.Trusted then { binding with Trust = McpTrust.Pending }
        else binding)

let detach (bindings: SessionMcpBinding list) name =
    bindings |> List.filter (fun binding -> binding.Name <> name)

let clear = empty

let binding name command args : SessionMcpBinding =
    { Name = orEmpty name
      DefinitionId = definitionId name command args
      Trust = McpTrust.Pending }

let decode (rows: SessionMcpBinding array) mcpName mcpCommand mcpArgs =
    if rows.Length > 0 then
        Array.toList rows
    elif String.IsNullOrWhiteSpace mcpCommand then
        empty
    else
        [ binding mcpName mcpCommand mcpArgs ]

let encode (bindings: SessionMcpBinding list) =
    List.toArray bindings
