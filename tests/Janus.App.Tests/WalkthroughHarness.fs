module Janus.App.Tests.WalkthroughHarness

open System
open System.IO
open System.Threading.Tasks
open Janus.Ahp
open Janus.Host
open Janus.Runtime
open Janus.App.ShellModel

type Harness(prefix: string, engine: ITurnEngine, ?providers: Func<ProviderResolution>) =
    let root = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"))
    let workspace = Path.Combine(root, "ws")
    do
        Directory.CreateDirectory workspace |> ignore
        File.WriteAllText(Path.Combine(workspace, "README.md"), "hello")
    let host = new JanusHost(root, engine, Option.toObj providers)

    member _.Root = root
    member _.Workspace = workspace
    member _.Host = host

    interface IAsyncDisposable with
        member _.DisposeAsync() = host.DisposeAsync()

let waitFor (timeout: TimeSpan) condition =
    task {
        let start = DateTime.UtcNow
        while not (condition ()) do
            if DateTime.UtcNow - start > timeout then
                failwith "Condition not met."
            do! Task.Delay 30
    }

let hasPending (kindPart: string) threadId (client: IAhpClient) =
    match client.FindActiveTurn threadId with
    | null -> false
    | turn ->
        turn.Items
        |> List.exists (function
            | Approval(_, _, kind, _, ApprovalStatus.Pending) when kind.Contains(kindPart) -> true
            | _ -> false)

let pendingId (kindPart: string) threadId (client: IAhpClient) =
    match client.FindActiveTurn threadId with
    | null -> failwith "No active turn."
    | turn ->
        turn.Items
        |> List.pick (function
            | Approval(_, approvalId, kind, _, ApprovalStatus.Pending) when kind.Contains(kindPart) -> Some approvalId
            | _ -> None)

let requireSession threadId (client: IAhpClient) =
    match client.FindSession threadId with
    | null -> failwith "Thread missing."
    | thread -> thread

let waitForDraining timeout threadId (client: IAhpClient) condition =
    waitFor timeout (fun () ->
        if hasPending "Write" threadId client then
            client.ResolveApproval(threadId, pendingId "Write" threadId client, true) |> ignore
        if hasPending "RunCommand" threadId client then
            client.ResolveApproval(threadId, pendingId "RunCommand" threadId client, true) |> ignore
        condition ())

let feedbackMessage (model: Model) =
    model.Feedback.Last |> Option.map (fun notice -> notice.Message) |> Option.defaultValue ""

let feedbackTone (model: Model) =
    model.Feedback.Last |> Option.map (fun notice -> notice.Tone)
