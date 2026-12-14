module Janus.App.ConversationView

open System
open Avalonia
open Avalonia.Controls
open Avalonia.Controls.Primitives
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Layout
open Avalonia.Media
open Janus.Ahp
open Janus.App.Design.Controls
open Janus.App.ShellModel
open Janus.App.ShellServices

let itemDispatch (p: Theme.Palette) (expandedItems: Set<string>) threadId dispatch (block: ItemView.Block) =
    let expanded = Set.contains block.Surface.Id expandedItems
    ItemView.viewStyled
        p
        expanded
        (fun itemId -> dispatch (ToggleActivityItem itemId))
        (fun text -> dispatch (CopyText text))
        block
        (fun id -> dispatch (Approve(threadId, id, true)))
        (fun id -> dispatch (Approve(threadId, id, false)))
        (fun id -> dispatch (AcceptForThread(threadId, id)))
    |> iview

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
                    ThreadRail.modes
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

let emptyState (model: Model) (p: Theme.Palette) dispatch (thread: Thread option) =
    let currentMode = thread |> Option.map (fun t -> t.Mode) |> Option.defaultValue model.Preferences.Mode
    let headlineText =
        match thread with
        | None -> "从哪里开始工作？"
        | Some _ -> "想在这个工作区完成什么？"
    let hintText =
        match thread with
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
                StackPanel.spacing 14.
                StackPanel.horizontalAlignment HorizontalAlignment.Center
                StackPanel.children (
                    [ Border.create [
                          Border.width 50.
                          Border.height 50.
                          Border.cornerRadius Theme.RadiusBubble
                          Border.classes [ "shadow-overlay" ]
                          Border.background p.AccentSoft
                          Border.borderBrush p.Accent
                          Border.borderThickness (Thickness 1.)
                          Border.horizontalAlignment HorizontalAlignment.Center
                          Border.child (
                              TextBlock.create [
                                  TextBlock.text "J"
                                  TextBlock.foreground p.RunningDot
                                  TextBlock.fontFamily Theme.display
                                  TextBlock.fontSize Theme.typeScaleDisplay.Size
                                  TextBlock.fontWeight FontWeight.Bold
                                  TextBlock.horizontalAlignment HorizontalAlignment.Center
                                  TextBlock.verticalAlignment VerticalAlignment.Center
                              ]
                          )
                      ]
                      |> iview
                      TextBlock.create [
                          TextBlock.text headlineText
                          TextBlock.foreground p.Text
                          TextBlock.fontFamily Theme.display
                          TextBlock.fontSize Theme.typeScaleDisplay.Size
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
                    @ (match thread with
                       | None ->
                           [ StackPanel.create [
                                 StackPanel.spacing 10.
                                 StackPanel.horizontalAlignment HorizontalAlignment.Center
                                 StackPanel.maxWidth 280.
                                 StackPanel.children [
                                     Button.create [
                                         Button.content ("工作区 · " + ThreadRail.workspaceName model.Workspace model.Preferences.Mode)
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
                                         Button.onClick (fun _ -> dispatch NewThread)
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
                                         Button.create [
                                             Button.width 196.
                                             Button.height 90.
                                             Button.horizontalContentAlignment HorizontalAlignment.Stretch
                                             Button.content (StackPanel.create [
                                                 StackPanel.spacing 7.
                                                 StackPanel.children [
                                                     Icons.label glyph title
                                                     TextBlock.create [
                                                         TextBlock.text prompt
                                                         TextBlock.foreground p.Muted
                                                         TextBlock.fontSize Theme.typeScaleCaption.Size
                                                         TextBlock.lineHeight 18.
                                                         TextBlock.textWrapping TextWrapping.Wrap
                                                     ]
                                                 ]
                                             ])
                                             Button.classes [ "btn-subtle" ]
                                             Button.fontSize Theme.typeScaleCaption.Size
                                             Button.padding (Thickness(14., 12.))
                                             Button.onClick ((fun _ -> dispatch (ComposerChanged prompt); focus Composer), SubPatchOptions.OnChangeOf prompt)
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
    (threadId: string)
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
    let headline =
        if isActiveTurn && beat.Running then
            ConversationTimeline.liveBeatLabel beat elapsedMs
        else
            beat.Summary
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
                                     (beat.Blocks |> List.map (itemDispatch p model.Timeline.ExpandedItems threadId dispatch))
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

let renderTurnSection (model: Model) (p: Theme.Palette) dispatch (thread: Thread) (section: Conversation.TurnSection) =
    let turn = section.Turn
    let anchoredPlan = TaskBoardCard.anchoredPlanId model.Client.Snapshot thread
    let visibleBlocks =
        match anchoredPlan with
        | Some planId ->
            section.Blocks
            |> List.filter (fun block ->
                not (block.Surface.Role = PlanView && block.Surface.Id = planId))
        | None -> section.Blocks
    let segments = ConversationTimeline.segment turn.Id visibleBlocks
    let hasRunningBeat =
        segments
        |> List.exists (function
            | ConversationTimeline.ActivityBeat b -> b.Running
            | _ -> false)

    let headline =
        match turn.Status, turn.Error with
        | InProgress, _ -> "执行中"
        | Completed, _ -> "已完成"
        | Aborted, Some "leftover" -> "已停止 · Host 在此轮次完成前重新启动"
        | status, error ->
            let label = if status = Failed then "失败" else "已停止"
            error |> Option.map (fun detail -> label + " · " + detail) |> Option.defaultValue label

    let statusBanner =
        match turn.Status with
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
        | Failed ->
            [ Border.create [
                  Border.background p.DangerSoft
                  Border.borderBrush p.Danger
                  Border.borderThickness (Thickness 1.)
                  Border.cornerRadius Theme.RadiusMd
                  Border.padding (Thickness(10., 7.))
                  Border.child (
                      SelectableTextBlock.create [
                          SelectableTextBlock.text headline
                          SelectableTextBlock.foreground p.Danger
                          SelectableTextBlock.fontSize Theme.typeScaleCaption.Size
                          SelectableTextBlock.textWrapping TextWrapping.Wrap
                      ]
                  )
              ]
              |> iview ]
        | Aborted ->
            [ Border.create [
                  Border.background p.SurfaceAlt
                  Border.borderBrush p.Line
                  Border.borderThickness (Thickness 1.)
                  Border.cornerRadius Theme.RadiusMd
                  Border.padding (Thickness(10., 6.))
                  Border.child (
                      TextBlock.create [
                          TextBlock.text headline
                          TextBlock.foreground p.Muted
                          TextBlock.fontSize Theme.typeScaleCaption.Size
                          TextBlock.textWrapping TextWrapping.Wrap
                      ]
                  )
              ]
              |> iview ]

    let footerActions =
        let replyText = Conversation.lastAgentText turn
        if not section.CanFork && not section.CanRetry && not section.CanContinue && replyText.IsNone then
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
                              Button.onClick ((fun _ -> dispatch (ContinueTurn thread.Id)), SubPatchOptions.OnChangeOf thread.Id)
                          ]
                          |> iview
                      match replyText with
                      | Some txt ->
                          Button.create [
                              Button.content "复制"
                              Button.fontSize Theme.typeScaleMicro.Size
                              Button.classes [ "btn-ghost" ]
                              Button.padding (Thickness(8., 3.))
                              Design.Controls.automationName<Button> "复制回复"
                              Control.tip "复制助手回复"
                              Button.onClick ((fun _ -> dispatch (CopyText txt)), SubPatchOptions.OnChangeOf txt)
                          ]
                          |> iview
                      | None -> ()
                      if section.CanFork then
                          Button.create [
                              Button.content "Fork"
                              Button.fontSize Theme.typeScaleMicro.Size
                              Button.classes [ "btn-ghost" ]
                              Button.padding (Thickness(8., 3.))
                              Design.Controls.automationName<Button> "从此处 Fork"
                              Control.tip "从本轮创建分支对话"
                              Button.onClick ((fun _ -> dispatch (Fork(thread.Id, turn.Id))), SubPatchOptions.OnChangeOf (thread.Id, turn.Id))
                          ]
                          |> iview
                      if section.CanRetry then
                          Button.create [
                              Button.content "重试"
                              Button.fontSize Theme.typeScaleMicro.Size
                              Button.classes [ "btn-ghost" ]
                              Button.padding (Thickness(8., 3.))
                              Design.Controls.automationName<Button> "重试当前轮次"
                              Control.tip "重新执行本轮"
                              Button.onClick ((fun _ -> dispatch (Retry thread.Id)), SubPatchOptions.OnChangeOf thread.Id)
                          ]
                          |> iview
                  ]
              ]
              |> iview ]

    let segmentViews =
        segments
        |> List.map (function
            | ConversationTimeline.NarrativeAnchor block ->
                itemDispatch p model.Timeline.ExpandedItems thread.Id dispatch block
            | ConversationTimeline.ActivityBeat beat ->
                renderActivityBeat p model dispatch thread.Id turn beat)

    let bodyViews = segmentViews @ statusBanner @ footerActions

    StackPanel.create [
        StackPanel.spacing 10.
        StackPanel.margin (Thickness(0., 4., 0., 20.))
        StackPanel.children bodyViews
    ]
    |> View.withKey turn.Id
    |> iview


let conversation (model: Model) (p: Theme.Palette) dispatch (selected: Thread option) =
    match selected with
    | Some t when not t.Turns.IsEmpty ->
        StackPanel.create [
            StackPanel.horizontalAlignment HorizontalAlignment.Stretch
            StackPanel.maxWidth 760.
            StackPanel.margin (Thickness(24., 20., 24., 24.))
            StackPanel.spacing 10.
            StackPanel.children (Conversation.sections t |> List.map (renderTurnSection model p dispatch t))
        ] |> ConversationViewport.viewWithPalette t.Id |> iview
    | _ ->
        ScrollViewer.create [
            ScrollViewer.verticalAlignment VerticalAlignment.Center
            ScrollViewer.horizontalScrollBarVisibility ScrollBarVisibility.Disabled
            ScrollViewer.content (emptyState model p dispatch selected)
        ] |> iview


let pendingOverlay (model: Model) (p: Theme.Palette) dispatch (selected: Thread option) =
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

