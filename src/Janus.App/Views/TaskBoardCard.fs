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

type Counts =
    { Completed: int
      InProgress: int
      Pending: int
      Blocked: int
      Failed: int }

let counts (steps: PlanStep list) : Counts =
    steps
    |> List.fold
        (fun acc step ->
            match step.Status with
            | PlanStepStatus.Completed -> { acc with Completed = acc.Completed + 1 }
            | PlanStepStatus.InProgress -> { acc with InProgress = acc.InProgress + 1 }
            | PlanStepStatus.Blocked -> { acc with Blocked = acc.Blocked + 1 }
            | PlanStepStatus.Failed -> { acc with Failed = acc.Failed + 1 }
            | PlanStepStatus.Pending -> { acc with Pending = acc.Pending + 1 })
        { Completed = 0; InProgress = 0; Pending = 0; Blocked = 0; Failed = 0 }

let summaryLine (steps: PlanStep list) : string =
    let c = counts steps
    let parts =
        [ if c.Completed > 0 || (c.InProgress = 0 && c.Pending = 0 && c.Blocked = 0 && c.Failed = 0) then
              yield sprintf "%d 已完成" c.Completed
          if c.InProgress > 0 then
              yield sprintf "%d 进行中" c.InProgress
          if c.Pending > 0 then
              yield sprintf "%d 待处理" c.Pending
          if c.Blocked > 0 then
              yield sprintf "%d 阻塞" c.Blocked
          if c.Failed > 0 then
              yield sprintf "%d 失败" c.Failed ]
    String.concat " · " parts

let formatElapsed (elapsedMs: int64) : string =
    let totalSeconds = max 0L (elapsedMs / 1000L)
    if totalSeconds < 60L then
        sprintf "%d 秒" totalSeconds
    else
        let minutes = totalSeconds / 60L
        let seconds = totalSeconds % 60L
        if seconds = 0L then sprintf "%d 分" minutes
        else sprintf "%d 分 %d 秒" minutes seconds

let formatTokens (tokens: int64) : string =
    let value = max 0L tokens
    if value >= 1_000_000L then sprintf "%.1fM" (float value / 1_000_000.)
    elif value >= 1_000L then sprintf "%.1fK" (float value / 1_000.)
    else string value

let telemetrySummaryWithElapsed (thread: Thread) (contextWindowTokens: int option) (elapsedMs: int64 option) : string option =
    let latestTurn =
        thread.ActiveTurn
        |> Option.orElseWith (fun () -> thread.Turns |> List.tryLast)
    let elapsedPart =
        match thread.ActiveTurn, elapsedMs with
        | Some _, Some ms when ms >= 1000L -> Some ("耗时 " + formatElapsed ms)
        | _ -> None
    let contextLabel =
        contextWindowTokens
        |> Option.filter (fun ctx -> ctx > 0)
        |> Option.map (fun ctx -> formatTokens (int64 ctx) + " 上下文")
    match latestTurn with
    | None ->
        let parts =
            [ match contextLabel with Some c -> yield c | None -> ()
              if String.Equals(thread.Mode, "coding", StringComparison.OrdinalIgnoreCase) then
                  yield "Shift+Tab 切换工作模式" ]
        if parts.IsEmpty then None
        else Some (String.concat " · " parts)
    | Some turn ->
        let turnCount = thread.Turns.Length
        match turn.Usage with
        | None ->
            let stepCount = Inspector.traceCount thread
            let parts =
                [ yield (if stepCount > 0 then sprintf "%d 轮 · %d 步" turnCount stepCount else sprintf "%d 轮" turnCount)
                  match elapsedPart with Some e -> yield e | None -> ()
                  match contextLabel with Some c -> yield c | None -> () ]
            if parts.IsEmpty then None
            else Some (String.concat " · " parts)
        | Some usage ->
            let totalTok = usage.InputTokens + usage.OutputTokens
            let parts =
                [ yield sprintf "%d 轮 %d 步" turnCount (max 1 usage.Iterations)
                  match elapsedPart with Some e -> yield e | None -> ()
                  if totalTok > 0L then
                      yield formatTokens totalTok + " tok"
                  if usage.InputTokens > 0L && usage.CachedInputTokens > 0L then
                      let hitPct = min 100 (int (usage.CachedInputTokens * 100L / usage.InputTokens))
                      if hitPct > 0 then
                          yield sprintf "缓存命中 %d%%" hitPct
                  match contextWindowTokens with
                  | Some ctx when ctx > 0 && usage.ContextTokens > 0L ->
                      let pct = min 100 (int (usage.ContextTokens * 100L / int64 ctx))
                      yield sprintf "上下文 %d%%" pct
                  | Some ctx when ctx > 0 ->
                      yield formatTokens (int64 ctx) + " 上下文"
                  | _ -> () ]
            if parts.IsEmpty then None
            else Some (String.concat " · " parts)

let telemetrySummary (thread: Thread) (contextWindowTokens: int option) : string option =
    telemetrySummaryWithElapsed thread contextWindowTokens None

let activeStepLabel (steps: PlanStep list) : string option =
    steps
    |> List.tryFind (fun step -> step.Status = PlanStepStatus.InProgress)
    |> Option.map (fun step -> step.Label)

let pulseText (activeSteps: PlanStep list) (elapsedMs: int64 option) : string =
    let prefix =
        match activeStepLabel activeSteps with
        | Some label ->
            let clipped = if label.Length > 36 then label.Substring(0, 36) + "…" else label
            "正在推进：" + clipped
        | None -> "深度执行中"
    match elapsedMs with
    | Some ms when ms >= 1000L -> sprintf "%s，用时 %s…" prefix (formatElapsed ms)
    | _ -> prefix + "…"

let private statusDot (p: Theme.Palette) (status: PlanStepStatus) =
    match status with
    | PlanStepStatus.Completed ->
        Ellipse.create [
            Ellipse.width 7.
            Ellipse.height 7.
            Ellipse.fill p.Success
            Ellipse.verticalAlignment VerticalAlignment.Center
            Ellipse.horizontalAlignment HorizontalAlignment.Center
        ] |> iview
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
    | PlanStepStatus.Blocked ->
        Ellipse.create [
            Ellipse.width 7.
            Ellipse.height 7.
            Ellipse.fill p.Warning
            Ellipse.verticalAlignment VerticalAlignment.Center
            Ellipse.horizontalAlignment HorizontalAlignment.Center
        ] |> iview
    | PlanStepStatus.Failed ->
        Ellipse.create [
            Ellipse.width 7.
            Ellipse.height 7.
            Ellipse.fill p.Danger
            Ellipse.verticalAlignment VerticalAlignment.Center
            Ellipse.horizontalAlignment HorizontalAlignment.Center
        ] |> iview
    | PlanStepStatus.Pending ->
        Ellipse.create [
            Ellipse.width 5.
            Ellipse.height 5.
            Ellipse.fill p.Muted
            Ellipse.verticalAlignment VerticalAlignment.Center
            Ellipse.horizontalAlignment HorizontalAlignment.Center
        ] |> iview

let private stepRow (p: Theme.Palette) (step: PlanStep) =
    let labelBrush : IBrush =
        match step.Status with
        | PlanStepStatus.Completed -> p.TextSecondary :> IBrush
        | PlanStepStatus.Pending -> p.Muted :> IBrush
        | PlanStepStatus.Failed -> p.Danger :> IBrush
        | PlanStepStatus.Blocked -> p.Warning :> IBrush
        | PlanStepStatus.InProgress -> p.Text :> IBrush
    let meta =
        [ match step.Owner with
          | Some owner when not (String.IsNullOrWhiteSpace owner) -> yield owner
          | _ -> ()
          if not step.BlockedBy.IsEmpty then
              yield "等待 " + String.concat ", " step.BlockedBy
          match step.Note with
          | Some note when not (String.IsNullOrWhiteSpace note) -> yield note
          | _ -> () ]
    Grid.create [
        Grid.columnDefinitions "18,*"
        Grid.margin (Thickness(2., 2., 2., 2.))
        Grid.children [
            Border.create [
                Grid.column 0
                Border.width 14.
                Border.height 18.
                Border.verticalAlignment VerticalAlignment.Top
                Border.child (statusDot p step.Status)
            ]
            StackPanel.create [
                Grid.column 1
                StackPanel.spacing 1.
                StackPanel.children [
                    TextBlock.create [
                        TextBlock.text step.Label
                        TextBlock.foreground labelBrush
                        TextBlock.fontSize Theme.typeScaleControl.Size
                        TextBlock.fontWeight (if step.Status = PlanStepStatus.InProgress then FontWeight.Medium else FontWeight.Normal)
                        TextBlock.textWrapping TextWrapping.Wrap
                        TextBlock.verticalAlignment VerticalAlignment.Center
                    ]
                    if not meta.IsEmpty then
                        TextBlock.create [
                            TextBlock.text (String.concat " · " meta)
                            TextBlock.foreground p.Muted
                            TextBlock.fontSize Theme.typeScaleMicro.Size
                            TextBlock.textWrapping TextWrapping.Wrap
                        ]
                ]
            ]
        ]
    ]
    |> iview

let private subagentDot (p: Theme.Palette) (status: string) =
    match status with
    | "Completed" -> statusDot p PlanStepStatus.Completed
    | "Running" -> statusDot p PlanStepStatus.InProgress
    | "Failed" -> statusDot p PlanStepStatus.Failed
    | "Aborted" -> statusDot p PlanStepStatus.Blocked
    | _ -> statusDot p PlanStepStatus.Pending

let private subagentStatusText (status: string) =
    match status with
    | "Running" -> "运行中"
    | "Completed" -> "已完成"
    | "Failed" -> "失败"
    | "Aborted" -> "已停止"
    | _ -> "待启动"

let view (model: Model) (p: Theme.Palette) dispatch (selected: Thread option) : IView list =
    match selected with
    | None -> []
    | Some thread ->
        let session = model.Client.Snapshot
        let activeTurn = thread.ActiveTurn
        let latestPlan = Inspector.latestPlan thread
        let children = Inspector.subagents session thread.Id
        let hasUnfinished =
            match latestPlan with
            | Some plan -> plan.Steps |> List.exists (fun s -> s.Status <> PlanStepStatus.Completed)
            | None -> false
        let showCard =
            match latestPlan with
            | Some _ when activeTurn.IsSome || hasUnfinished -> true
            | _ -> false
        let parentBanner =
            match thread.Parent with
            | None -> []
            | Some parentRef ->
                let parentTitle =
                    session.TryThread parentRef.ParentThreadId
                    |> Option.map (fun pt -> pt.Title)
                    |> Option.defaultValue "父对话"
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
                                      Button.onClick ((fun _ -> dispatch (SelectThread parentRef.ParentThreadId)), SubPatchOptions.OnChangeOf parentRef.ParentThreadId)
                                  ]
                                  |> iview
                                  TextBlock.create [
                                      TextBlock.text (
                                          sprintf "正在查看子代理 · %s%s"
                                              parentRef.Role
                                              (parentRef.TaskId |> Option.map (sprintf " (%s)") |> Option.defaultValue ""))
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
                          WrapPanel.create [
                              WrapPanel.orientation Orientation.Horizontal
                              WrapPanel.itemSpacing 6.
                              WrapPanel.lineSpacing 4.
                              WrapPanel.children (
                                  [ TextBlock.create [
                                        TextBlock.text (sprintf "子代理 (%d)" children.Length)
                                        TextBlock.foreground p.Muted
                                        TextBlock.fontSize Theme.typeScaleMicro.Size
                                        TextBlock.verticalAlignment VerticalAlignment.Center
                                        TextBlock.margin (Thickness(0., 0., 4., 0.))
                                    ]
                                    |> iview ]
                                  @ (children
                                     |> List.map (fun sub ->
                                         let label =
                                             sprintf "%s%s · %s"
                                                 sub.Role
                                                 (sub.TaskId |> Option.map (sprintf " %s") |> Option.defaultValue "")
                                                 (subagentStatusText sub.Status)
                                         Button.create [
                                             Button.classes [ "btn-ghost" ]
                                             Button.padding (Thickness(6., 2.))
                                             Design.Controls.automationName<Button> ("查看子代理 · " + sub.Id)
                                             Control.tip ("点击查看子代理完整轨迹：" + sub.Title)
                                             Button.onClick ((fun _ -> dispatch (SelectThread sub.Id)), SubPatchOptions.OnChangeOf sub.Id)
                                             Button.content (
                                                 StackPanel.create [
                                                     StackPanel.orientation Orientation.Horizontal
                                                     StackPanel.spacing 5.
                                                     StackPanel.children [
                                                         subagentDot p sub.Status
                                                         TextBlock.create [
                                                             TextBlock.text label
                                                             TextBlock.foreground p.TextSecondary
                                                             TextBlock.fontSize Theme.typeScaleMicro.Size
                                                             TextBlock.verticalAlignment VerticalAlignment.Center
                                                         ]
                                                     ]
                                                 ]
                                             )
                                         ]
                                         |> iview)))
                          ]
                      )
                  ]
                  |> iview ]
        let elapsedMs =
            activeTurn
            |> Option.bind (fun turn ->
                Map.tryFind turn.Id model.Timeline.ActiveTurnStartedUtcMs
                |> Option.map (fun started -> max 0L (model.RailUi.NowUtcMs - started)))
        let pulseRow =
            match activeTurn with
            | None -> []
            | Some _ ->
                let steps = latestPlan |> Option.map (fun pl -> pl.Steps) |> Option.defaultValue []
                [ StackPanel.create [
                      StackPanel.orientation Orientation.Horizontal
                      StackPanel.spacing 7.
                      StackPanel.margin (Thickness(4., 0., 4., 2.))
                      StackPanel.children [
                          Icons.viewSemantic Icons.statusGlyph p.RunningDot
                          TextBlock.create [
                              TextBlock.text (pulseText steps elapsedMs)
                              TextBlock.foreground p.RunningDot
                              TextBlock.fontSize Theme.typeScaleCaption.Size
                              TextBlock.fontWeight FontWeight.Medium
                              TextBlock.textTrimming TextTrimming.CharacterEllipsis
                              TextBlock.verticalAlignment VerticalAlignment.Center
                          ]
                      ]
                  ]
                  |> iview ]
        let boardCard =
            match latestPlan with
            | Some plan when showCard ->
                let collapsed = Set.contains thread.Id model.Timeline.CollapsedTaskBoards
                let chevron = if collapsed then Icons.forward else Icons.chevronDown
                let headerSummary = summaryLine plan.Steps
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
                                        Button.onClick ((fun _ -> dispatch (ToggleTaskBoard thread.Id)), SubPatchOptions.OnChangeOf thread.Id)
                                        Button.content (
                                            DockPanel.create [
                                                DockPanel.children [
                                                    Icons.viewSized 12. chevron |> View.withAttrs [ DockPanel.dock Dock.Right ]
                                                    StackPanel.create [
                                                        StackPanel.orientation Orientation.Horizontal
                                                        StackPanel.spacing 8.
                                                        StackPanel.children [
                                                            Icons.viewSemantic Icons.plan p.TextSecondary
                                                            TextBlock.create [
                                                                TextBlock.text "任务"
                                                                TextBlock.foreground p.Text
                                                                TextBlock.fontSize Theme.typeScaleControl.Size
                                                                TextBlock.fontWeight FontWeight.Medium
                                                                TextBlock.verticalAlignment VerticalAlignment.Center
                                                            ]
                                                            TextBlock.create [
                                                                TextBlock.text headerSummary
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
                                  @ (if collapsed then []
                                     else
                                         [ ScrollViewer.create [
                                               ScrollViewer.maxHeight 180.
                                               ScrollViewer.horizontalScrollBarVisibility ScrollBarVisibility.Disabled
                                               ScrollViewer.content (
                                                   StackPanel.create [
                                                       StackPanel.spacing 4.
                                                       StackPanel.margin (Thickness(0., 2., 0., 0.))
                                                       StackPanel.children (plan.Steps |> List.map (stepRow p))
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
                  StackPanel.maxWidth 820.
                  StackPanel.margin (Thickness(24., 4., 24., 2.))
                  StackPanel.spacing 6.
                  StackPanel.children combined
              ]
              |> iview ]
