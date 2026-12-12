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

let setTitle (client: IAhpClient) threadId title =
    let mutable error: string | null = null
    finish (client.SetThreadTitle(threadId, title, &error)) error "Title updated." "Could not set title."

let setModel (client: IAhpClient) threadId modelId =
    let mutable error: string | null = null
    finish (client.SetThreadModel(threadId, Option.toObj modelId, &error)) error "Next Turn model updated." "Could not set model."

let setModelOptions (client: IAhpClient) threadId (thinkingLevel: string option) (contextWindowTokens: int option) (fastMode: bool option) =
    let mutable error: string | null = null
    let ok =
        client.SetThreadModelOptions(
            threadId,
            Option.toObj thinkingLevel,
            Option.toNullable contextWindowTokens,
            Option.toNullable fastMode,
            &error)
    finish ok error "Model options updated." "Could not update model options."

let setWorkMode (client: IAhpClient) threadId (workMode: string option) =
    let mutable error: string | null = null
    finish (client.SetThreadWorkMode(threadId, Option.toObj workMode, &error)) error "Work mode updated." "Could not set work mode."

let setApprovalPolicy (client: IAhpClient) threadId (policy: string option) =
    let mutable error: string | null = null
    finish (client.SetThreadApprovalPolicy(threadId, Option.toObj policy, &error)) error "Approval policy updated." "Could not set approval policy."

let setPinned (client: IAhpClient) threadId pinned =
    let mutable error: string | null = null
    let status = if pinned then "Thread pinned." else "Thread unpinned."
    finish (client.SetThreadPinned(threadId, pinned, &error)) error status "Could not update pin."

let setArchived (client: IAhpClient) threadId archived =
    let mutable error: string | null = null
    let status = if archived then "Thread archived." else "Thread unarchived."
    finish (client.SetThreadArchived(threadId, archived, &error)) error status "Could not update archive."

let setWorkspace (client: IAhpClient) threadId workspace =
    let mutable error: string | null = null
    finish (client.SetThreadWorkspace(threadId, workspace, &error)) error "Workspace updated." "Could not set workspace."

let delete (client: IAhpClient) threadId =
    let mutable error: string | null = null
    finish (client.DeleteThread(threadId, &error)) error "Thread deleted." "Could not delete thread."

let compact (client: IAhpClient) threadId =
    let mutable error: string | null = null
    finish (client.CompactThread(threadId, &error)) error "Compact started." "Could not compact."

let rollbackTwo (client: IAhpClient) threadId =
    let mutable error: string | null = null
    finish (client.RollbackThread(threadId, 2, &error)) error "Rolled back two turns." "Could not rollback."

let startTurn (client: IAhpClient) threadId text =
    let mutable error: string | null = null
    finish (client.TryStartTurn(threadId, text, &error)) error "Turn started." "Could not start turn."

let attachMcp (client: IAhpClient) threadId name command arguments =
    let server = if String.IsNullOrWhiteSpace name then "desktop" else name.Trim()
    let args = if String.IsNullOrWhiteSpace arguments then null else arguments
    let mutable error: string | null = null
    finish (client.AttachThreadMcp(threadId, server, command, args, &error)) error "MCP registered; trust confirmation required." "Could not register MCP."

let clearMcp (client: IAhpClient) threadId =
    let mutable error: string | null = null
    finish (client.ClearThreadMcp(threadId, &error)) error "MCP cleared." "Could not clear MCP."

let detachMcp (client: IAhpClient) threadId name =
    let server = if String.IsNullOrWhiteSpace name then "desktop" else name.Trim()
    let mutable error: string | null = null
    finish (client.DetachThreadMcp(threadId, server, &error)) error "MCP detached." "Could not detach MCP."

let clearQueue (client: IAhpClient) threadId =
    let mutable error: string | null = null
    finish (client.ClearQueue(threadId, &error)) error "Queue cleared." "Could not clear queue."

let dropQueue (client: IAhpClient) threadId =
    let mutable error: string | null = null
    finish (client.DropQueue(threadId, &error)) error "Queue dropped." "Could not drop queue."

let stopTurn (client: IAhpClient) threadId =
    let mutable error: string | null = null
    finish (client.StopTurn(threadId, &error)) error "Turn stopped." "Could not stop turn."

let forgetGrant (client: IAhpClient) threadId =
    let mutable error: string | null = null
    finish (client.ForgetThreadGrant(threadId, &error)) error "Grant forgotten." "Could not forget grant."
