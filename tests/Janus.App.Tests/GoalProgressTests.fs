module Janus.App.Tests.GoalProgressTests

open Xunit
open Janus.Ahp
open Janus.App

let private seed = [ ThreadCreated("t","test","ws","coding"); TurnStarted("t","1","reader + search") ]
let private a = PlanStep.create "a" "reader" PlanStepStatus.Pending
let private b = PlanStep.create "b" "search" PlanStepStatus.Blocked
let private plan steps = ItemUpserted("t","1",Plan("p","Title",steps))
let private finish = TurnCompleted("t","1")
let private replay events = (Reducer.replay (seed @ events)).Threads.Head

[<Fact>]
let replacingBoardCannotCloseOriginalScopeButFullDeliveryAndNewInputCan () =
    let partial = [plan [a;b];plan [{a with Status=PlanStepStatus.Completed}];finish]
    let thread = replay partial
    Assert.True((GoalProgress.current thread).NeedsReview)
    Assert.True((Conversation.section thread thread.Turns.Head).CanContinue)
    let restored = Codec.sessionFromDto (Codec.sessionToDto (Reducer.replay (seed @ partial)))
    Assert.True((GoalProgress.current restored.Threads.Head).NeedsReview)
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
        {InputTokens=200L; OutputTokens=40L; CachedInputTokens=100L; ContextTokens=50L; ElapsedMs=0L; Iterations=n}
    let start = [finish; TurnStarted("t","2","again"); ItemUpserted("t","2",Reasoning("r","notes"))]
    let show after =
        let thread = replay (start @ after)
        (TaskBoard.telemetrySummary thread (Some 1000)).Value
    Assert.Contains("1 项轨迹",show [])
    Assert.DoesNotContain("步",show [])
    let text = show [TurnUsageUpdated("t","2",usage 1);TurnUsageUpdated("t","2",usage 3)]
    for part in ["共 2 轮";"本轮 3 步";"本轮 240 tok";"本轮缓存命中 50%";"当前上下文 5%"] do
        Assert.Contains(part,text)
    Assert.DoesNotContain("累计",text)
