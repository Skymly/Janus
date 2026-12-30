module Janus.App.ConversationView

open System
open Avalonia
open Avalonia.Controls
open Avalonia.Controls.Primitives
open Avalonia.FuncUI.Builder
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Layout
open Avalonia.Media
open Janus.Ahp
open Janus.App.Design.Controls
open Janus.App.ShellModel
open Janus.App.ShellServices

let private dispatchWithFiles onFile (p: Theme.Palette) (expandedItems: Set<string>) sessionId dispatch (block: ItemView.Block) =
    let expanded = Set.contains block.Surface.Id expandedItems
    ItemView.viewStyledWithFiles onFile (fun id -> dispatch (AcceptForTurn(sessionId, id)))
        p
        expanded
        (fun itemId -> dispatch (ToggleActivityItem itemId))
        (fun text -> dispatch (CopyText text))
        block
        (fun id -> dispatch (Approve(sessionId, id, true)))
        (fun id -> dispatch (Approve(sessionId, id, false)))
        (fun id -> dispatch (AcceptForSession(sessionId, id)))
    |> iview

let itemDispatch = dispatchWithFiles None

let modePillSelector (p: Theme.Palette) (currentMode: string) dispatch =
    Border.create [
        Border.background p.SurfaceAlt
        Border.borderBrush p.Line
        Border.borderThickness (Thickness 1.)
        Border.cornerRadius Theme.RadiusMd
        Border.padding 2.
        Border.child (
            Grid.create [
                Grid.columnDefinitions "*,*,*"
                Grid.children (
                    SessionRail.modes
                    |> List.mapi (fun idx m ->
                        let active = String.Equals(currentMode, m.Id, StringComparison.OrdinalIgnoreCase)
                        navRowButton active ("模式 · " + m.Label) [
                            Grid.column idx
                            Button.content m.Label
                            Button.fontSize Theme.typeScaleMicro.Size
                            Button.fontWeight (if active then FontWeight.SemiBold else FontWeight.Normal)
                            Button.horizontalAlignment HorizontalAlignment.Stretch
                            Button.horizontalContentAlignment HorizontalAlignment.Center
                            Button.padding (Thickness(6., 4.))
                            Button.cornerRadius Theme.RadiusSm
                            Button.onClick ((fun _ -> dispatch (ModeChanged m.Id)), SubPatchOptions.OnChangeOf m.Id)
                        ]
                        |> iview)
                )
            ]
        )
    ]

let emptyState (model: Model) (p: Theme.Palette) dispatch (session: Session option) =
    let currentMode = session |> Option.map (fun t -> t.Mode) |> Option.defaultValue model.Preferences.Mode
    let headlineText =
        match session with
        | None -> "从哪里开始工作？"
        | Some _ -> "想在这个工作区完成什么？"
    let hintText =
        match session with
        | None -> "选择工作区和模式，创建第一条对话。"
        | Some _ when model.Preferences.EnterToSend -> "描述要完成的任务，按 Enter 发送，Shift+Enter 换行。"
        | Some _ -> "描述要完成的任务，按 Ctrl+Enter 发送，Enter 换行。"
    let starterPrompts =
        if currentMode = "cowork" then
            [ Icons.folderGlyph, "梳理资料", "梳理工作区资料的主题。"
              Icons.plan, "整理待办", "从现有资料中提取待办事项。"
              Icons.file, "起草摘要", "根据工作区资料起草摘要。" ]
        else
            [ Icons.folderGlyph, "了解项目", "概括项目结构与近期改动。"
              Icons.search, "检查代码", "检查近期改动中的边界情况。"
              Icons.plan, "补充测试", "为核心模块设计并编写测试。" ]
    Border.create [
        Border.horizontalAlignment HorizontalAlignment.Center
        Border.verticalAlignment VerticalAlignment.Center
        Border.margin (Thickness(16., 12., 16., 28.))
        Border.maxWidth 640.
        Border.child (
            StackPanel.create [
                StackPanel.spacing 12.
                StackPanel.horizontalAlignment HorizontalAlignment.Center
                StackPanel.children (
                    [ Border.create [
                          Border.width 44.
                          Border.height 44.
                          Border.cornerRadius Theme.RadiusFull
                          Border.background p.SurfaceRaised
                          Border.borderBrush p.BorderHairline
                          Border.borderThickness (Thickness 1.)
                          Border.horizontalAlignment HorizontalAlignment.Center
                          Border.child (Icons.viewSemanticSized 20. Icons.customizationsGlyph p.TextSecondary)
                      ]
                      |> iview
                      TextBlock.create [
                          TextBlock.text headlineText
                          TextBlock.foreground p.Text
                          TextBlock.fontFamily Theme.display
                          TextBlock.fontSize 26.
                          TextBlock.fontWeight FontWeight.SemiBold
                          TextBlock.horizontalAlignment HorizontalAlignment.Center
                          TextBlock.textAlignment TextAlignment.Center
                          TextBlock.textWrapping TextWrapping.Wrap
                      ]
                      |> iview
                      TextBlock.create [
                          TextBlock.text hintText
                          TextBlock.foreground p.Muted
                          TextBlock.fontSize Theme.typeScaleBody.Size
                          TextBlock.horizontalAlignment HorizontalAlignment.Center
                          TextBlock.textAlignment TextAlignment.Center
                          TextBlock.textWrapping TextWrapping.Wrap
                      ]
                      |> iview ]
                    @ (match session with
                       | None ->
                           [ StackPanel.create [
                                 StackPanel.spacing 10.
                                 StackPanel.horizontalAlignment HorizontalAlignment.Center
                                 StackPanel.maxWidth 280.
                                 StackPanel.children [
                                     Button.create [
                                         Button.content ("工作区 · " + SessionRail.workspaceName model.Workspace model.Preferences.Mode)
                                         Button.classes [ "btn-ghost" ]
                                         Button.fontSize Theme.typeScaleCaption.Size
                                         Button.horizontalAlignment HorizontalAlignment.Center
                                         Control.tip model.Workspace
                                         Button.onClick (fun _ -> pickWorkspaceFolder (ApplyWorkspaceFolder >> dispatch))
                                     ] |> iview
                                     modePillSelector p model.Preferences.Mode dispatch |> iview
                                     primaryButton "新建对话" [
                                         Button.content "新建对话"
                                         Button.horizontalAlignment HorizontalAlignment.Center
                                         Button.padding (Thickness(18., 9.))
                                         Button.onClick (fun _ -> dispatch NewSession)
                                     ]
                                     |> iview
                                 ]
                             ]
                             |> iview ]
                       | Some _ ->
                           [ WrapPanel.create [
                                 WrapPanel.orientation Orientation.Horizontal
                                 WrapPanel.horizontalAlignment HorizontalAlignment.Center
                                 WrapPanel.margin (Thickness(0., 6., 0., 0.))
                                 WrapPanel.itemsAlignment WrapPanelItemsAlignment.Center
                                 WrapPanel.itemSpacing 10.
                                 WrapPanel.lineSpacing 10.
                                 WrapPanel.children (
                                     starterPrompts
                                     |> List.map (fun (glyph, title, prompt) ->
                                         Border.create [
                                             Border.classes [ "starter-card" ]
                                             Border.clipToBounds true
                                             Border.child (
                                                 Button.create [
                                                     Button.width 196.
                                                     Button.height 90.
                                                     Button.cornerRadius Theme.RadiusLg
                                                     Button.horizontalContentAlignment HorizontalAlignment.Stretch
                                                     Button.verticalContentAlignment VerticalAlignment.Top
                                                     Button.content (StackPanel.create [
                                                         StackPanel.spacing 6.
                                                         StackPanel.children [
                                                             StackPanel.create [
                                                                 StackPanel.orientation Orientation.Horizontal
                                                                 StackPanel.spacing 6.
                                                                 StackPanel.verticalAlignment VerticalAlignment.Center
                                                                 StackPanel.children [
                                                                     Icons.viewSemanticSized 14. glyph p.TextSecondary
                                                                     TextBlock.create [
                                                                         TextBlock.text title
                                                                         TextBlock.foreground p.Text
                                                                         TextBlock.fontSize 13.
                                                                         TextBlock.fontWeight FontWeight.SemiBold
                                                                         TextBlock.verticalAlignment VerticalAlignment.Center
                                                                     ]
                                                                 ]
                                                             ]
                                                             TextBlock.create [
                                                                 TextBlock.text prompt
                                                                 TextBlock.foreground p.Muted
                                                                 TextBlock.fontSize Theme.typeScaleCaption.Size
                                                                 TextBlock.lineHeight 18.
                                                                 TextBlock.textWrapping TextWrapping.Wrap
                                                             ]
                                                         ]
                                                     ])
                                                     Button.classes [ "nav-row" ]
                                                     Button.fontSize Theme.typeScaleCaption.Size
                                                     Button.padding (Thickness(14., 12.))
                                                     Button.onClick ((fun _ -> dispatch (ComposerChanged prompt); focus Composer), SubPatchOptions.OnChangeOf prompt)
                                                 ]
                                             )
                                         ]
                                         |> iview)
                                 )
                             ]
                             |> iview ]))
            ]
        )
    ]
    |> iview

let private beatIcon (p: Theme.Palette) (beat: ConversationTimeline.ActivityBeat) : Geometry * IBrush =
    if beat.Running then
        Icons.runningGlyph, (p.RunningDot :> IBrush)
    else
        match beat.Blocks with
        | [ single ] ->
            match single.Surface.Role with
            | CommandLine -> Icons.terminal, (p.Muted :> IBrush)
            | FileEdit -> Icons.changes, (p.Muted :> IBrush)
            | ToolUse -> Icons.modeGlyph, (p.Muted :> IBrush)
            | Thought -> Icons.bolt, (p.Muted :> IBrush)
            | ItemRole.Compact -> Icons.plan, (p.Muted :> IBrush)
            | ApprovalView -> Icons.check, (p.Muted :> IBrush)
            | _ -> Icons.ring, (p.Muted :> IBrush)
        | _ -> Icons.check, (p.Muted :> IBrush)

let renderActivityBeat
    (p: Theme.Palette)
    (model: Model)
    dispatch
    (sessionId: string)
    (turn: Turn)
    (beat: ConversationTimeline.ActivityBeat)
    =
    let isActiveTurn = turn.Status = InProgress
    let expanded = Set.contains beat.Id model.Timeline.ExpandedBeats
    let elapsedMs =
        if isActiveTurn && beat.Running then
            model.Timeline.ActiveTurnStartedUtcMs
            |> Map.tryFind turn.Id
            |> Option.map (fun started -> max 0L (model.RailUi.NowUtcMs - started))
        else
            None
    let phases = if beat.Blocks.Length >= 8 then ConversationTimeline.phases beat.Blocks else []
    let headline =
        match phases, isActiveTurn && beat.Running with
        | [], true -> ConversationTimeline.liveBeatLabel beat elapsedMs
        | [], false -> ConversationTimeline.beatHeadline beat
        | _, true -> ConversationTimeline.phaseHeadline phases + " · " + ConversationTimeline.liveBeatLabel beat elapsedMs
        | _, false -> ConversationTimeline.phaseHeadline phases
    let details () =
        let row = itemDispatch p model.Timeline.ExpandedItems sessionId dispatch
        if phases.IsEmpty then beat.Blocks |> List.map row
        else
            phases |> List.collect (fun phase ->
                let key = beat.Id + ":phase:" + phase.Blocks.Head.Surface.Id
                let shown = model.Timeline.ExpandedBeats.Contains key
                [ yield Button.create [
                      automationName<Button> ("展开或收起 " + phase.Label)
                      Button.classes [ "btn-ghost" ]
                      Button.horizontalAlignment HorizontalAlignment.Left
                      Button.content (StackPanel.create [
                          StackPanel.orientation Orientation.Horizontal
                          StackPanel.spacing Theme.gap
                          StackPanel.children [
                              Icons.viewSized 11. (if shown then Icons.chevronDown else Icons.forward)
                              TextBlock.create [ TextBlock.text (sprintf "%s · %d 项轨迹" phase.Label phase.Blocks.Length) ]
                          ]
                      ])
                      Button.fontSize Theme.typeScaleCaption.Size
                      Button.foreground (if phase.Failed + phase.Unverified > 0 then p.Warning else p.TextSecondary)
                      Button.onClick ((fun _ -> dispatch (ToggleBeat key)), SubPatchOptions.OnChangeOf key)
                  ] |> iview
                  if shown then yield! phase.Blocks |> List.map row ])
    let glyph, glyphBrush = beatIcon p beat
    let chevron = if expanded then Icons.chevronDown else Icons.forward
    let hasFileStats = beat.FileStats.Added > 0 || beat.FileStats.Removed > 0
    StackPanel.create [
        StackPanel.spacing 4.
        StackPanel.children (
            [ Button.create [
                  Button.horizontalAlignment HorizontalAlignment.Left
                  Button.horizontalContentAlignment HorizontalAlignment.Left
                  Button.classes [ "btn-ghost" ]
                  Button.padding (Thickness(4., 3.))
                  Button.cornerRadius Theme.RadiusSm
                  Design.Controls.automationName<Button> ("活动节拍 · " + beat.Id)
                  Button.onClick ((fun _ -> dispatch (ToggleBeat beat.Id)), SubPatchOptions.OnChangeOf beat.Id)
                  Button.content (
                      StackPanel.create [
                          StackPanel.orientation Orientation.Horizontal
                          StackPanel.spacing 6.
                          StackPanel.verticalAlignment VerticalAlignment.Center
                          StackPanel.children [
                              Icons.viewSemanticSized 12. glyph glyphBrush
                              TextBlock.create [
                                  TextBlock.text headline
                                  TextBlock.foreground (if isActiveTurn && beat.Running then p.RunningDot else p.Muted)
                                  TextBlock.fontSize Theme.typeScaleCaption.Size
                                  TextBlock.fontWeight (if isActiveTurn && beat.Running then FontWeight.Medium else FontWeight.Normal)
                                  TextBlock.maxLines 1
                                  TextBlock.textTrimming TextTrimming.CharacterEllipsis
                                  TextBlock.verticalAlignment VerticalAlignment.Center
                              ]
                              if hasFileStats then
                                  DiffView.badge p beat.FileStats
                              Icons.viewSized 11. chevron
                          ]
                      ]
                  )
              ]
              |> iview ]
            @ (if expanded then
                   [ Border.create [
                         Border.margin (Thickness(8., 0., 0., 4.))
                         Border.borderBrush p.BorderHairline
                         Border.borderThickness (Thickness(1., 0., 0., 0.))
                         Border.padding (Thickness(12., 2., 0., 2.))
                         Border.child (
                             StackPanel.create [
                                 StackPanel.spacing 4.
                                 StackPanel.children (
                                     (details ())
                                     @ [ Button.create [
                                             Button.horizontalAlignment HorizontalAlignment.Left
                                             Button.classes [ "btn-ghost" ]
                                             Button.content "在轨迹中查看 →"
                                             Button.fontSize Theme.typeScaleMicro.Size
                                             Button.padding (Thickness(6., 2.))
                                             Design.Controls.automationName<Button> "在轨迹中查看"
                                             Button.onClick (fun _ -> dispatch (SelectCenterView Chrome.Trace))
                                         ]
                                         |> iview ])
                             ]
                         )
                     ]
                     |> iview ]
               else
                   []))
    ]
    |> View.withKey beat.Id
    |> iview

let renderTurnSection (model: Model) (p: Theme.Palette) dispatch (session: Session) (section: Conversation.TurnSection) =
    let turn = section.Turn
    let anchoredPlan = TaskBoardCard.anchoredPlanId model.Client.Snapshot session
    let visibleBlocks =
        match anchoredPlan with
        | Some planId ->
            section.Blocks
            |> List.filter (fun block ->
                not (block.Surface.Role = PlanView && block.Surface.Id = planId &&
                     (Inspector.latestPlan session |> Option.exists (fun plan -> session.Turns[plan.TurnNumber-1].Id = turn.Id))))
        | None -> section.Blocks
    let segments = ConversationTimeline.segmentIn (turn.Origin |> Option.bind _.PreviousWorkspace |> Option.defaultValue session.Workspace) turn.Id visibleBlocks
    let hasRunningBeat =
        segments
        |> List.exists (function
            | ConversationTimeline.ActivityBeat b -> b.Running
            | _ -> false)

    let headline =
        TurnActivity.currentAt model.RailUi.NowUtcMs turn

    let statusBanner =
        match turn.Status with
        | Completed when section.CanContinue -> TurnOutcome.review p session
        | Completed when section.CanRetry -> TurnOutcome.reconciliation p session
        | Completed -> []
        | InProgress when hasRunningBeat -> []
        | InProgress ->
            [ StackPanel.create [
                  StackPanel.orientation Orientation.Horizontal
                  StackPanel.spacing 7.
                  StackPanel.margin (Thickness(2., 2., 0., 0.))
                  StackPanel.children [
                      Icons.viewSemanticSized 12. Icons.runningGlyph p.RunningDot
                      TextBlock.create [
                          TextBlock.text headline
                          TextBlock.foreground p.RunningDot
                          TextBlock.fontSize Theme.typeScaleCaption.Size
                          TextBlock.fontWeight FontWeight.Medium
                      ]
                  ]
              ]
              |> iview ]
        | Failed | Aborted -> [ TurnOutcome.interrupted model p dispatch session turn ]

    let actionClass = if (List.last session.Turns).Id=turn.Id then "reply-last" else "reply-action"
    let footerActions =
        let replyText = Conversation.lastAgentText turn
        let build = turn.JanusBuild |> Option.filter (fun _ -> turn.Status <> InProgress)
        let reattach = Conversation.imageRequest turn && turn.Status <> InProgress && actionClass = "reply-last"
        if not reattach && not section.CanFork && not section.CanRetry && not section.CanContinue && replyText.IsNone && build.IsNone then
            []
        else
            [ StackPanel.create [
                  StackPanel.orientation Orientation.Horizontal
                  StackPanel.spacing 4.
                  StackPanel.margin (Thickness(0., 2., 0., 4.))
                  StackPanel.children [
                      if section.CanContinue then
                          Button.create [
                              Button.content "继续执行"
                              Button.fontSize Theme.typeScaleMicro.Size
                              Button.classes [ "btn-subtle" ]
                              Button.padding (Thickness(10., 3.))
                              Design.Controls.automationName<Button> "继续执行"
                              Control.tip "基于当前工作区与任务板进度继续推进未完成任务"
                              Button.onClick ((fun _ -> dispatch (ContinueTurn(session.Id, turn.Id))), SubPatchOptions.OnChangeOf (session.Id, turn.Id))
                          ]
                          |> iview
                      match replyText with
                      | Some txt ->
                          Button.create [
                              Button.content (Icons.viewSized 14. Icons.copyGlyph)
                              Button.classes [ "btn-icon"; actionClass ]
                              Button.padding (Thickness 5.)
                              Design.Controls.automationName<Button> "复制回复"
                              Control.tip "复制助手回复"
                              Button.onClick ((fun _ -> dispatch (CopyText txt)), SubPatchOptions.OnChangeOf txt)
                          ]
                          |> iview
                      | None -> ()
                      if section.CanFork then
                          Button.create [
                              Button.content (Icons.viewSized 14. Icons.forkGlyph)
                              Button.classes [ "btn-icon"; actionClass ]
                              Button.padding (Thickness 5.)
                              Design.Controls.automationName<Button> "从此处 Fork"
                              Control.tip "从本轮创建分支对话"
                              Button.onClick ((fun _ -> dispatch (Fork(session.Id, turn.Id))), SubPatchOptions.OnChangeOf (session.Id, turn.Id))
                          ]
                          |> iview
                      if reattach then
                          TextBlock.create [
                              TextBlock.text "如需重试，请重新附图"
                              TextBlock.foreground p.Muted
                              TextBlock.fontSize Theme.typeScaleCaption.Size
                          ] |> iview
                      if section.CanRetry then
                          Button.create [
                              Button.content (Icons.viewSized 14. Icons.refresh)
                              Button.classes [ "btn-icon"; actionClass ]
                              Button.padding (Thickness 5.)
                              Design.Controls.automationName<Button> "重试当前轮次"
                              Control.tip "重试原始请求，不继承任务板或追加输入"
                              Button.onClick ((fun _ -> dispatch (RetryTurn(session.Id, turn.Id))), SubPatchOptions.OnChangeOf (session.Id, turn.Id))
                          ]
                          |> iview
                      match build with
                      | Some info ->
                          let details = BuildDisplay.details info
                          let label, action, payload =
                              if String.IsNullOrWhiteSpace info.Commit then
                                  info.Version, "复制 Janus 构建信息", details
                              else
                                  info.Commit[..8], "复制 Janus 完整提交号", info.Commit
                          Button.create [
                              Button.content ("Janus " + label)
                              Button.classes [ "btn-ghost"; actionClass ]
                              Button.fontFamily Theme.mono
                              Button.fontSize Theme.typeScaleMicro.Size
                              Button.padding (Thickness(6., 3.))
                              automationName<Button> action
                              Control.tip (details + "\n" + action)
                              Button.onClick ((fun _ -> dispatch (CopyText payload)), SubPatchOptions.OnChangeOf payload)
                          ]
                          |> iview
                      | None -> ()
                  ]
              ]
              |> iview ]

    let currentRoot = isNull turn.PreviousWorkspaceOrNull || turn.PreviousWorkspaceOrNull = session.Workspace
    let navigate path = dispatch (OpenArtifact(session.Id, session.Workspace, path))
    let artifact =
        if not currentRoot || turn.Status <> TurnStatus.Completed ||
           (session.Turns |> List.tryLast |> Option.map _.Id) <> Some turn.Id then None
        else
            let lastReply = turn.Items |> List.rev |> List.tryPick (function AgentMessage(id,_) -> Some id | _ -> None)
            let image =
                turn.Items |> List.rev |> List.tryPick (function
                    | FileChange(_,path,_,FileChangeStatus.Applied)
                    | ToolCall(_,"janus.tools","PreviewArtifact",path,CommandStatus.Completed,_) ->
                        let relative = path.Replace('\\','/')
                        if MarkdownView.validWorkspacePath relative && Janus.Runtime.ArtifactPreview.Supports relative &&
                           not (IO.Path.GetFileName(relative).StartsWith ".") then Some relative else None
                    | _ -> None)
            Option.map2 (fun id path -> id,path) lastReply image
    let renderSegment = function
        | ConversationTimeline.NarrativeAnchor block ->
            let onFile = if currentRoot then Some navigate else None
            let content = dispatchWithFiles onFile p model.Timeline.ExpandedItems session.Id dispatch block
            match artifact with
            | Some(id,path) when block.Surface.Id = id ->
                let action (label:string) message =
                    Button.create [
                        Button.classes [ "btn-ghost" ]
                        Button.content label
                        Button.fontSize Theme.typeScaleCaption.Size
                        automationName<Button> label
                        Button.onClick ((fun _ -> dispatch message), SubPatchOptions.OnChangeOf (session.Id,session.Workspace,path))
                    ] |> iview
                StackPanel.create [
                    StackPanel.spacing Theme.gap
                    StackPanel.children [
                        ViewBuilder.Create<WorkspaceFiles.Thumbnail> [
                            AttrBuilder<WorkspaceFiles.Thumbnail>.CreateProperty(
                                WorkspaceFiles.Thumbnail.SourceFileProperty, Some(session.Workspace,path,turn.Id), ValueNone)
                            automationName<WorkspaceFiles.Thumbnail> ("静态预览 " + path)
                        ] |> iview
                        WrapPanel.create [
                            WrapPanel.horizontalAlignment HorizontalAlignment.Center
                            WrapPanel.children [
                                action "打开文件" (OpenArtifact(session.Id,session.Workspace,path))
                                action "复制路径" (CopyText (IO.Path.Combine(session.Workspace,path)))
                                action "打开目录" (ShowArtifactFolder(session.Id,session.Workspace,path))
                                action "查看变更" (SelectWorkspaceTab Chrome.Changes)
                            ]
                        ] |> iview
                        content
                    ]
                ] |> iview
            | _ when block.Surface.Role <> PlanView -> content
            | _ ->
                let number = model.Client.TurnCount(session.Id) - session.Turns.Length + 1 + List.findIndex (fun (t:Turn) -> t.Id=turn.Id) session.Turns
                StackPanel.create [
                    StackPanel.spacing 4.
                    StackPanel.children [
                        TextBlock.create [
                            TextBlock.text (sprintf "第 %d 轮 · 计划快照" number)
                            TextBlock.foreground p.Muted
                            TextBlock.fontSize Theme.typeScaleCaption.Size
                        ] |> iview
                        content
                    ]
                ] |> iview
        | ConversationTimeline.ActivityBeat beat ->
            renderActivityBeat p model dispatch session.Id turn beat

    let segmentViews =
        segments
        |> List.map (fun segment ->
            let id =
                match segment with
                | ConversationTimeline.NarrativeAnchor block -> block.Surface.Id
                | ConversationTimeline.ActivityBeat beat -> beat.Id
            Border.create [
                Border.tag (turn.Id + ":" + id)
                Border.child (renderSegment segment)
            ] |> iview)

    let bodyViews = segmentViews @ statusBanner @ footerActions

    StackPanel.create [
        StackPanel.spacing 12.
        StackPanel.margin (Thickness(0., 6., 0., 18.))
        StackPanel.classes [ "turn-section" ]
        StackPanel.children bodyViews
    ]
    |> View.withKey turn.Id
    |> iview


let conversation (model: Model) (p: Theme.Palette) dispatch (selected: Session option) =
    match selected with
    | Some t when not t.Turns.IsEmpty ->
        StackPanel.create [
            StackPanel.horizontalAlignment HorizontalAlignment.Stretch
            StackPanel.maxWidth 760.
            StackPanel.margin (Thickness(24., 20., 24., 24.))
            StackPanel.spacing 10.
            StackPanel.children [
                if model.Client.TurnCount(t.Id) > t.Turns.Length then
                    subtleButton "加载更早的对话记录" [
                        Button.content "加载更早的对话记录"
                        Button.onClick ((fun _ -> dispatch (LoadEarlier t.Id)), SubPatchOptions.OnChangeOf t.Id)
                    ] |> iview
                yield! Conversation.sections t |> List.map (renderTurnSection model p dispatch t)
            ]
        ] |> ConversationViewport.viewWithPalette t.Id |> iview
    | _ ->
        ScrollViewer.create [
            ScrollViewer.verticalAlignment VerticalAlignment.Center
            ScrollViewer.horizontalScrollBarVisibility ScrollBarVisibility.Disabled
            ScrollViewer.content (emptyState model p dispatch selected)
        ] |> iview


let pendingOverlay (model: Model) (p: Theme.Palette) dispatch (selected: Session option) =
    let pendingApprovals =
        match selected with
        | Some t -> Conversation.pending t
        | None -> []
    match selected with
    | Some t when not pendingApprovals.IsEmpty ->
        [ Border.create [
              Border.horizontalAlignment HorizontalAlignment.Stretch
              Border.maxWidth 760.
              Border.margin (Thickness(24., 6., 24., 2.))
              Border.child (
                  ScrollViewer.create [
                      ScrollViewer.maxHeight 220.
                      ScrollViewer.horizontalScrollBarVisibility ScrollBarVisibility.Disabled
                      ScrollViewer.content (StackPanel.create [
                          StackPanel.spacing 8.
                          StackPanel.children (pendingApprovals |> List.map (itemDispatch p model.Timeline.ExpandedItems t.Id dispatch))
                      ])
                  ]
              )
          ]
          |> iview ]
    | _ -> []
