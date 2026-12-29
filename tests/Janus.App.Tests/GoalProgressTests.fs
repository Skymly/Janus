module Janus.App.Tests.GoalProgressTests

open Xunit
open Janus.Ahp
open Janus.App

let private seed = [ SessionCreated("t","test","ws","coding"); TurnStarted("t","1","reader + search") ]
let private a = PlanStep.create "a" "reader" PlanStepStatus.Pending
let private b = PlanStep.create "b" "search" PlanStepStatus.Blocked
let private plan steps = ItemUpserted("t","1",Plan("p","Title",steps))
let private finish = TurnCompleted("t","1")
let private replay events = (Reducer.replay (seed @ events)).Sessions.Head

[<Fact>]
let blockedPlanStillShowsTheTurnVerdictAndKeepsReviewVisible () =
    let step = { a with Status = PlanStepStatus.Completed }
    let review = ItemUpserted("t","1",ToolCall("1:review","janus.checks","ReviewNeeded","",CommandStatus.Failed,""))
    let evidence = ItemUpserted("t","1",ToolCall("1:evidence","janus.checks","Evidence","review",CommandStatus.Completed,""))
    let partial = replay [plan [ step; b ]; review; evidence; finish]
    Assert.Contains("待复核", TaskBoard.telemetryDetails partial)
    Assert.Contains("1/2", GoalProgress.deliveryStatus partial |> Option.get)
    let finished = replay [plan [step]; review; evidence; finish]
    Assert.Equal(Some "p", TaskBoardCard.anchoredPlanId HostState.empty finished)
    Assert.Equal(None, TaskBoardCard.anchoredPlanId HostState.empty (replay [plan [step];finish]))

[<Fact>]
let pendingVisionIsNotAFailedFunctionalTaskAndOldReviewStillWorks () =
    let step = { a with Status = PlanStepStatus.Completed }
    let report = "视觉待验收 · 未配置独立视觉模型。请在设置 → 模型中选择。"
    let review = ItemUpserted("t","1",ToolCall("1:review","janus.checks","ReviewNeeded","visual-pending,environment",CommandStatus.Completed,report))
    let evidence = ItemUpserted("t","1",ToolCall("1:evidence","janus.checks","Evidence","review",CommandStatus.Completed,"验证记录\n详情"))
    let reply = ItemUpserted("t","1",AgentMessage("m","**Janus 验证状态**\n\n验证记录\n详情"))
    let session = replay [ plan [step]; review; evidence; reply; finish ]
    let status = GoalProgress.deliveryStatus session |> Option.get
    Assert.Contains("视觉待验收",status)
    Assert.Contains("环境",status)
    Assert.DoesNotContain("阻塞",status)
    Assert.True((GoalProgress.current session).ReviewOnly)
    let blocks = (Conversation.section session session.Turns.Head).Blocks
    Assert.Contains("设置 → 模型", (blocks |> List.find (fun b -> b.Surface.Role = AgentText)).Surface.Detail)
    let mixed = replay [ plan [step;b]; review; evidence; finish ]
    Assert.Contains("1 阻塞", GoalProgress.deliveryStatus mixed |> Option.get)

[<Fact>]
let timingBreakdownIsSeparateAndNotInventedForOldTurns () =
    let details timing =
        let usage =
            { InputTokens = 1L; OutputTokens = 0L; CachedInputTokens = 0L; ContextTokens = 1L
              Iterations = 1; ElapsedMs = 232138L
              Metrics = Some { Provider = ""; Model = ""; Thinking = ""; Window = 0; GrowthStep = 0; Growth = 0L; Timing = timing } }
        TaskBoard.telemetryDetails (replay [TurnUsageUpdated("t","1",usage);finish])
    Assert.DoesNotContain("审批等待",details null)
    Assert.Contains("审批等待 3 分 48 秒 · 模型等待 2 秒 · 工具执行 750 ms",
                    details { ApprovalMs = 228788L; ModelMs = 2600L; ToolMs = 750L })
    Assert.Contains("模型占本轮 89%", details { ApprovalMs = 0L; ModelMs = 206603L; ToolMs = 25000L })
    Assert.DoesNotContain("模型占本轮", details null)

[<Fact>]
let streamingActivityAndSlowRequestsUseOneItemPerAttempt () =
    let stream step phase data status =
        ItemUpserted("t","1",ModelAttempt(sprintf "1:stream:%d:1" step,phase,data,status,""))
    let first = stream 1 "Completed" """{"Step":1,"ElapsedMs":42420,"Output":3089}""" CommandStatus.Completed
    let waiting = stream 2 "Waiting" """{"Step":2,"ElapsedMs":0,"LastActivityUtcMs":1000}""" CommandStatus.Running
    let busy = stream 2 "Streaming" """{"Step":2,"ElapsedMs":2000,"Updates":34,"LastActivityUtcMs":3000}""" CommandStatus.Running
    Assert.Contains("已等待 6 秒", TurnActivity.currentAt 7000L (replay [waiting]).Turns.Head)
    let active = replay [first;waiting;busy]
    let label = TurnActivity.current active.Turns.Head
    Assert.Contains("第 2 步", label)
    Assert.Contains("34 次更新", label)
    Assert.DoesNotContain("tok", label)
    Assert.Contains("距上次更新 8 秒", TurnActivity.currentAt 11000L active.Turns.Head)
    Assert.DoesNotContain("距上次更新", TurnActivity.currentAt 5000L active.Turns.Head)
    let quiet = TurnActivity.currentAt 146000L active.Turns.Head
    Assert.Contains("等待模型继续输出", quiet)
    Assert.Contains("145.0 s", quiet)
    Assert.Contains("距上次更新 143 秒", quiet)
    Assert.DoesNotContain("正在接收", quiet)
    let resumed = stream 2 "Streaming" """{"Step":2,"ElapsedMs":146000,"Updates":35,"Frames":600,"LastActivityUtcMs":147000}""" CommandStatus.Running
    Assert.Contains("600 帧", TurnActivity.currentAt 147000L (replay [busy;resumed]).Turns.Head)
    let doneStep = stream 2 "Completed" """{"Step":2,"ElapsedMs":3000,"Output":321}""" CommandStatus.Completed
    let thread = replay [first;waiting;busy;doneStep;finish]
    let details = TaskBoard.telemetryDetails thread
    Assert.Contains("流式尝试 2 次", details)
    Assert.Contains("最近请求：第 2 步", details)
    Assert.Contains("输出 321 tok", details)
    Assert.Contains("耗时最长的已记录请求：第 1 步", details)
    Assert.Contains("输出最多的已记录请求：第 1 步", details)
    Assert.Contains("输出 3089 tok", details)
    let old = replay [stream 1 "Streaming" "{}" CommandStatus.Running]
    Assert.Equal("正在接收模型输出", TurnActivity.current old.Turns.Head)

[<Fact>]
let cacheDetailsDistinguishLocalPrefixFromProviderHits () =
    let lines = TurnActivity.cacheDetail """{"Input":66619,"Cached":5105,"Prefix":{"PreviousMessages":17,"SharedMessages":16,"FirstChangedMessage":17,"Change":"tool_result"}}"""
    for part in ["5,105 / 66,619";"7.7%";"16 / 17 条消息";"工具结果变化";"首次变化在第 17 条"] do
        Assert.Contains(part,lines)
    Assert.Equal("",TurnActivity.cacheDetail """{"Input":100}""")
    Assert.Equal("",TurnActivity.cacheDetail "invalid")
    Assert.Equal(Some "0.0%",TurnActivity.cacheRate 100L 0L)
    Assert.Equal(Some "0.1%",TurnActivity.cacheRate 2000L 1L)
    Assert.Equal(None,TurnActivity.cacheRate 0L 0L)
    Assert.Equal(None,TurnActivity.cacheRate 100L 101L)

[<Fact>]
let argumentActivityAndHeartbeatWaitAreNotBodyGeneration () =
    let show args =
        let data = sprintf """{"Step":6,"ElapsedMs":76000,"SnapshotUtcMs":77000,"Body":{"Count":282,"LastMs":76000},"Sse":{"Count":1,"LastMs":1200},"Sdk":{"Count":1,"LastMs":1200},"Text":{"Count":0},"ArgumentDeltas":%s}""" args
        let event = ItemUpserted("t","1",ModelAttempt("one","Streaming",data,CommandStatus.Running,""))
        TurnActivity.currentAt 78000L (replay [event]).Turns.Head
    let waiting = show """{"Count":0}"""
    Assert.Contains("等待模型",waiting)
    Assert.DoesNotContain("SDK",waiting)
    Assert.DoesNotContain("生成正文",waiting)
    let active = show """{"Count":4,"LastMs":75500}"""
    Assert.Contains("接收工具参数",active)
    Assert.DoesNotContain("等待正文",active)
    Assert.Contains("距上次参数 75 秒",show """{"Count":1,"LastMs":1200}""")

[<Fact>]
let conversationCollapsesOnlyTheExactRuntimeEvidenceAndPreservesCopyAndTrace () =
    let details = "验证记录 · 当前版本通过 4 项，未解决 1 项。\ninternal/key/a · 失败 v17\n实际输入后业务效果未核实"
    let text = "运行：`go`\n\n---\n\n**Janus 验证状态**\n\n" + details
    let evidence = ItemUpserted("t","1",ToolCall("1:evidence","janus.checks","Evidence","review",CommandStatus.Completed,details))
    let reply = ItemUpserted("t","1",AgentMessage("final",text))
    let thread = replay [evidence;reply;finish]
    let display (t: Session) =
        (Conversation.section t t.Turns.Head).Blocks |> List.last |> fun block -> block.Surface.Detail
    Assert.DoesNotContain("internal/key", display thread)
    Assert.Contains("未解决 1 项",display thread)
    Assert.Contains("业务效果未核实",display thread)
    Assert.Contains("运行：`go`",display thread)
    Assert.Equal(Some text,Conversation.lastAgentText thread.Turns.Head)
    Assert.Equal(text,display (replay [reply;finish]))

[<Fact>]
let bodyOnlyActivityCannotHideAStalledFrameOrTextStream () =
    let show phase body frames sdk text =
        let json = sprintf """{"ElapsedMs":14000,"LastActivityUtcMs":15000,"Body":%s,"Sse":{"Count":%d},"Sdk":{"Count":%d},"Text":{"Count":%d,"LastMs":2000}}""" body frames sdk text
        let item = ItemUpserted("t","1",ModelAttempt("one",phase,json,CommandStatus.Running,""))
        let turn = (replay [item]).Turns.Head
        TurnActivity.currentAt 16000L turn
    Assert.Contains("尚未读到响应体",show "Waiting" """{"Count":0}""" 0 0 0)
    Assert.Contains("等待完整数据帧",show "Waiting" """{"Count":74}""" 0 0 0)
    Assert.Contains("等待 SDK 更新",show "Streaming" """{"Count":144}""" 2 0 0)
    Assert.Contains("等待正文",show "Streaming" """{"Count":175}""" 2 1 0)
    let quiet = show "Streaming" """{"Count":213}""" 3 2 1
    Assert.Contains("距上次正文 13 秒",quiet)
    Assert.DoesNotContain("正在接收",quiet)
    Assert.DoesNotContain("tok",quiet)
    let guarded = """{"TextBuffered": true,"Text":{"Count":1,"LastMs":120},"ElapsedMs":120}"""
    let item = ItemUpserted("t","1",ModelAttempt("one","Streaming",guarded,CommandStatus.Running,""))
    Assert.Contains("等待核验",TurnActivity.current (replay [item]).Turns.Head)

[<Fact>]
let recoveredEvidenceExplainsTheDecisionAndRetainsTheOriginalReply () =
    let add item = ItemUpserted("t","1",item)
    let manifest version (content: string) =
        let key = "op:" + System.Guid.NewGuid().ToString("N")
        let passed = version > 0
        let state = if passed then CommandStatus.Completed else CommandStatus.Failed
        let digest letter = System.String(letter,64)
        let json =
            System.Text.Json.JsonSerializer.Serialize
                {| Id="test"; Scope="app"; Version=version; Complete=passed
                   Passed=if passed then [|"tap"|] else [||]
                   Failed=if passed then [||] else [|"tap"|]
                   Inputs=if passed then [|"src"|] else [|"out"|]
                   InputIssue=if passed then null else "输入无法安全核对，请缩小 checkPaths"
                   Stamp=if passed then box {| Workspace=digest 'A'; Scope=digest 'B'; Content=content; Documents=digest 'C' |} else null |}
        [ add (CommandExecution(key+":cmd","run-check",state,""))
          add (ToolCall(key+":check","janus.checks","Verification",json,state,"")) ]
    let change n = add (FileChange(n,"src/window.fs","+change",FileChangeStatus.Applied))
    let old = "原始验证记录 · 未解决 1 项"
    let thread =
        replay [
            yield! manifest 0 ""
            yield change "edit1"
            yield! manifest 1 (System.String('D',64))
            yield change "edit2"
            yield! manifest 2 (System.String('E',64))
            yield add (ToolCall("1:review","janus.checks","ReviewNeeded","",CommandStatus.Failed,""))
            yield add (ToolCall("1:evidence","janus.checks","Evidence","",CommandStatus.Completed,old))
            yield add (AgentMessage("1:reply",old))
            yield finish
        ]
    let turn = thread.Turns.Head
    Assert.False((Conversation.section thread turn).CanContinue)
    Assert.Equal(old,Conversation.lastAgentText turn |> Option.get)
    let details = TaskBoard.telemetryDetails thread
    Assert.Contains("历史复核 · 该轮结束时通过 1 项，未解决 0 项",details)
    Assert.DoesNotContain(old,details)

[<Fact>]
let continueIsUnavailableForDelegatedAndImageInputTurns () =
    let unfinished = replay [plan [a];finish]
    let delegated = { unfinished with Parent = Some { ParentSessionId="parent"; ParentTurnId="p"; Role="worker"; TaskId=None } }
    let image = { unfinished.Turns.Head with Origin = Some { TurnOrigin.empty with Intent="images"; FirstPlan=[a] } }
    let check expected (thread: Session) =
        Assert.Equal<bool>(expected, Janus.Host.JanusHost.CanContinue thread)
        Assert.Equal<bool>(expected, (Conversation.section thread thread.Turns.Head).CanContinue)
    check true unfinished
    check false delegated
    check false { unfinished with Turns=[image] }

[<Fact>]
let unlinkedHistoricalItemsUseExplicitCountsWhileOperationsStayIndependent () =
    let add item = ItemUpserted("t","1",item)
    let cmd id = add (CommandExecution(id,"same",CommandStatus.Failed,"same"))
    let tool id = add (ToolCall(id,"janus.tools","RunCommand","",CommandStatus.Failed,"same"))
    let details events = TaskBoard.telemetryDetails (replay (events @ [finish]))
    let old = details [cmd "x";tool "y"]
    Assert.Contains("失败 2 次",old)
    Assert.Contains(TurnActivity.countingNote,old)
    let run () =
        let key = "op:" + System.Guid.NewGuid().ToString("N")
        [tool (key+":tool"); cmd (key+":cmd")
         add (ToolCall(key+":check","janus.checks","Verification","""{"Failed":["x"]}""",CommandStatus.Failed,"fail"))]
    let recent = details (run() @ run())
    Assert.Contains("失败 2 次",recent)
    Assert.DoesNotContain(TurnActivity.countingNote,recent)

[<Fact>]
let planTimeUsesTheMostRecentActivityIncludingStaleAndResumedPlans () =
    let clock id phase stamp =
        ItemUpserted("t","1",ToolCall(id,"janus.plan",phase,string stamp, CommandStatus.Completed,""))
    let time items = TurnActivity.planClock (replay items).Turns.Head
    let first = clock "call1" "Updated" 1000
    let next = clock "call2" "Updated" 2000
    let stale = clock "1:plan-clock" "Stale" 2000
    Assert.Equal(time [next], time [first;next])
    Assert.Contains("较久未更新", time [first;next;stale])
    Assert.Equal(time [next], time [first;stale;next])

[<Fact>]
let replacingBoardCannotCloseOriginalScopeButFullDeliveryAndNewInputCan () =
    let partial = [plan [a;b];plan [{a with Status=PlanStepStatus.Completed}];finish]
    let thread = replay partial
    Assert.True((GoalProgress.current thread).NeedsReview)
    Assert.True((Conversation.section thread thread.Turns.Head).CanContinue)
    let restored = Codec.hostStateFromDto (Codec.hostStateToDto (Reducer.replay (seed @ partial)))
    Assert.True((GoalProgress.current restored.Sessions.Head).NeedsReview)
    let complete = replay [plan [a;b];plan [{b with Status=PlanStepStatus.Completed};{a with Status=PlanStepStatus.Completed}];finish]
    Assert.False((GoalProgress.current complete).CanContinue)
    Assert.True((GoalProgress.current (replay [plan [b];finish])).CanContinue)
    Assert.False((GoalProgress.current (replay [finish])).CanContinue)
    for prompt in ["Cancel reader";"Only search now";"Independent"] do
        let fresh = replay (partial @ [TurnStarted("t","2",prompt);TurnCompleted("t","2")])
        Assert.False((GoalProgress.current fresh).CanContinue)
        Assert.True((Inspector.latestPlan fresh).IsNone)

[<Fact>]
let checkboxSemanticsSurviveInlineHistoryTsvAndStructuredMetadata () =
    let old = { a with Label="1. [X] read: a;b" }
    let explicit = { b with Label="* [x] blocked"; BlockedBy=["a"]; Owner=Some "worker"; Note=Some "why" }
    let item = Plan("p","T",[old;explicit;{a with Label="- [?] other"};{a with Label="- list"}])
    let block = ItemView.block item false
    Assert.Equal("read: a;b",block.PlanSteps.Head.Label)
    Assert.Equal(PlanStepStatus.Completed,block.PlanSteps.Head.Status)
    Assert.Equal({explicit with Label="blocked"},block.PlanSteps[1])
    Assert.Equal("- [?] other",block.PlanSteps[2].Label)
    Assert.Equal("- list",block.PlanSteps[3].Label)
    let dto = Codec.itemToDto (Plan("p","T",[old]))
    let decoded = Codec.itemFromDto dto
    Assert.Equal(block.PlanSteps.Head,(ItemView.block decoded false).PlanSteps.Head)
    let json = """[{"id":"a","label":"- [x] check","status":"Pending","owner":"me"}]"""
    let modern = Codec.itemFromDto { dto with StepsJson=json }
    let normalized = (ItemView.block modern false).PlanSteps.Head
    Assert.Equal(PlanStepStatus.Pending,normalized.Status)
    Assert.Equal("check",normalized.Label)
    Assert.Equal(Some "me",normalized.Owner)
    Assert.Equal(normalized, PlanStep.normalize normalized)
    let rich = { a with Label="- [x] check"; Owner=Some "me" }
    let mixed = Plan("p","Title",[rich;old])
    let reloaded = mixed |> Codec.itemToDto |> Codec.itemFromDto
    let progress item = replay [ItemUpserted("t","1",item);finish] |> GoalProgress.current
    Assert.Equal(normalized, (ItemView.block mixed false).PlanSteps.Head)
    Assert.Equal<PlanStep list>((ItemView.block mixed false).PlanSteps,(ItemView.block reloaded false).PlanSteps)
    Assert.True((progress mixed).CanContinue)
    Assert.True((progress reloaded).CanContinue)

[<Fact>]
let usageAndErrorsDoNotInventStepsOrDiscloseSecrets () =
    let t = replay [plan [a];TurnFailed("t","1","ResponseEnded")]
    let summary = (TaskBoard.telemetrySummary t None).Value
    Assert.DoesNotContain("步",summary)
    let detail = TurnDiagnostics.redact "ResponseEnded https://host/path?token=private Bearer private"
    Assert.DoesNotContain("private",detail)
    Assert.Contains("ResponseEnded",detail)

[<Fact>]
let partialUsageStaysScopedToItsTurnDuringStreaming () =
    let usage n : TurnUsage =
        {InputTokens=200L; OutputTokens=40L; CachedInputTokens=100L; ContextTokens=50L; ElapsedMs=0L; Iterations=n; Metrics = None }
    let start = [finish; TurnStarted("t","2","again"); ItemUpserted("t","2",Reasoning("r","notes"))]
    let show after =
        let thread = replay (start @ after)
        (TaskBoard.telemetrySummary thread (Some 1000)).Value
    Assert.Contains("1 项轨迹",show [])
    Assert.DoesNotContain("步",show [])
    let text = show [TurnUsageUpdated("t","2",usage 1);TurnUsageUpdated("t","2",usage 3)]
    for part in ["共 2 轮";"模型调用 3 次";"本轮 240 tok";"本轮缓存命中 50.0%";"当前上下文 5%"] do
        Assert.Contains(part,text)
    Assert.DoesNotContain("累计",text)

[<Fact>]
let pelicanActivityFollowsObservedWorkAcrossReconnect () =
    let service = ItemUpserted("t","1",CommandExecution("s","[后台] dev",CommandStatus.Running,""))
    let cmd = ItemUpserted("t","1",CommandExecution("c","check",CommandStatus.Running,""))
    let retry = ItemUpserted("t","1",ModelAttempt("1:stream:1:1","Retry","{}",CommandStatus.Running,""))
    let ask = ItemUpserted("t","1",Approval("q","q","RunCommand","ok",ApprovalStatus.Pending))
    let board = plan [for n in 1..6 -> {a with Id=string n; Status=PlanStepStatus.InProgress}]
    let state items =
        let restored = Codec.hostStateFromDto (Codec.hostStateToDto (Reducer.replay (seed @ [board] @ items)))
        TurnActivity.current restored.Sessions.Head.Turns.Head
    Assert.Equal("执行中", state [])
    Assert.Equal("后台服务运行中", state [service])
    Assert.Equal("正在执行命令", state [service;cmd])
    Assert.Equal("等待重试", state [service;retry])
    Assert.Equal("等待审批", state [service;retry;ask])
    Assert.Equal("已结束", state [service;finish])
    Assert.Contains("HTTP 发送 未知", TaskBoard.telemetryDetails (replay [retry]))

[<Fact>]
let finishedDevelopmentDoesNotSettleReview () =
    let donePlan = plan [ { a with Status = PlanStepStatus.Completed } ]
    let evidence state = ItemUpserted("t","1",ToolCall("1:evidence","janus.checks","Evidence",state,CommandStatus.Completed,""))
    Assert.Equal(Some "开发已完成，本轮仍在执行或补验",GoalProgress.deliveryStatus (replay [donePlan]))
    Assert.Equal(None,GoalProgress.deliveryStatus (replay [donePlan;finish]))
    for state,label in ["review","仍有待核对项";"verified","已声明检查通过";"undeclared","未声明检查";"previous","当前未复测"] do
        let thread = replay [donePlan;evidence state;finish]
        Assert.Contains(label,TaskBoard.telemetryDetails thread)
        Assert.Contains(label,GoalProgress.deliveryStatus thread |> Option.get)
