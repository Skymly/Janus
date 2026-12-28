module Janus.App.HostCommand

open System
open Janus.Host

let private finish ok (error: string | null) okStatus failStatus =
    if ok then
        true, Strings.hostStatus okStatus
    else
        match error with
        | null -> false, Strings.hostStatus failStatus
        | message -> false, Strings.hostStatus message

let setTitle (client: IAhpClient) sessionId title =
    let mutable error: string | null = null
    finish (client.SetSessionTitle(sessionId, title, &error)) error "Title updated." "Could not set title."

let setModel (client: IAhpClient) sessionId modelId =
    let mutable error: string | null = null
    finish (client.SetSessionModel(sessionId, Option.toObj modelId, &error)) error "Next Turn model updated." "Could not set model."

let setModelOptions (client: IAhpClient) sessionId (thinkingLevel: string option) (contextWindowTokens: int option) (fastMode: bool option) =
    let mutable error: string | null = null
    let ok =
        client.SetSessionModelOptions(
            sessionId,
            Option.toObj thinkingLevel,
            Option.toNullable contextWindowTokens,
            Option.toNullable fastMode,
            &error)
    finish ok error "Model options updated." "Could not update model options."

let setWorkMode (client: IAhpClient) sessionId (workMode: string option) =
    let mutable error: string | null = null
    finish (client.SetSessionWorkMode(sessionId, Option.toObj workMode, &error)) error "Work mode updated." "Could not set work mode."

let setApprovalPolicy (client: IAhpClient) sessionId (policy: string option) =
    let mutable error: string | null = null
    finish (client.SetSessionApprovalPolicy(sessionId, Option.toObj policy, &error)) error "Approval policy updated." "Could not set approval policy."

let setPinned (client: IAhpClient) sessionId pinned =
    let mutable error: string | null = null
    let status = if pinned then "Thread pinned." else "Thread unpinned."
    finish (client.SetSessionPinned(sessionId, pinned, &error)) error status "Could not update pin."

let setArchived (client: IAhpClient) sessionId archived =
    let mutable error: string | null = null
    let status = if archived then "Thread archived." else "Thread unarchived."
    finish (client.SetSessionArchived(sessionId, archived, &error)) error status "Could not update archive."

let setWorkspace (client: IAhpClient) sessionId workspace =
    let mutable error: string | null = null
    finish (client.SetSessionWorkspace(sessionId, workspace, &error)) error "Workspace updated." "Could not set workspace."

let delete (client: IAhpClient) sessionId =
    let mutable error: string | null = null
    finish (client.DeleteSession(sessionId, &error)) error "Thread deleted." "Could not delete thread."

let compact (client: IAhpClient) sessionId =
    let mutable error: string | null = null
    finish (client.CompactSession(sessionId, &error)) error "Compact started." "Could not compact."

let rollbackTwo (client: IAhpClient) sessionId =
    let mutable error: string | null = null
    finish (client.RollbackSession(sessionId, 2, &error)) error "Rolled back two turns." "Could not rollback."

let startTurn (client: IAhpClient) sessionId text =
    let mutable error: string | null = null
    finish (client.TryStartTurn(sessionId, text, &error)) error "Turn started." "Could not start turn."

let attachMcp (client: IAhpClient) sessionId name command arguments =
    let server = if String.IsNullOrWhiteSpace name then "desktop" else name.Trim()
    let args = if String.IsNullOrWhiteSpace arguments then null else arguments
    let mutable error: string | null = null
    finish (client.AttachSessionMcp(sessionId, server, command, args, &error)) error "MCP registered; trust confirmation required." "Could not register MCP."

let clearMcp (client: IAhpClient) sessionId =
    let mutable error: string | null = null
    finish (client.ClearSessionMcp(sessionId, &error)) error "MCP cleared." "Could not clear MCP."

let detachMcp (client: IAhpClient) sessionId name =
    let server = if String.IsNullOrWhiteSpace name then "desktop" else name.Trim()
    let mutable error: string | null = null
    finish (client.DetachSessionMcp(sessionId, server, &error)) error "MCP detached." "Could not detach MCP."

let clearQueue (client: IAhpClient) sessionId =
    let mutable error: string | null = null
    finish (client.ClearQueue(sessionId, &error)) error "Queue cleared." "Could not clear queue."

let dropQueue (client: IAhpClient) sessionId =
    let mutable error: string | null = null
    finish (client.DropQueue(sessionId, &error)) error "Queue dropped." "Could not drop queue."

let stopTurn (client: IAhpClient) sessionId =
    let mutable error: string | null = null
    finish (client.StopTurn(sessionId, &error)) error "Turn stopped." "Could not stop turn."

let forgetGrant (client: IAhpClient) sessionId =
    let mutable error: string | null = null
    finish (client.ForgetSessionGrant(sessionId, &error)) error "Grant forgotten." "Could not forget grant."
