module Janus.App.Tests.DesktopSurfaceTests

open Xunit
open Janus.Ahp
open Janus.App
open Janus.App.Shell
open Janus.App.ShellModel
open Janus.App.Tests.WalkthroughHarness
open Janus.Host

let private thread title mode turns queued =
    { Id = "t"
      Title = title
      Workspace = "ws"
      Mode = mode
      WorkMode = None
      ApprovalPolicy = None
      Model = None
      ThinkingLevel = None
      ContextWindowTokens = None
      FastMode = None
      Pinned = false
      Archived = false
      ForkedFrom = None
      Parent = None
      CreatedAtUtc = None
      UpdatedAtUtc = None
      Turns = turns
      QueuedText = queued
      Inputs = []
      McpBindings = []
      ForgottenKinds = [] }

let private turn id status items =
    { Id = id
      Status = status
      Items = items
      Error = None
      Origin = None
      Usage = None }

[<Fact>]
let desktopEntryPointUsesStaForWindowsClipboard () =
    let entryPoint = typeof<App>.Assembly.EntryPoint |> nonNull
    Assert.True(entryPoint.IsDefined(typeof<System.STAThreadAttribute>, false),
                "The Windows clipboard requires an STA UI thread.")

[<Fact>]
let itemViewCoversEveryRoleAndPendingOnlyWhenActionable () =
    let items =
        [ UserMessage("u", "hi")
          AgentMessage("a", "yo")
          Reasoning("r", "think")
          CommandExecution("c", "echo", CommandStatus.Completed, "out")
          FileChange("f", "README.md", "+x", FileChangeStatus.Applied)
          Approval("ap", "ap1", "WriteFile", "write", ApprovalStatus.Pending)
          ToolCall("t", "env", "echo", "hi", CommandStatus.Completed, "ok")
          Compaction("k", "sum", "turn1")
          Plan("p", "Edit", [ PlanStep.create "s1" "Write" PlanStepStatus.Completed ]) ]
    let roles =
        items
        |> List.map (fun item -> (ItemView.block item true).Surface.Role)
    Assert.Equal(9, roles |> List.distinct |> List.length)
    let pending = ItemView.block (Approval("ap", "ap1", "WriteFile", "write", ApprovalStatus.Pending)) true
    let idle = ItemView.block (Approval("ap", "ap1", "WriteFile", "write", ApprovalStatus.Pending)) false
    let accepted = ItemView.block (Approval("ap", "ap1", "WriteFile", "write", ApprovalStatus.Accepted)) true
    Assert.True(pending.Pending)
    Assert.False(idle.Pending)
    Assert.False(accepted.Pending)
    Assert.Equal("Approval", ItemView.roleLabel pending.Surface)
    Assert.Equal("You", ItemView.roleLabel (Item.surface (UserMessage("u", "hi"))))
    Assert.Equal("Janus", ItemView.roleLabel (Item.surface (AgentMessage("a", "yo"))))

[<Fact>]
let composerPrimaryIsSteerDuringTurnAndQueueNeedsBusyComposer () =
    let idle = thread "Alpha" "coding" [] []
    let busy =
        thread
            "Alpha"
            "coding"
            [ turn "n1" InProgress [ UserMessage("u", "go") ] ]
            []
    Assert.Equal(ComposerBar.Send, ComposerBar.primary (Some idle))
    Assert.Equal(ComposerBar.Steer, ComposerBar.primary (Some busy))
    Assert.Equal(ComposerBar.Disabled, ComposerBar.primary None)
    Assert.Equal("追加", ComposerBar.label ComposerBar.Steer)
    Assert.Equal("Send", ComposerBar.label ComposerBar.Send)
    Assert.False(ComposerBar.sendEnabled ComposerBar.Disabled)
    Assert.False(ComposerBar.canQueue (Some idle) "next")
    Assert.True(ComposerBar.canQueue (Some busy) "next")
    Assert.False(ComposerBar.canQueue (Some busy) "  ")
    Assert.True(ComposerBar.canStop (Some busy))
    Assert.False(ComposerBar.canStop (Some idle))
    Assert.Equal<string list>([ "hi" ], ComposerBar.remember "hi" [])
    Assert.Equal(Some "hi", ComposerBar.restore "" [ "hi" ])
    Assert.Equal(None, ComposerBar.restore "still typing" [ "hi" ])

[<Fact>]
let sessionRailMarksRunningQueuedAndSelected () =
    let running =
        thread "Alpha" "coding" [ turn "n1" InProgress [] ] []
    let queued = { running with Id = "q"; Title = "Beta"; Turns = []; QueuedText = [ "next" ] }
    let hostState = { HostState.empty with Sessions = [ running; queued ] }
    let allRows = SessionRail.rows hostState (Some "q") "" false
    Assert.Equal("running", SessionRail.badge allRows[0])
    Assert.Equal("queued", SessionRail.badge allRows[1])
    Assert.False(allRows[0].Selected)
    Assert.True(allRows[1].Selected)
    Assert.Equal("coding", allRows[0].Mode)
    let alpha = SessionRail.rows hostState (Some "q") "Alpha" false
    Assert.Equal("Alpha", alpha.Head.Title)
    Assert.Equal(1, alpha.Length)
    Assert.Equal(1, (SessionRail.rows hostState (Some "q") "be" false).Length)
    Assert.True(SessionRail.canDelete allRows[1])
    Assert.False(SessionRail.canDelete allRows[0])
    Assert.Equal<string list>([ "coding"; "cowork"; "external" ], SessionRail.modeIds)

[<Fact>]
let conversationPendingAndRetryFollowActiveTurn () =
    let completed =
        turn "done" Completed [ UserMessage("u", "first") ]
    let active =
        turn
            "live"
            InProgress
            [ Approval("ap", "ap1", "WriteFile", "write", ApprovalStatus.Pending) ]
    let t = thread "Alpha" "coding" [ completed; active ] []
    let sections = Conversation.sections t
    Assert.Equal(2, sections.Length)
    Assert.False(sections[0].CanFork)
    Assert.False(sections[0].CanRetry)
    Assert.False(sections[1].CanFork)
    Assert.False(sections[1].CanRetry)
    Assert.True(sections[1].Blocks.Head.Pending)
    Assert.Equal(1, Conversation.pending t |> List.length)
    Assert.Equal("In progress", sections[1].Headline)
    let idle = { t with Turns = [ completed ] }
    Assert.True((Conversation.sections idle).Head.CanFork)
    Assert.True((Conversation.sections idle).Head.CanRetry)

[<Fact>]
let inspectorListsChangesetFilesAndMcpBindings () =
    let t =
        { thread "Alpha" "coding" [] [] with
            McpBindings = [ { Name = "desk"; DefinitionId = "id"; Trust = McpTrust.Pending } ] }
    let hostState =
        { HostState.empty with
            Sessions = [ t ]
            Changesets =
                [ { Id = "cs"
                    SessionId = "t"
                    TurnId = "n1"
                    Files = [ { Path = "README.md"; Patch = "+x"; Status = FileChangeStatus.Applied } ] } ] }
    let files = Inspector.files hostState "t"
    Assert.Equal("README.md", files.Head.Path)
    Assert.Equal("Applied", files.Head.Status)
    Assert.Equal("n1:README.md", Inspector.fileKey files.Head)
    Assert.Equal<string list>([ "desk · 待确认" ], Inspector.mcpSummary t)
    Assert.Empty(Inspector.plans t)
    let withPlan =
        { t with
            Turns =
                [ { Id = "n1"
                    Status = Completed
                    Items =
                        [ Plan("p", "Edit", [ PlanStep.create "s1" "Write" PlanStepStatus.Completed ]) ]
                    Error = None
                    Origin = None
                    Usage = None } ] }
    Assert.Equal("Edit", (Inspector.plans withPlan).Head.Title)
    Assert.Equal("Write · Completed", (Inspector.plans withPlan).Head.Steps.Head)

[<Fact>]
let taskBoardCardSummarizesCountsElapsedAndPulse () =
    let steps =
        [ PlanStep.create "t1" "盘点现有脚本" PlanStepStatus.Completed
          PlanStep.create "t2" "生成逻辑类存根" PlanStepStatus.InProgress
          PlanStep.create "t3" "配置层重写" PlanStepStatus.Pending
          PlanStep.create "t4" "编译验证" PlanStepStatus.Blocked ]
    Assert.Equal("1 已完成 · 1 进行中 · 1 待处理 · 1 阻塞", TaskBoardCard.summaryLine steps)
    Assert.Equal("45 秒", TaskBoardCard.formatElapsed 45_000L)
    Assert.Equal("5 分 17 秒", TaskBoardCard.formatElapsed 317_000L)
    Assert.Equal("正在推进：生成逻辑类存根，用时 5 分 17 秒…", TaskBoardCard.pulseText steps (Some 317_000L))
    Assert.Equal("深度执行中…", TaskBoardCard.pulseText [] None)
    Assert.Equal("850", TaskBoardCard.formatTokens 850L)
    Assert.Equal("14.2K", TaskBoardCard.formatTokens 14_200L)
    Assert.Equal("1.5M", TaskBoardCard.formatTokens 1_500_000L)
    let usageTurn =
        { Id = "n1"
          Status = Completed
          Items = []
          Error = None
          Origin = None
          Usage =
            Some
                { InputTokens = 10_000L
                  OutputTokens = 2_000L
                  CachedInputTokens = 8_000L
                  ContextTokens = 10_000L
                  ElapsedMs = 3_000L
                  Iterations = 3
                  Metrics = None } }
    let t = thread "Alpha" "coding" [ usageTurn ] []
    Assert.Equal(Some "共 1 轮 · 模型调用 3 次 · 耗时 3 秒 · 主代理本轮 12.0K tok · 本轮缓存命中 80.0% · 当前上下文 10%", TaskBoardCard.telemetrySummary t (Some 100_000))
    Assert.Contains("未命中 2,000", TaskBoard.telemetryDetails t)
    Assert.Contains("输出 2,000", TaskBoard.telemetryDetails t)

[<Fact>]
let sessionRailHidesSubagentsAndInspectorListsSubagentRows () =
    let parent = thread "Parent" "coding" [ turn "n1" InProgress [] ] []
    let child =
        { thread "Subagent · explorer" "coding" [ turn "sn1" InProgress [] ] [] with
            Id = "sub-1"
            Parent =
                Some
                    { ParentSessionId = parent.Id
                      ParentTurnId = "n1"
                      TaskId = Some "t1"
                      Role = "explorer" } }
    let hostState = { HostState.empty with Sessions = [ parent; child ] }
    let railRows = SessionRail.rows hostState (Some parent.Id) "" false
    Assert.Equal(1, railRows.Length)
    Assert.Equal(parent.Id, railRows.Head.Id)
    let subs = Inspector.subagents hostState parent.Id
    Assert.Equal(1, subs.Length)
    Assert.Equal("explorer", subs.Head.Role)
    Assert.Equal("Running", subs.Head.Status)
    Assert.Equal(Some "t1", subs.Head.TaskId)

[<Fact>]
let initComposerIsEmptyAndViewRendersEmptyAndBusySurfaces () =
    task {
        use harness = new Harness("janus-surface-", Janus.Runtime.ScriptedTurnEngine())
        let mutable model, _ = init harness.Host harness.Workspace
        Assert.Equal("", model.Composer.Text)
        view model ignore |> ignore
        model <- fst (update NewSession model)
        view model ignore |> ignore
        model <- { model with Composer.Text = "Add janus-0.1 to README and show git diff." }
        model <- fst (update Send model)
        view model ignore |> ignore
    }

[<Fact>]
let pinSortsSidebarAndArchiveLeavesTheDefaultRows () =
    let alpha = { thread "Alpha" "coding" [] [] with Id = "a" }
    let beta = { alpha with Id = "b"; Title = "Beta" }
    let gamma =
        { alpha with
            Id = "c"
            Title = "Gamma"
            Pinned = true
            Turns = [ turn "n1" Completed [ UserMessage("u", "keep") ] ] }
    let hostState = { HostState.empty with Sessions = [ alpha; beta; gamma ] }
    let rows = SessionRail.rows hostState None "" false
    Assert.Equal<string list>([ "c"; "a"; "b" ], rows |> List.map (fun row -> row.Id))
    Assert.Equal<string list>([ "a"; "b"; "c" ], hostState.Sessions |> List.map (fun item -> item.Id))
    Assert.Equal(1, (Option.get (hostState.TrySession "c")).Turns.Length)
    Assert.Equal("pinned", SessionRail.markText rows.Head)
    let filtered = SessionRail.rows hostState None "Alpha" false
    Assert.Equal<string list>([ "a" ], filtered |> List.map (fun row -> row.Id))
    let archived = { hostState with Sessions = [ alpha; { beta with Archived = true }; gamma ] }
    let visible = SessionRail.rows archived None "" false
    Assert.Equal<string list>([ "c"; "a" ], visible |> List.map (fun row -> row.Id))
    Assert.Empty(SessionRail.rows archived None "Beta" false)
    let archivedView = SessionRail.rows archived None "" true
    Assert.Equal<string list>([ "b" ], archivedView |> List.map (fun row -> row.Id))
    Assert.Equal(Strings.menuPinSession true, SessionRail.pinLabel true)
    Assert.Equal(Strings.menuArchiveSession false, SessionRail.archiveLabel false)
    Assert.Equal(Strings.menuArchivedView true, SessionRail.archivedViewLabel true)
    Assert.Equal(Strings.menuArchivedView false, SessionRail.archivedViewLabel false)


[<Fact>]
let sidebarNeighborFollowsFilterPinAndArchive () =
    let alpha = { thread "Alpha" "coding" [] [] with Id = "a" }
    let beta = { alpha with Id = "b"; Title = "Beta"; Pinned = true; Archived = true }
    let gamma = { alpha with Id = "c"; Title = "Gamma" }
    let hostState = { HostState.empty with Sessions = [ alpha; beta; gamma ] }
    let rows = SessionRail.rows hostState (Some "a") "" false
    Assert.Equal<string list>([ "a"; "c" ], rows |> List.map (fun row -> row.Id))
    Assert.Equal(Some "c", SessionRail.neighbor rows (Some "a") 1)
    Assert.Equal(Some "a", SessionRail.neighbor rows (Some "c") 1)
    Assert.Equal(Some "c", SessionRail.neighbor rows (Some "a") -1)
    let red = { alpha with Id = "r"; Title = "Red" }
    let blue = { alpha with Id = "u"; Title = "Blue" }
    let green = { alpha with Id = "g"; Title = "Green" }
    let named = { HostState.empty with Sessions = [ red; blue; green ] }
    let filtered = SessionRail.rows named (Some "u") "r" false
    Assert.Equal<string list>([ "r"; "g" ], filtered |> List.map (fun row -> row.Id))
    Assert.Equal(Some "g", SessionRail.neighbor filtered (Some "r") 1)
    Assert.Equal(Some "r", SessionRail.neighbor filtered (Some "u") 1)
    Assert.Equal(Some "g", SessionRail.neighbor filtered None -1)
    let archived = SessionRail.rows hostState None "" true
    Assert.Equal(Some "b", SessionRail.neighbor archived None 1)
    Assert.Equal(None, SessionRail.neighbor [] None 1)


[<Fact>]
let chineseShellsKeepCodingNamesInEnglish () =
    Assert.Equal("变更", Chrome.tabLabel Chrome.Changes)
    Assert.Equal("文件", Chrome.tabLabel Chrome.Files)
    Assert.Equal("计划", Chrome.tabLabel Chrome.Plan)
    Assert.Equal("浏览器", Chrome.tabLabel Chrome.Browser)
    Assert.Equal("模式", Chrome.modeShell)
    Assert.Equal("Coding", SessionRail.modeLabel "coding")
    Assert.Equal("CoWork", SessionRail.modeLabel "cowork")
    Assert.Equal("External", SessionRail.modeLabel "external")
    let shown = Chrome.header (Some (thread "Alpha" "coding" [] []))
    Assert.Equal("模式 · Coding · ws", Chrome.headerLine shown (SessionRail.modeLabel shown.Mode))
    Assert.Equal("", Chrome.headerLine (Chrome.header None) "Coding")
    Assert.Equal("追加", ComposerBar.label ComposerBar.Steer)
    Assert.Equal("Send", ComposerBar.label ComposerBar.Send)


[<Fact>]
let repeatedNoticesExpireIndependentlyAndFailuresStayUntilDismissed () =
    task {
        use harness = new Harness("janus-status-toast-", Janus.Runtime.ScriptedTurnEngine())
        let initial, _ = init harness.Host harness.Workspace
        let created, _ = update NewSession initial
        let repeated, _ = update NewSession created
        let token (model: Model) =
            match FeedbackState.activeTransient model.Feedback with
            | Some notice -> notice.Id
            | None -> failwith "Expected a transient notice"
        let previous, latest = token created, token repeated
        Assert.NotEqual(previous, latest)
        let afterOldTimer, _ = update (ExpireFeedback previous) repeated
        Assert.Equal<FeedbackState.FeedbackNotice list>(repeated.Feedback.Visible, afterOldTimer.Feedback.Visible)
        let expired, _ = update (ExpireFeedback latest) afterOldTimer
        Assert.Empty(expired.Feedback.Visible)
        Assert.Equal("对话已创建", feedbackMessage expired)

        let failed, _ = update (ClipboardWritten (Error "clipboard busy")) repeated
        let failure = failed.Feedback.Visible |> List.find (fun notice -> notice.Tone = FeedbackState.Error)
        Assert.Equal(FeedbackState.Error, failure.Tone)
        Assert.True(failure.Persistent)
        Assert.Equal("复制失败 · clipboard busy", failure.Message)
        let afterSuccessTimer, _ = update (ExpireFeedback latest) failed
        Assert.DoesNotContain(afterSuccessTimer.Feedback.Visible, fun notice -> notice.Id = latest)
        Assert.Contains(afterSuccessTimer.Feedback.Visible, fun notice -> notice.Id = failure.Id)
        let afterSuccess, _ = update NewSession afterSuccessTimer
        Assert.Contains(afterSuccess.Feedback.Visible, fun notice -> notice.Id = failure.Id)
        Assert.Equal("对话已创建", feedbackMessage afterSuccess)
        let dismissed, _ = update (DismissFeedback failure.Id) afterSuccess
        Assert.DoesNotContain(dismissed.Feedback.Visible, fun notice -> notice.Id = failure.Id)
        Assert.Contains(dismissed.Feedback.Visible, fun notice -> not notice.Persistent)
    }
