module Janus.App.Tests.ChangeReviewTests

open Xunit
open Janus.Ahp
open Janus.App

let private row id path patch status = ItemUpserted("t","a",FileChange(id,path,patch,status))
let private applied id path patch = row id path patch FileChangeStatus.Applied
let private replay root events =
    Reducer.replay ([SessionCreated("t","example",root,"coding");TurnStarted("t","a","edit")] @ events @ [TurnCompleted("t","a")])

[<Fact>]
let parentIncludesOnlyRetainedChildWorkAndKeepsItsOwnTurnMetrics () =
    let usage input : TurnUsage =
        { InputTokens=input; OutputTokens=40L; CachedInputTokens=100L; ContextTokens=50L
          ElapsedMs=1000L; Iterations=2; Metrics=None }
    let child id parentTurn =
        let parent = { ParentSessionId="t"; ParentTurnId=parentTurn; Role="worker"; TaskId=None }
        [ SubagentSessionCreated(id,"UI","/ws","coding",parent)
          TurnStarted(id,"c","work")
          ItemUpserted(id,"c",FileChange("edit","a.txt","+two\n+three",Applied))
          ItemUpserted(id,"c",FileChange("new","ui.fs","+code",Applied))
          TurnUsageUpdated(id,"c",usage 300L)
          TurnCompleted(id,"c") ]
    let snapshot = replay "/ws" ([applied "ok" "a.txt" "+one";TurnUsageUpdated("t","a",usage 200L)] @ child "ui" "a" @ child "orphan" "removed")
    let parent = snapshot.Sessions.Head
    let rows = Inspector.files snapshot parent.Id
    Assert.Equal(3, rows.Length)
    Assert.Equal(2, Inspector.distinctFileCount snapshot parent.Id)
    Assert.Equal(4, (Inspector.diffTotals rows).Added)
    Assert.Equal(2, (Inspector.files snapshot "ui").Length)
    Assert.Contains("本轮 240 tok", (TaskBoard.telemetrySummary parent None).Value)
    Assert.Contains("580 tok", TaskBoard.telemetryWithSubagents snapshot parent)
    let rollback = Reducer.apply snapshot (SessionRolledBack("t",1))
    Assert.Empty(Inspector.files rollback "t")
    Assert.DoesNotContain("580 tok",TaskBoard.telemetryWithSubagents rollback rollback.Sessions.Head)

[<Fact>]
let declinedAttemptsRemainInTraceAndCannotOverwriteSuccessfulEdits () =
    let rejected = row "d" "a.txt" "+x\n+y" FileChangeStatus.Declined
    let proposed = row "d" "a.txt" "+x\n+y" FileChangeStatus.Proposed
    for events in [[proposed];[proposed;rejected;rejected]] do
        let snap = replay "/ws" events
        Assert.Empty(Inspector.files snap "t")
        let thread = snap.Sessions.Head
        let blocks = (Conversation.section thread thread.Turns.Head).Blocks.Tail
        Assert.DoesNotContain("修改了",ConversationTimeline.beatSummary blocks)
    let ok = applied "ok" "a.txt" "+one"
    let snap = replay "/ws" [ok;ok;proposed;rejected;applied "two" "other" "+two"]
    let rows = Inspector.files snap "t"
    Assert.Equal(2,rows.Length)
    Assert.Equal(2,(Inspector.diffTotals rows).Added)
    Assert.Equal("+one",rows.Head.Patch)
    let restored = Codec.hostStateFromDto (Codec.hostStateToDto snap)
    Assert.Equal<Inspector.FileRow list>(rows, Inspector.files restored "t")
    let forked = Reducer.reduce restored (SessionForked("copy","t","a")) |> Result.defaultWith (failwithf "%A")
    Assert.Equal(2,(Inspector.files forked "copy").Length)
    let rolled = Reducer.reduce forked (SessionRolledBack("t",1)) |> Result.defaultWith (failwithf "%A")
    Assert.Empty(Inspector.files rolled "t")
    Assert.Equal(2,(Inspector.files rolled "copy").Length)

[<Fact>]
let pathIdentityUsesWorkspaceAndDismissalUsesOrderedContent () =
    let files root events = Inspector.files (replay root events) "t"
    let events = [applied "f" "src/A.fs" "+abc";applied "g" @"src\.\a.fs" "+xyz"]
    let win = files @"C:\work" events
    Assert.Equal(1,win.Length)
    Assert.Equal("+xyz",win.Head.Patch)
    let unix = files "/project" [applied "a" "A" "+abc";applied "b" "a" "+xyz"]
    Assert.Equal(2,unix.Length)
    let switched =
        Reducer.replay [SessionCreated("t","example","/first","coding");TurnStarted("t","a","edit")
                        applied "f" "a" "+first";TurnCompleted("t","a");SessionWorkspaceSet("t","/second")
                        TurnStarted("t","b","edit");ItemUpserted("t","b",FileChange("g","a","+second",Applied))]
    Assert.Equal(2,Inspector.distinctFileCount switched "t")
    let before = (Inspector.changesetStrip unix None).Value
    Assert.True((Inspector.changesetStrip (List.rev unix) (Some before.Fingerprint)).IsNone)
    let after = { unix.Head with Patch="+xyz" } :: unix.Tail
    Assert.True((Inspector.changesetStrip after (Some before.Fingerprint)).IsSome)
    Assert.True((Inspector.changesetStrip unix None).IsSome)

[<Fact>]
let dismissalsAreIsolatedAndExpireOnRollbackEvenIfTheSameEditIsReapplied () =
    let events = [applied "f" "a" "+first"]
    let snapshot = replay "/project" events
    let forked = Reducer.apply snapshot (SessionForked("other","t","a"))
    let fingerprint id = (Inspector.changesetStrip (Inspector.files forked id) None).Value.Fingerprint
    let dismissed = Map.ofList ["t",fingerprint "t"; "other",fingerprint "other"]
    Assert.True(Inspector.retainDismissals forked dismissed = dismissed)
    let rollback = Reducer.apply forked (SessionRolledBack("t",1))
    let left = Inspector.retainDismissals rollback dismissed
    Assert.True(left.ContainsKey "other")
    Assert.False(left.ContainsKey "t")
    let edited = Reducer.apply rollback (TurnStarted("t","a","edit"))
    let again = Reducer.apply edited events.Head
    Assert.True((Inspector.changesetStrip (Inspector.files again "t") (left.TryFind "t")).IsSome)

[<Fact>]
let incompleteScanAndMissingStartHaveDifferentRecoveryAdvice () =
    let advice = Inspector.workspaceReviewIssue
    let budget = advice Janus.Host.WorkspaceReviewIssue.CurrentScanLimit
    let offline = advice Janus.Host.WorkspaceReviewIssue.CurrentScanIncomplete
    let missing = advice Janus.Host.WorkspaceReviewIssue.SnapshotMissing
    let active = advice Janus.Host.WorkspaceReviewIssue.BackgroundCommand
    Assert.Contains("后台命令", active)
    Assert.Contains("重新核对", active)
    Assert.Contains("预算", budget)
    Assert.Contains("重新核对", offline)
    Assert.DoesNotContain("缺少", offline)
    Assert.Contains("起点", missing)
    Assert.NotEqual(missing, budget)
    Assert.Contains("无法确认", advice Janus.Host.WorkspaceReviewIssue.None)
