module Janus.App.Tests.PhaseTwoThreeTests

open System
open Avalonia.Automation
open Avalonia.Controls
open Avalonia.FuncUI.VirtualDom
open Avalonia.Input
open Avalonia.Interactivity
open Avalonia.LogicalTree
open Avalonia.Threading
open Xunit
open Janus.Runtime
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

let private makeSession id title workspace turns =
    { Id = id
      Title = title
      Workspace = workspace
      Mode = "coding"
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
      QueuedText = []
      Inputs = []
      McpBindings = []
      ForgottenKinds = [] }

[<Fact>]
let conversationTimelinePreservesStrictChronologicalInterleaving () =
    let items =
        [ UserMessage("u1", "检查并修复测试")
          Reasoning("r1", "先查看项目结构")
          CommandExecution("c1", "dotnet test", CommandStatus.Completed, "ok")
          AgentMessage("a1", "已确认结构，接下来修改文件。")
          FileChange("f1", "src/App.fs", "@@ -1 +1 @@\n-old\n+new1\n+new2", FileChangeStatus.Applied)
          CommandExecution("c2", "dotnet build", CommandStatus.Completed, "0 errors")
          AgentMessage("a2", "全部完成。") ]
    let blocks = items |> List.map (fun item -> ItemView.block item false)
    let segments = ConversationTimeline.segment "turn-1" blocks

    Assert.Equal(5, segments.Length)
    match segments with
    | [ ConversationTimeline.NarrativeAnchor u
        ConversationTimeline.ActivityBeat beat1
        ConversationTimeline.NarrativeAnchor a1
        ConversationTimeline.ActivityBeat beat2
        ConversationTimeline.NarrativeAnchor a2 ] ->
        Assert.Equal("u1", u.Surface.Id)
        Assert.Equal<string list>([ "r1"; "c1" ], beat1.Blocks |> List.map (fun b -> b.Surface.Id))
        Assert.False(beat1.Running)
        Assert.Contains("2 项轨迹", beat1.Summary)
        Assert.Equal("a1", a1.Surface.Id)
        Assert.Equal<string list>([ "f1"; "c2" ], beat2.Blocks |> List.map (fun b -> b.Surface.Id))
        Assert.Equal(2, beat2.FileStats.Added)
        Assert.Equal(1, beat2.FileStats.Removed)
        Assert.Contains("2 项轨迹", beat2.Summary)
        Assert.Equal("a2", a2.Surface.Id)
    | other -> failwithf "Unexpected chronological segmentation: %A" other

[<Fact>]
let conversationTimelineBuildsSemanticSummariesAndSeparatesPendingApprovals () =
    let singleSummary item actionable =
        let segs = ConversationTimeline.segment "t1" [ ItemView.block item actionable ]
        match segs with
        | [ ConversationTimeline.ActivityBeat beat ] -> beat.Summary
        | other -> failwithf "Expected single beat, got %A" other

    Assert.Equal("已完成分析", singleSummary (Reasoning("r1", "think")) false)
    Assert.Equal("运行了命令 · dotnet test", singleSummary (CommandExecution("c1", "dotnet test", CommandStatus.Completed, "")) false)
    Assert.Equal("修改了 src/App.fs", singleSummary (FileChange("f1", "src/App.fs", "+a\n-b", FileChangeStatus.Applied)) false)
    Assert.Equal("已加载 Skill · code-scan", singleSummary (ToolCall("t1", "customizations", "LoadSkill", """{"id":"code-scan"}""", CommandStatus.Completed, "")) false)
    Assert.Equal("已委派子任务 · verifier", singleSummary (ToolCall("t2", "subagent", "Delegate", """{"role":"verifier"}""", CommandStatus.Completed, "")) false)
    Assert.Equal("已压缩上下文", singleSummary (Compaction("cmp1", "summary", "turn-0")) false)

    // Pending actionable approval stays out of inline segments (anchored above composer), while resolved stays in beat.
    let mixed =
        [ ItemView.block (Approval("ap-pending", "ap-1", "RunCommand", "rm -rf tmp", ApprovalStatus.Pending)) true
          ItemView.block (Approval("ap-done", "ap-2", "WriteFile", "README.md", ApprovalStatus.AutoApproved)) false ]
    let segments = ConversationTimeline.segment "turn-ap" mixed
    match segments with
    | [ ConversationTimeline.ActivityBeat beat ] ->
        Assert.Equal<string list>([ "ap-done" ], beat.Blocks |> List.map (fun b -> b.Surface.Id))
        Assert.Contains("已自动批准", beat.Summary)
    | other -> failwithf "Expected only resolved approval in beat, got %A" other

[<Fact>]
let traceViewFiltersAllSevenCategoriesFromAuthoritativeAhpTurns () =
    let turn =
        { Id = "turn-1"
          Status = Completed
          Error = None
          Origin = None
          Usage = None
          Items =
            [ UserMessage("u1", "hi")
              Reasoning("r1", "plan")
              CommandExecution("c1", "git status", CommandStatus.Completed, "clean")
              FileChange("f1", "README.md", "+line", FileChangeStatus.Applied)
              ToolCall("t1", "github", "list_issues", "{}", CommandStatus.Completed, "[]")
              ToolCall("t2", "customizations", "ReadMemory", "{}", CommandStatus.Completed, "note")
              Approval("ap1", "ap-1", "WriteFile", "README.md", ApprovalStatus.AcceptedForSession)
              Compaction("cmp1", "compacted", "turn-0")
              AgentMessage("a1", "done") ] }
    let thread = makeSession "th-1" "Trace" "." [ turn ]

    Assert.Equal(7, Inspector.traceCount thread)
    Assert.Equal(7, TraceView.filterCount thread AllTrace)
    Assert.Equal(2, TraceView.filterCount thread ReasoningTrace)
    Assert.Equal(1, TraceView.filterCount thread CommandTrace)
    Assert.Equal(1, TraceView.filterCount thread FileTrace)
    Assert.Equal(2, TraceView.filterCount thread ToolTrace)
    Assert.Equal(1, TraceView.filterCount thread ApprovalTrace)
    Assert.Equal(1, TraceView.filterCount thread CustomizationTrace)

[<Fact>]
let phaseTwoDefaultsUseSingleLineRailFourTabWorkbenchAndBacktickTerminal () =
    Assert.True(Set.isEmpty RailState.defaults.VisibleProperties)
    Assert.Equal<Chrome.WorkspaceTab list>([ Chrome.Changes; Chrome.Files; Chrome.Plan; Chrome.Browser ], Chrome.tools)
    Assert.True(CommandMenu.isToggleBottom Key.J KeyModifiers.Control)
    Assert.True(CommandMenu.isToggleBottom Key.OemTilde KeyModifiers.Control)
    Assert.False(CommandMenu.isToggleBottom Key.OemTilde KeyModifiers.None)

    task {
        use harness = new Harness("janus-phase2-default-tab-", ScriptedTurnEngine())
        let initial, _ = init harness.Host harness.Workspace
        let created, _ = update NewSession initial
        let openedNoChanges, _ = update ToggleWorkspace created
        Assert.True(openedNoChanges.Chrome.WorkspaceOpen)
        Assert.Equal(Chrome.Files, openedNoChanges.Chrome.WorkspaceTab)

        let tid = Option.get created.SelectedSessionId
        let withPrompt =
            { created with
                Composer = { created.Composer with Text = "Add janus-0.1 to README and show git diff." }
                Chrome = { created.Chrome with WorkspaceOpen = false; WorkspaceTabExplicit = false } }
        let afterSend, _ = update Send withPrompt
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" tid harness.Host)
        let afterWrite, _ = update (Approve(tid, pendingId "Write" tid harness.Host, true)) afterSend
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" tid harness.Host)
        let afterCmd, _ = update (Approve(tid, pendingId "RunCommand" tid harness.Host, true)) afterWrite
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (harness.Host.FindActiveTurn tid))
        let synced, _ = update Snapshot afterCmd
        let openedWithChanges, _ = update ToggleWorkspace synced
        Assert.True(openedWithChanges.Chrome.WorkspaceOpen)
        Assert.Equal(Chrome.Changes, openedWithChanges.Chrome.WorkspaceTab)
    }

[<Fact>]
let dialogRemovesJanusPrefixExpandsBeatsToTraceAndKeepsApprovalAnchored () =
    task {
        use harness = new Harness("janus-phase3-ui-", ScriptedTurnEngine())
        let palette = Theme.palette Theme.Dark
        onUiThread (fun () ->
            // 1. AgentMessage no longer renders a "Janus" prefix header in the conversation canvas.
            let agentBlock = ItemView.block (AgentMessage("a1", "直接渲染正文内容")) false
            let agentView = ItemView.viewStyled palette false ignore ignore agentBlock ignore ignore ignore
            let agentRoot = VirtualDom.create agentView
            let texts =
                descendantsOfType<TextBlock> agentRoot
                |> List.collect (fun tb ->
                    let direct = Option.ofObj tb.Text |> Option.toList
                    let inlineTexts =
                        match Option.ofObj tb.Inlines with
                        | Some inlines ->
                            inlines
                            |> Seq.choose (function
                                | :? Avalonia.Controls.Documents.Run as r -> Option.ofObj r.Text
                                | _ -> None)
                            |> Seq.toList
                        | None -> []
                    direct @ inlineTexts)
            Assert.DoesNotContain("Janus", texts)
            Assert.Contains(texts, fun t -> t.Contains("直接渲染正文内容"))

            // 2. Pending approval stays anchored above composer in both Dialog and Trace views,
            //    and expanding an ActivityBeat offers "在轨迹中查看" jumping to Chrome.Trace.
            let baseModel, _ = init harness.Host harness.Workspace
            let activeTurn =
                { Id = "turn-1"
                  Status = InProgress
                  Error = None
                  Origin = None
                  Usage = None
                  Items =
                    [ UserMessage("u1", "开始检查")
                      CommandExecution("c1", "dotnet test", CommandStatus.Completed, "all passed")
                      AgentMessage("a1", "测试通过，等待你的确认。")
                      Approval("ap1", "ap-1", "WriteFile", "Write README.md", ApprovalStatus.Pending) ] }
            let thread = makeSession "th-1" "Phase3" harness.Workspace [ activeTurn ]
            let beatId = "turn-1:beat:0:c1"
            let expandedModel =
                { baseModel with
                    Timeline = { baseModel.Timeline with ExpandedBeats = Set.singleton beatId } }

            let messages = ResizeArray<Msg>()
            let dialogView = ConversationView.conversation expandedModel palette messages.Add (Some thread)
            let dialogRoot = VirtualDom.create dialogView
            let traceLink =
                descendantsOfType<Button> dialogRoot
                |> List.find (fun b -> AutomationProperties.GetName(b) = "在轨迹中查看")
            traceLink.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            Assert.Equal<Msg list>([ SelectCenterView Chrome.Trace ], List.ofSeq messages)

            let interrupted = { activeTurn with Status = Aborted; Error = Some "leftover" }
            let old = { thread with Turns = [ interrupted ] }
            Assert.Empty(Conversation.pending old)
            let approval = (Conversation.section old interrupted).Blocks |> List.last
            Assert.Equal("已失效", ItemView.statusText approval.Surface.Status)
            let trace = TraceView.entries old ApprovalTrace |> Array.exactlyOne
            Assert.False(trace.Actionable)
            Assert.True(ItemView.approvalExpired trace.Item trace.Actionable)
            let image = { interrupted with Origin = Some { TurnOrigin.empty with Intent = "images" } }
            let imageSession = { old with Turns = [image] }
            Assert.False((Conversation.section imageSession image).CanRetry))
    }

[<Fact>]
let approvalMountedInBothProjectionsResolvesExactIdAndDisappears () =
    task {
        for trace in [ false; true ] do
            use harness = new Harness("janus-mounted-approval-", ScriptedTurnEngine())
            let model = fst (update NewSession (fst (init harness.Host harness.Workspace)))
            let id = model.SelectedSessionId.Value
            let model = if trace then fst (update (SelectCenterView Chrome.Trace) model) else model
            Assert.True(harness.Host.TryStartTurn(id, "edit readme") |> fst)
            do! waitFor (TimeSpan.FromSeconds 10.) (fun () -> hasPending "Write" id harness.Host)
            let approval = pendingId "Write" id harness.Host
            let other = IO.Directory.CreateDirectory(IO.Path.Combine(harness.Root, "other")).FullName
            let busy = fst (update (ApplyWorkspaceFolder other) model)
            Assert.Equal(model.Workspace, busy.Workspace)
            Assert.Equal(model.Workspace, (requireSession id harness.Host).Workspace)
            let buttons model dispatch =
                let root = VirtualDom.create (view model dispatch)
                descendantsOfType<Button> root
                |> List.filter (fun b -> b.IsVisible && AutomationProperties.GetName(b) = "允许一次 · " + approval)
            let msg =
                onUiThread (fun () ->
                    let messages = ResizeArray<Msg>()
                    let button = Assert.Single(buttons model messages.Add)
                    Assert.True(button.IsEnabled)
                    button.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
                    Assert.Single messages)
            Assert.Equal(Approve(id, approval, true), msg)
            let after = fst (update msg model)
            do! waitFor (TimeSpan.FromSeconds 5.) (fun () -> not (hasPending "Write" id harness.Host))
            onUiThread (fun () -> Assert.Empty(buttons after ignore))
            harness.Host.Interrupt(id) |> ignore
    }

[<Fact>]
let collapsedActivityCountsAllPhasesAndSeparatesMissingEvidenceFromFailures () =
    let blocks =
        [ CommandExecution("a","build", CommandStatus.Failed,"error")
          ToolCall("v:check","janus.checks","Verification","""{"Failed":[],"Complete":false}""",CommandStatus.Failed,"")
          FileChange("f","README.md","+run",FileChangeStatus.Applied)
          CommandExecution("b","build", CommandStatus.Failed,"error")
          ToolCall("w:check","janus.checks","Verification","""{"Failed":["bell"],"Complete":true}""",CommandStatus.Failed,"")
          ToolCall("x:inspection","janus.checks","InspectionSkipped","NoRoute",CommandStatus.Completed,"")
          ToolCall("t:review","janus.checks","ReviewNeeded","",CommandStatus.Failed,"") ]
        |> List.map (fun item -> ItemView.block item false)
    let status index = blocks[index].Surface |> TurnActivity.displayStatus |> ItemView.statusText
    Assert.Equal("未核实",status 1)
    Assert.Equal("失败",status 4)
    Assert.Equal("未核实",status 5)
    Assert.Equal("核验汇总",status 6)
    match ConversationTimeline.segment "short" blocks[4..] with
    | [ ConversationTimeline.ActivityBeat beat ] ->
        Assert.Contains("1 项失败 · 1 项未核实",ConversationTimeline.beatHeadline beat)
    | _ -> failwith "Expected a single activity beat"
    let phases = ConversationTimeline.phases blocks
    let headline = ConversationTimeline.phaseHeadline phases
    Assert.Contains("3 项失败",headline)
    Assert.Contains("2 项未核实",headline)
    Assert.Contains("3 个阶段",headline)
    Assert.Contains("7 项轨迹",headline)
    Assert.Contains("2 项失败",(List.last phases).Label)

[<Fact>]
let longRunsGroupByVisibleEditsWithoutLosingOrderOrLeakingThoughts () =
    let input =
        [ Reasoning("r", "private")
          FileChange("f", "p.svg", "contents", FileChangeStatus.Applied)
          ToolCall("v", "janus.tools", "RenderSvg", "{}", CommandStatus.Completed, "ok")
          FileChange("h", ".inspect.py", "script", FileChangeStatus.Applied)
          CommandExecution("c", "python", CommandStatus.Failed, "error")
          FileChange("f2", "p.svg", "v2", FileChangeStatus.Applied) ]
        |> List.map (fun item -> ItemView.block item false)
    let phases = ConversationTimeline.phases input
    Assert.Equal<ItemView.Block list>(input, phases |> List.collect _.Blocks)
    Assert.Equal(4, phases.Length)
    let labels = phases |> List.map _.Label |> String.concat " "
    for label in [ "写入"; "渲染成功"; "失败"; "调整" ] do Assert.Contains(label, labels)
    Assert.DoesNotContain("private",labels)
    Assert.DoesNotContain("script",labels)

[<Fact>]
let localArtifactLinksStayRelativeAndDecodeOnlyOnce () =
    Assert.Equal(Some "图/p 1.svg", MarkdownView.tryWorkspaceLink "./图/p%201.svg")
    for path in [ "../out"; "%2e%2e/out"; @"C:\secret"; "//share/file"; "/root"; "file:///a"; "x:stream"; "a/%00"; @"..\out"; "a?" ] do
        Assert.True((MarkdownView.tryWorkspaceLink path).IsNone, path)
