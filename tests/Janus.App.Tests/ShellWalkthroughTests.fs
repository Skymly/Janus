module Janus.App.Tests.ShellWalkthroughTests

open System
open System.IO
open System.Threading
open System.Threading.Channels
open System.Threading.Tasks
open Microsoft.Extensions.AI
open Xunit
open Avalonia.Controls
open Avalonia.Automation
open Avalonia.FuncUI.VirtualDom
open Avalonia.LogicalTree
open Avalonia.Interactivity
open Avalonia.Threading
open Janus.Ahp
open Janus.App.Shell
open Janus.App.ShellModel
open Janus.App.SessionLabel
open Janus.App.TurnRow
open Janus.App.Tests.WalkthroughHarness
open Janus.Host
open Janus.Runtime

let private userTexts (turn: Turn) =
    turn.Items
    |> List.choose (function
        | UserMessage(_, text) -> Some text
        | _ -> None)

let private requireHostSession (host: JanusHost) threadId =
    match host.FindSession threadId with
    | null -> failwith "Thread missing."
    | thread -> thread

[<Fact>]
let elmishShellWalksFakeRuntime () =
    task {
        use harness = new Harness("janus-app-", ScriptedTurnEngine())
        let host = harness.Host
        let workspace = harness.Workspace
        let mutable model, _ = init host workspace
        model <- fst (update NewSession model)
        Assert.True(model.SelectedSessionId.IsSome)

        model <- { model with Composer.Text = "Add janus-0.1 to README and show git diff." }
        model <- fst (update Send model)
        Assert.Equal("已开始新一轮", feedbackMessage model)

        let threadId = Option.get model.SelectedSessionId
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)
        model <- fst (update (Approve(threadId, pendingId "Write" threadId host, true)) model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" threadId host)
        model <- fst (update (Approve(threadId, pendingId "RunCommand" threadId host, true)) model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (host.FindActiveTurn threadId))

        match host.FindSession threadId with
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
        model <- fst (update NewSession model)
        let threadId = Option.get model.SelectedSessionId

        model <- { model with Composer.Text = "在 README 末尾加一行 janus-0.2。" }
        model <- fst (update Send model)
        Assert.Equal("已开始新一轮", feedbackMessage model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)

        model <- { model with Composer.Text = "改 CHANGELOG，不要动 README" }
        model <- fst (update Send model)
        Assert.Equal("已追加到当前轮次", feedbackMessage model)
        Assert.Equal("", model.Composer.Text)

        let thread = requireSession threadId host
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
        model <- fst (update NewSession model)
        let threadId = Option.get model.SelectedSessionId

        model <- { model with Composer.Text = "在 README 末尾加一行 janus-0.2。" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)
        let approvalId = pendingId "Write" threadId host

        model <- fst (update (Cancel threadId) model)
        Assert.Equal("已中断当前轮次", feedbackMessage model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () ->
            let thread = requireSession threadId host
            thread.Turns.Length = 1 && thread.Turns.Head.Status = TurnStatus.Aborted)
        Assert.Equal(Some "interrupted", (requireSession threadId host).Turns.Head.Error)
        Assert.Contains("interrupted", text (requireSession threadId host).Turns.Head)
        view model ignore |> ignore

        model <- fst (update (Approve(threadId, approvalId, true)) model)
        Assert.Equal("已丢弃过期审批 " + approvalId + "。", feedbackMessage model)
        Assert.Contains(approvalId, host.DiscardedApprovals)

        model <- { model with Composer.Text = "再开一轮" }
        model <- fst (update Send model)
        Assert.Equal("已开始新一轮", feedbackMessage model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)
        Assert.Equal(2, (requireSession threadId host).Turns.Length)
        view model ignore |> ignore
    }

[<Fact>]
let acceptForSessionGrantsWriteOnSameSession () =
    task {
        let root = Path.Combine(Path.GetTempPath(), "janus-app-grant-" + Guid.NewGuid().ToString("N"))
        let workspace = Path.Combine(root, "ws")
        Directory.CreateDirectory workspace |> ignore
        File.WriteAllText(Path.Combine(workspace, "README.md"), "hello")

        use host = new JanusHost(root, ScriptedTurnEngine())
        let mutable model, _ = init host workspace
        model <- fst (update NewSession model)
        let threadId = Option.get model.SelectedSessionId

        model <- { model with Composer.Text = "Add janus-0.1 to README and show git diff." }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)
        model <- fst (update (AcceptForSession(threadId, pendingId "Write" threadId host)) model)
        Assert.Equal("审批已提交", feedbackMessage model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" threadId host)
        model <- fst (update (Approve(threadId, pendingId "RunCommand" threadId host, true)) model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (host.FindActiveTurn threadId))

        let granted =
            SessionGrants.live (requireSession threadId host)
            |> List.ofSeq
        Assert.Equal<string list>([ "WriteFile" ], granted)

        model <- { model with Composer.Text = "write again" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () ->
            hasPending "RunCommand" threadId host || isNull (host.FindActiveTurn threadId))
        Assert.False(hasPending "Write" threadId host)
        Assert.True(hasPending "RunCommand" threadId host)
        view model ignore |> ignore
    }


[<Fact>]
let forgetGrantRepromptsWriteOnNextTurn () =
    task {
        let mutable data = ""
        let mutable threadId = ""
        do!
            task {
                use harness = new Harness("janus-app-forget-grant-", ScriptedTurnEngine())
                let host = harness.Host
                data <- harness.Root
                let mutable model, _ = init host harness.Workspace
                model <- fst (update NewSession model)
                threadId <- Option.get model.SelectedSessionId
                model <- { model with Composer.Text = "Add janus-0.1 to README and show git diff." }
                model <- fst (update Send model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)
                model <- fst (update (AcceptForSession(threadId, pendingId "Write" threadId host)) model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" threadId host)
                model <- fst (update (Approve(threadId, pendingId "RunCommand" threadId host, true)) model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (host.FindActiveTurn threadId))
                Assert.Equal<string list>([ "WriteFile" ], SessionGrants.live (requireSession threadId host))

                model <- { model with Composer.Text = "write again" }
                model <- fst (update Send model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () ->
                    hasPending "RunCommand" threadId host || isNull (host.FindActiveTurn threadId))
                Assert.False(hasPending "Write" threadId host)
                model <- fst (update (Cancel threadId) model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (host.FindActiveTurn threadId))

                model <- fst (update ForgetGrant model)
                Assert.Equal("已清除授权", feedbackMessage model)
                Assert.Empty(SessionGrants.live (requireSession threadId host))
                use other = host.Subscribe()
                Assert.Empty(SessionGrants.live (requireSession threadId other))

                model <- { model with Composer.Text = "write after forget" }
                model <- fst (update Send model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)
                Assert.True(hasPending "Write" threadId host)
                view model ignore |> ignore
            }
        use resumed = new JanusHost(data, ScriptedTurnEngine())
        Assert.Empty(SessionGrants.live (requireSession threadId resumed))
        let mutable error = null
        Assert.True(resumed.TryStartTurn(threadId, "write after resume", &error))
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId resumed)
    }

[<Fact>]
let sidebarDistinguishesCodingAndCoworkSessions () =
    task {
        use harness = new Harness("janus-app-mode-", ScriptedTurnEngine())
        let host = harness.Host
        let workspace = harness.Workspace
        let mutable model, _ = init host workspace
        model <- fst (update NewSession model)
        let codingId = Option.get model.SelectedSessionId
        model <- fst (update (ModeChanged "cowork") model)
        model <- fst (update NewSession model)
        let coworkId = Option.get model.SelectedSessionId
        Assert.NotEqual<string>(codingId, coworkId)

        let coding = requireSession codingId host
        let cowork = requireSession coworkId host
        Assert.Equal("coding", coding.Mode)
        Assert.Equal("cowork", cowork.Mode)
        Assert.Equal(coding.Title, cowork.Title)
        Assert.Contains("coding", sessionLabel host.Snapshot coding)
        Assert.Contains("cowork", sessionLabel host.Snapshot cowork)
        Assert.NotEqual<string>(sessionLabel host.Snapshot coding, sessionLabel host.Snapshot cowork)
        view model ignore |> ignore
    }

[<Fact>]
let newSessionUsesTitleBoxAndKeepsItAfterFirstTurn () =
    task {
        let mutable data = ""
        let mutable namedId = ""
        do!
            task {
                use harness = new Harness("janus-app-new-title-", ScriptedTurnEngine())
                let host = harness.Host
                data <- harness.Root
                let mutable model, _ = init host harness.Workspace
                model <- fst (update (TitleDraftChanged "janus-0.52") model)
                model <- fst (update NewSession model)
                namedId <- Option.get model.SelectedSessionId
                Assert.Equal("janus-0.52", (requireSession namedId host).Title)
                Assert.Equal("janus-0.52", model.RailUi.TitleDraft)
                use other = host.Subscribe()
                Assert.Equal("janus-0.52", (requireSession namedId other).Title)

                model <- { model with Composer.Text = "Add janus-0.1 to README and show git diff." }
                model <- fst (update Send model)
                do! waitForDraining (TimeSpan.FromSeconds 8.0) namedId host (fun () -> isNull (host.FindActiveTurn namedId))
                Assert.Equal("janus-0.52", (requireSession namedId host).Title)

                model <- fst (update (TitleDraftChanged "") model)
                model <- fst (update NewSession model)
                let blankId = Option.get model.SelectedSessionId
                Assert.Equal("Thread", (requireSession blankId host).Title)
                view model ignore |> ignore
            }
        use resumed = new JanusHost(data, ScriptedTurnEngine())
        Assert.Equal("janus-0.52", (requireSession namedId resumed).Title)
    }


[<Fact>]
let forkCopiesPrefixThenNewSessionGetsItsOwnTurn () =
    task {
        use harness = new Harness("janus-app-fork-", ScriptedTurnEngine())
        let host = harness.Host
        let workspace = harness.Workspace
        let mutable model, _ = init host workspace
        model <- fst (update NewSession model)
        let sourceId = Option.get model.SelectedSessionId

        model <- { model with Composer.Text = "Add janus-0.1 to README and show git diff." }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" sourceId host)
        model <- fst (update (Approve(sourceId, pendingId "Write" sourceId host, true)) model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" sourceId host)
        model <- fst (update (Approve(sourceId, pendingId "RunCommand" sourceId host, true)) model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (host.FindActiveTurn sourceId))

        let completedTurn = (requireSession sourceId host).Turns.Head
        let sourcePrefix = userTexts completedTurn
        model <- fst (update (Fork(sourceId, completedTurn.Id)) model)
        Assert.Equal("已创建 Fork", feedbackMessage model)
        let forkedId = Option.get model.SelectedSessionId
        Assert.NotEqual<string>(sourceId, forkedId)

        let source = requireSession sourceId host
        let forked = requireSession forkedId host
        Assert.Equal(sourceId, forked.ForkedFrom.Value)
        Assert.Equal(source.Title, forked.Title)
        Assert.DoesNotContain("Fork 自", sessionLabel host.Snapshot source)
        Assert.Contains("Fork 自", sessionLabel host.Snapshot forked)
        Assert.NotEqual<string>(sessionLabel host.Snapshot source, sessionLabel host.Snapshot forked)
        view model ignore |> ignore
        Assert.Equal(1, forked.Turns.Length)
        Assert.Equal<string list>(sourcePrefix, userTexts forked.Turns.Head)
        Assert.Equal(1, source.Turns.Length)

        model <- { model with Composer.Text = "only on the forked thread" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" forkedId host)
        model <- fst (update (Approve(forkedId, pendingId "Write" forkedId host, true)) model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" forkedId host)
        model <- fst (update (Approve(forkedId, pendingId "RunCommand" forkedId host, true)) model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (host.FindActiveTurn forkedId))

        let sourceAfter = requireSession sourceId host
        let forkedAfter = requireSession forkedId host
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
                model <- fst (update NewSession model)
                let threadId = Option.get model.SelectedSessionId

                model <- { model with Composer.Text = "first turn" }
                model <- fst (update Send model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)
                model <- fst (update (Approve(threadId, pendingId "Write" threadId host, true)) model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" threadId host)
                model <- fst (update (Approve(threadId, pendingId "RunCommand" threadId host, true)) model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (host.FindActiveTurn threadId))

                model <- { model with Composer.Text = "second turn that we cancel" }
                model <- fst (update Send model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)
                model <- fst (update (Cancel threadId) model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () ->
                    let thread = requireSession threadId host
                    thread.Turns.Length = 2 && thread.Turns[1].Status = TurnStatus.Aborted)

                model <- fst (update (Rollback threadId) model)
                Assert.Equal("已回退最近一轮", feedbackMessage model)
                let thread = requireSession threadId host
                Assert.Equal(1, thread.Turns.Length)
                Assert.Equal(TurnStatus.Completed, thread.Turns.Head.Status)
                Assert.Equal<string list>([ "first turn" ], userTexts thread.Turns.Head)
                view model ignore |> ignore
                return threadId
            }

        let! threadId = sourceId
        use resumed = new JanusHost(root, ScriptedTurnEngine())
        let model, _ = init resumed workspace
        let thread = requireSession threadId resumed
        Assert.Equal(1, thread.Turns.Length)
        Assert.Equal(TurnStatus.Completed, thread.Turns.Head.Status)
        Assert.Equal<string list>([ "first turn" ], userTexts thread.Turns.Head)
        view model ignore |> ignore
    }

[<Fact>]
let rollbackTwoTurnsSurvivesReload () =
    task {
        let root = Path.Combine(Path.GetTempPath(), "janus-app-rollback2-" + Guid.NewGuid().ToString("N"))
        let workspace = Path.Combine(root, "ws")
        Directory.CreateDirectory workspace |> ignore
        File.WriteAllText(Path.Combine(workspace, "README.md"), "hello")

        let sourceId =
            task {
                use host = new JanusHost(root, ScriptedTurnEngine())
                let mutable model, _ = init host workspace
                model <- fst (update NewSession model)
                let threadId = Option.get model.SelectedSessionId

                model <- fst (update (RollbackTwo threadId) model)
                Assert.Equal("不能回退到对话开始之前。", feedbackMessage model)
                Assert.Equal(0, (requireSession threadId host).Turns.Length)

                model <- { model with Composer.Text = "first turn" }
                model <- fst (update Send model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)
                model <- fst (update (Approve(threadId, pendingId "Write" threadId host, true)) model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" threadId host)
                model <- fst (update (Approve(threadId, pendingId "RunCommand" threadId host, true)) model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (host.FindActiveTurn threadId))

                model <- fst (update (RollbackTwo threadId) model)
                Assert.Equal("不能回退到对话开始之前。", feedbackMessage model)
                Assert.Equal(1, (requireSession threadId host).Turns.Length)

                model <- { model with Composer.Text = "second turn" }
                model <- fst (update Send model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)
                model <- fst (update (Approve(threadId, pendingId "Write" threadId host, true)) model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" threadId host)
                model <- fst (update (Approve(threadId, pendingId "RunCommand" threadId host, true)) model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (host.FindActiveTurn threadId))

                Assert.Equal(2, (requireSession threadId host).Turns.Length)
                model <- fst (update (RollbackTwo threadId) model)
                Assert.Equal("已回退最近两轮", feedbackMessage model)
                let thread = requireSession threadId host
                Assert.Equal(0, thread.Turns.Length)
                use observer = host.Subscribe()
                Assert.Equal(0, (requireSession threadId observer).Turns.Length)
                view model ignore |> ignore
                return threadId
            }

        let! threadId = sourceId
        use resumed = new JanusHost(root, ScriptedTurnEngine())
        let model, _ = init resumed workspace
        let thread = requireSession threadId resumed
        Assert.Equal(0, thread.Turns.Length)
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
        model <- fst (update NewSession model)
        let threadId = Option.get model.SelectedSessionId

        model <- { model with Composer.Text = "write file" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)
        let turnId =
            match host.FindActiveTurn threadId with
            | null -> failwith "No active turn."
            | turn -> turn.Id

        model <- fst (update (Fork(threadId, turnId)) model)
        Assert.Contains("正在进行", feedbackMessage model, StringComparison.OrdinalIgnoreCase)
        Assert.Equal(1, host.Snapshot.Sessions.Length)

        model <- fst (update (Rollback threadId) model)
        Assert.Contains("正在进行", feedbackMessage model, StringComparison.OrdinalIgnoreCase)
        Assert.Equal(1, (requireSession threadId host).Turns.Length)
        Assert.Equal(TurnStatus.InProgress, (requireSession threadId host).Turns.Head.Status)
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

        let! threadId, newSessionId =
            task {
                use host = new JanusHost(root, ScriptedTurnEngine())
                let mutable model, _ = init host workspace
                model <- fst (update NewSession model)
                let threadId = Option.get model.SelectedSessionId

                model <- { model with Composer.Text = firstUser }
                model <- fst (update Send model)
                Assert.Equal("已开始新一轮", feedbackMessage model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)

                model <- { model with Composer.Text = steerUser }
                model <- fst (update Send model)
                Assert.Equal("已追加到当前轮次", feedbackMessage model)
                Assert.Equal<string list>([ firstUser; steerUser ], userTexts (requireSession threadId host).Turns.Head)

                model <- fst (update (Approve(threadId, pendingId "Write" threadId host, true)) model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" threadId host)
                model <- fst (update (Approve(threadId, pendingId "RunCommand" threadId host, true)) model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (host.FindActiveTurn threadId))
                Assert.Equal(TurnStatus.Completed, (requireSession threadId host).Turns.Head.Status)
                let completedTurnId = (requireSession threadId host).Turns.Head.Id

                model <- { model with Composer.Text = "another turn to cancel" }
                model <- fst (update Send model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)
                let lateApproval = pendingId "Write" threadId host
                model <- fst (update (Cancel threadId) model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () ->
                    let thread = requireSession threadId host
                    thread.Turns.Length = 2 && thread.Turns[1].Status = TurnStatus.Aborted)
                model <- fst (update (Approve(threadId, lateApproval, true)) model)
                Assert.Equal("已丢弃过期审批 " + lateApproval + "。", feedbackMessage model)

                model <- fst (update (Fork(threadId, completedTurnId)) model)
                Assert.Equal("已创建 Fork", feedbackMessage model)
                let newSessionId = Option.get model.SelectedSessionId
                Assert.NotEqual<string>(threadId, newSessionId)
                Assert.Equal<string list>([ firstUser; steerUser ], userTexts (requireSession newSessionId host).Turns.Head)

                model <- { model with Composer.Text = forkOnly }
                model <- fst (update Send model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" newSessionId host)
                model <- fst (update (Approve(newSessionId, pendingId "Write" newSessionId host, true)) model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" newSessionId host)
                model <- fst (update (Approve(newSessionId, pendingId "RunCommand" newSessionId host, true)) model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (host.FindActiveTurn newSessionId))
                Assert.Equal(2, (requireSession newSessionId host).Turns.Length)
                Assert.Contains(forkOnly, userTexts (requireSession newSessionId host).Turns[1])
                Assert.DoesNotContain(forkOnly, (requireSession threadId host).Turns |> List.collect userTexts)

                model <- fst (update (SelectSession threadId) model)
                model <- fst (update (Rollback threadId) model)
                Assert.Equal("已回退最近一轮", feedbackMessage model)
                let source = requireSession threadId host
                Assert.Equal(1, source.Turns.Length)
                Assert.Equal(TurnStatus.Completed, source.Turns.Head.Status)
                Assert.Equal<string list>([ firstUser; steerUser ], userTexts source.Turns.Head)
                view model ignore |> ignore
                return threadId, newSessionId
            }

        use resumed = new JanusHost(root, ScriptedTurnEngine())
        let resumedModel, _ = init resumed workspace
        let resumedSource = requireSession threadId resumed
        let resumedFork = requireSession newSessionId resumed
        Assert.Equal(1, resumedSource.Turns.Length)
        Assert.Equal<string list>([ firstUser; steerUser ], userTexts resumedSource.Turns.Head)
        Assert.Equal(2, resumedFork.Turns.Length)
        Assert.Contains(forkOnly, userTexts resumedFork.Turns[1])
        view resumedModel ignore |> ignore
    }

let private lastTurn (threadId: string) (client: IAhpClient) =
    match client.FindSession threadId with
    | null -> failwith "Thread missing."
    | thread ->
        match List.tryLast thread.Turns with
        | None -> failwith "Turn missing."
        | Some turn -> turn

let private hasAppliedFile threadId (client: IAhpClient) =
    match client.FindSession threadId with
    | null -> false
    | thread ->
        thread.Turns
        |> List.collect (fun turn -> turn.Items)
        |> List.exists (function
            | FileChange(_, _, _, Janus.Ahp.FileChangeStatus.Applied) -> true
            | _ -> false)

let private hasApprovalKind (kindPart: string) threadId (client: IAhpClient) =
    match client.FindSession threadId with
    | null -> false
    | thread ->
        thread.Turns
        |> List.collect (fun turn -> turn.Items)
        |> List.exists (function
            | Approval(_, _, kind, _, _) when kind.Contains(kindPart) -> true
            | _ -> false)

[<Fact>]
let dualClientWalksTurnApprovalSteerAndCancel () =
    task {
        let root = Path.Combine(Path.GetTempPath(), "janus-app-dual-" + Guid.NewGuid().ToString("N"))
        let workspace = Path.Combine(root, "ws")
        Directory.CreateDirectory workspace |> ignore
        File.WriteAllText(Path.Combine(workspace, "README.md"), "hello")
        let firstUser = "在 README 末尾加一行 janus-0.3。"
        let steerUser = "再写一行到 CHANGELOG。"

        use host = new JanusHost(root, ScriptedTurnEngine())
        use clientA = host.Subscribe()
        use clientB = host.Subscribe()
        let mutable a, _ = init clientA workspace
        let mutable b, _ = init clientB workspace
        a <- fst (update NewSession a)
        let threadId = Option.get a.SelectedSessionId
        Assert.True(b.SelectedSessionId.IsNone)

        a <- { a with Composer.Text = firstUser }
        Assert.NotEqual<string>(a.Composer.Text, b.Composer.Text)

        a <- fst (update Send a)
        Assert.Equal("已开始新一轮", feedbackMessage a)
        Assert.Equal("", a.Composer.Text)
        Assert.Equal("", b.Composer.Text)

        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () ->
            hasPending "Write" threadId clientA && hasPending "Write" threadId clientB)
        Assert.Equal<string list>([ firstUser ], userTexts (lastTurn threadId clientB))
        Assert.True(hasPending "Write" threadId clientA)

        let writeId = pendingId "Write" threadId clientB
        b <- fst (update (Approve(threadId, writeId, true)) b)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () ->
            not (hasPending "Write" threadId clientA) && hasAppliedFile threadId clientA)
        Assert.False(hasPending "Write" threadId clientA)
        Assert.True(hasAppliedFile threadId clientB)

        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" threadId clientA)
        a <- { a with Composer.Text = steerUser }
        a <- fst (update Send a)
        Assert.Equal("已追加到当前轮次", feedbackMessage a)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () ->
            userTexts (lastTurn threadId clientA) = [ firstUser; steerUser ]
            && userTexts (lastTurn threadId clientB) = [ firstUser; steerUser ])

        b <- fst (update (Cancel threadId) b)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () ->
            (lastTurn threadId clientA).Status = TurnStatus.Aborted
            && (lastTurn threadId clientB).Status = TurnStatus.Aborted)

        view a ignore |> ignore
        view b ignore |> ignore
    }

[<Fact>]
let coworkWriteSkipsApprovalWhileCodingStillAsks () =
    task {
        let root = Path.Combine(Path.GetTempPath(), "janus-app-mode-" + Guid.NewGuid().ToString("N"))
        let workspace = Path.Combine(root, "ws")
        Directory.CreateDirectory workspace |> ignore
        File.WriteAllText(Path.Combine(workspace, "README.md"), "hello")

        use host = new JanusHost(root, ScriptedTurnEngine())
        use client = host.Subscribe()
        let mutable model, _ = init client workspace
        model <- fst (update NewSession model)
        let codingId = Option.get model.SelectedSessionId

        model <- fst (update (ModeChanged "cowork") model)
        model <- fst (update NewSession model)
        let coworkId = Option.get model.SelectedSessionId
        let coworkRoot = Path.Combine(root, "cowork")
        Assert.Equal("cowork", (requireSession coworkId client).Mode)
        Assert.Equal(coworkRoot, (requireSession coworkId client).Workspace)

        model <- { model with Composer.Text = "写一份 notes.md，第一行 janus-0.3-cowork。" }
        model <- fst (update Send model)
        Assert.Equal("已开始新一轮", feedbackMessage model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" coworkId client)
        Assert.False(hasPending "Write" coworkId client)
        Assert.False(hasApprovalKind "Write" coworkId client)
        Assert.Equal("janus-0.1" + Environment.NewLine, File.ReadAllText(Path.Combine(coworkRoot, "README.md")))
        Assert.Equal("hello", File.ReadAllText(Path.Combine(workspace, "README.md")))

        model <- fst (update (Cancel coworkId) model)
        model <- fst (update (SelectSession codingId) model)
        model <- { model with Composer.Text = "在 README 末尾加一行 janus-0.3。" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" codingId client)
        view model ignore |> ignore
    }

[<Fact>]
let newCoworkSessionDoesNotNeedGitWorkspace () =
    task {
        let root = Path.Combine(Path.GetTempPath(), "janus-app-cowork-home-" + Guid.NewGuid().ToString("N"))
        Directory.CreateDirectory root |> ignore
        use host = new JanusHost(root, ScriptedTurnEngine())
        use client = host.Subscribe()
        let missing = Path.Combine(root, "no-such-git")
        let mutable model, _ = init client missing
        model <- fst (update (ModeChanged "cowork") model)
        model <- fst (update NewSession model)
        Assert.Equal("对话已创建", feedbackMessage model)
        let thread = requireSession (Option.get model.SelectedSessionId) client
        Assert.Equal("cowork", thread.Mode)
        Assert.Equal(Path.Combine(root, "cowork"), thread.Workspace)
        view model ignore |> ignore
    }


[<Fact>]
let scriptedTurnExposesPlanAndChangesetToView () =
    task {
        let root = Path.Combine(Path.GetTempPath(), "janus-app-plan-" + Guid.NewGuid().ToString("N"))
        let workspace = Path.Combine(root, "ws")
        Directory.CreateDirectory workspace |> ignore
        File.WriteAllText(Path.Combine(workspace, "README.md"), "hello")

        use host = new JanusHost(root, ScriptedTurnEngine())
        use client = host.Subscribe()
        let mutable model, _ = init client workspace
        model <- fst (update NewSession model)
        let threadId = Option.get model.SelectedSessionId
        model <- { model with Composer.Text = "先列出计划然后执行。" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId client)
        model <- fst (update (Approve(threadId, pendingId "Write" threadId client, true)) model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" threadId client)
        model <- fst (update (Approve(threadId, pendingId "RunCommand" threadId client, true)) model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (client.FindActiveTurn threadId))

        let thread = requireSession threadId client
        match thread.Turns.Head.Items |> List.tryFind (function Plan _ -> true | _ -> false) with
        | Some(Plan(_, title, steps)) ->
            Assert.Equal("Edit README", title)
            Assert.Equal(2, steps.Length)
            Assert.Equal(Janus.Ahp.PlanStepStatus.Completed, steps.Tail.Head.Status)
        | other -> failwithf "expected Plan, got %A" other

        let changeset = List.exactlyOne (client.Snapshot.ChangesetsFor threadId)
        Assert.Contains(changeset.Files, fun file -> file.Path = "README.md")
        view model ignore |> ignore
    }

[<Fact>]
let dualClientSeesSamePlanAndChangeset () =
    task {
        let root = Path.Combine(Path.GetTempPath(), "janus-app-plan-dual-" + Guid.NewGuid().ToString("N"))
        let workspace = Path.Combine(root, "ws")
        Directory.CreateDirectory workspace |> ignore
        File.WriteAllText(Path.Combine(workspace, "README.md"), "hello")

        use host = new JanusHost(root, ScriptedTurnEngine())
        use clientA = host.Subscribe()
        use clientB = host.Subscribe()
        let mutable a, _ = init clientA workspace
        let mutable b, _ = init clientB workspace
        a <- fst (update NewSession a)
        let threadId = Option.get a.SelectedSessionId
        a <- { a with Composer.Text = "先列出计划然后执行。" }
        a <- fst (update Send a)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId clientA && hasPending "Write" threadId clientB)
        b <- fst (update (Approve(threadId, pendingId "Write" threadId clientB, true)) b)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" threadId clientA)
        a <- fst (update (Approve(threadId, pendingId "RunCommand" threadId clientA, true)) a)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () ->
            isNull (clientA.FindActiveTurn threadId) && isNull (clientB.FindActiveTurn threadId))

        let planA = (requireSession threadId clientA).Turns.Head.Items |> List.pick (function Plan(_, title, steps) -> Some(title, steps) | _ -> None)
        let planB = (requireSession threadId clientB).Turns.Head.Items |> List.pick (function Plan(_, title, steps) -> Some(title, steps) | _ -> None)
        Assert.Equal(planA, planB)
        Assert.Equal<string list>(
            (clientA.Snapshot.ChangesetsFor threadId) |> List.collect (fun cs -> cs.Files |> List.map (fun file -> file.Path)),
            (clientB.Snapshot.ChangesetsFor threadId) |> List.collect (fun cs -> cs.Files |> List.map (fun file -> file.Path)))
        view a ignore |> ignore
        view b ignore |> ignore
    }
[<Fact>]
let windowTitleIsNotPointOne () =
    Assert.False(windowTitle.Contains("0.1", StringComparison.Ordinal))
    Assert.False(String.IsNullOrWhiteSpace windowTitle)

[<Fact>]
let externalModeWalksAcpLoopback () =
    task {
        let root = Path.Combine(Path.GetTempPath(), "janus-app-ext-" + Guid.NewGuid().ToString("N"))
        let workspace = Path.Combine(root, "ws")
        Directory.CreateDirectory workspace |> ignore
        File.WriteAllText(Path.Combine(workspace, "README.md"), "hello")

        use host = new JanusHost(root, Janus.Protocols.Acp.HostEngines.Create(true))
        use client = host.Subscribe()
        let mutable model, _ = init client workspace
        model <- fst (update (ModeChanged "external") model)
        model <- fst (update NewSession model)
        let threadId = Option.get model.SelectedSessionId
        Assert.Equal("external", (requireSession threadId client).Mode)

        model <- { model with Composer.Text = "do 0.6" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 8.0) (fun () -> hasPending "RunCommand" threadId client)
        model <- fst (update (Approve(threadId, pendingId "RunCommand" threadId client, true)) model)
        do! waitFor (TimeSpan.FromSeconds 8.0) (fun () -> isNull (client.FindActiveTurn threadId))

        let turn = (requireSession threadId client).Turns.Head
        Assert.Equal(TurnStatus.Completed, turn.Status)
        match turn.Items |> List.tryFindBack (function AgentMessage _ -> true | _ -> false) with
        | Some(AgentMessage(_, text)) -> Assert.Equal("janus-0.6", text)
        | other -> failwithf "expected janus-0.6, got %A" other
        view model ignore |> ignore
    }

type CodewordChatClient() =
    static member Reply(messages: ChatMessage seq) =
        let blob =
            messages
            |> Seq.map (fun message -> message.Text)
            |> String.concat " "
        if blob.Contains("janus-0.7", StringComparison.Ordinal) then
            "the codeword is janus-0.7"
        else
            "I do not know."

    interface IChatClient with
        member this.GetService(serviceType, _) =
            if serviceType = typeof<ChatClientMetadata> then box (ChatClientMetadata("codeword")) else null
        member _.Dispose() = ()
        member _.GetResponseAsync(messages, _, _) =
            let reply = ChatMessage(ChatRole.Assistant, CodewordChatClient.Reply messages)
            Task.FromResult(ChatResponse(ResizeArray<ChatMessage>([ reply ])))
        member _.GetStreamingResponseAsync(messages, _, ct) =
            let channel = Channel.CreateUnbounded<ChatResponseUpdate>()
            ignore (channel.Writer.TryWrite(ChatResponseUpdate(ChatRole.Assistant, CodewordChatClient.Reply messages)))
            channel.Writer.Complete()
            channel.Reader.ReadAllAsync(ct)

[<Fact>]
let codewordMemoryWalksFakeRuntime () =
    task {
        let root = Path.Combine(Path.GetTempPath(), "janus-app-codeword-" + Guid.NewGuid().ToString("N"))
        Directory.CreateDirectory root |> ignore
        use host = new JanusHost(root, new CodingLiteTurnEngine(new CodewordChatClient()))
        use client = host.Subscribe()
        let mutable model, _ = init client root
        model <- fst (update NewSession model)
        let threadId = Option.get model.SelectedSessionId

        model <- { model with Composer.Text = "remember the codeword janus-0.7, do not write a file" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (client.FindActiveTurn threadId))

        model <- { model with Composer.Text = "what is the codeword?" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (client.FindActiveTurn threadId))

        let turn = (requireSession threadId client).Turns |> List.item 1
        match turn.Items |> List.tryFindBack (function AgentMessage _ -> true | _ -> false) with
        | Some(AgentMessage(_, text)) -> Assert.Contains("janus-0.7", text)
        | other -> failwithf "expected codeword, got %A" other
        view model ignore |> ignore
    }

[<Fact>]
let compactionRendersOnTurnAndSecondClient () =
    task {
        let compact = CompactSettings(10, "summary janus-0.7")
        let root = Path.Combine(Path.GetTempPath(), "janus-app-compact-" + Guid.NewGuid().ToString("N"))
        let workspace = Path.Combine(root, "ws")
        Directory.CreateDirectory workspace |> ignore
        File.WriteAllText(Path.Combine(workspace, "README.md"), "hello")

        use host = new JanusHost(root, ScriptedTurnEngine(compact))
        use clientA = host.Subscribe()
        use clientB = host.Subscribe()
        let mutable a, _ = init clientA workspace
        let mutable b, _ = init clientB workspace
        a <- fst (update NewSession a)
        let threadId = Option.get a.SelectedSessionId

        a <- { a with Composer.Text = "edit readme" }
        a <- fst (update Send a)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId clientA)
        a <- fst (update (Approve(threadId, pendingId "Write" threadId clientA, true)) a)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" threadId clientA)
        a <- fst (update (Approve(threadId, pendingId "RunCommand" threadId clientA, true)) a)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (clientA.FindActiveTurn threadId))

        a <- { a with Composer.Text = "continue" }
        a <- fst (update Send a)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId clientA)
        b <- fst (update (Approve(threadId, pendingId "Write" threadId clientB, true)) b)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" threadId clientA)
        a <- fst (update (Approve(threadId, pendingId "RunCommand" threadId clientA, true)) a)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () ->
            isNull (clientA.FindActiveTurn threadId) && isNull (clientB.FindActiveTurn threadId))

        let compactionA =
            (requireSession threadId clientA).Turns
            |> List.collect (fun turn -> turn.Items)
            |> List.pick (function Compaction(_, summary, _) -> Some summary | _ -> None)
        let compactionB =
            (requireSession threadId clientB).Turns
            |> List.collect (fun turn -> turn.Items)
            |> List.pick (function Compaction(_, summary, _) -> Some summary | _ -> None)
        Assert.Equal("summary janus-0.7", compactionA)
        Assert.Equal(compactionA, compactionB)
        Assert.True(obj.ReferenceEquals(clientA.Snapshot, clientA.Snapshot))
        view a ignore |> ignore
        view b ignore |> ignore
    }

[<Fact>]
let compactionRendersWithoutInjectedSummary () =
    task {
        let compact = CompactSettings(10, Unchecked.defaultof<string>)
        let root = Path.Combine(Path.GetTempPath(), "janus-app-summarize-" + Guid.NewGuid().ToString("N"))
        Directory.CreateDirectory root |> ignore
        use host = new JanusHost(root, new CodingLiteTurnEngine(new CodewordChatClient(), compact = compact))
        use client = host.Subscribe()
        let mutable model, _ = init client root
        model <- fst (update NewSession model)
        let threadId = Option.get model.SelectedSessionId

        model <- { model with Composer.Text = "remember janus-0.7 " + String('x', 40) }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (client.FindActiveTurn threadId))

        model <- { model with Composer.Text = "continue" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (client.FindActiveTurn threadId))

        let summary =
            (requireSession threadId client).Turns
            |> List.collect (fun turn -> turn.Items)
            |> List.pick (function Compaction(_, text, _) -> Some text | _ -> None)
        Assert.False(String.IsNullOrWhiteSpace summary)
        view model ignore |> ignore
    }

[<Fact>]
let queueThenSteerThenSecondTurn () =
    task {
        use harness = new Harness("janus-app-queue-", ScriptedTurnEngine())
        let host = harness.Host
        let workspace = harness.Workspace
        use client = host.Subscribe()
        let mutable model, _ = init client workspace
        model <- fst (update NewSession model)
        let threadId = Option.get model.SelectedSessionId

        model <- { model with Composer.Text = "edit readme" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId client)

        model <- { model with Composer.Text = "remember janus-0.8, do not write a file" }
        model <- fst (update Queue model)
        Assert.Equal("已加入下一轮队列", feedbackMessage model)
        Assert.Equal("", model.Composer.Text)
        Assert.Equal(1, (requireSession threadId client).Turns.Length)
        Assert.Equal("remember janus-0.8, do not write a file", (requireSession threadId client).QueuedTextOrNull)
        let queued = requireSession threadId client
        Assert.Contains("(queued)", sessionLabel client.Snapshot queued)

        model <- { model with Composer.Text = "also CHANGELOG" }
        model <- fst (update Send model)
        Assert.Equal("已追加到当前轮次", feedbackMessage model)
        Assert.Equal(1, (requireSession threadId client).Turns.Length)

        model <- fst (update (Approve(threadId, pendingId "Write" threadId client, true)) model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" threadId client)
        model <- fst (update (Approve(threadId, pendingId "RunCommand" threadId client, true)) model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () ->
            (requireSession threadId client).Turns.Length = 2
            && isNull (client.FindActiveTurn threadId) = false || (requireSession threadId client).Turns.Length = 2)

        do! waitFor (TimeSpan.FromSeconds 8.0) (fun () ->
            let thread = requireSession threadId client
            thread.Turns.Length >= 2 && String.IsNullOrEmpty thread.QueuedTextOrNull)

        let consumed = requireSession threadId client
        Assert.DoesNotContain("(queued)", sessionLabel client.Snapshot consumed)
        let second = consumed.Turns |> List.item 1
        match second.Items |> List.tryFind (function UserMessage _ -> true | _ -> false) with
        | Some(UserMessage(_, text)) -> Assert.Contains("janus-0.8", text)
        | other -> failwithf "expected queued user message, got %A" other
        view model ignore |> ignore
    }

[<Fact>]
let dualClientAgreesOnQueuedSecondTurn () =
    task {
        let root = Path.Combine(Path.GetTempPath(), "janus-app-queue-dual-" + Guid.NewGuid().ToString("N"))
        let workspace = Path.Combine(root, "ws")
        Directory.CreateDirectory workspace |> ignore
        File.WriteAllText(Path.Combine(workspace, "README.md"), "hello")

        use host = new JanusHost(root, ScriptedTurnEngine())
        use clientA = host.Subscribe()
        use clientB = host.Subscribe()
        let mutable a, _ = init clientA workspace
        let mutable b, _ = init clientB workspace
        a <- fst (update NewSession a)
        let threadId = Option.get a.SelectedSessionId
        b <- { b with SelectedSessionId = Some threadId }

        a <- { a with Composer.Text = "edit readme" }
        a <- fst (update Send a)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId clientA && hasPending "Write" threadId clientB)

        a <- { a with Composer.Text = "remember janus-0.8, do not write a file" }
        a <- fst (update Queue a)
        Assert.Equal("remember janus-0.8, do not write a file", (requireSession threadId clientB).QueuedTextOrNull)
        Assert.Equal(1, (requireSession threadId clientA).Turns.Length)
        Assert.Equal(1, (requireSession threadId clientB).Turns.Length)

        a <- { a with Composer.Text = "also CHANGELOG" }
        a <- fst (update Send a)
        Assert.Equal("已追加到当前轮次", feedbackMessage a)

        b <- fst (update (Approve(threadId, pendingId "Write" threadId clientB, true)) b)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" threadId clientA)
        a <- fst (update (Approve(threadId, pendingId "RunCommand" threadId clientA, true)) a)
        do! waitFor (TimeSpan.FromSeconds 8.0) (fun () ->
            let ta = requireSession threadId clientA
            let tb = requireSession threadId clientB
            ta.Turns.Length = 2 && tb.Turns.Length = 2 && String.IsNullOrEmpty ta.QueuedTextOrNull && String.IsNullOrEmpty tb.QueuedTextOrNull)

        let textA =
            (requireSession threadId clientA).Turns
            |> List.item 1
            |> fun turn -> turn.Items |> List.pick (function UserMessage(_, text) -> Some text | _ -> None)
        let textB =
            (requireSession threadId clientB).Turns
            |> List.item 1
            |> fun turn -> turn.Items |> List.pick (function UserMessage(_, text) -> Some text | _ -> None)
        Assert.Contains("janus-0.8", textA)
        Assert.Equal(textA, textB)
        view a ignore |> ignore
        view b ignore |> ignore
    }

[<Fact>]
let firstSendRenamesSidebarTitleToJanus011 () =
    task {
        let root = Path.Combine(Path.GetTempPath(), "janus-app-title-" + Guid.NewGuid().ToString("N"))
        let workspace = Path.Combine(root, "ws")
        Directory.CreateDirectory workspace |> ignore
        use host = new JanusHost(root, ScriptedTurnEngine())
        let mutable model, _ = init host workspace
        model <- fst (update NewSession model)
        let threadId = Option.get model.SelectedSessionId
        Assert.Equal("Thread", (requireSession threadId host).Title)
        model <- { model with Composer.Text = "remember janus-0.11, do not write a file" }
        model <- fst (update Send model)
        Assert.Equal("已开始新一轮", feedbackMessage model)
        let title = (requireSession threadId host).Title
        Assert.Contains("janus-0.11", title)
        Assert.NotEqual<string>("Thread", title)
        view model ignore |> ignore
        model <- fst (update (Cancel threadId) model)
    }

[<Fact>]
let failedTurnShowsErrorInView () =
    task {
        let root = Path.Combine(Path.GetTempPath(), "janus-app-error-" + Guid.NewGuid().ToString("N"))
        let workspace = Path.Combine(root, "ws")
        Directory.CreateDirectory workspace |> ignore
        use host = new JanusHost(root, FailingTurnEngine())
        let mutable model, _ = init host workspace
        model <- fst (update NewSession model)
        let threadId = Option.get model.SelectedSessionId
        model <- { model with Composer.Text = "hello" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () ->
            let thread = requireSession threadId host
            thread.Turns.Length = 1 && thread.Turns.Head.Status = Failed && thread.Turns.Head.Error = Some FailingTurnEngine.Message)
        Assert.Equal(Some FailingTurnEngine.Message, (requireSession threadId host).Turns.Head.Error)
        Dispatcher.UIThread.Invoke(fun () ->
            let thread = requireSession threadId host
            let turn = thread.Turns.Head
            let messages = ResizeArray<Msg>()
            let render state current =
                let section = Janus.App.Conversation.section thread current
                let tree = Janus.App.ConversationView.renderTurnSection state (Janus.App.Theme.palette Janus.App.Theme.Dark) messages.Add thread section
                (VirtualDom.create tree).GetLogicalDescendants() |> List.ofSeq
            let controls = render model turn
            Assert.Contains(controls, function :? TextBlock as t -> string t.Text = "执行失败，本轮已结束" | _ -> false)
            let kilo = render model { turn with Error = Some "模型请求失败（HTTP 403，account_restricted）。Kilo 账户受限，请联系 Kilo 支持。" }
            Assert.Contains(kilo, function :? TextBlock as t -> string t.Text = "Kilo 账户受限，请联系 Kilo 支持。" | _ -> false)
            let invalidToken = render model { turn with Error = Some "模型请求失败（HTTP 401，invalid_token）。Kilo 令牌无效，请在提供商设置中更新 API Key。" }
            Assert.Contains(invalidToken, function :? TextBlock as t -> string t.Text = "Kilo 令牌无效，请在提供商设置中更新 API Key。" | _ -> false)
            let details = controls |> List.pick (function :? Button as b when AutomationProperties.GetName b = "技术详情" -> Some b | _ -> None)
            details.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            let msg = Assert.Single messages
            Assert.Equal(ToggleActivityItem("error:" + threadId + ":" + turn.Id), msg)
            let expanded = fst (update msg model)
            let diagnostic = FailingTurnEngine.Message + " https://host/path?token=private Bearer private"
            let rows = render expanded { turn with Error = Some diagnostic }
            let visible = rows |> List.choose (function :? SelectableTextBlock as t -> Option.ofObj t.Text | _ -> None)
            Assert.Contains(TurnDiagnostics.redact diagnostic, visible)
            Assert.DoesNotContain(visible, fun text -> text.Contains("private")))
    }

[<Fact>]
let initSelectsFocusedSessionNotLaterEmptySession () =
    task {
        let root = Path.Combine(Path.GetTempPath(), "janus-app-focus-" + Guid.NewGuid().ToString("N"))
        let workspace = Path.Combine(root, "ws")
        Directory.CreateDirectory workspace |> ignore
        use host = new JanusHost(root, FailingTurnEngine())
        let mutable model, _ = init host workspace
        model <- fst (update NewSession model)
        let sessionA = Option.get model.SelectedSessionId
        model <- { model with Composer.Text = "hello" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () ->
            let thread = requireSession sessionA host
            thread.Turns.Length = 1 && thread.Turns.Head.Status = Failed)
        model <- fst (update NewSession model)
        let sessionB = Option.get model.SelectedSessionId
        Assert.NotEqual<string>(sessionA, sessionB)
        Assert.Equal(Some sessionB, model.SelectedSessionId)
        Assert.Equal(Some sessionA, host.Snapshot.FocusedSessionId)

        model <- fst (update (SelectSession sessionB) model)
        Assert.Equal(Some sessionB, model.SelectedSessionId)
        Assert.Equal(Some sessionA, host.Snapshot.FocusedSessionId)

        let reinit, _ = init host workspace
        Assert.Equal(Some sessionA, reinit.SelectedSessionId)
        view reinit ignore |> ignore
    }

[<Fact>]
let initFallsBackToLastSessionWhenNeverTurned () =
    task {
        let root = Path.Combine(Path.GetTempPath(), "janus-app-focus-tryLast-" + Guid.NewGuid().ToString("N"))
        let workspace = Path.Combine(root, "ws")
        Directory.CreateDirectory workspace |> ignore
        use host = new JanusHost(root, FailingTurnEngine())
        let mutable model, _ = init host workspace
        model <- fst (update NewSession model)
        let sessionA = Option.get model.SelectedSessionId
        model <- fst (update NewSession model)
        let sessionB = Option.get model.SelectedSessionId
        Assert.NotEqual<string>(sessionA, sessionB)
        Assert.Equal(None, host.Snapshot.FocusedSessionId)
        let reinit, _ = init host workspace
        Assert.Equal(Some sessionB, reinit.SelectedSessionId)
    }

let private readShared path =
    use fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)
    use reader = new StreamReader(fs)
    reader.ReadToEnd()

[<Fact>]
let resumeAfterUnfinishedTurnAllowsSendWithoutRetryButton () =
    task {
        let root = Path.Combine(Path.GetTempPath(), "janus-app-resume-abort-" + Guid.NewGuid().ToString("N"))
        let workspace = Path.Combine(root, "ws")
        Directory.CreateDirectory workspace |> ignore
        let rollout = Path.Combine(root, "rollout.jsonl")
        let host = new JanusHost(root, ScriptedTurnEngine())
        let mutable model, _ = init host workspace
        model <- fst (update NewSession model)
        let threadId = Option.get model.SelectedSessionId
        model <- { model with Composer.Text = "hello" }
        model <- fst (update Send model)
        Assert.Equal("已开始新一轮", feedbackMessage model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> host.FindActiveTurn threadId <> null)
        let crashJsonl = readShared rollout
        view model ignore |> ignore
        do! host.DisposeAsync().AsTask()
        File.WriteAllText(rollout, crashJsonl)
        use resumed = new JanusHost(root, ScriptedTurnEngine())
        let mutable resumedModel, _ = init resumed workspace
        Assert.Equal(Some threadId, resumedModel.SelectedSessionId)
        Assert.Equal(TurnStatus.Aborted, (requireSession threadId resumed).Turns.Head.Status)
        Assert.Equal(Some "leftover", (requireSession threadId resumed).Turns.Head.Error)
        Assert.Contains("leftover", text (requireSession threadId resumed).Turns.Head)
        Assert.True(isNull (resumed.FindActiveTurn threadId))
        resumedModel <- { resumedModel with Composer.Text = "again after crash" }
        resumedModel <- fst (update Send resumedModel)
        Assert.Equal("已开始新一轮", feedbackMessage resumedModel)
        Assert.Equal(2, (requireSession threadId resumed).Turns.Length)
        view resumedModel ignore |> ignore
        resumedModel <- fst (update (Cancel threadId) resumedModel)
    }

[<Fact>]
let userCanSetSessionTitle () =
    task {
        use harness = new Harness("janus-app-title-", FailingTurnEngine())
        let host = harness.Host
        let workspace = harness.Workspace
        let mutable model, _ = init host workspace
        model <- fst (update NewSession model)
        let threadId = Option.get model.SelectedSessionId
        model <- { model with Composer.Text = "remember janus-0.11, do not write a file" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () ->
            let thread = requireSession threadId host
            thread.Turns.Length = 1 && thread.Turns.Head.Status = Failed)
        Assert.Equal("remember janus-0.11, do not write a file", (requireSession threadId host).Title)
        Assert.Contains("remember janus-0.11", sessionLabel host.Snapshot (requireSession threadId host))

        model <- fst (update (TitleDraftChanged "janus-0.21") model)
        model <- fst (update SetTitle model)
        Assert.Equal("对话标题已更新", feedbackMessage model)
        Assert.Equal("janus-0.21", (requireSession threadId host).Title)
        Assert.Contains("janus-0.21", sessionLabel host.Snapshot (requireSession threadId host))

        use other = host.Subscribe()
        Assert.Equal("janus-0.21", (requireSession threadId other).Title)

        model <- fst (update (TitleDraftChanged "   ") model)
        model <- fst (update SetTitle model)
        Assert.Contains("不能为空", feedbackMessage model)
        Assert.Equal("janus-0.21", (requireSession threadId host).Title)

        model <- { model with Composer.Text = "second prompt" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> (requireSession threadId host).Turns.Length = 2)
        Assert.Equal("janus-0.21", (requireSession threadId host).Title)
        view model ignore |> ignore
    }

[<Fact>]
let userCanDeleteIdleSession () =
    task {
        use harness = new Harness("janus-app-delete-", ScriptedTurnEngine())
        let host = harness.Host
        let workspace = harness.Workspace
        let mutable model, _ = init host workspace
        model <- fst (update NewSession model)
        let keepId = Option.get model.SelectedSessionId
        model <- fst (update NewSession model)
        let dropId = Option.get model.SelectedSessionId
        model <- fst (update (Delete dropId) model)
        Assert.Equal("对话已删除", feedbackMessage model)
        Assert.Null(host.FindSession dropId)
        Assert.NotNull(host.FindSession keepId)
        Assert.Equal(Some keepId, model.SelectedSessionId)
        view model ignore |> ignore

        model <- { model with Composer.Text = "Add janus-0.1 to README and show git diff." }
        model <- fst (update Send model)
        Assert.Equal("已开始新一轮", feedbackMessage model)
        model <- fst (update (Delete keepId) model)
        Assert.Contains("正在进行", feedbackMessage model)
        Assert.NotNull(host.FindSession keepId)
        model <- fst (update (Cancel keepId) model)
    }

[<Fact>]
let retryFailedTurnStartsWithOriginalPrompt () =
    task {
        use harness = new Harness("janus-app-retry-fail-", FailingTurnEngine())
        let host = harness.Host
        let workspace = harness.Workspace
        let mutable model, _ = init host workspace
        model <- fst (update NewSession model)
        let threadId = Option.get model.SelectedSessionId
        model <- { model with Composer.Text = "remember janus-0.22, do not write a file" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () ->
            let thread = requireSession threadId host
            thread.Turns.Length = 1 && thread.Turns.Head.Status = Failed)
        model <- fst (update (Retry threadId) model)
        Assert.Equal("已开始新一轮", feedbackMessage model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> (requireSession threadId host).Turns.Length = 2)
        let thread = requireSession threadId host
        Assert.Equal(Failed, thread.Turns.Head.Status)
        Assert.Equal<string list>([ "remember janus-0.22, do not write a file" ], userTexts thread.Turns[1])
        use other = host.Subscribe()
        Assert.Equal(2, (requireSession threadId other).Turns.Length)
        view model ignore |> ignore
    }

[<Fact>]
let retryAbortedTurnIgnoresSteerText () =
    task {
        use harness = new Harness("janus-app-retry-abort-", ScriptedTurnEngine())
        let host = harness.Host
        let workspace = harness.Workspace
        let mutable model, _ = init host workspace
        model <- fst (update NewSession model)
        let threadId = Option.get model.SelectedSessionId
        model <- { model with Composer.Text = "original janus-0.22 prompt" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)
        model <- { model with Composer.Text = "steer should not retry" }
        model <- fst (update Send model)
        Assert.Equal("已追加到当前轮次", feedbackMessage model)
        model <- fst (update (Cancel threadId) model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () ->
            let thread = requireSession threadId host
            thread.Turns.Length = 1 && thread.Turns.Head.Status = TurnStatus.Aborted)
        model <- fst (update (Retry threadId) model)
        Assert.Equal("已开始新一轮", feedbackMessage model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> (requireSession threadId host).Turns.Length = 2)
        let second = (requireSession threadId host).Turns[1]
        Assert.Equal<string list>([ "original janus-0.22 prompt" ], userTexts second)
        Assert.DoesNotContain("steer should not retry", userTexts second)
        view model ignore |> ignore
    }

[<Fact>]
let retryCompletedTurnStartsWithOriginalPrompt () =
    task {
        let mutable data = ""
        let mutable threadId = ""
        do!
            task {
                use harness = new Harness("janus-app-retry-done-", ScriptedTurnEngine())
                let host = harness.Host
                data <- harness.Root
                let mutable model, _ = init host harness.Workspace
                model <- fst (update NewSession model)
                threadId <- Option.get model.SelectedSessionId
                model <- { model with Composer.Text = "Add janus-0.1 to README and show git diff." }
                model <- fst (update Send model)
                do! waitForDraining (TimeSpan.FromSeconds 8.0) threadId host (fun () -> isNull (host.FindActiveTurn threadId))
                Assert.Equal(TurnStatus.Completed, (requireSession threadId host).Turns.Head.Status)
                model <- fst (update (Retry threadId) model)
                Assert.Equal("已开始新一轮", feedbackMessage model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> (requireSession threadId host).Turns.Length = 2)
                Assert.Equal<string list>(
                    [ "Add janus-0.1 to README and show git diff." ],
                    userTexts (requireSession threadId host).Turns[1])
                use other = host.Subscribe()
                Assert.Equal(2, (requireSession threadId other).Turns.Length)
                view model ignore |> ignore
            }
        use resumed = new JanusHost(data, ScriptedTurnEngine())
        Assert.Equal(2, (requireHostSession resumed threadId).Turns.Length)
    }


[<Fact>]
let queueTwoPromptsRunsFifo () =
    task {
        use harness = new Harness("janus-app-queue-two-", ScriptedTurnEngine())
        let host = harness.Host
        let workspace = harness.Workspace
        let mutable model, _ = init host workspace
        model <- fst (update NewSession model)
        let threadId = Option.get model.SelectedSessionId
        model <- { model with Composer.Text = "edit readme" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)
        model <- { model with Composer.Text = "queue-one" }
        model <- fst (update Queue model)
        Assert.Equal("已加入下一轮队列", feedbackMessage model)
        model <- { model with Composer.Text = "queue-two" }
        model <- fst (update Queue model)
        Assert.Equal("已加入下一轮队列", feedbackMessage model)
        Assert.Equal(2, (requireSession threadId host).QueuedText.Length)
        Assert.Contains("(queued)", sessionLabel host.Snapshot (requireSession threadId host))
        use other = host.Subscribe()
        Assert.Equal(2, (requireSession threadId other).QueuedText.Length)
        do! waitForDraining (TimeSpan.FromSeconds 12.0) threadId host (fun () ->
            let thread = requireSession threadId host
            thread.Turns.Length = 3 && String.IsNullOrEmpty thread.QueuedTextOrNull)
        let thread = requireSession threadId host
        Assert.DoesNotContain("(queued)", sessionLabel host.Snapshot thread)
        let text1 =
            thread.Turns
            |> List.item 1
            |> fun turn -> turn.Items |> List.pick (function UserMessage(_, text) -> Some text | _ -> None)
        let text2 =
            thread.Turns
            |> List.item 2
            |> fun turn -> turn.Items |> List.pick (function UserMessage(_, text) -> Some text | _ -> None)
        Assert.Equal("queue-one", text1)
        Assert.Equal("queue-two", text2)
        view model ignore |> ignore
    }


[<Fact>]
let compactIdleShortSessionShowsCompaction () =
    task {
        use harness = new Harness("janus-app-compact-", ScriptedTurnEngine(CompactSettings(CompactSettings.DefaultChars, "summary janus-0.24")))
        let host = harness.Host
        let workspace = harness.Workspace
        let mutable model, _ = init host workspace
        model <- fst (update NewSession model)
        let threadId = Option.get model.SelectedSessionId
        model <- { model with Composer.Text = "edit readme" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)
        model <- fst (update (Compact threadId) model)
        Assert.Contains("正在进行", feedbackMessage model)
        do! waitForDraining (TimeSpan.FromSeconds 12.0) threadId host (fun () ->
            isNull (host.FindActiveTurn threadId))
        model <- fst (update (Compact threadId) model)
        Assert.Equal("已开始压缩上下文", feedbackMessage model)
        do! waitForDraining (TimeSpan.FromSeconds 12.0) threadId host (fun () ->
            let thread = requireSession threadId host
            thread.Turns.Length >= 2
            && (thread.Turns
                |> List.exists (fun turn ->
                    turn.Items |> List.exists (function Compaction _ -> true | _ -> false))))
        use other = host.Subscribe()
        Assert.True(
            (requireSession threadId other).Turns
            |> List.exists (fun turn ->
                turn.Items |> List.exists (function Compaction _ -> true | _ -> false)))
        view model ignore |> ignore
    }

type DesktopEchoChatClient() =
    let mutable called = false
    let collect (options: ChatOptions | null) =
        if called then
            [ TextContent("desk echo done") :> AIContent ]
        else
            called <- true
            let name =
                match options with
                | null -> "mcp_desk_echo"
                | o ->
                    match o.Tools with
                    | null -> "mcp_desk_echo"
                    | tools ->
                        tools
                        |> Seq.tryPick (function
                            | :? AIFunction as fn when fn.Name = "mcp_desk_echo" -> Some fn.Name
                            | _ -> None)
                        |> Option.defaultValue "mcp_desk_echo"
            let args = System.Collections.Generic.Dictionary<string, obj>()
            args["text"] <- "janus-0.36"
            [ FunctionCallContent("call-desk-echo", name, args) :> AIContent ]

    interface IChatClient with
        member this.GetService(serviceType, _) =
            if serviceType = typeof<ChatClientMetadata> then box (ChatClientMetadata("desktop-mcp")) else null
        member _.Dispose() = ()
        member _.GetResponseAsync(_, options, _) =
            let msg = ChatMessage(ChatRole.Assistant, ResizeArray(collect options))
            Task.FromResult(ChatResponse(ResizeArray([ msg ])))
        member _.GetStreamingResponseAsync(_, options, ct) =
            let channel = Channel.CreateUnbounded<ChatResponseUpdate>()
            for content in collect options do
                ignore (channel.Writer.TryWrite(ChatResponseUpdate(ChatRole.Assistant, ResizeArray([ content ]))))
            channel.Writer.Complete()
            channel.Reader.ReadAllAsync(ct)

let private reviewAndTrustMcp name (model: Model) =
    let threadId = Option.get model.SelectedSessionId
    let binding = (requireSession threadId model.Client).McpBindings |> List.find (fun item -> item.Name = name)
    let model =
        if binding.Trust = McpTrust.Missing then
            fst (update Attach { model with Workbench.McpName = name; Workbench.McpCommand = "echo"; Workbench.McpArgs = "" })
        else model
    let binding = (requireSession threadId model.Client).McpBindings |> List.find (fun item -> item.Name = name)
    Assert.Equal(McpTrust.Pending, binding.Trust)
    let refused = fst (update (SetSessionMcpTrust(threadId, name, binding.DefinitionId, true)) model)
    Assert.Equal("请先查看 MCP 启动命令。", feedbackMessage refused)
    let reviewed = fst (update (ReviewSessionMcp(threadId, name, binding.DefinitionId)) model)
    Assert.True(reviewed.Workbench.McpReview.IsSome)
    let confirmed = fst (update (SetSessionMcpTrust(threadId, name, binding.DefinitionId, true)) reviewed)
    Assert.Equal("MCP 已信任并启动", feedbackMessage confirmed)
    Assert.True(confirmed.Workbench.McpReview.IsNone)
    confirmed

[<Fact>]
let userCannotReuseMcpReviewAfterClearingBinding () =
    task {
        use harness = new Harness("janus-app-mcp-review-", ScriptedTurnEngine())
        let mutable model, _ = init harness.Host harness.Workspace
        model <- fst (update NewSession model)
        let threadId = Option.get model.SelectedSessionId
        model <- fst (update Attach { model with Workbench.McpName = "desk"; Workbench.McpCommand = "echo" })
        let binding = (requireSession threadId model.Client).McpBindings.Head
        model <- fst (update (ReviewSessionMcp(threadId, "desk", binding.DefinitionId)) model)
        Assert.True(model.Workbench.McpReview.IsSome)
        model <- fst (update ClearMcp model)
        Assert.True(model.Workbench.McpReview.IsNone)
        model <- fst (update Attach { model with Workbench.McpName = "desk"; Workbench.McpCommand = "echo" })
        model <- fst (update (SetSessionMcpTrust(threadId, "desk", binding.DefinitionId, true)) model)
        Assert.Equal("请先查看 MCP 启动命令。", feedbackMessage model)
        Assert.Equal(McpTrust.Pending, (requireSession threadId model.Client).McpBindings.Head.Trust)
    }

[<Fact>]
let mcpReviewSurvivesUnrelatedSnapshotsButNotBindingOrWorkspaceChanges () =
    task {
        use harness = new Harness("janus-app-mcp-review-validity-", ScriptedTurnEngine())
        let host = harness.Host
        let threadId = host.CreateSession("Review", harness.Workspace)
        let otherId = host.CreateSession("Other", harness.Workspace)
        let mutable model, _ = init host harness.Workspace
        model <- fst (update (SelectSession threadId) model)
        let mutable error = null
        Assert.True(host.AttachSessionMcp(threadId, "desk", "echo", "first", &error), error)
        let binding = (requireSession threadId host).McpBindings.Head
        model <- fst (update (ReviewSessionMcp(threadId, "desk", binding.DefinitionId)) model)
        let review = model.Workbench.McpReview
        Assert.True(review.IsSome)
        Assert.True(host.SetSessionTitle(otherId, "Other changed", &error), error)
        model <- fst (update Snapshot model)
        Assert.Equal(review, model.Workbench.McpReview)
        Assert.True(host.SetSessionTitle(threadId, "Review changed", &error), error)
        model <- fst (update Snapshot model)
        Assert.Equal(review, model.Workbench.McpReview)

        Assert.True(host.AttachSessionMcp(threadId, "desk", "echo", "replacement", &error), error)
        let stale = model
        model <- fst (update Snapshot model)
        Assert.True(model.Workbench.McpReview.IsNone)
        let denied = fst (update (SetSessionMcpTrust(threadId, "desk", binding.DefinitionId, true)) stale)
        Assert.Equal("请先查看 MCP 启动命令。", feedbackMessage denied)
        let replacement = (requireSession threadId host).McpBindings.Head
        model <- fst (update (ReviewSessionMcp(threadId, "desk", replacement.DefinitionId)) model)
        Assert.True(model.Workbench.McpReview.IsSome)
        let otherWorkspace = Path.Combine(harness.Root, "other-workspace")
        Directory.CreateDirectory(otherWorkspace) |> ignore
        Assert.True(host.SetSessionWorkspace(threadId, otherWorkspace, &error), error)
        let staleWorkspace = model
        model <- fst (update Snapshot model)
        Assert.True(model.Workbench.McpReview.IsNone)
        let deniedWorkspace = fst (update (SetSessionMcpTrust(threadId, "desk", replacement.DefinitionId, true)) staleWorkspace)
        Assert.Equal("请先查看 MCP 启动命令。", feedbackMessage deniedWorkspace)
        Assert.Equal(McpTrust.Pending, (requireSession threadId host).McpBindings.Head.Trust)
    }

[<Fact>]
let userCanAttachLocalMcpOnSelectedSession () =
    task {
        let mutable data = ""
        let mutable threadId = ""
        do!
            task {
                use harness = new Harness("janus-app-mcp-attach-", new CodingLiteTurnEngine(new DesktopEchoChatClient()))
                let host = harness.Host
                data <- harness.Root
                let mutable model, _ = init host harness.Workspace
                model <- fst (update NewSession model)
                threadId <- Option.get model.SelectedSessionId
                model <- { model with Workbench.McpName = "desk"; Workbench.McpCommand = "echo" }
                model <- fst (update Attach model)
                Assert.Equal("MCP 已登记，等待信任确认", feedbackMessage model)
                model <- reviewAndTrustMcp "desk" model
                model <- { model with Composer.Text = "echo please" }
                model <- fst (update Send model)
                Assert.Equal("已开始新一轮", feedbackMessage model)
                do! waitFor (TimeSpan.FromSeconds 8.0) (fun () -> hasPending "Mcp" threadId host)
                model <- fst (update (Approve(threadId, pendingId "Mcp" threadId host, true)) model)
                do! waitFor (TimeSpan.FromSeconds 8.0) (fun () -> isNull (host.FindActiveTurn threadId))
                match (requireSession threadId host).Turns.Head.Items
                      |> List.tryPick (function
                          | ToolCall(_, server, name, _, _, output) -> Some(server, name, output)
                          | _ -> None) with
                | Some(server, name, output) ->
                    Assert.Equal("desk", server)
                    Assert.Equal("echo", name)
                    Assert.Equal("janus-0.36", output)
                | None -> failwith "expected ToolCall"
                use other = host.Subscribe()
                Assert.True(
                    (requireSession threadId other).Turns.Head.Items
                    |> List.exists (function ToolCall(_, "desk", _, _, _, _) -> true | _ -> false))
                model <- { model with Workbench.McpCommand = "/nonexistent/janus-mcp-does-not-exist" }
                model <- fst (update Attach model)
                Assert.Equal("MCP 已登记，等待信任确认", feedbackMessage model)
                let bad = (requireSession threadId host).McpBindings |> List.find (fun b -> b.Name = "desktop")
                model <- fst (update (ReviewSessionMcp(threadId, bad.Name, bad.DefinitionId)) model)
                model <- fst (update (SetSessionMcpTrust(threadId, bad.Name, bad.DefinitionId, true)) model)
                Assert.Equal("无法启动 MCP。", feedbackMessage model)
                Assert.NotNull(host.FindSession threadId)
                Assert.True(
                    (requireSession threadId host).Turns.Head.Items
                    |> List.exists (function ToolCall(_, "desk", _, _, _, _) -> true | _ -> false))
                view model ignore |> ignore
            }
        use resumed = new JanusHost(data, ScriptedTurnEngine())
        Assert.True(
            (requireSession threadId resumed).Turns.Head.Items
            |> List.exists (function ToolCall(_, "desk", _, _, _, _) -> true | _ -> false))
    }

[<Fact>]
let userCanCallDesktopMcpAfterHostResumeWithConfirmation () =
    task {
        let mutable data = ""
        let mutable threadId = ""
        let mutable workspace = ""
        do!
            task {
                use harness = new Harness("janus-app-mcp-resume-", new CodingLiteTurnEngine(new DesktopEchoChatClient()))
                let host = harness.Host
                data <- harness.Root
                workspace <- harness.Workspace
                let mutable model, _ = init host workspace
                model <- fst (update NewSession model)
                threadId <- Option.get model.SelectedSessionId
                model <- { model with Workbench.McpName = "desk"; Workbench.McpCommand = "echo" }
                model <- fst (update Attach model)
                Assert.Equal("MCP 已登记，等待信任确认", feedbackMessage model)
                model <- reviewAndTrustMcp "desk" model
                model <- { model with Composer.Text = "echo please" }
                model <- fst (update Send model)
                do! waitFor (TimeSpan.FromSeconds 8.0) (fun () -> hasPending "Mcp" threadId host)
                model <- fst (update (Approve(threadId, pendingId "Mcp" threadId host, true)) model)
                do! waitFor (TimeSpan.FromSeconds 8.0) (fun () -> isNull (host.FindActiveTurn threadId))
                Assert.True(
                    (requireSession threadId host).Turns.Head.Items
                    |> List.exists (function ToolCall(_, "desk", _, _, _, _) -> true | _ -> false))
            }
        use resumed = new JanusHost(data, new CodingLiteTurnEngine(new DesktopEchoChatClient()))
        let mutable model, _ = init resumed workspace
        model <- fst (update (SelectSession threadId) model)
        model <- reviewAndTrustMcp "desk" model
        model <- { model with Composer.Text = "echo again" }
        model <- fst (update Send model)
        Assert.Equal("已开始新一轮", feedbackMessage model)
        do! waitFor (TimeSpan.FromSeconds 8.0) (fun () -> hasPending "Mcp" threadId resumed)
        model <- fst (update (Approve(threadId, pendingId "Mcp" threadId resumed, true)) model)
        do! waitFor (TimeSpan.FromSeconds 8.0) (fun () -> isNull (resumed.FindActiveTurn threadId))
        let calls =
            (requireSession threadId resumed).Turns
            |> List.collect (fun turn -> turn.Items)
            |> List.choose (function ToolCall(_, server, _, _, _, _) -> Some server | _ -> None)
        Assert.Equal(2, calls.Length)
        Assert.All(calls, fun server -> Assert.Equal("desk", server))
        view model ignore |> ignore
    }

type DeskEchoWhenPresentChatClient() =
    let collect (messages: ChatMessage seq) (options: ChatOptions | null) =
        let hasTool =
            match options with
            | null -> false
            | o ->
                match o.Tools with
                | null -> false
                | tools ->
                    tools
                    |> Seq.exists (function
                        | :? AIFunction as fn when fn.Name = "mcp_desk_echo" -> true
                        | _ -> false)
        let already =
            messages
            |> Seq.collect (fun message ->
                match box message.Contents with
                | null -> Seq.empty
                | _ -> message.Contents :> _)
            |> Seq.exists (function
                | :? FunctionResultContent -> true
                | _ -> false)
        if hasTool && not already then
            let args = System.Collections.Generic.Dictionary<string, obj>()
            args["text"] <- "janus-0.38"
            [ FunctionCallContent("call-desk-echo", "mcp_desk_echo", args) :> AIContent ]
        else
            [ TextContent("done") :> AIContent ]

    interface IChatClient with
        member this.GetService(serviceType, _) =
            if serviceType = typeof<ChatClientMetadata> then box (ChatClientMetadata("desk-when-present")) else null
        member _.Dispose() = ()
        member _.GetResponseAsync(messages, options, _) =
            let msg = ChatMessage(ChatRole.Assistant, ResizeArray(collect messages options))
            Task.FromResult(ChatResponse(ResizeArray([ msg ])))
        member _.GetStreamingResponseAsync(messages, options, ct) =
            let channel = Channel.CreateUnbounded<ChatResponseUpdate>()
            for content in collect messages options do
                ignore (channel.Writer.TryWrite(ChatResponseUpdate(ChatRole.Assistant, ResizeArray([ content ]))))
            channel.Writer.Complete()
            channel.Reader.ReadAllAsync(ct)

[<Fact>]
let userCanClearDesktopMcpSoLaterTurnsDoNotCallIt () =
    task {
        let mutable data = ""
        let mutable threadId = ""
        let mutable workspace = ""
        do!
            task {
                use harness = new Harness("janus-app-mcp-clear-", new CodingLiteTurnEngine(new DeskEchoWhenPresentChatClient()))
                let host = harness.Host
                data <- harness.Root
                workspace <- harness.Workspace
                let mutable model, _ = init host workspace
                model <- fst (update NewSession model)
                threadId <- Option.get model.SelectedSessionId
                model <- { model with Workbench.McpName = "desk"; Workbench.McpCommand = "echo" }
                model <- fst (update Attach model)
                Assert.Equal("MCP 已登记，等待信任确认", feedbackMessage model)
                model <- reviewAndTrustMcp "desk" model
                model <- { model with Composer.Text = "echo please" }
                model <- fst (update Send model)
                do! waitFor (TimeSpan.FromSeconds 8.0) (fun () -> hasPending "Mcp" threadId host)
                model <- fst (update (Approve(threadId, pendingId "Mcp" threadId host, true)) model)
                do! waitFor (TimeSpan.FromSeconds 8.0) (fun () -> isNull (host.FindActiveTurn threadId))
                Assert.True(
                    (requireSession threadId host).Turns.Head.Items
                    |> List.exists (function ToolCall(_, "desk", _, _, _, _) -> true | _ -> false))
                model <- fst (update ClearMcp model)
                Assert.Equal("MCP 已清空", feedbackMessage model)
                model <- { model with Composer.Text = "echo again" }
                model <- fst (update Send model)
                Assert.Equal("已开始新一轮", feedbackMessage model)
                do! waitFor (TimeSpan.FromSeconds 8.0) (fun () -> isNull (host.FindActiveTurn threadId))
                let servers =
                    (requireSession threadId host).Turns
                    |> List.collect (fun turn -> turn.Items)
                    |> List.choose (function ToolCall(_, server, _, _, _, _) -> Some server | _ -> None)
                Assert.Equal<string list>([ "desk" ], servers)
                view model ignore |> ignore
            }
        use resumed = new JanusHost(data, new CodingLiteTurnEngine(new DeskEchoWhenPresentChatClient()))
        let mutable model, _ = init resumed workspace
        model <- fst (update (SelectSession threadId) model)
        model <- { model with Composer.Text = "echo after resume" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 8.0) (fun () -> isNull (resumed.FindActiveTurn threadId))
        let servers =
            (requireSession threadId resumed).Turns
            |> List.collect (fun turn -> turn.Items)
            |> List.choose (function ToolCall(_, server, _, _, _, _) -> Some server | _ -> None)
        Assert.Equal<string list>([ "desk" ], servers)
    }

type TwoDeskEchoChatClient() =
    let collect (messages: ChatMessage seq) (options: ChatOptions | null) =
        let toolNames =
            match options with
            | null -> Set.empty
            | o ->
                match o.Tools with
                | null -> Set.empty
                | tools ->
                    tools
                    |> Seq.choose (function
                        | :? AIFunction as fn when fn.Name = "mcp_desk_echo" || fn.Name = "mcp_desk2_echo" -> Some fn.Name
                        | _ -> None)
                    |> Set.ofSeq
        let results =
            messages
            |> Seq.collect (fun message ->
                match box message.Contents with
                | null -> Seq.empty
                | _ -> message.Contents :> _)
            |> Seq.choose (function
                | :? FunctionResultContent -> Some 1
                | _ -> None)
            |> Seq.length
        let next =
            if results = 0 && toolNames.Contains "mcp_desk_echo" then Some "mcp_desk_echo"
            elif results = 1 && toolNames.Contains "mcp_desk2_echo" then Some "mcp_desk2_echo"
            elif results = 0 && toolNames.Contains "mcp_desk2_echo" then Some "mcp_desk2_echo"
            else None
        match next with
        | Some name ->
            let args = System.Collections.Generic.Dictionary<string, obj>()
            args["text"] <- "janus-0.39"
            [ FunctionCallContent("call-" + name, name, args) :> AIContent ]
        | None -> [ TextContent("done") :> AIContent ]

    interface IChatClient with
        member this.GetService(serviceType, _) =
            if serviceType = typeof<ChatClientMetadata> then box (ChatClientMetadata("two-desk")) else null
        member _.Dispose() = ()
        member _.GetResponseAsync(messages, options, _) =
            let msg = ChatMessage(ChatRole.Assistant, ResizeArray(collect messages options))
            Task.FromResult(ChatResponse(ResizeArray([ msg ])))
        member _.GetStreamingResponseAsync(messages, options, ct) =
            let channel = Channel.CreateUnbounded<ChatResponseUpdate>()
            for content in collect messages options do
                ignore (channel.Writer.TryWrite(ChatResponseUpdate(ChatRole.Assistant, ResizeArray([ content ]))))
            channel.Writer.Complete()
            channel.Reader.ReadAllAsync(ct)

let private drainMcp timeout threadId (client: IAhpClient) (model: Model) =
    task {
        let mutable current = model
        do! waitFor timeout (fun () -> hasPending "Mcp" threadId client || isNull (client.FindActiveTurn threadId))
        while hasPending "Mcp" threadId client do
            current <- fst (update (Approve(threadId, pendingId "Mcp" threadId client, true)) current)
            do! waitFor timeout (fun () -> hasPending "Mcp" threadId client || isNull (client.FindActiveTurn threadId))
        do! waitFor timeout (fun () -> isNull (client.FindActiveTurn threadId))
        return current
    }

[<Fact>]
let userCanAttachTwoDesktopMcpsAndKeepThemAfterResume () =
    task {
        let mutable data = ""
        let mutable threadId = ""
        let mutable workspace = ""
        do!
            task {
                use harness = new Harness("janus-app-mcp-two-", new CodingLiteTurnEngine(new TwoDeskEchoChatClient()))
                let host = harness.Host
                data <- harness.Root
                workspace <- harness.Workspace
                let mutable model, _ = init host workspace
                model <- fst (update NewSession model)
                threadId <- Option.get model.SelectedSessionId
                model <- { model with Workbench.McpName = "desk"; Workbench.McpCommand = "echo" }
                model <- fst (update Attach model)
                Assert.Equal("MCP 已登记，等待信任确认", feedbackMessage model)
                model <- reviewAndTrustMcp "desk" model
                model <- { model with Workbench.McpName = "desk2"; Workbench.McpCommand = "echo" }
                model <- fst (update Attach model)
                Assert.Equal("MCP 已登记，等待信任确认", feedbackMessage model)
                model <- reviewAndTrustMcp "desk2" model
                model <- { model with Composer.Text = "echo both" }
                model <- fst (update Send model)
                let! next = drainMcp (TimeSpan.FromSeconds 8.0) threadId host model
                model <- next
                let servers =
                    (requireSession threadId host).Turns.Head.Items
                    |> List.choose (function ToolCall(_, server, _, _, _, _) -> Some server | _ -> None)
                    |> List.sort
                Assert.Equal<string list>([ "desk"; "desk2" ], servers)
                view model ignore |> ignore
            }
        use resumed = new JanusHost(data, new CodingLiteTurnEngine(new TwoDeskEchoChatClient()))
        let mutable model, _ = init resumed workspace
        model <- fst (update (SelectSession threadId) model)
        model <- reviewAndTrustMcp "desk" model
        model <- reviewAndTrustMcp "desk2" model
        model <- { model with Composer.Text = "echo both again" }
        model <- fst (update Send model)
        let! next = drainMcp (TimeSpan.FromSeconds 8.0) threadId resumed model
        model <- next
        let servers =
            (requireSession threadId resumed).Turns
            |> List.collect (fun turn -> turn.Items)
            |> List.choose (function ToolCall(_, server, _, _, _, _) -> Some server | _ -> None)
            |> List.sort
        Assert.Equal(4, servers.Length)
        Assert.Equal(2, servers |> List.filter ((=) "desk") |> List.length)
        Assert.Equal(2, servers |> List.filter ((=) "desk2") |> List.length)
        model <- fst (update ClearMcp model)
        Assert.Equal("MCP 已清空", feedbackMessage model)
        model <- { model with Composer.Text = "echo after clear" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 8.0) (fun () -> isNull (resumed.FindActiveTurn threadId))
        let afterClear =
            (requireSession threadId resumed).Turns
            |> List.collect (fun turn -> turn.Items)
            |> List.choose (function ToolCall(_, server, _, _, _, _) -> Some server | _ -> None)
        Assert.Equal(4, afterClear.Length)
    }

[<Fact>]
let userCanDetachOneDesktopMcpByNameAndKeepTheOtherAfterResume () =
    task {
        let mutable data = ""
        let mutable threadId = ""
        let mutable workspace = ""
        do!
            task {
                use harness = new Harness("janus-app-mcp-detach-", new CodingLiteTurnEngine(new TwoDeskEchoChatClient()))
                let host = harness.Host
                data <- harness.Root
                workspace <- harness.Workspace
                let mutable model, _ = init host workspace
                model <- fst (update NewSession model)
                threadId <- Option.get model.SelectedSessionId
                model <- { model with Workbench.McpName = "desk"; Workbench.McpCommand = "echo" }
                model <- fst (update Attach model)
                Assert.Equal("MCP 已登记，等待信任确认", feedbackMessage model)
                model <- reviewAndTrustMcp "desk" model
                model <- { model with Workbench.McpName = "desk2"; Workbench.McpCommand = "echo" }
                model <- fst (update Attach model)
                Assert.Equal("MCP 已登记，等待信任确认", feedbackMessage model)
                model <- reviewAndTrustMcp "desk2" model
                model <- { model with Workbench.McpName = "nope" }
                model <- fst (update Detach model)
                Assert.Equal("MCP 已断开", feedbackMessage model)
                model <- { model with Composer.Text = "echo both" }
                model <- fst (update Send model)
                let! next = drainMcp (TimeSpan.FromSeconds 8.0) threadId host model
                model <- next
                let first =
                    (requireSession threadId host).Turns.Head.Items
                    |> List.choose (function ToolCall(_, server, _, _, _, _) -> Some server | _ -> None)
                    |> List.sort
                Assert.Equal<string list>([ "desk"; "desk2" ], first)
                model <- { model with Workbench.McpName = "desk2" }
                model <- fst (update Detach model)
                Assert.Equal("MCP 已断开", feedbackMessage model)
                model <- { model with Composer.Text = "echo leftover" }
                model <- fst (update Send model)
                let! afterDetach = drainMcp (TimeSpan.FromSeconds 8.0) threadId host model
                model <- afterDetach
                let second =
                    (requireSession threadId host).Turns
                    |> List.last
                    |> fun turn -> turn.Items
                    |> List.choose (function ToolCall(_, server, _, _, _, _) -> Some server | _ -> None)
                Assert.Equal<string list>([ "desk" ], second)
                view model ignore |> ignore
            }
        use resumed = new JanusHost(data, new CodingLiteTurnEngine(new TwoDeskEchoChatClient()))
        let mutable model, _ = init resumed workspace
        model <- fst (update (SelectSession threadId) model)
        model <- reviewAndTrustMcp "desk" model
        model <- { model with Composer.Text = "echo after resume" }
        model <- fst (update Send model)
        let! next = drainMcp (TimeSpan.FromSeconds 8.0) threadId resumed model
        model <- next
        let last =
            (requireSession threadId resumed).Turns
            |> List.last
            |> fun turn -> turn.Items
            |> List.choose (function ToolCall(_, server, _, _, _, _) -> Some server | _ -> None)
        Assert.Equal<string list>([ "desk" ], last)
        model <- fst (update ClearMcp model)
        Assert.Equal("MCP 已清空", feedbackMessage model)
        model <- { model with Composer.Text = "echo after clear" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 8.0) (fun () -> isNull (resumed.FindActiveTurn threadId))
        let afterClear =
            (requireSession threadId resumed).Turns
            |> List.last
            |> fun turn -> turn.Items
            |> List.choose (function ToolCall(_, server, _, _, _, _) -> Some server | _ -> None)
        Assert.Empty afterClear
    }

[<Fact>]
let userCanClearQueuedNextTurnWithoutAbortingCurrent () =
    task {
        let mutable data = ""
        let mutable threadId = ""
        do!
            task {
                use harness = new Harness("janus-app-clear-queue-", ScriptedTurnEngine())
                let host = harness.Host
                data <- harness.Root
                use client = host.Subscribe()
                let mutable model, _ = init client harness.Workspace
                model <- fst (update NewSession model)
                threadId <- Option.get model.SelectedSessionId
                model <- fst (update ClearQueue model)
                Assert.Equal("队列已清空", feedbackMessage model)
                model <- { model with Composer.Text = "edit readme" }
                model <- fst (update Send model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId client)
                model <- { model with Composer.Text = "remember janus-0.42, do not write a file" }
                model <- fst (update Queue model)
                Assert.Equal("已加入下一轮队列", feedbackMessage model)
                Assert.Equal("remember janus-0.42, do not write a file", (requireSession threadId client).QueuedTextOrNull)
                model <- fst (update ClearQueue model)
                Assert.Equal("队列已清空", feedbackMessage model)
                Assert.True(String.IsNullOrEmpty (requireSession threadId client).QueuedTextOrNull)
                Assert.False(isNull (client.FindActiveTurn threadId))
                model <- fst (update (Approve(threadId, pendingId "Write" threadId client, true)) model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" threadId client)
                model <- fst (update (Approve(threadId, pendingId "RunCommand" threadId client, true)) model)
                do! waitFor (TimeSpan.FromSeconds 8.0) (fun () -> isNull (client.FindActiveTurn threadId))
                let doneSession = requireSession threadId client
                Assert.Equal(1, doneSession.Turns.Length)
                Assert.True(String.IsNullOrEmpty doneSession.QueuedTextOrNull)
                view model ignore |> ignore
            }
        use resumed = new JanusHost(data, ScriptedTurnEngine())
        let resumedSession = requireHostSession resumed threadId
        Assert.Equal(1, resumedSession.Turns.Length)
        Assert.True(String.IsNullOrEmpty resumedSession.QueuedTextOrNull)
        let mutable error = null
        Assert.True(resumed.TryStartTurn(threadId, "hello after resume", &error), error)
    }

[<Fact>]
let userCanDropQueuedHeadAndKeepTheRest () =
    task {
        let mutable data = ""
        let mutable threadId = ""
        do!
            task {
                use harness = new Harness("janus-app-drop-queue-", ScriptedTurnEngine())
                let host = harness.Host
                data <- harness.Root
                use client = host.Subscribe()
                let mutable model, _ = init client harness.Workspace
                model <- fst (update NewSession model)
                threadId <- Option.get model.SelectedSessionId
                model <- fst (update DropQueue model)
                Assert.Equal("队列已丢弃", feedbackMessage model)
                model <- { model with Composer.Text = "edit readme" }
                model <- fst (update Send model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId client)
                model <- { model with Composer.Text = "remember first-janus-0.43, do not write a file" }
                model <- fst (update Queue model)
                Assert.Equal("已加入下一轮队列", feedbackMessage model)
                model <- { model with Composer.Text = "remember second-janus-0.43, do not write a file" }
                model <- fst (update Queue model)
                Assert.Equal("已加入下一轮队列", feedbackMessage model)
                Assert.Equal("remember first-janus-0.43, do not write a file", (requireSession threadId client).QueuedTextOrNull)
                model <- fst (update DropQueue model)
                Assert.Equal("队列已丢弃", feedbackMessage model)
                Assert.Equal("remember second-janus-0.43, do not write a file", (requireSession threadId client).QueuedTextOrNull)
                Assert.False(isNull (client.FindActiveTurn threadId))
                model <- fst (update (Approve(threadId, pendingId "Write" threadId client, true)) model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" threadId client)
                model <- fst (update (Approve(threadId, pendingId "RunCommand" threadId client, true)) model)
                do! waitFor (TimeSpan.FromSeconds 8.0) (fun () ->
                    let thread = requireSession threadId client
                    thread.Turns.Length >= 2 && hasPending "Write" threadId client)
                let second = requireSession threadId client |> fun t -> t.Turns |> List.item 1
                match second.Items |> List.tryFind (function UserMessage _ -> true | _ -> false) with
                | Some(UserMessage(_, text)) ->
                    Assert.Contains("second-janus-0.43", text)
                    Assert.DoesNotContain("first-janus-0.43", text)
                | other -> failwithf "expected second queued user message, got %A" other
                do! waitForDraining (TimeSpan.FromSeconds 8.0) threadId client (fun () -> isNull (client.FindActiveTurn threadId))
                Assert.Equal(2, (requireSession threadId client).Turns.Length)
                view model ignore |> ignore
            }
        use resumed = new JanusHost(data, ScriptedTurnEngine())
        let resumedSession = requireHostSession resumed threadId
        Assert.Equal(2, resumedSession.Turns.Length)
        let secondText =
            resumedSession.Turns
            |> List.item 1
            |> fun turn ->
                turn.Items
                |> List.choose (function UserMessage(_, text) -> Some text | _ -> None)
        Assert.Contains("second-janus-0.43", String.concat " " secondText)
        Assert.DoesNotContain("first-janus-0.43", String.concat " " secondText)
        Assert.True(String.IsNullOrEmpty resumedSession.QueuedTextOrNull)
    }

[<Fact>]
let userCanSetExistingSessionWorkspaceAndWriteThere () =
    task {
        let mutable data = ""
        let mutable threadId = ""
        let mutable folderB = ""
        do!
            task {
                use harness = new Harness("janus-app-set-ws-", ScriptedTurnEngine())
                let host = harness.Host
                data <- harness.Root
                let folderA = harness.Workspace
                folderB <- Path.Combine(harness.Root, "ws-b")
                Directory.CreateDirectory folderB |> ignore
                File.WriteAllText(Path.Combine(folderB, "README.md"), "other")
                let mutable model, _ = init host folderA
                model <- fst (update NewSession model)
                threadId <- Option.get model.SelectedSessionId
                Assert.Equal(folderA, (requireSession threadId host).Workspace)
                model <- { model with Workspace = "" }
                model <- fst (update SetWorkspace model)
                Assert.Equal("请先选择现有的工作区文件夹。", feedbackMessage model)
                Assert.Equal(folderA, (requireSession threadId host).Workspace)
                model <- { model with Workspace = Path.Combine(harness.Root, "missing-ws") }
                model <- fst (update SetWorkspace model)
                Assert.Equal("请先选择现有的工作区文件夹。", feedbackMessage model)
                model <- { model with Workspace = folderB }
                model <- fst (update SetWorkspace model)
                Assert.Equal("工作区已更新", feedbackMessage model)
                Assert.Equal(folderB, (requireSession threadId host).Workspace)
                model <- { model with Composer.Text = "edit readme" }
                model <- fst (update Send model)
                do! waitForDraining (TimeSpan.FromSeconds 8.0) threadId host (fun () -> isNull (host.FindActiveTurn threadId))
                Assert.Contains("janus-0.1", File.ReadAllText(Path.Combine(folderB, "README.md")))
                Assert.Equal("hello", File.ReadAllText(Path.Combine(folderA, "README.md")))
                model <- { model with Composer.Text = "edit readme again" }
                model <- fst (update Send model)
                do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId host)
                model <- { model with Workspace = folderA }
                model <- fst (update SetWorkspace model)
                Assert.Equal("当前已有正在进行的轮次。", feedbackMessage model)
                Assert.Equal(folderB, (requireSession threadId host).Workspace)
                do! waitForDraining (TimeSpan.FromSeconds 8.0) threadId host (fun () -> isNull (host.FindActiveTurn threadId))
                model <- { model with Preferences.Mode = "cowork"; Workspace = "" }
                model <- fst (update (ModeChanged "cowork") model)
                model <- fst (update NewSession model)
                Assert.Equal("对话已创建", feedbackMessage model)
                let coworkId = Option.get model.SelectedSessionId
                let coworkWs = (requireSession coworkId host).Workspace
                Assert.NotEqual<string>(folderA, coworkWs)
                Assert.NotEqual<string>(folderB, coworkWs)
                view model ignore |> ignore
            }
        use resumed = new JanusHost(data, ScriptedTurnEngine())
        let resumedSession = requireHostSession resumed threadId
        Assert.Equal(folderB, resumedSession.Workspace)
    }

[<Fact>]
let userCanStopCurrentTurnAndKeepQueuedNext () =
    task {
        use harness = new Harness("janus-app-stop-turn-", ScriptedTurnEngine())
        let host = harness.Host
        use client = host.Subscribe()
        let mutable model, _ = init client harness.Workspace
        model <- fst (update NewSession model)
        let threadId = Option.get model.SelectedSessionId
        model <- fst (update StopTurn model)
        Assert.Equal("当前没有正在进行的轮次。", feedbackMessage model)
        model <- { model with Composer.Text = "edit readme" }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId client)
        model <- { model with Composer.Text = "remember janus-0.46, do not write a file" }
        model <- fst (update Queue model)
        Assert.Equal("已加入下一轮队列", feedbackMessage model)
        model <- fst (update StopTurn model)
        Assert.Equal("已停止当前轮次", feedbackMessage model)
        do! waitFor (TimeSpan.FromSeconds 8.0) (fun () ->
            let thread = requireSession threadId client
            thread.Turns.Length >= 2 && thread.Turns.Head.Status = TurnStatus.Aborted)
        let second = requireSession threadId client |> fun t -> t.Turns |> List.item 1
        match second.Items |> List.tryFind (function UserMessage _ -> true | _ -> false) with
        | Some(UserMessage(_, text)) -> Assert.Contains("janus-0.46", text)
        | other -> failwithf "expected queued user message, got %A" other
        do! waitForDraining (TimeSpan.FromSeconds 8.0) threadId client (fun () -> isNull (client.FindActiveTurn threadId))
        view model ignore |> ignore
    }
