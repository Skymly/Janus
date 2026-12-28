module Janus.App.GatewayUpdates

open System.Threading
open Avalonia.Threading
open Elmish
open Janus.App.ShellModel

// Serialize remote updates, not rendering. The next message always sees the result
// of its predecessor; a delayed RPC cannot overwrite a subsequent composer edit.
let start initial (publish: Dispatch<Model * Cmd<Msg>>) (stop: CancellationToken) =
    let mutable pendingSnapshot = 0
    let inbox =
        MailboxProcessor.Start((fun inbox ->
            let rec loop model = async {
                let! msg = inbox.Receive()
                match msg with
                | Snapshot -> Interlocked.Exchange(&pendingSnapshot, 0) |> ignore
                | _ -> ()
                let run () =
                    let updated, commands = Shell.update msg model
                    if updated.SelectedSessionId <> model.SelectedSessionId then
                        updated.Client.SelectHistory(defaultArg updated.SelectedSessionId "")
                    updated, commands
                let next, commands =
                    try
                        match msg with
                        | FrameLoaded _ | SetTheme _ | ToggleTheme | RunCommand "toggle-theme" ->
                            Dispatcher.UIThread.Invoke(fun () -> run ())
                        | _ -> run ()
                    with _ ->
                        ShellQueries.notifyFailure "操作结果未确认，请检查 Gateway 连接和对话状态。" model, Cmd.none
                if not stop.IsCancellationRequested then
                    Dispatcher.UIThread.Post(fun () ->
                        if not stop.IsCancellationRequested then publish (next, commands))
                return! loop next
            }
            loop initial), cancellationToken = stop)
    fun msg ->
        match msg with
        | Snapshot when Interlocked.Exchange(&pendingSnapshot, 1) = 1 -> ()
        | _ when not stop.IsCancellationRequested -> inbox.Post msg
        | _ -> ()
