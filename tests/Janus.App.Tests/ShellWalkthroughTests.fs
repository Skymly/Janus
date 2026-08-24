module Janus.App.Tests.ShellWalkthroughTests

open System
open System.IO
open System.Threading.Tasks
open Xunit
open Janus.Ahp
open Janus.App.Shell
open Janus.Host
open Janus.Runtime

let private waitFor (timeout: TimeSpan) condition =
    task {
        let start = DateTime.UtcNow
        while not (condition ()) do
            if DateTime.UtcNow - start > timeout then
                failwith "Condition not met."
            do! Task.Delay 30
    }

let private hasPending (kindPart: string) threadId (host: JanusHost) =
    match host.FindActiveTurn threadId with
    | null -> false
    | turn ->
        turn.Items
        |> List.exists (function
            | Approval(_, _, kind, _, Pending) when kind.Contains(kindPart) -> true
            | _ -> false)

let private pendingId (kindPart: string) threadId (host: JanusHost) =
    match host.FindActiveTurn threadId with
    | null -> failwith "No active turn."
    | turn ->
        turn.Items
        |> List.pick (function
            | Approval(_, approvalId, kind, _, Pending) when kind.Contains(kindPart) -> Some approvalId
            | _ -> None)

[<Fact>]
let elmishShellWalksFakeRuntime () =
    task {
        let root = Path.Combine(Path.GetTempPath(), "janus-app-" + Guid.NewGuid().ToString("N"))
        let workspace = Path.Combine(root, "ws")
        Directory.CreateDirectory workspace |> ignore
        File.WriteAllText(Path.Combine(workspace, "README.md"), "hello")

        use host = new JanusHost(root, ScriptedTurnEngine())
        let mutable model, _ = init host workspace
        model <- fst (update NewThread model)
        Assert.True(model.SelectedThreadId.IsSome)

        model <- { model with Composer = "Add janus-0.1 to README and show git diff." }
        model <- fst (update Send model)
        Assert.Equal("Turn started.", model.Status)

        let threadId = Option.get model.SelectedThreadId
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)
        model <- fst (update (Approve(threadId, pendingId "Write" threadId host, true)) model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" threadId host)
        model <- fst (update (Approve(threadId, pendingId "RunCommand" threadId host, true)) model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (host.FindActiveTurn threadId))

        match host.FindThread threadId with
        | null -> failwith "Thread missing."
        | thread ->
            Assert.Equal(TurnStatus.Completed, thread.Turns.Head.Status)
            Assert.True(thread.Turns.Head.Items.Length >= 4)
            Assert.Contains("janus-0.1", File.ReadAllText(Path.Combine(workspace, "README.md")))
            view model ignore |> ignore
    }
