module Janus.App.TaskBoardCard

open System
open Avalonia
open Avalonia.Controls
open Avalonia.Controls.Primitives
open Avalonia.Controls.Shapes
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Layout
open Avalonia.Media
open Janus.Ahp
open Janus.App.Design.Controls
open Janus.App.ShellModel

type Counts = TaskBoard.Counts
type TaskReadiness = TaskBoard.TaskReadiness

let counts = TaskBoard.counts
let summaryLine = TaskBoard.summaryLine
let hasDependencies = TaskBoard.hasDependencies
let readinessSummary = TaskBoard.readinessSummary
let evaluateStep = TaskBoard.evaluateStep
let readySteps = TaskBoard.readySteps
let linkSubagents = TaskBoard.linkSubagents
let subagentSummaryLine = TaskBoard.subagentSummaryLine
let formatElapsed = TaskBoard.formatElapsed
let formatTokens = TaskBoard.formatTokens
let telemetrySummaryWithElapsed = TaskBoard.telemetrySummaryWithElapsed
let telemetrySummary = TaskBoard.telemetrySummary
let activeStepLabel = TaskBoard.activeStepLabel
let pulseText = TaskBoard.pulseText

let anchoredPlanId (hostState: HostState) (session: Session) : string option =
    match Inspector.latestPlan session, Inspector.latestPlanId session with
    | Some plan, Some id ->
        let hasUnfinished = plan.Steps |> List.exists (fun s -> s.Status <> PlanStepStatus.Completed)
        let children = Inspector.subagents hostState session.Id
        if session.ActiveTurn.IsSome || hasUnfinished || not children.IsEmpty then Some id
        else None
    | _ -> None

let private dot (size: float) (fill: IBrush) =
    Ellipse.create [
        Ellipse.width size
        Ellipse.height size
        Ellipse.fill fill
        Ellipse.verticalAlignment VerticalAlignment.Center
        Ellipse.horizontalAlignment HorizontalAlignment.Center
    ] |> iview

let private statusDot (p: Theme.Palette) (status: PlanStepStatus) =
    match status with
    | PlanStepStatus.Completed -> dot 7. p.Success
    | PlanStepStatus.InProgress ->
        Ellipse.create [
            Ellipse.width 9.
            Ellipse.height 9.
            Ellipse.stroke p.RunningDot
            Ellipse.strokeThickness 1.6
            Ellipse.fill Brushes.Transparent
            Ellipse.verticalAlignment VerticalAlignment.Center
            Ellipse.horizontalAlignment HorizontalAlignment.Center
        ] |> iview
    | PlanStepStatus.Blocked -> dot 7. p.Warning
    | PlanStepStatus.Failed -> dot 7. p.Danger
    | PlanStepStatus.Pending -> dot 5. p.Muted

let private readinessDot (p: Theme.Palette) (showReadiness: bool) (readiness: TaskReadiness) =
    match readiness with
    | TaskBoard.Done -> statusDot p PlanStepStatus.Completed
    | TaskBoard.Active -> statusDot p PlanStepStatus.InProgress
    | TaskBoard.Ready ->
        if showReadiness then dot 6. p.Accent
        else statusDot p PlanStepStatus.Pending
    | TaskBoard.DepBlocked _
    | TaskBoard.Blocked -> statusDot p PlanStepStatus.Blocked
    | TaskBoard.Failed -> statusDot p PlanStepStatus.Failed
    | TaskBoard.WaitingOn _ -> statusDot p PlanStepStatus.Pending

let private subagentDot (p: Theme.Palette) (status: string) =
    match status with
    | "Completed" -> statusDot p PlanStepStatus.Completed
    | "Running" -> statusDot p PlanStepStatus.InProgress
    | "Failed" -> statusDot p PlanStepStatus.Failed
    | "Aborted" -> statusDot p PlanStepStatus.Blocked
    | _ -> statusDot p PlanStepStatus.Pending

let private liveSubagentElapsed (model: Model) (hostState: HostState) (sub: Inspector.SubagentRow) : int64 option =
    if sub.Status = "Running" then
        hostState.TrySession sub.Id
        |> Option.bind (fun t -> t.ActiveTurn)
        |> Option.bind (fun turn -> Map.tryFind turn.Id model.Timeline.ActiveTurnStartedUtcMs)
        |> Option.map (fun started -> max 0L (model.RailUi.NowUtcMs - started))
        |> Option.orElse sub.ElapsedMs
    else
        sub.ElapsedMs

let private subagentActionRow
    (model: Model)
    (hostState: HostState)
    (p: Theme.Palette)
    dispatch
    (automationPrefix: string)
    (showTaskBadge: bool)
    (sub: Inspector.SubagentRow)
    =
    let elapsed = liveSubagentElapsed model hostState sub
    let metrics = TaskBoard.subagentMetricsText sub elapsed
    let detail = TaskBoard.subagentDetailLine sub
    let headerText =
        if showTaskBadge then
            sprintf "%s%s · %s"
                sub.Role
                (sub.TaskId |> Option.map (sprintf " · %s") |> Option.defaultValue "")
                metrics
        else
            sprintf "%s · %s" sub.Role metrics
    let tooltip =
        match sub.OutputSummary with
        | Some summary -> sprintf "点击进入子对话（%s）\n%s" sub.Title summary
        | None -> sprintf "点击进入子对话（%s）\n%s" sub.Title sub.ProgressText
    Button.create [
        Button.horizontalAlignment HorizontalAlignment.Stretch
        Button.horizontalContentAlignment HorizontalAlignment.Stretch
        Button.classes [ "btn-ghost" ]
        Button.padding (Thickness(6., 4.))
        Design.Controls.automationName<Button> (automationPrefix + sub.Id)
        Control.tip tooltip
        Button.onClick ((fun _ -> dispatch (SelectSession sub.Id)), SubPatchOptions.OnChangeOf sub.Id)
        Button.content (
            DockPanel.create [
                DockPanel.children [
                    TextBlock.create [
                        DockPanel.dock Dock.Right
                        TextBlock.text "查看 →"
                        TextBlock.foreground p.Muted
                        TextBlock.fontSize Theme.typeScaleMicro.Size
                        TextBlock.verticalAlignment VerticalAlignment.Center
                        TextBlock.margin (Thickness(8., 0., 0., 0.))
                    ]
                    StackPanel.create [
                        StackPanel.spacing 2.
                        StackPanel.children [
                            StackPanel.create [
                                StackPanel.orientation Orientation.Horizontal
                                StackPanel.spacing 6.
                                StackPanel.verticalAlignment VerticalAlignment.Center
                                StackPanel.children [
                                    subagentDot p sub.Status
                                    TextBlock.create [
                                        TextBlock.text headerText
                                        TextBlock.foreground (if sub.Status = "Running" then p.RunningDot else p.TextSecondary)
                                        TextBlock.fontSize Theme.typeScaleMicro.Size
                                        TextBlock.fontWeight (if sub.Status = "Running" then FontWeight.Medium else FontWeight.Normal)
                                        TextBlock.maxLines 1
                                        TextBlock.textTrimming TextTrimming.CharacterEllipsis
                                        TextBlock.verticalAlignment VerticalAlignment.Center
                                    ]
                                ]
                            ]
                            match detail with
                            | Some text when not (String.IsNullOrWhiteSpace text) ->
                                TextBlock.create [
                                    TextBlock.text text
                                    TextBlock.foreground p.Muted
                                    TextBlock.fontSize Theme.typeScaleMicro.Size
                                    TextBlock.maxLines 1
                                    TextBlock.textTrimming TextTrimming.CharacterEllipsis
                                    TextBlock.margin (Thickness(13., 0., 0., 0.))
                                ]
                            | _ -> ()
                        ]
                    ]
                ]
            ]
        )
    ]
    |> View.withKey (automationPrefix + sub.Id)
    |> iview

let private stepRow
    (model: Model)
    (hostState: HostState)
    (p: Theme.Palette)
    dispatch
    (interrupted: bool)
    (showReadiness: bool)
    (allSteps: PlanStep list)
    (children: Inspector.SubagentRow list)
    (step: PlanStep)
    =
    let readiness = evaluateStep allSteps step
    let linked = linkSubagents step children
    let labelBrush : IBrush =
        match readiness with
        | TaskBoard.Done -> p.TextSecondary :> IBrush
        | TaskBoard.Failed -> p.Danger :> IBrush
        | TaskBoard.Blocked | TaskBoard.DepBlocked _ -> p.Warning :> IBrush
        | TaskBoard.Active -> p.Text :> IBrush
        | TaskBoard.Ready -> if showReadiness then p.Text :> IBrush else p.TextSecondary :> IBrush
        | TaskBoard.WaitingOn _ -> p.Muted :> IBrush
    let meta =
        [ if interrupted && readiness = TaskBoard.Active then yield "中断时正在处理"
          match step.Owner with
          | Some owner when not (String.IsNullOrWhiteSpace owner) && linked.IsEmpty -> yield owner
          | _ -> ()
          match readiness with
          | TaskBoard.WaitingOn deps -> yield "等待 " + String.concat ", " deps
          | TaskBoard.DepBlocked deps -> yield "前置受阻 · " + String.concat ", " deps
          | _ -> ()
          match step.Note with
          | Some note when not (String.IsNullOrWhiteSpace note) -> yield note
          | _ -> () ]
    let metaBrush : IBrush =
        match readiness with
        | TaskBoard.DepBlocked _ -> p.Warning :> IBrush
        | _ -> p.Muted :> IBrush
    Grid.create [
        Grid.columnDefinitions "18,*"
        Grid.margin (Thickness(2., 2., 2., 2.))
        Grid.children [
            Border.create [
                Grid.column 0
                Border.width 14.
                Border.height 18.
                Border.verticalAlignment VerticalAlignment.Top
                Border.child (if interrupted && readiness = TaskBoard.Active then dot 5. p.Muted else readinessDot p showReadiness readiness)
            ]
            StackPanel.create [
                Grid.column 1
                StackPanel.spacing 2.
                StackPanel.children (
                    [ DockPanel.create [
                          DockPanel.children [
                              if showReadiness && readiness = TaskBoard.Ready then
                                  Border.create [
                                      DockPanel.dock Dock.Right
                                      Border.background p.SurfaceAlt
                                      Border.cornerRadius Theme.RadiusXs
                                      Border.padding (Thickness(6., 1.))
                                      Border.margin (Thickness(6., 0., 0., 0.))
                                      Border.verticalAlignment VerticalAlignment.Center
                                      Border.child (
                                          TextBlock.create [
                                              TextBlock.text "可执行"
                                              TextBlock.foreground p.Accent
                                              TextBlock.fontSize Theme.typeScaleMicro.Size
                                              TextBlock.fontWeight FontWeight.Medium
                                          ]
                                      )
                                  ]
                                  |> iview
                              TextBlock.create [
                                  TextBlock.text step.Label
                                  TextBlock.foreground labelBrush
                                  TextBlock.fontSize Theme.typeScaleControl.Size
                                  TextBlock.fontWeight (if readiness = TaskBoard.Active then FontWeight.Medium else FontWeight.Normal)
                                  TextBlock.textWrapping TextWrapping.Wrap
                                  TextBlock.verticalAlignment VerticalAlignment.Center
                              ]
                              |> iview
                          ]
                      ]
                      |> iview ]
                    @ (if meta.IsEmpty then []
                       else
                           [ TextBlock.create [
                                 TextBlock.text (String.concat " · " meta)
                                 TextBlock.foreground metaBrush
                                 TextBlock.fontSize Theme.typeScaleMicro.Size
                                 TextBlock.textWrapping TextWrapping.Wrap
                             ]
                             |> iview ])
                    @ (linked
                       |> List.map (subagentActionRow model hostState p dispatch "任务子代理 · " false)))
            ]
        ]
    ]
    |> View.withKey ("step:" + step.Id)
    |> iview

let view (model: Model) (p: Theme.Palette) dispatch (selected: Session option) : IView list =
    match selected with
    | None -> []
    | Some session ->
        let hostState = model.Client.Snapshot
        let activeTurn = session.ActiveTurn
        let latestPlan = Inspector.latestPlan session
        let children = Inspector.subagents hostState session.Id
        let hasUnfinished =
            match latestPlan with
            | Some plan -> plan.Steps |> List.exists (fun s -> s.Status <> PlanStepStatus.Completed)
            | None -> false
        let showCard =
            match latestPlan with
            | Some _ when activeTurn.IsSome || hasUnfinished || not children.IsEmpty -> true
            | _ -> false
        let parentBanner =
            match session.Parent with
            | None -> []
            | Some parentRef ->
                let parentTitle =
                    hostState.TrySession parentRef.ParentSessionId
                    |> Option.map (fun pt -> pt.Title)
                    |> Option.defaultValue "父对话"
                let parentTaskLabel = Inspector.subagentParentTaskLabel hostState parentRef
                let childStatus =
                    match session.Turns |> List.tryLast with
                    | None -> "排队中"
                    | Some t ->
                        match t.Status with
                        | InProgress -> "运行中"
                        | Completed -> "已完成"
                        | Failed -> "失败"
                        | Aborted -> "已停止"
                let taskSegment =
                    match parentRef.TaskId, parentTaskLabel with
                    | Some tid, Some label -> sprintf " · %s %s" tid label
                    | Some tid, None -> sprintf " · %s" tid
                    | _ -> ""
                [ Border.create [
                      Border.background p.SurfaceRaised
                      Border.borderBrush p.BorderHairline
                      Border.borderThickness (Thickness 1.)
                      Border.cornerRadius Theme.RadiusMd
                      Border.padding (Thickness(10., 6.))
                      Border.child (
                          DockPanel.create [
                              DockPanel.children [
                                  Button.create [
                                      DockPanel.dock Dock.Right
                                      Button.classes [ "btn-ghost" ]
                                      Button.content ("← 返回 " + parentTitle)
                                      Button.fontSize Theme.typeScaleCaption.Size
                                      Button.padding (Thickness(8., 2.))
                                      Design.Controls.automationName<Button> "返回父对话"
                                      Button.onClick ((fun _ -> dispatch (SelectSession parentRef.ParentSessionId)), SubPatchOptions.OnChangeOf parentRef.ParentSessionId)
                                  ]
                                  |> iview
                                  TextBlock.create [
                                      TextBlock.text (sprintf "正在查看子代理 · %s · %s%s" parentRef.Role childStatus taskSegment)
                                      TextBlock.foreground p.TextSecondary
                                      TextBlock.fontSize Theme.typeScaleCaption.Size
                                      TextBlock.verticalAlignment VerticalAlignment.Center
                                      TextBlock.textTrimming TextTrimming.CharacterEllipsis
                                  ]
                                  |> iview
                              ]
                          ]
                      )
                  ]
                  |> iview ]
        let subagentStrip =
            if children.IsEmpty then []
            else
                [ Border.create [
                      Border.background p.SurfaceRaised
                      Border.borderBrush p.BorderHairline
                      Border.borderThickness (Thickness 1.)
                      Border.cornerRadius Theme.RadiusMd
                      Border.padding (Thickness(10., 6.))
                      Border.child (
                          StackPanel.create [
                              StackPanel.spacing 4.
                              StackPanel.children [
                                  DockPanel.create [
                                      DockPanel.children [
                                          TextBlock.create [
                                              DockPanel.dock Dock.Right
                                              TextBlock.text (subagentSummaryLine children)
                                              TextBlock.foreground p.Muted
                                              TextBlock.fontSize Theme.typeScaleMicro.Size
                                              TextBlock.verticalAlignment VerticalAlignment.Center
                                          ]
                                          TextBlock.create [
                                              TextBlock.text (sprintf "子代理 (%d)" children.Length)
                                              TextBlock.foreground p.TextSecondary
                                              TextBlock.fontSize Theme.typeScaleMicro.Size
                                              TextBlock.fontWeight FontWeight.SemiBold
                                              TextBlock.verticalAlignment VerticalAlignment.Center
                                          ]
                                      ]
                                  ]
                                  ScrollViewer.create [
                                      ScrollViewer.maxHeight 148.
                                      ScrollViewer.horizontalScrollBarVisibility ScrollBarVisibility.Disabled
                                      ScrollViewer.content (
                                          StackPanel.create [
                                              StackPanel.spacing 2.
                                              StackPanel.children (
                                                  children
                                                  |> List.map (subagentActionRow model hostState p dispatch "查看子代理 · " true))
                                          ]
                                      )
                                  ]
                              ]
                          ]
                      )
                  ]
                  |> iview ]
        let elapsedMs =
            activeTurn
            |> Option.bind (fun turn ->
                Map.tryFind turn.Id model.Timeline.ActiveTurnStartedUtcMs
                |> Option.map (fun started -> max 0L (model.RailUi.NowUtcMs - started)))
        let waiting = activeTurn |> Option.exists (fun t -> t.Items |> List.exists (function
            | Approval(_,_,_,_,ApprovalStatus.Pending) -> true
            | _ -> false))
        let pulseRow =
            match activeTurn with
            | Some _ when waiting -> []
            | None -> []
            | Some turn ->
                let elapsed = elapsedMs |> Option.map (fun ms -> " · 本轮 " + formatElapsed ms) |> Option.defaultValue ""
                [ StackPanel.create [
                      StackPanel.orientation Orientation.Horizontal
                      StackPanel.spacing 7.
                      StackPanel.margin (Thickness(4., 0., 4., 2.))
                      StackPanel.children [
                          Icons.viewSemantic Icons.runningGlyph p.RunningDot
                          TextBlock.create [
                              TextBlock.text (TurnActivity.currentAt model.RailUi.NowUtcMs turn + elapsed)
                              TextBlock.foreground p.RunningDot
                              TextBlock.fontSize Theme.typeScaleCaption.Size
                              TextBlock.fontWeight FontWeight.Medium
                              TextBlock.textTrimming TextTrimming.CharacterEllipsis
                              TextBlock.verticalAlignment VerticalAlignment.Center
                          ]
                      ]
                  ]
                  |> iview ]
        let latestTurnStopped =
            activeTurn.IsNone
            && (match List.tryLast session.Turns with
                | Some t when t.Status = Failed || t.Status = Aborted -> true
                | _ -> false)
        let boardCard =
            match latestPlan with
            | Some plan when showCard ->
                let linkedChildren =
                    children |> List.filter (fun child -> child.ParentTurnId = session.Turns[plan.TurnNumber-1].Id)
                let collapsed = Set.contains session.Id model.Timeline.CollapsedTaskBoards
                let chevron = if collapsed then Icons.forward else Icons.chevronDown
                let headerSummary =
                    if latestTurnStopped then
                        sprintf "中断时 %d/%d 已完成 · 剩余 %d 项" plan.CompletedCount plan.TotalCount (plan.TotalCount-plan.CompletedCount)
                    elif waiting then sprintf "等待审批 · %d/%d 已完成" plan.CompletedCount plan.TotalCount
                    else GoalProgress.deliveryStatus session |> Option.defaultWith (fun () -> summaryLine plan.Steps)
                let showReadiness = activeTurn.IsSome && not waiting && hasDependencies plan.Steps
                let readyHint =
                    if latestTurnStopped then
                        let label = if (List.last session.Turns).Status = Aborted then "已停止" else "已中断"
                        Some (label, p.Muted :> IBrush)
                    elif showReadiness then readinessSummary plan.Steps |> Option.map (fun h -> h, (p.Accent :> IBrush))
                    else None
                [ Border.create [
                      Border.background p.SurfaceRaised
                      Border.borderBrush p.BorderHairline
                      Border.borderThickness (Thickness 1.)
                      Border.cornerRadius Theme.RadiusLg
                      Border.padding (Thickness(12., 8., 12., if collapsed then 8. else 10.))
                      Border.child (
                          StackPanel.create [
                              StackPanel.spacing 6.
                              StackPanel.children (
                                  [ Button.create [
                                        Button.horizontalAlignment HorizontalAlignment.Stretch
                                        Button.horizontalContentAlignment HorizontalAlignment.Stretch
                                        Button.classes [ "btn-ghost" ]
                                        Button.padding (Thickness(2., 2.))
                                        Design.Controls.automationName<Button> "活任务板"
                                        Button.onClick ((fun _ -> dispatch (ToggleTaskBoard session.Id)), SubPatchOptions.OnChangeOf session.Id)
                                        Button.content (
                                            DockPanel.create [
                                                DockPanel.children [
                                                    Icons.viewSized 12. chevron |> View.withAttrs [ DockPanel.dock Dock.Right ]
                                                    match readyHint with
                                                    | Some (hint, hintBrush) ->
                                                        TextBlock.create [
                                                            DockPanel.dock Dock.Right
                                                            TextBlock.text hint
                                                            TextBlock.foreground hintBrush
                                                            TextBlock.fontSize Theme.typeScaleMicro.Size
                                                            TextBlock.fontWeight FontWeight.Medium
                                                            TextBlock.margin (Thickness(8., 0., 8., 0.))
                                                            TextBlock.verticalAlignment VerticalAlignment.Center
                                                        ]
                                                        |> iview
                                                    | None -> ()
                                                    Grid.create [
                                                        Grid.columnDefinitions "Auto,*,Auto"
                                                        Grid.columnSpacing 8.
                                                        Grid.children [
                                                            Icons.viewSemantic Icons.plan p.TextSecondary
                                                            TextBlock.create [
                                                                Grid.column 1
                                                                TextBlock.text (
                                                                    if latestTurnStopped || String.IsNullOrWhiteSpace plan.Title
                                                                       || String.Equals(plan.Title, "Plan", StringComparison.OrdinalIgnoreCase)
                                                                       || plan.Title = "任务" then
                                                                        "任务"
                                                                    else
                                                                        plan.Title)
                                                                TextBlock.foreground p.Text
                                                                TextBlock.fontSize Theme.typeScaleControl.Size
                                                                TextBlock.fontWeight FontWeight.Medium
                                                                TextBlock.maxWidth 340.
                                                                TextBlock.maxLines 1
                                                                TextBlock.textTrimming TextTrimming.CharacterEllipsis
                                                                TextBlock.verticalAlignment VerticalAlignment.Center
                                                            ]
                                                            TextBlock.create [
                                                                Grid.column 2
                                                                TextBlock.text headerSummary
                                                                TextBlock.textTrimming TextTrimming.CharacterEllipsis
                                                                TextBlock.foreground p.Muted
                                                                TextBlock.fontSize Theme.typeScaleCaption.Size
                                                                TextBlock.verticalAlignment VerticalAlignment.Center
                                                            ]
                                                        ]
                                                    ]
                                                ]
                                            ]
                                        )
                                    ]
                                    |> iview ]
                                  @ [ TextBlock.create [
                                          TextBlock.text ("模型计划 · " + TurnActivity.planClock session.Turns[plan.TurnNumber-1])
                                          TextBlock.foreground p.Muted
                                          TextBlock.fontSize Theme.typeScaleMicro.Size
                                          TextBlock.textTrimming TextTrimming.CharacterEllipsis
                                      ] |> iview ]
                                  @ (if collapsed then []
                                     else
                                         [ ScrollViewer.create [
                                               ScrollViewer.maxHeight (if Chrome.shortCanvas model.Chrome then 84. else 200.)
                                               ScrollViewer.horizontalScrollBarVisibility ScrollBarVisibility.Disabled
                                               ScrollViewer.content (
                                                   StackPanel.create [
                                                       StackPanel.spacing 4.
                                                       StackPanel.margin (Thickness(0., 2., 0., 0.))
                                                       StackPanel.children (plan.Steps |> List.map (stepRow model hostState p dispatch latestTurnStopped showReadiness plan.Steps linkedChildren))
                                                   ]
                                               )
                                           ]
                                           |> iview ]))
                          ]
                      )
                  ]
                  |> iview ]
            | _ -> []
        let combined = parentBanner @ pulseRow @ boardCard @ subagentStrip
        if combined.IsEmpty then []
        else
            [ StackPanel.create [
                  StackPanel.horizontalAlignment HorizontalAlignment.Stretch
                  StackPanel.maxWidth 760.
                  StackPanel.margin (Thickness(24., 4., 24., 2.))
                  StackPanel.spacing 6.
                  StackPanel.children combined
              ]
              |> iview ]
