module Janus.App.Tests.PhaseFourTests

open System
open Avalonia.Automation
open Avalonia.Controls
open Avalonia.FuncUI.VirtualDom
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
let primaryActionStateMachineCoversIdleRunningEmptyAndRunningWithInput () =
    let idle = makeSession "t1" "Idle" "." []
    let runningTurn =
        { Id = "turn-1"; Status = InProgress; Error = None; Usage = None; Origin = None; Items = [ UserMessage("u1", "go") ] }
    let running = makeSession "t2" "Running" "." [ runningTurn ]

    Assert.Equal(ComposerBar.DisabledSend, ComposerBar.primaryAction None "hello")
    Assert.Equal(ComposerBar.DisabledSend, ComposerBar.primaryAction (Some idle) "")
    Assert.Equal(ComposerBar.DisabledSend, ComposerBar.primaryAction (Some idle) "   ")
    Assert.Equal(ComposerBar.SendPrompt, ComposerBar.primaryAction (Some idle) "fix tests")
    Assert.Equal(ComposerBar.StopActiveTurn, ComposerBar.primaryAction (Some running) "")
    Assert.Equal(ComposerBar.StopActiveTurn, ComposerBar.primaryAction (Some running) "  ")
    Assert.Equal(ComposerBar.SteerPrompt, ComposerBar.primaryAction (Some running) "also update docs")

[<Fact>]
let changesetStripShowsCountsDismissesByFingerprintAndReappearsOnNewChange () =
    Assert.True((Inspector.changesetStrip [] None).IsNone)

    let firstFiles : Inspector.FileRow list =
        [ { SessionId = "t"; TurnId = "turn-1"; Path = "src/A.fs"; Status = "Applied"; Patch = "@@ -1 +1 @@\n-old\n+new1\n+new2" }
          { SessionId = "t"; TurnId = "turn-1"; Path = "src/B.fs"; Status = "Applied"; Patch = "@@ -1 +1 @@\n+added" } ]
    let strip = Inspector.changesetStrip firstFiles None |> Option.get
    Assert.Equal(2, strip.FileCount)
    Assert.Equal(3, strip.Stats.Added)
    Assert.Equal(1, strip.Stats.Removed)

    // Dismissing with current fingerprint hides the strip.
    Assert.True((Inspector.changesetStrip firstFiles (Some strip.Fingerprint)).IsNone)

    // A new FileChange invalidates the dismissed fingerprint and automatically shows the strip again.
    let updatedFiles =
        firstFiles
        @ [ { SessionId = "t"; TurnId = "turn-2"; Path = "src/C.fs"; Status = "Applied"; Patch = "+more" } ]
    let reappeared = Inspector.changesetStrip updatedFiles (Some strip.Fingerprint)
    Assert.True(reappeared.IsSome)
    Assert.Equal(3, reappeared.Value.FileCount)
    Assert.Equal(4, reappeared.Value.Stats.Added)

[<Fact>]
let unifiedModelSelectorCombinesModelThinkingFastAndRemovesStaticContextBox () =
    task {
        use harness = new Harness("janus-phase4-model-", ScriptedTurnEngine())
        let baseModel, _ = init harness.Host harness.Workspace
        let caps =
            ModelCapabilities(
                [| "low"; "medium"; "high" |],
                "medium",
                ThinkingWireKind.ReasoningEffort,
                false,
                1_000_000,
                32_000,
                [| ContextWindowOption(1_000_000, "1M", "固定上下文") |],
                true,
                FastWireKind.None,
                null,
                "优先速度")
        let desc = ModelDescriptor("demo/pro", "Demo Pro", "demo", caps, IsDefault = true)
        let thread =
            { makeSession "t1" "Model" harness.Workspace [] with
                Model = Some "demo/pro"
                ThinkingLevel = Some "high"
                FastMode = Some true }
        let label, detail = ComposerBar.unifiedModelLabel thread [ desc ] [ "demo/pro" ]
        Assert.Equal("Demo Pro · High · Fast", label)
        Assert.Equal("demo/pro", detail)
        Assert.False(label.Contains("模型 ·"))

        let model =
            { baseModel with
                Catalog =
                    { baseModel.Catalog with
                        ModelCatalog = [ "demo/pro" ]
                        ModelDescriptors = [ desc ] } }
        let palette = Theme.palette Theme.Dark
        onUiThread (fun () ->
            let quick, workMode, approval, modelPicker =
                ComposerSelectors.pickers model palette ignore (Some thread)
            Assert.Single(quick) |> ignore
            Assert.Single(workMode) |> ignore
            Assert.Single(approval) |> ignore
            let modelBtnView = Assert.Single(modelPicker)
            let btn = Assert.IsType<Button>(VirtualDom.create modelBtnView)
            Assert.Equal("选择模型：Demo Pro · High · Fast", AutomationProperties.GetName(btn))
            Assert.Contains("btn-ghost", btn.Classes)
            let flyout = Assert.IsType<MenuFlyout>(btn.Flyout)
            let headers =
                flyout.Items
                |> Seq.choose (function :? MenuItem as item -> Option.ofObj (string item.Header) | _ -> None)
                |> Seq.toList
            Assert.Contains(headers, fun h -> h.StartsWith("思考级别"))
            Assert.Contains(headers, fun h -> h.StartsWith("✓ Fast 模式"))
            Assert.Contains("管理提供商…", headers)
            // Single fixed context option must NOT add a submenu or static badge inside the picker.
            Assert.DoesNotContain(headers, fun h -> h.StartsWith("上下文窗口")))
    }

[<Fact>]
let aboutShowsTheConnectedHostAndCopiesItsBuildWithoutGuessingForLegacyHosts () =
    task {
        use harness = new Harness("janus-about-", ScriptedTurnEngine())
        let model, _ = init harness.Host harness.Workspace
        let state = SettingsViewAdapter.state model
        let client = Janus.Host.JanusBuildInfo.Current
        Assert.Equal<JanusBuild option>(Some client, state.HostBuild)
        let other =
            { client with Version = "0.8.1-preview.2"; Branch = "other"
                          Commit = "abc1234567890abcdef1234567890abcdef12345" }
        onUiThread (fun () ->
            let messages = ResizeArray<Msg>()
            let render hostBuild =
                SettingsPage.view { state with HostBuild = hostBuild } (Theme.palette Theme.Dark)
                    (SettingsViewAdapter.dispatchAction messages.Add) (fun _ -> true)
                |> VirtualDom.create
            let texts root = descendantsOfType<TextBlock> root |> List.choose (fun tb -> Option.ofObj tb.Text) |> String.concat "\n"
            let click name root =
                let button = descendantsOfType<Button> root |> List.find (fun b -> AutomationProperties.GetName b = name)
                button.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            let mismatch = "客户端与 Host 的构建不同"
            Assert.DoesNotContain(mismatch, render (Some { client with Branch = "" }) |> texts)
            if not (String.IsNullOrWhiteSpace client.Commit) then
                let differentCommit = { client with Commit = client.Commit[..8] + String('0', 31) }
                Assert.Contains(mismatch, render (Some differentCommit) |> texts)
            let remote = render (Some other)
            Assert.Contains("关于 Janus", texts remote)
            Assert.Contains(mismatch, texts remote)
            Assert.Contains(other.Version, texts remote)
            click "复制 Host 完整提交号" remote
            click "复制诊断信息" remote
            Assert.Equal<Msg>(CopyText other.Commit, messages[0])
            match messages[1] with
            | CopyText details ->
                Assert.Contains("当前客户端：Janus " + client.Version, details)
                Assert.Contains("已连接 Host：Janus " + other.Version, details)
                Assert.Contains(other.Commit, details)
                Assert.DoesNotContain(harness.Workspace, details)
            | _ -> failwith "Expected build diagnostics."
            let legacy = render None
            Assert.DoesNotContain(mismatch, texts legacy)
            click "复制诊断信息" legacy
            match messages[2] with
            | CopyText details -> Assert.EndsWith("已连接 Host：未知", details)
            | _ -> failwith "Expected build diagnostics.")
    }

[<Fact>]
let historyCopiesTheSelectedTurnsCommitAndShowsTheLatestBuildInTheRail () =
    task {
        use harness = new Harness("janus-build-history-", ScriptedTurnEngine())
        let model, _ = init harness.Host harness.Workspace
        let first =
            { Version = "1.0.0"; Configuration = "Release"; Branch = "stable"; TargetFramework = "net11.0"
              Commit = "1234567890abcdef1234567890abcdef12345678" }
        let latest = { first with Version = "1.1.0"; Branch = ""; Commit = "" }
        let snapshot =
            Reducer.replay [
                SessionCreated("t", "Demo", harness.Workspace, "coding")
                TurnStarted("t", "legacy", "old")
                TurnCompleted("t", "legacy")
                TurnStartedWithIntent("t", "a", "first", "new", Some first)
                TurnCompleted("t", "a")
                TurnStartedWithIntent("t", "b", "second", "new", Some latest)
                TurnCompleted("t", "b") ]
        let thread = snapshot.Sessions.Head
        let palette = Theme.palette Theme.Dark
        onUiThread (fun () ->
            let messages = ResizeArray<Msg>()
            let row = SessionRail.row snapshot None thread
            let rail = SidebarRowsView.renderRailRow model palette messages.Add "" row |> VirtualDom.create
            let tip = string (ToolTip.GetTip rail)
            Assert.Contains("Janus 1.1.0", tip)
            Assert.DoesNotContain(first.Commit, tip)
            let buttons =
                Conversation.sections thread
                |> List.collect (ConversationView.renderTurnSection model palette messages.Add thread
                                 >> VirtualDom.create >> descendantsOfType<Button>)
            let commit = Assert.Single(buttons |> List.filter (fun b -> AutomationProperties.GetName b = "复制 Janus 完整提交号"))
            Assert.Equal("Janus 123456789", string commit.Content)
            Assert.Contains(first.Branch, string (ToolTip.GetTip commit))
            commit.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            Assert.Equal<Msg>(CopyText first.Commit, Assert.Single messages)
            Assert.Contains(buttons, fun b -> string b.Content = "Janus 1.1.0"))
    }

[<Fact>]
let latestArtifactRendersClickableCardAndRespectsPreviousWorkspace () =
    task {
        use harness = new Harness("janus-result-card-", ScriptedTurnEngine())
        let model, _ = init harness.Host harness.Workspace
        let turn : Turn =
            { Id = "result"; Status = TurnStatus.Completed; Usage = None; Error = None; Origin = None
              Items = [ UserMessage("u","draw")
                        FileChange("edit","bird.svg","<svg/>",FileChangeStatus.Applied)
                        AgentMessage("final","[成品](bird.svg)") ] }
        let thread = makeSession "art" "Art" harness.Workspace [ turn ]
        onUiThread (fun () ->
            let messages = ResizeArray<Msg>()
            let render t =
                let owner = { thread with Turns = [t] }
                VirtualDom.create (ConversationView.renderTurnSection model (Theme.palette Theme.Dark) messages.Add owner (Conversation.section owner t))
            let root = render turn
            let buttons = descendantsOfType<Button> root
            let openButton = buttons |> List.find (fun b -> AutomationProperties.GetName b = "打开文件")
            openButton.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            Assert.Contains(OpenArtifact("art",harness.Workspace,"bird.svg"),messages)
            Assert.Single(descendantsOfType<WorkspaceFiles.Thumbnail> root) |> ignore
            let beforeMove = render { turn with Origin = Some { TurnOrigin.empty with Intent = "move"; PreviousWorkspace = Some "other" } }
            Assert.Empty(descendantsOfType<WorkspaceFiles.Thumbnail> beforeMove))
    }

[<Fact>]
let deepSeekPickerOffersSupportedLevelsAndResetsTheCurrentSession () =
    task {
        use harness = new Harness("janus-thinking-", ScriptedTurnEngine())
        let initial, _ = init harness.Host harness.Workspace
        let id = "opencode-go/deepseek-v4.1-flash"
        let caps = ModelCapabilityRegistry.Resolve("opencode-go", "deepseek-v4.1-flash")
        let desc = ModelDescriptor(id, "DeepSeek V4.1 Flash", "opencode-go", caps, IsDefault = true)
        let model =
            { initial with Catalog = { initial.Catalog with ModelCatalog = [ id ]; ModelDescriptors = [ desc ] } }
        let thread = { makeSession "t1" "Model" harness.Workspace [] with ThinkingLevel = Some "high" }
        onUiThread (fun () ->
            let sent = ResizeArray<Msg>()
            let _, _, _, buttons = ComposerSelectors.pickers model (Theme.palette Theme.Dark) sent.Add (Some thread)
            let button = Assert.IsType<Button>(VirtualDom.create (Assert.Single buttons))
            Assert.Equal("选择模型：DeepSeek V4.1 Flash · High", AutomationProperties.GetName button)
            let menu = Assert.IsType<MenuFlyout>(button.Flyout)
            let thinking = Assert.IsType<MenuItem>(menu.Items[0])
            Assert.Equal("思考级别 · High", string thinking.Header)
            let items = thinking.Items |> Seq.cast<MenuItem> |> Seq.toList
            Assert.Equal<string list>([ "跟随模型默认"; "Off"; "Low"; "✓ High"; "Max" ], items |> List.map (fun item -> string item.Header))
            Assert.False(items[3].IsEnabled)
            items[4].RaiseEvent(RoutedEventArgs(MenuItem.ClickEvent))
            items[0].RaiseEvent(RoutedEventArgs(MenuItem.ClickEvent))
            match List.ofSeq sent with
            | [ SetThinkingLevel("t1", "max"); ResetThinkingLevel "t1" ] -> ()
            | _ -> failwith "Unexpected thinking selection")
    }

[<Fact>]
let circularPrimaryCtaSwitchesBetweenSendStopAndSteerAndDispatchesCorrectMsgs () =
    task {
        use harness = new Harness("janus-phase4-cta-", ScriptedTurnEngine())
        let baseModel, _ = init harness.Host harness.Workspace
        let palette = Theme.palette Theme.Dark
        let idleSession = makeSession "t1" "Idle" harness.Workspace []
        let runningSession =
            makeSession "t2" "Running" harness.Workspace
                [ { Id = "turn-1"; Status = InProgress; Error = None; Usage = None; Origin = None; Items = [ UserMessage("u1", "hi") ] } ]

        onUiThread (fun () ->
            let renderCta model thread =
                let messages = ResizeArray<Msg>()
                let view = ComposerView.composer model palette messages.Add (Some thread) []
                let root = VirtualDom.create view
                let cta =
                    descendantsOfType<Button> root
                    |> List.find (fun b -> b.Classes.Contains("btn-cta-circle"))
                cta, messages

            let emptySendBtn, emptyMsgs = renderCta { baseModel with Composer.Text = "" } idleSession
            Assert.Equal("发送", AutomationProperties.GetName(emptySendBtn))
            Assert.False(emptySendBtn.IsEnabled)
            Assert.Empty(emptyMsgs)

            let sendBtn, sendMsgs = renderCta { baseModel with Composer.Text = "hello" } idleSession
            Assert.Equal("发送", AutomationProperties.GetName(sendBtn))
            Assert.True(sendBtn.IsEnabled)
            sendBtn.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            Assert.Equal<Msg list>([ Send ], List.ofSeq sendMsgs)

            let stopBtn, stopMsgs = renderCta { baseModel with Composer.Text = "" } runningSession
            Assert.Equal("停止当前轮次", AutomationProperties.GetName(stopBtn))
            Assert.True(stopBtn.IsEnabled)
            stopBtn.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            Assert.Equal<Msg list>([ StopTurn ], List.ofSeq stopMsgs)

            let steerBtn, steerMsgs = renderCta { baseModel with Composer.Text = "steer now" } runningSession
            let alternate, _ = renderCta { baseModel with Composer.Text = "steer now"; Preferences.EnterToSend = false } runningSession
            Assert.Equal(ComposerBar.steerHint false, string (ToolTip.GetTip alternate))
            Assert.Equal("追加", AutomationProperties.GetName(steerBtn))
            Assert.True(steerBtn.IsEnabled)
            steerBtn.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            Assert.Equal<Msg list>([ Send ], List.ofSeq steerMsgs))
    }

[<Fact>]
let composerRendersChangesetStripAndMicroTelemetryFooter () =
    task {
        use harness = new Harness("janus-phase4-strip-telemetry-", ScriptedTurnEngine())
        let initial, _ = init harness.Host harness.Workspace
        let created, _ = update NewSession initial
        let tid = Option.get created.SelectedSessionId

        // Trigger a FileChange via ScriptedTurnEngine so Snapshot has a real Changeset.
        let withPrompt = { created with Composer.Text = "Add janus-0.1 to README and show git diff." }
        let afterSend, _ = update Send withPrompt
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" tid harness.Host)
        let afterWrite, _ = update (Approve(tid, pendingId "Write" tid harness.Host, true)) afterSend
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" tid harness.Host)
        let afterCmd, _ = update (Approve(tid, pendingId "RunCommand" tid harness.Host, true)) afterWrite
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (harness.Host.FindActiveTurn tid))
        let waiting, countCommand = update Snapshot afterCmd
        let counted = System.Threading.Tasks.TaskCompletionSource<Msg>()
        for run in countCommand do run (fun message -> counted.TrySetResult message |> ignore)
        let! reply = counted.Task.WaitAsync(TimeSpan.FromSeconds 5.)
        let synced, _ = update reply waiting
        let selected = synced.Client.Snapshot.TrySession tid

        // Pure AHP micro-telemetry check (even when Usage is None).
        let activeTurn =
            { Id = "turn-live"
              Status = InProgress
              Error = None
              Origin = None
              Usage = None
              Items =
                [ UserMessage("u1", "run")
                  CommandExecution("c1", "dotnet test", CommandStatus.Completed, "ok")
                  Reasoning("r1", "done") ] }
        let liveSession = makeSession "t-live" "Live" harness.Workspace [ activeTurn ]
        let liveLine = TaskBoardCard.telemetrySummaryWithElapsed liveSession (Some 1_000_000) (Some 12_000L)
        Assert.Equal(Some "共 1 轮 · 2 项轨迹 · 耗时 12 秒 · 1.0M 上下文", liveLine)

        let palette = Theme.palette Theme.Dark
        onUiThread (fun () ->
            let messages = ResizeArray<Msg>()
            let view = ComposerView.composer synced palette messages.Add selected []
            let root = VirtualDom.create view

            Assert.Contains(descendantsOfType<TextBlock> root, fun tb ->
                not (String.IsNullOrEmpty tb.Text) && (nonNull tb.Text).Contains "现存 1 个")
            let viewChangesBtn =
                descendantsOfType<Button> root
                |> List.find (fun b -> AutomationProperties.GetName(b) = "查看变更")
            viewChangesBtn.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            Assert.Contains(SelectWorkspaceTab Chrome.Changes, messages)

            let dismissBtn =
                descendantsOfType<Button> root
                |> List.find (fun b -> AutomationProperties.GetName(b) = "收起变更摘要")
            dismissBtn.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            let dismissedMsg =
                messages
                |> Seq.tryPick (function DismissChangesetStrip(id, fp) -> Some(id, fp) | _ -> None)
            Assert.True(dismissedMsg.IsSome)

            let telemetry =
                descendantsOfType<TextBlock> root
                |> List.tryFind (fun tb -> AutomationProperties.GetName(tb) = "微型遥测栏")
            Assert.True(telemetry.IsSome)
            let bar = telemetry.Value
            bar.Text <- "共 1 轮 · 完成 83 步 · 尝试 85 次 · 耗时 78 分钟 · 已报告 20.5M tok · 当前上下文 61%"
            Assert.Equal(Avalonia.Media.TextWrapping.Wrap, bar.TextWrapping)
            for width in [ 240.; 840. ] do
                bar.Measure(Avalonia.Size(width, Double.PositiveInfinity))
                Assert.InRange(bar.DesiredSize.Width, 1., width)
                Assert.True(bar.DesiredSize.Height > 0.)
            let details = descendantsOfType<Button> root |> List.find (fun b -> AutomationProperties.GetName b = "切换本轮用量详情")
            details.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            Assert.Contains(ToggleTurnActivity ("usage:" + tid), messages)
            let opened, _ = update (OpenArtifact(tid, harness.Workspace, "README.md")) synced
            Assert.Equal(Chrome.Files, opened.Chrome.WorkspaceTab)
            Assert.True(opened.Chrome.WorkspaceOpen && opened.Workbench.FileRequest.IsSome)
            let escaped, _ = update (OpenArtifact(tid, harness.Workspace, "../readme")) synced
            Assert.True(escaped.Workbench.FileRequest.IsNone)

            // Applying DismissChangesetStrip hides the strip on re-render.
            let id, fp = dismissedMsg.Value
            let afterDismiss, _ = update (DismissChangesetStrip(id, fp)) synced
            let dismissedRoot = VirtualDom.create (ComposerView.composer afterDismiss palette ignore selected [])
            Assert.DoesNotContain(
                descendantsOfType<Button> dismissedRoot,
                fun b -> AutomationProperties.GetName(b) = "查看变更"))
    }
