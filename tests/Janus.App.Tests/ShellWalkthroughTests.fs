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

let private requireThread threadId (host: JanusHost) =
    match host.FindThread threadId with
    | null -> failwith "Thread missing."
    | thread -> thread

let private userTexts (turn: Turn) =
    turn.Items
    |> List.choose (function
        | UserMessage(_, text) -> Some text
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

[<Fact>]
let sendDuringTurnSteersSameTurn () =
    task {
        let root = Path.Combine(Path.GetTempPath(), "janus-app-steer-" + Guid.NewGuid().ToString("N"))
        let workspace = Path.Combine(root, "ws")
        Directory.CreateDirectory workspace |> ignore
        File.WriteAllText(Path.Combine(workspace, "README.md"), "hello")

        use host = new JanusHost(root, ScriptedTurnEngine())
        let mutable model, _ = init host workspace
        model <- fst (update NewThread model)
        let threadId = Option.get model.SelectedThreadId

        model <- { model with Composer = "在 README 末尾加一行 janus-0.2。" }
        model <- fst (update Send model)
        Assert.Equal("Turn started.", model.Status)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)

        model <- { model with Composer = "改 CHANGELOG，不要动 README" }
        model <- fst (update Send model)
        Assert.Equal("Steered.", model.Status)
        Assert.Equal("", model.Composer)

        let thread = requireThread threadId host
        Assert.Equal(1, thread.Turns.Length)
        Assert.Equal(TurnStatus.InProgress, thread.Turns.Head.Status)
        Assert.Equal<string list>(
            [ "在 README 末尾加一行 janus-0.2。"; "改 CHANGELOG，不要动 README" ],
            userTexts thread.Turns.Head)
        view model ignore |> ignore
    }

[<Fact>]
let cancelAbortsTurnAndSendWorksAgain () =
    task {
        let root = Path.Combine(Path.GetTempPath(), "janus-app-cancel-" + Guid.NewGuid().ToString("N"))
        let workspace = Path.Combine(root, "ws")
        Directory.CreateDirectory workspace |> ignore
        File.WriteAllText(Path.Combine(workspace, "README.md"), "hello")

        use host = new JanusHost(root, ScriptedTurnEngine())
        let mutable model, _ = init host workspace
        model <- fst (update NewThread model)
        let threadId = Option.get model.SelectedThreadId

        model <- { model with Composer = "在 README 末尾加一行 janus-0.2。" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)
        let approvalId = pendingId "Write" threadId host

        model <- fst (update (Cancel threadId) model)
        Assert.Equal("Turn interrupted.", model.Status)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () ->
            let thread = requireThread threadId host
            thread.Turns.Length = 1 && thread.Turns.Head.Status = TurnStatus.Aborted)

        model <- fst (update (Approve(threadId, approvalId, true)) model)
        Assert.Equal("discard approval " + approvalId, model.Status)
        Assert.Contains(approvalId, host.DiscardedApprovals)

        model <- { model with Composer = "再开一轮" }
        model <- fst (update Send model)
        Assert.Equal("Turn started.", model.Status)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)
        Assert.Equal(2, (requireThread threadId host).Turns.Length)
        view model ignore |> ignore
    }

[<Fact>]
let acceptForThreadGrantsWriteOnSameThread () =
    task {
        let root = Path.Combine(Path.GetTempPath(), "janus-app-grant-" + Guid.NewGuid().ToString("N"))
        let workspace = Path.Combine(root, "ws")
        Directory.CreateDirectory workspace |> ignore
        File.WriteAllText(Path.Combine(workspace, "README.md"), "hello")

        use host = new JanusHost(root, ScriptedTurnEngine())
        let mutable model, _ = init host workspace
        model <- fst (update NewThread model)
        let threadId = Option.get model.SelectedThreadId

        model <- { model with Composer = "Add janus-0.1 to README and show git diff." }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)
        model <- fst (update (AcceptForThread(threadId, pendingId "Write" threadId host)) model)
        Assert.Equal("Approval sent.", model.Status)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" threadId host)
        model <- fst (update (Approve(threadId, pendingId "RunCommand" threadId host, true)) model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (host.FindActiveTurn threadId))

        let granted =
            (requireThread threadId host).GrantedKinds
            |> List.ofSeq
        Assert.Equal<string list>([ "WriteFile" ], granted)

        model <- { model with Composer = "write again" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () ->
            hasPending "RunCommand" threadId host || isNull (host.FindActiveTurn threadId))
        Assert.False(hasPending "Write" threadId host)
        Assert.True(hasPending "RunCommand" threadId host)
        view model ignore |> ignore
    }

[<Fact>]
let forkCopiesPrefixThenNewThreadGetsItsOwnTurn () =
    task {
        let root = Path.Combine(Path.GetTempPath(), "janus-app-fork-" + Guid.NewGuid().ToString("N"))
        let workspace = Path.Combine(root, "ws")
        Directory.CreateDirectory workspace |> ignore
        File.WriteAllText(Path.Combine(workspace, "README.md"), "hello")

        use host = new JanusHost(root, ScriptedTurnEngine())
        let mutable model, _ = init host workspace
        model <- fst (update NewThread model)
        let sourceId = Option.get model.SelectedThreadId

        model <- { model with Composer = "Add janus-0.1 to README and show git diff." }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" sourceId host)
        model <- fst (update (Approve(sourceId, pendingId "Write" sourceId host, true)) model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" sourceId host)
        model <- fst (update (Approve(sourceId, pendingId "RunCommand" sourceId host, true)) model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (host.FindActiveTurn sourceId))

        let completedTurn = (requireThread sourceId host).Turns.Head
        let sourcePrefix = userTexts completedTurn
        model <- fst (update (Fork(sourceId, completedTurn.Id)) model)
        Assert.Equal("Thread forked.", model.Status)
        let forkedId = Option.get model.SelectedThreadId
        Assert.NotEqual<string>(sourceId, forkedId)

        let source = requireThread sourceId host
        let forked = requireThread forkedId host
        Assert.Equal(sourceId, forked.ForkedFrom.Value)
        Assert.Equal(1, forked.Turns.Length)
        Assert.Equal<string list>(sourcePrefix, userTexts forked.Turns.Head)
        Assert.Equal(1, source.Turns.Length)

        model <- { model with Composer = "only on the forked thread" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" forkedId host)
        model <- fst (update (Approve(forkedId, pendingId "Write" forkedId host, true)) model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" forkedId host)
        model <- fst (update (Approve(forkedId, pendingId "RunCommand" forkedId host, true)) model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (host.FindActiveTurn forkedId))

        let sourceAfter = requireThread sourceId host
        let forkedAfter = requireThread forkedId host
        Assert.Equal(1, sourceAfter.Turns.Length)
        Assert.Equal(2, forkedAfter.Turns.Length)
        Assert.Contains("only on the forked thread", userTexts forkedAfter.Turns[1])
        Assert.DoesNotContain("only on the forked thread", userTexts sourceAfter.Turns.Head)
        view model ignore |> ignore
    }

[<Fact>]
let rollbackLatestTurnSurvivesReload () =
    task {
        let root = Path.Combine(Path.GetTempPath(), "janus-app-rollback-" + Guid.NewGuid().ToString("N"))
        let workspace = Path.Combine(root, "ws")
        Directory.CreateDirectory workspace |> ignore
        File.WriteAllText(Path.Combine(workspace, "README.md"), "hello")

        let sourceId =
            task {
                use host = new JanusHost(root, ScriptedTurnEngine())
                let mutable model, _ = init host workspace
                model <- fst (update NewThread model)
                let threadId = Option.get model.SelectedThreadId

                model <- { model with Composer = "first turn" }
                model <- fst (update Send model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)
                model <- fst (update (Approve(threadId, pendingId "Write" threadId host, true)) model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" threadId host)
                model <- fst (update (Approve(threadId, pendingId "RunCommand" threadId host, true)) model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (host.FindActiveTurn threadId))

                model <- { model with Composer = "second turn that we cancel" }
                model <- fst (update Send model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)
                model <- fst (update (Cancel threadId) model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () ->
                    let thread = requireThread threadId host
                    thread.Turns.Length = 2 && thread.Turns[1].Status = TurnStatus.Aborted)

                model <- fst (update (Rollback threadId) model)
                Assert.Equal("Rolled back.", model.Status)
                let thread = requireThread threadId host
                Assert.Equal(1, thread.Turns.Length)
                Assert.Equal(TurnStatus.Completed, thread.Turns.Head.Status)
                Assert.Equal<string list>([ "first turn" ], userTexts thread.Turns.Head)
                view model ignore |> ignore
                return threadId
            }

        let! threadId = sourceId
        use resumed = new JanusHost(root, ScriptedTurnEngine())
        let model, _ = init resumed workspace
        let thread = requireThread threadId resumed
        Assert.Equal(1, thread.Turns.Length)
        Assert.Equal(TurnStatus.Completed, thread.Turns.Head.Status)
        Assert.Equal<string list>([ "first turn" ], userTexts thread.Turns.Head)
        view model ignore |> ignore
    }

[<Fact>]
let forkAndRollbackFailWhileTurnInProgress () =
    task {
        let root = Path.Combine(Path.GetTempPath(), "janus-app-busy-" + Guid.NewGuid().ToString("N"))
        let workspace = Path.Combine(root, "ws")
        Directory.CreateDirectory workspace |> ignore
        File.WriteAllText(Path.Combine(workspace, "README.md"), "hello")

        use host = new JanusHost(root, ScriptedTurnEngine())
        let mutable model, _ = init host workspace
        model <- fst (update NewThread model)
        let threadId = Option.get model.SelectedThreadId

        model <- { model with Composer = "write file" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)
        let turnId =
            match host.FindActiveTurn threadId with
            | null -> failwith "No active turn."
            | turn -> turn.Id

        model <- fst (update (Fork(threadId, turnId)) model)
        Assert.Contains("progress", model.Status, StringComparison.OrdinalIgnoreCase)
        Assert.Equal(1, host.Snapshot.Threads.Length)

        model <- fst (update (Rollback threadId) model)
        Assert.Contains("progress", model.Status, StringComparison.OrdinalIgnoreCase)
        Assert.Equal(1, (requireThread threadId host).Turns.Length)
        Assert.Equal(TurnStatus.InProgress, (requireThread threadId host).Turns.Head.Status)
        view model ignore |> ignore
    }

[<Fact>]
let elmishShellWalksDesktopControlPlane () =
    task {
        let root = Path.Combine(Path.GetTempPath(), "janus-app-s4-" + Guid.NewGuid().ToString("N"))
        let workspace = Path.Combine(root, "ws")
        Directory.CreateDirectory workspace |> ignore
        File.WriteAllText(Path.Combine(workspace, "README.md"), "hello")
        let firstUser = "在 README 末尾加一行 janus-0.2。"
        let steerUser = "改 CHANGELOG，不要动 README"
        let forkOnly = "only on the forked thread"

        let! threadId, newThreadId =
            task {
                use host = new JanusHost(root, ScriptedTurnEngine())
                let mutable model, _ = init host workspace
                model <- fst (update NewThread model)
                let threadId = Option.get model.SelectedThreadId

                model <- { model with Composer = firstUser }
                model <- fst (update Send model)
                Assert.Equal("Turn started.", model.Status)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)

                model <- { model with Composer = steerUser }
                model <- fst (update Send model)
                Assert.Equal("Steered.", model.Status)
                Assert.Equal<string list>([ firstUser; steerUser ], userTexts (requireThread threadId host).Turns.Head)

                model <- fst (update (Approve(threadId, pendingId "Write" threadId host, true)) model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" threadId host)
                model <- fst (update (Approve(threadId, pendingId "RunCommand" threadId host, true)) model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (host.FindActiveTurn threadId))
                Assert.Equal(TurnStatus.Completed, (requireThread threadId host).Turns.Head.Status)
                let completedTurnId = (requireThread threadId host).Turns.Head.Id

                model <- { model with Composer = "another turn to cancel" }
                model <- fst (update Send model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)
                let lateApproval = pendingId "Write" threadId host
                model <- fst (update (Cancel threadId) model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () ->
                    let thread = requireThread threadId host
                    thread.Turns.Length = 2 && thread.Turns[1].Status = TurnStatus.Aborted)
                model <- fst (update (Approve(threadId, lateApproval, true)) model)
                Assert.Equal("discard approval " + lateApproval, model.Status)

                model <- fst (update (Fork(threadId, completedTurnId)) model)
                Assert.Equal("Thread forked.", model.Status)
                let newThreadId = Option.get model.SelectedThreadId
                Assert.NotEqual<string>(threadId, newThreadId)
                Assert.Equal<string list>([ firstUser; steerUser ], userTexts (requireThread newThreadId host).Turns.Head)

                model <- { model with Composer = forkOnly }
                model <- fst (update Send model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" newThreadId host)
                model <- fst (update (Approve(newThreadId, pendingId "Write" newThreadId host, true)) model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" newThreadId host)
                model <- fst (update (Approve(newThreadId, pendingId "RunCommand" newThreadId host, true)) model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (host.FindActiveTurn newThreadId))
                Assert.Equal(2, (requireThread newThreadId host).Turns.Length)
                Assert.Contains(forkOnly, userTexts (requireThread newThreadId host).Turns[1])
                Assert.DoesNotContain(forkOnly, (requireThread threadId host).Turns |> List.collect userTexts)

                model <- fst (update (SelectThread threadId) model)
                model <- fst (update (Rollback threadId) model)
                Assert.Equal("Rolled back.", model.Status)
                let source = requireThread threadId host
                Assert.Equal(1, source.Turns.Length)
                Assert.Equal(TurnStatus.Completed, source.Turns.Head.Status)
                Assert.Equal<string list>([ firstUser; steerUser ], userTexts source.Turns.Head)
                view model ignore |> ignore
                return threadId, newThreadId
            }

        use resumed = new JanusHost(root, ScriptedTurnEngine())
        let resumedModel, _ = init resumed workspace
        let resumedSource = requireThread threadId resumed
        let resumedFork = requireThread newThreadId resumed
        Assert.Equal(1, resumedSource.Turns.Length)
        Assert.Equal<string list>([ firstUser; steerUser ], userTexts resumedSource.Turns.Head)
        Assert.Equal(2, resumedFork.Turns.Length)
        Assert.Contains(forkOnly, userTexts resumedFork.Turns[1])
        view resumedModel ignore |> ignore
    }
