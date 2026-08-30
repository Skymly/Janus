module Janus.App.HostCommand

open Janus.Host

let private finish ok (error: string) okStatus failStatus =
    if ok then
        true, okStatus
    else
        false, if isNull error then failStatus else string error

let setTitle (client: IAhpClient) threadId title =
    let mutable error = null
    finish (client.SetThreadTitle(threadId, title, &error)) error "Title updated." "Could not set title."

let delete (client: IAhpClient) threadId =
    let mutable error = null
    finish (client.DeleteThread(threadId, &error)) error "Thread deleted." "Could not delete thread."

let compact (client: IAhpClient) threadId =
    let mutable error = null
    finish (client.CompactThread(threadId, &error)) error "Compact started." "Could not compact."

let startTurn (client: IAhpClient) threadId text =
    let mutable error = null
    finish (client.TryStartTurn(threadId, text, &error)) error "Turn started." "Could not start turn."
