module Janus.App.Tests.TaskBoardSubagentTests

open System
open System.Collections.Generic
open System.Threading
open System.Threading.Tasks
open Avalonia.Automation
open Avalonia.Controls
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.VirtualDom
open Avalonia.Interactivity
open Avalonia.LogicalTree
open Avalonia.Threading
open Microsoft.Extensions.AI
open Xunit
open Janus.Ahp
open Janus.App
open Janus.App.Shell
open Janus.App.ShellModel
open Janus.App.Tests.WalkthroughHarness

let private onUiThread (action: unit -> 'T) : 'T =
    if Dispatcher.UIThread.CheckAccess() then action () else Dispatcher.UIThread.Invoke(Func<'T>(action))

let private descendantsOfType<'T when 'T :> Control> (root: Control) =
    root.GetLogicalDescendants()
    |> Seq.choose (function :? 'T as control -> Some control | _ -> None)
    |> Seq.toList

let private makeStep id label status blockedBy owner note : PlanStep =
    { Id = id
      Label = label
      Status = status
      BlockedBy = blockedBy
      Owner = owner
      Note = note }

let private makeSession id title workspace parent turns : Session =
    { Id = id
      Title = title
      Workspace = workspace
      Mode = "coding"
      WorkMode = Some "code"
      ApprovalPolicy = None
      Model = None
      ThinkingLevel = None
      ContextWindowTokens = None
      FastMode = None
      Pinned = false
      Archived = false
      ForkedFrom = None
      Parent = parent
      CreatedAtUtc = None
      UpdatedAtUtc = None
      Turns = turns
      QueuedText = []
      Inputs = []
      McpBindings = []
      ForgottenKinds = [] }

type private LiveSubagentUiClient(releaseResearcher: TaskCompletionSource<bool>) =
    interface IChatClient with
        member _.GetResponseAsync(_, _, _) =
            Task.FromResult(ChatResponse(ChatMessage(ChatRole.Assistant, "ok")))

        member _.GetStreamingResponseAsync(messages, _, cancellationToken) =
            let list = messages |> Seq.toList
            let firstUser =
                list
                |> List.tryFind (fun m -> m.Role = ChatRole.User)
                |> Option.map (fun m -> m.Text)
                |> Option.defaultValue ""
            let toolResults =
                list
                |> List.filter (fun m -> m.Role = ChatRole.Tool)
                |> List.collect (fun m -> m.Contents |> Seq.choose (function :? FunctionResultContent as fr -> Some fr | _ -> None) |> Seq.toList)

            let args (pairs: (string * (obj | null)) list) =
                let d = Dictionary<string, obj | null>()
                for k, v in pairs do d[k] <- v
                d

            let stream =
                seq {
                    if firstUser.StartsWith("[Subagent Role: Researcher", StringComparison.Ordinal) then
                        yield ChatResponseUpdate(Nullable ChatRole.Assistant, ([| TextReasoningContent("分析目录与调用链") :> AIContent |] :> IList<AIContent>))
                    elif firstUser.StartsWith("[Subagent Role: Verifier", StringComparison.Ordinal) then
                        yield ChatResponseUpdate(Nullable ChatRole.Assistant, "已验证全部测试通过")
                    elif toolResults.IsEmpty then
                        let tasks : Janus.Runtime.SubagentSpawnItem array =
                            [| Janus.Runtime.SubagentSpawnItem("researcher", "Inspect architecture", TaskId = "t1")
                               Janus.Runtime.SubagentSpawnItem("verifier", "Verify test suite", TaskId = "t2") |]
                        yield ChatResponseUpdate(
                            Nullable ChatRole.Assistant,
                            ([| FunctionCallContent("tc1", "TaskCreate", args [ "id", box "t1"; "label", box "只读架构分析" ]) :> AIContent
                                FunctionCallContent("tc2", "TaskCreate", args [ "id", box "t2"; "label", box "核验构建状态" ]) :> AIContent
                                FunctionCallContent("tc3", "TaskCreate", args [ "id", box "t3"; "label", box "下一步可执行任务"; "blockedBy", box [| "t2" |] ]) :> AIContent
                                FunctionCallContent("sp1", "SpawnSubagents", args [ "tasks", box tasks; "wait", box false ]) :> AIContent |]
                             :> IList<AIContent>))
                    elif toolResults.Length = 4 then
                        yield ChatResponseUpdate(
                            Nullable ChatRole.Assistant,
                            ([| FunctionCallContent("tu2", "TaskUpdate", args [ "id", box "t2"; "status", box "completed" ]) :> AIContent
                                FunctionCallContent("w1", "WaitSubagents", Dictionary<string, obj | null>()) :> AIContent |]
                             :> IList<AIContent>))
                    else
                        yield ChatResponseUpdate(Nullable ChatRole.Assistant, "子代理汇总完成")
                }

            { new IAsyncEnumerable<ChatResponseUpdate> with
                member _.GetAsyncEnumerator(ct) =
                    let linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ct)
                    let enumerator = stream.GetEnumerator()
                    let mutable yieldedReasoning = false
                    let isResearcher = firstUser.StartsWith("[Subagent Role: Researcher", StringComparison.Ordinal)
                    { new IAsyncEnumerator<ChatResponseUpdate> with
                        member _.Current = enumerator.Current
                        member _.MoveNextAsync() =
                            if isResearcher && yieldedReasoning then
                                ValueTask<bool>(
                                    task {
                                        let! _ = releaseResearcher.Task.WaitAsync(linked.Token)
                                        return false
                                    })
                            elif enumerator.MoveNext() then
                                if isResearcher then yieldedReasoning <- true
                                ValueTask<bool>(true)
                            else
                                ValueTask<bool>(false)
                        member _.DisposeAsync() =
                            enumerator.Dispose()
                            linked.Dispose()
                            ValueTask() } }

        member _.GetService(_, _) = null
        member _.Dispose() = ()

[<Fact>]
let taskBoardEvaluatesBlockedByAndAutoComputesReadySteps () =
    let initial =
        [ makeStep "t1" "盘点架构" PlanStepStatus.Completed [] None None
          makeStep "t2" "分析并发调度" PlanStepStatus.Pending [ "t1" ] None None
          makeStep "t3" "核验权限隔离" PlanStepStatus.Pending [ "t1" ] None None
          makeStep "t4" "汇总结论" PlanStepStatus.Pending [ "t2"; "t3" ] None None
          makeStep "t5" "等待未知前置" PlanStepStatus.Pending [ "t99" ] None None
          makeStep "t6" "自依赖项" PlanStepStatus.Pending [ "t6" ] None None ]

    Assert.Equal(TaskBoard.Done, TaskBoard.evaluateStep initial initial[0])
    Assert.Equal(TaskBoard.Ready, TaskBoard.evaluateStep initial initial[1])
    Assert.Equal(TaskBoard.Ready, TaskBoard.evaluateStep initial initial[2])
    Assert.Equal(TaskBoard.WaitingOn [ "t2"; "t3" ], TaskBoard.evaluateStep initial initial[3])
    Assert.Equal(TaskBoard.WaitingOn [ "t99" ], TaskBoard.evaluateStep initial initial[4])
    Assert.Equal(TaskBoard.DepBlocked [ "t6" ], TaskBoard.evaluateStep initial initial[5])

    let readyIds = TaskBoard.readySteps initial |> List.map (fun s -> s.Id)
    Assert.Equal<string list>([ "t2"; "t3" ], readyIds)
    Assert.Equal(Some "2 可执行 · 3 等待依赖", TaskBoard.readinessSummary initial)

    // When t2 fails, t4 transitions from WaitingOn to DepBlocked rather than Ready.
    let withFailure =
        initial
        |> List.map (fun s -> if s.Id = "t2" then { s with Status = PlanStepStatus.Failed } else s)
    Assert.Equal(TaskBoard.DepBlocked [ "t2" ], TaskBoard.evaluateStep withFailure withFailure[3])
    Assert.Equal<string list>([ "t3" ], TaskBoard.readySteps withFailure |> List.map (fun s -> s.Id))

[<Fact>]
let inspectorProjectsLiveSubagentProgressAndOutputSummaries () =
    let parentPlan =
        Plan(
            "p1",
            "多子代理编排",
            [ makeStep "t1" "梳理架构入口" PlanStepStatus.InProgress [] (Some "researcher:sub-r1") None
              makeStep "t2" "运行测试验证" PlanStepStatus.Completed [] (Some "verifier:sub-v1") None ])
    let parent =
        makeSession "parent-1" "并发重构对话" "." None
            [ { Id = "pt-1"; Status = InProgress; Error = None; Usage = None; Origin = None; Items = [ parentPlan ] } ]

    let runningChild =
        makeSession "sub-r1" "Subagent · researcher (t1)" "."
            (Some { ParentSessionId = "parent-1"; ParentTurnId = "pt-1"; TaskId = Some "t1"; Role = "researcher" })
            [ { Id = "ct-1"
                Status = InProgress
                Error = None
                Origin = None
                Usage = Some { InputTokens = 500L; OutputTokens = 80L; CachedInputTokens = 0L; ContextTokens = 500L; ElapsedMs = 2400L; Iterations = 2; Metrics = None }
                Items =
                    [ UserMessage("u1", "inspect")
                      CommandExecution("cmd1", "rg TurnDirector src/", CommandStatus.Running, "")
                      FileChange("declined", "x.txt", "+x", FileChangeStatus.Declined) ] } ]

    let completedChild =
        makeSession "sub-v1" "Subagent · verifier (t2)" "."
            (Some { ParentSessionId = "parent-1"; ParentTurnId = "pt-1"; TaskId = Some "t2"; Role = "verifier" })
            [ { Id = "ct-2"
                Status = Completed
                Error = None
                Origin = None
                Usage = Some { InputTokens = 800L; OutputTokens = 150L; CachedInputTokens = 0L; ContextTokens = 800L; ElapsedMs = 4100L; Iterations = 3; Metrics = None }
                Items =
                    [ UserMessage("u2", "verify")
                      FileChange("f1", "src/A.cs", "+1", FileChangeStatus.Applied)
                      FileChange("f2", "src/A.cs", "+2", FileChangeStatus.Applied)
                      FileChange("f3", "src/skip.cs", "", FileChangeStatus.Declined)
                      AgentMessage("a2", "全部 12 项并发用例通过。\n无冲突。") ] } ]

    let queuedChild =
        makeSession "sub-q1" "Subagent · worker (t3)" "."
            (Some { ParentSessionId = "parent-1"; ParentTurnId = "pt-1"; TaskId = Some "t3"; Role = "worker" })
            []

    let failedChild =
        makeSession "sub-f1" "Subagent · verifier (t4)" "."
            (Some { ParentSessionId = "parent-1"; ParentTurnId = "pt-1"; TaskId = Some "t4"; Role = "verifier" })
            [ { Id = "ct-4"; Status = Failed; Error = Some "Verification command failed"; Usage = None; Origin = None; Items = [] } ]

    let hostState = { HostState.empty with Sessions = [ parent; runningChild; completedChild; queuedChild; failedChild ] }
    let next = { parent.Turns.Head with Id = "pt-2"; Items = [ Plan("p2","next",[makeStep "t1" "新目标" PlanStepStatus.Pending [] None None]) ] }
    let historical = { parent with Turns = [ { parent.Turns.Head with Status = Completed }; next ] }
    let later = { hostState with Sessions = [ historical; runningChild ] }
    Assert.Equal(Some "梳理架构入口", Inspector.subagentParentTaskLabel later runningChild.Parent.Value)
    let visible = SessionRail.query later None "" false None SessionRail.AllStatus SessionRail.UpdatedDesc
    Assert.Equal(parent.Id, (Assert.Single visible).Id)
    let rows = Inspector.subagents hostState "parent-1"
    Assert.Equal(4, rows.Length)

    let r1 = rows |> List.find (fun r -> r.Id = "sub-r1")
    Assert.Equal("Running", r1.Status)
    Assert.Equal("正在运行命令 · rg TurnDirector src/", r1.ProgressText)
    Assert.Equal(2, r1.Iterations)

    let v1 = rows |> List.find (fun r -> r.Id = "sub-v1")
    Assert.Equal("Completed", v1.Status)
    Assert.Equal(Some "全部 12 项并发用例通过。 无冲突。", v1.OutputSummary)
    Assert.Equal(1, v1.FileChangeCount)
    Assert.Contains("3 步", v1.ProgressText)

    let q1 = rows |> List.find (fun r -> r.Id = "sub-q1")
    Assert.Equal("Pending", q1.Status)
    Assert.Equal("排队等待并发槽位", q1.ProgressText)

    let f1 = rows |> List.find (fun r -> r.Id = "sub-f1")
    Assert.Equal("Failed", f1.Status)
    Assert.Equal(Some "Verification command failed", f1.OutputSummary)

    Assert.Equal("1/4 已完成 · 1 运行中 · 1 排队中 · 1 失败", TaskBoard.subagentSummaryLine rows)
    Assert.Equal(Some "梳理架构入口", Inspector.subagentParentTaskLabel hostState (Option.get runningChild.Parent))

[<Fact>]
let taskBoardCardAndTitleBarSupportSubagentDrillDownAndOneClickReturnToParent () =
    task {
        let releaseResearcher = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
        use client = new LiveSubagentUiClient(releaseResearcher)
        let engine = new Janus.Runtime.CodingLiteTurnEngine(client, Janus.Runtime.CodingLiteMode())
        use harness = new Harness("janus-subagent-ui-", engine)
        let initial, _ = init harness.Host harness.Workspace
        let created, _ = update NewSession initial
        let parentId = Option.get created.SelectedSessionId

        let sent, _ = update Send { created with Composer.Text = "orchestrate parallel researcher and verifier" }
        do! waitFor (TimeSpan.FromSeconds 10.0) (fun () ->
            let subs = Inspector.subagents harness.Host.Snapshot parentId
            let hasRunningResearcher = subs |> List.exists (fun s -> s.Role = "researcher" && s.Status = "Running" && s.ProgressText.Contains("分析"))
            let hasDoneVerifier = subs |> List.exists (fun s -> s.Role = "verifier" && s.Status = "Completed" && s.OutputSummary = Some "已验证全部测试通过")
            let planReady =
                harness.Host.Snapshot.TrySession parentId
                |> Option.bind Inspector.latestPlan
                |> Option.map (fun p -> TaskBoard.readySteps p.Steps |> List.exists (fun st -> st.Id = "t3"))
                |> Option.defaultValue false
            hasRunningResearcher && hasDoneVerifier && planReady)

        let synced, _ = update Snapshot sent
        let parentModel =
            { synced with
                SelectedSessionId = Some parentId
                Chrome = { synced.Chrome with WorkspaceTab = Chrome.Plan } }
        let parentSession = synced.Client.Snapshot.TrySession parentId |> Option.get
        let subs = Inspector.subagents synced.Client.Snapshot parentId
        let researcherSub = subs |> List.find (fun s -> s.Role = "researcher")
        let verifierSub = subs |> List.find (fun s -> s.Role = "verifier")
        let researcherSession = synced.Client.Snapshot.TrySession researcherSub.Id |> Option.get

        onUiThread (fun () ->
            let palette = Theme.palette Theme.Dark
            // 1. Parent view renders ready badge, live subagent progress & output summary, and drills into child threads.
            let parentMsgs = ResizeArray<Msg>()
            let cardViews = TaskBoardCard.view parentModel palette parentMsgs.Add (Some parentSession)
            let cardRoot = VirtualDom.create (Assert.Single(cardViews))

            let texts = descendantsOfType<TextBlock> cardRoot |> List.choose (fun tb -> Option.ofObj tb.Text)
            Assert.Contains("可执行", texts)
            Assert.Contains(texts, fun t -> t.Contains("正在分析推理"))
            Assert.Contains(texts, fun t -> t.Contains("已验证全部测试通过"))

            let inlineSubBtn =
                descendantsOfType<Button> cardRoot
                |> List.find (fun b -> AutomationProperties.GetName(b) = "任务子代理 · " + researcherSub.Id)
            inlineSubBtn.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            Assert.Contains(SelectSession researcherSub.Id, parentMsgs)

            let stripSubBtn =
                descendantsOfType<Button> cardRoot
                |> List.find (fun b -> AutomationProperties.GetName(b) = "查看子代理 · " + verifierSub.Id)
            stripSubBtn.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            Assert.Contains(SelectSession verifierSub.Id, parentMsgs)

            // Right workbench Plan tab also exposes ready indicator and drill-down into subagents.
            let planMsgs = ResizeArray<Msg>()
            let planViews = SessionInspectorView.inspectorChildren parentModel palette planMsgs.Add parentSession
            let planRoot = VirtualDom.create (StackPanel.create [ StackPanel.children planViews ])
            let planSubBtn =
                descendantsOfType<Button> planRoot
                |> List.find (fun b -> AutomationProperties.GetName(b) = "计划子代理 · " + researcherSub.Id)
            planSubBtn.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            Assert.Contains(SelectSession researcherSub.Id, planMsgs)

            // 2. Child view displays parent task banner and top bar back button, both returning to parent in one click.
            let childModel, _ = update (SelectSession researcherSub.Id) parentModel
            Assert.Equal(Some researcherSub.Id, childModel.SelectedSessionId)

            let childMsgs = ResizeArray<Msg>()
            let childCardViews = TaskBoardCard.view childModel palette childMsgs.Add (Some researcherSession)
            let childCardRoot = VirtualDom.create (Assert.Single(childCardViews))
            let childTexts = descendantsOfType<TextBlock> childCardRoot |> List.choose (fun tb -> Option.ofObj tb.Text)
            Assert.Contains(childTexts, fun t -> t.Contains("只读架构分析"))

            let bannerBackBtn =
                descendantsOfType<Button> childCardRoot
                |> List.find (fun b -> AutomationProperties.GetName(b) = "返回父对话")
            bannerBackBtn.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            Assert.Contains(SelectSession parentId, childMsgs)

            let headerMsgs = ResizeArray<Msg>()
            let titleRoot = VirtualDom.create (TitleBarView.view childModel palette headerMsgs.Add (Some researcherSession) 0)
            let topBackBtn =
                descendantsOfType<Button> titleRoot
                |> List.find (fun b -> AutomationProperties.GetName(b) = "顶栏返回父对话")
            topBackBtn.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            Assert.Contains(SelectSession parentId, headerMsgs)

            let returnedModel, _ = update (SelectSession parentId) childModel
            Assert.Equal(Some parentId, returnedModel.SelectedSessionId))

        releaseResearcher.TrySetResult(true) |> ignore
        do! waitFor (TimeSpan.FromSeconds 10.0) (fun () -> isNull (harness.Host.FindActiveTurn parentId))
    }

[<Fact>]
let linearPlanAndFailedTurnFixTaskBoardDuplicationDiffStatsAndSidebarLayout () =
    task {
        use harness = new Harness("janus-ui-fixes-", Janus.Runtime.ScriptedTurnEngine())
        let initialModel, _ = init harness.Host harness.Workspace
        let steps =
            [ makeStep "s1" "编写规则引擎" PlanStepStatus.InProgress [] (Some "main") None
              makeStep "s2" "编写 AI 引擎" PlanStepStatus.Pending [] None None
              makeStep "s3" "编写 Web 界面" PlanStepStatus.Pending [] None None ]
        Assert.False(TaskBoard.hasDependencies steps)
        Assert.Equal(None, TaskBoard.readinessSummary steps)

        let patch1 = "--- /dev/null\n+++ b/engine.js\n@@ -0,0 +1,4 @@\n+line1\n+line2\n+line3\n+line4"
        let patch2 = "--- /dev/null\n+++ b/engine.js\n@@ -0,0 +1,4 @@\n+line1\n+line2b\n+line3\n+line4"
        let failedTurn =
            { Id = "turn-fail"
              Status = Failed
              Items =
                [ UserMessage("u1", "编写一个单机版中国象棋")
                  Plan("plan-1", "任务", steps)
                  FileChange("f1", "engine.js", patch1, FileChangeStatus.Applied)
                  FileChange("f2", "engine.js", patch2, FileChangeStatus.Applied) ]
              Error = Some "Turn exceeded max iterations (100)."
              Origin = None
              Usage = None }
        let thread = makeSession "th-chess" "中国象棋" harness.Workspace None [ failedTurn ]
        let section = Conversation.section thread failedTurn
        Assert.True(section.CanContinue)
        Assert.True(section.CanRetry)

        // ActivityBeat file stats deduplicate repeated edits on the same file path.
        let segments = ConversationTimeline.segment failedTurn.Id section.Blocks
        let beat =
            segments
            |> List.pick (function ConversationTimeline.ActivityBeat b -> Some b | _ -> None)
        Assert.Equal(4, beat.FileStats.Added)
        Assert.Equal(0, beat.FileStats.Removed)

        let hostState = { HostState.empty with Sessions = [ thread ] }
        Assert.Equal(Some "plan-1", TaskBoardCard.anchoredPlanId hostState thread)

        onUiThread (fun () ->
            Assert.Equal(40., Theme.headerHeight)
            let palette = Theme.palette Theme.Dark
            // 1. TaskBoardCard hides noisy '可执行' badges on linear/failed turns and shows '已中断'.
            let cardMsgs = ResizeArray<Msg>()
            let cardViews = TaskBoardCard.view initialModel palette cardMsgs.Add (Some thread)
            let cardRoot = VirtualDom.create (Assert.Single(cardViews))
            let cardTexts = descendantsOfType<TextBlock> cardRoot |> List.choose (fun tb -> Option.ofObj tb.Text)
            Assert.DoesNotContain("可执行", cardTexts)
            Assert.Contains("已中断", cardTexts)

            // 2. ConversationView omits duplicate inline Plan card when anchored in TaskBoardCard and offers '继续执行'.
            let convMsgs = ResizeArray<Msg>()
            let modelWithClient = { initialModel with SelectedSessionId = Some thread.Id }
            let sectionView = ConversationView.renderTurnSection modelWithClient palette convMsgs.Add thread section
            let sectionRoot = VirtualDom.create sectionView
            let sectionTexts = descendantsOfType<TextBlock> sectionRoot |> List.choose (fun tb -> Option.ofObj tb.Text)
            Assert.DoesNotContain("0 / 3 已完成", sectionTexts)
            Assert.DoesNotContain("第 1 轮 · 计划快照", sectionTexts)
            let inlinePlan = ItemView.block (Plan("plan-1","任务",steps)) false
            let positive = VirtualDom.create (ItemView.viewStyled palette false ignore ignore inlinePlan ignore ignore ignore)
            Assert.Contains(descendantsOfType<TextBlock> positive, fun t -> t.Text = "0 / 3 已完成")
            let continueBtn =
                descendantsOfType<Button> sectionRoot
                |> List.find (fun b -> AutomationProperties.GetName(b) = "继续执行")
            continueBtn.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            Assert.Contains(ContinueTurn(thread.Id, failedTurn.Id), convMsgs)

            // 3. Sidebar property strip is left-aligned in Grid.Column 0 (not shifted to Column 2).
            let stripControl =
                SidebarRowsView.railPropertyStrip
                    palette
                    false
                    [ { Property = SessionRail.Mode; Label = "模式"; Value = "Coding" } ]
                |> VirtualDom.create
            Assert.Equal(0, Grid.GetColumn(stripControl))
            Assert.Equal(1, Grid.GetRow(stripControl)))
    }

[<Fact>]
let legacyMarkdownChecklistPlanNormalizesAndCompletedTurnWithOpenTasksCanContinue () =
    task {
        use harness = new Harness("janus-legacy-plan-", Janus.Runtime.ScriptedTurnEngine())
        let initialModel, _ = init harness.Host harness.Workspace
        let legacySteps =
            [ makeStep "s1" "- [x] 运行现有测试" PlanStepStatus.Pending [] None None
              makeStep "s2" "- [x] 交叉验证 perft" PlanStepStatus.Pending [] None None
              makeStep "s3" "- [ ] 修改 js/xiangqi.js" PlanStepStatus.Pending [] None None ]
        let completedTurn =
            { Id = "turn-wrap"
              Status = Completed
              Items =
                [ UserMessage("u1", "继续修复")
                  Plan("p-legacy", "象棋规则引擎", legacySteps)
                  AgentMessage("a1", "已完成测试诊断，剩余修改待继续。") ]
              Error = None
              Origin = None
              Usage = None }
        let thread = makeSession "th-legacy" "象棋" harness.Workspace None [ completedTurn ]

        let plan = Inspector.latestPlan thread |> Option.get
        Assert.Equal("象棋规则引擎", plan.Title)
        Assert.Equal(2, plan.CompletedCount)
        Assert.Equal(3, plan.TotalCount)
        Assert.Equal("运行现有测试", plan.Steps[0].Label)
        Assert.Equal(PlanStepStatus.Completed, plan.Steps[0].Status)
        Assert.Equal("修改 js/xiangqi.js", plan.Steps[2].Label)
        Assert.Equal(PlanStepStatus.Pending, plan.Steps[2].Status)

        let section = Conversation.section thread completedTurn
        Assert.True(section.CanContinue)

        let cs1 =
            { Id = "cs1"
              SessionId = thread.Id
              TurnId = "t1"
              Files = [ { Path = "js/xiangqi.js"; Patch = "+a"; Status = FileChangeStatus.Applied } ] }
        let cs2 =
            { Id = "cs2"
              SessionId = thread.Id
              TurnId = "t2"
              Files =
                [ { Path = "js/xiangqi.js"; Patch = "+b"; Status = FileChangeStatus.Applied }
                  { Path = "test/engine.test.js"; Patch = "+c"; Status = FileChangeStatus.Applied } ] }
        let hostState = { HostState.empty with Sessions = [ thread ]; Changesets = [ cs1; cs2 ] }
        Assert.Equal(2, Inspector.distinctFileCount hostState thread.Id)

        onUiThread (fun () ->
            let palette = Theme.palette Theme.Dark
            let msgs = ResizeArray<Msg>()
            let cardViews = TaskBoardCard.view initialModel palette msgs.Add (Some thread)
            let cardRoot = VirtualDom.create (Assert.Single(cardViews))
            let cardTexts = descendantsOfType<TextBlock> cardRoot |> List.choose (fun tb -> Option.ofObj tb.Text)
            Assert.Contains("象棋规则引擎", cardTexts)
            Assert.Contains("2 已完成 · 1 待处理", cardTexts)
            Assert.Contains("运行现有测试", cardTexts)
            Assert.DoesNotContain(cardTexts, fun t -> t.Contains("- [x]")))
    }

[<Fact>]
let inlineCodeRendersAsBaselineRunAndActivityBeatDeduplicatesSameFileEdits () =
    let sameFileBlocks =
        [ ItemView.block (FileChange("f1", "js/xiangqi.js", "+a", FileChangeStatus.Applied)) false
          ItemView.block (FileChange("f2", "js/xiangqi.js", "+b", FileChangeStatus.Applied)) false
          ItemView.block (FileChange("f3", "js/xiangqi.js", "+c", FileChangeStatus.Applied)) false ]
    Assert.Equal("修改了 js/xiangqi.js（3 次）", ConversationTimeline.beatSummary sameFileBlocks)

    let multiFileBlocks =
        [ ItemView.block (FileChange("f1", "js/xiangqi.js", "+a", FileChangeStatus.Applied)) false
          ItemView.block (FileChange("f2", "test/engine.test.js", "+b", FileChangeStatus.Applied)) false ]
    Assert.Equal("已修改 2 个文件", ConversationTimeline.beatSummary multiFileBlocks)

    onUiThread (fun () ->
        let palette = Theme.palette Theme.Dark
        let root = VirtualDom.create (MarkdownView.render palette ignore "现在处理 `isChecked` 和 `makeMove` 报错。")
        let textBlocks = descendantsOfType<SelectableTextBlock> root
        let tb = Assert.Single(textBlocks)
        let inlines = tb.Inlines |> Option.ofObj |> Option.map Seq.toList |> Option.defaultValue []
        Assert.DoesNotContain(inlines, fun inlineItem -> inlineItem :? Avalonia.Controls.Documents.InlineUIContainer)
        let codeRuns =
            inlines
            |> List.choose (function :? Avalonia.Controls.Documents.Run as r -> Some r | _ -> None)
            |> List.filter (fun r -> r.Text = "isChecked" || r.Text = "makeMove")
        Assert.Equal(2, codeRuns.Length)
        for run in codeRuns do
            Assert.Same(palette.InlineCodeBg, run.Background)
            Assert.Equal(Theme.mono, run.FontFamily))
