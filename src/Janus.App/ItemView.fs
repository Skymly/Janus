module Janus.App.ItemView

open System
open Avalonia
open Avalonia.Controls
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Layout
open Avalonia.Media
open Janus.Ahp
open Janus.App.Design.Controls


type Block =
    { Surface: ItemSurface
      Pending: bool
      PlanSteps: PlanStep list }

let approvalExpired (item: Item) actionable =
    match item with
    | Approval(_,_,_,_,ApprovalStatus.Pending) -> not actionable
    | _ -> false

let block (item: Item) actionable : Block =
    let surface = Item.surface item
    { Surface = if approvalExpired item actionable then { surface with Status = "Not active" } else surface
      Pending =
        actionable
        && surface.Role = ApprovalView
        && surface.Status = string ApprovalStatus.Pending
        && surface.ApprovalId <> ""
      PlanSteps =
        match item with
        | Item.Plan(_, _, steps) -> List.map PlanStep.normalize steps
        | _ -> [] }

let roleLabel (surface: ItemSurface) =
    match surface.Role with
    | UserText -> "You"
    | AgentText -> "Janus"
    | Thought -> "Reasoning"
    | CommandLine -> "Command"
    | FileEdit -> "File"
    | ToolUse -> "Tool"
    | PlanView -> "Plan"
    | Compact -> "Compact"
    | ApprovalView -> "Approval"

let private framed (backgroundBrush: IBrush) (borderBrush: IBrush) (thickness: Thickness) (radius: float) (padding: Thickness) (child: IView) =
    Border.create [
        Border.background backgroundBrush
        Border.borderBrush borderBrush
        Border.borderThickness thickness
        Border.cornerRadius radius
        Border.padding padding
        Border.child child
    ]

let private approvalActions (p: Theme.Palette) (surface: ItemSurface) onAccept onDecline onAcceptForTurn onAcceptForSession =
    let approvalSubscription = SubPatchOptions.OnChangeOf surface.ApprovalId
    WrapPanel.create [
        WrapPanel.orientation Orientation.Horizontal
        WrapPanel.margin (Thickness(0., 8., 0., 0.))
        WrapPanel.isVisible (surface.ApprovalId <> "")
        WrapPanel.children [
            primaryButton ("允许一次 · " + surface.ApprovalId) [
                Button.content "允许一次"
                Button.padding (Thickness(14., 7.))
                Button.margin (Thickness(0., 0., 8., 4.))
                Button.onClick ((fun _ -> onAccept surface.ApprovalId), approvalSubscription)
            ]
            if not (surface.Title.StartsWith("[仅本次]", System.StringComparison.Ordinal)) then
                subtleButton ("本轮允许同类操作 · " + surface.ApprovalId) [
                    Button.content "本轮允许同类操作"
                    Button.padding (Thickness(11., 7.))
                    Button.margin (Thickness(0., 0., 8., 4.))
                    Button.onClick ((fun _ -> onAcceptForTurn surface.ApprovalId), approvalSubscription)
                ]
            subtleButton ("本对话允许同类操作 · " + surface.ApprovalId) [
                Button.isVisible (not (surface.Title.StartsWith("[仅本次]", System.StringComparison.Ordinal)))
                Button.content "本对话允许同类操作，含后续轮次"
                Button.padding (Thickness(11., 7.))
                Button.margin (Thickness(0., 0., 8., 4.))
                Button.onClick ((fun _ -> onAcceptForSession surface.ApprovalId), approvalSubscription)
            ]
            dangerButton ("拒绝 · " + surface.ApprovalId) [
                Button.content "拒绝"
                Button.padding (Thickness(11., 7.))
                Button.margin (Thickness(0., 0., 0., 4.))
                Button.onClick ((fun _ -> onDecline surface.ApprovalId), approvalSubscription)
            ]
        ]
    ]

let private pendingApproval (p: Theme.Palette) (surface: ItemSurface) onAccept onDecline onAcceptForTurn onAcceptForSession =
    let badge =
        if String.IsNullOrWhiteSpace surface.Kind then "待审批"
        else surface.Kind
    let detailVisible =
        not (String.IsNullOrWhiteSpace surface.Detail)
        && surface.Detail <> surface.Title
    framed
        p.ApprovalBg
        p.ApprovalBorder
        (Thickness 1.5)
        12.
        (Thickness(14., 12.))
        (StackPanel.create [
            StackPanel.spacing 6.
            StackPanel.children [
                DockPanel.create [
                    DockPanel.children [
                        Border.create [
                            DockPanel.dock Dock.Right
                            Border.background p.WarningSoft
                            Border.cornerRadius 6.
                            Border.padding (Thickness(8., 2.))
                            Border.child (
                                TextBlock.create [
                                    TextBlock.text badge
                                    TextBlock.foreground p.Warning
                                    TextBlock.fontSize 11.
                                    TextBlock.fontWeight FontWeight.SemiBold
                                ]
                            )
                        ]
                        TextBlock.create [
                            TextBlock.text "需要你的批准"
                            TextBlock.foreground p.Warning
                            TextBlock.fontSize 11.5
                            TextBlock.fontWeight FontWeight.SemiBold
                            TextBlock.verticalAlignment VerticalAlignment.Center
                        ]
                    ]
                ]
                SelectableTextBlock.create [
                    SelectableTextBlock.text surface.Title
                    SelectableTextBlock.foreground p.Text
                    SelectableTextBlock.fontSize 14.5
                    SelectableTextBlock.fontWeight FontWeight.SemiBold
                    SelectableTextBlock.textWrapping TextWrapping.Wrap
                ]
                SelectableTextBlock.create [
                    SelectableTextBlock.text surface.Detail
                    SelectableTextBlock.foreground p.TextSecondary
                    SelectableTextBlock.fontSize 13.
                    SelectableTextBlock.fontFamily Theme.mono
                    SelectableTextBlock.textWrapping TextWrapping.Wrap
                    SelectableTextBlock.isVisible detailVisible
                ]
                approvalActions p surface onAccept onDecline onAcceptForTurn onAcceptForSession
            ]
        ])

let private stepStatusText status =
    match status with
    | PlanStepStatus.InProgress -> "进行中"
    | PlanStepStatus.Completed -> "已完成"
    | PlanStepStatus.Blocked -> "阻塞"
    | PlanStepStatus.Failed -> "失败"
    | PlanStepStatus.Pending -> "待处理"

let private stepMarker (p: Theme.Palette) status =
    match status with
    | PlanStepStatus.InProgress -> Icons.runningGlyph, (p.RunningDot :> IBrush)
    | PlanStepStatus.Completed -> Icons.check, (p.Success :> IBrush)
    | PlanStepStatus.Blocked -> Icons.blockedGlyph, (p.Warning :> IBrush)
    | PlanStepStatus.Failed -> Icons.close, (p.Danger :> IBrush)
    | PlanStepStatus.Pending -> Icons.ring, (p.Muted :> IBrush)

let private planStepRow (p: Theme.Palette) (step: PlanStep) =
    let marker, markerBrush = stepMarker p step.Status
    let textBrush : IBrush =
        match step.Status with
        | PlanStepStatus.Completed -> p.Muted :> IBrush
        | PlanStepStatus.Failed -> p.Danger :> IBrush
        | _ -> p.Text :> IBrush
    let metaParts =
        [ match step.Owner with
          | Some owner when not (String.IsNullOrWhiteSpace owner) -> yield owner
          | _ -> ()
          if not step.BlockedBy.IsEmpty then
              yield "等待 " + String.concat ", " step.BlockedBy
          match step.Note with
          | Some note when not (String.IsNullOrWhiteSpace note) -> yield note
          | _ -> () ]
    Grid.create [
        Grid.columnDefinitions "18,*,Auto"
        Grid.children [
            Icons.viewSemantic marker markerBrush |> View.withAttrs [ Grid.column 0; Control.verticalAlignment VerticalAlignment.Top; Control.margin (Thickness(0., 3., 0., 0.)) ]
            StackPanel.create [
                Grid.column 1
                StackPanel.spacing 2.
                StackPanel.children [
                    SelectableTextBlock.create [
                        SelectableTextBlock.text step.Label
                        SelectableTextBlock.foreground textBrush
                        SelectableTextBlock.fontSize 13.
                        SelectableTextBlock.textWrapping TextWrapping.Wrap
                        SelectableTextBlock.verticalAlignment VerticalAlignment.Center
                    ]
                    if not metaParts.IsEmpty then
                        TextBlock.create [
                            TextBlock.text (String.concat " · " metaParts)
                            TextBlock.foreground p.Muted
                            TextBlock.fontSize 11.
                            TextBlock.textWrapping TextWrapping.Wrap
                        ]
                ]
            ]
            TextBlock.create [
                Grid.column 2
                TextBlock.text (stepStatusText step.Status)
                TextBlock.foreground (
                    match step.Status with
                    | PlanStepStatus.Blocked -> p.Warning :> IBrush
                    | PlanStepStatus.Failed -> p.Danger :> IBrush
                    | _ -> p.Muted :> IBrush)
                TextBlock.fontSize 11.
                TextBlock.margin (Thickness(10., 2., 0., 0.))
                TextBlock.verticalAlignment VerticalAlignment.Top
            ]
        ]
    ]
    |> iview
    |> List.singleton

let private planView (p: Theme.Palette) (surface: ItemSurface) (steps: PlanStep list) =
    let completed = steps |> List.filter (fun step -> step.Status = PlanStepStatus.Completed) |> List.length
    let progress =
        if steps.IsEmpty then ""
        else sprintf "%d / %d 已完成" completed steps.Length
    let ratio =
        if steps.IsEmpty then 0.
        else float completed / float steps.Length
    framed
        p.SurfaceRaised
        p.BorderHairline
        (Thickness 1.)
        Theme.RadiusLg
        (Thickness(13., 10.))
        (StackPanel.create [
            StackPanel.spacing 7.
            StackPanel.children (
                [ DockPanel.create [
                      DockPanel.children [
                          Border.create [
                              DockPanel.dock Dock.Right
                              Border.background p.AccentSoft
                              Border.cornerRadius 99.
                              Border.padding (Thickness(8., 2.))
                              Border.isVisible (progress <> "")
                              Border.child (
                                  TextBlock.create [
                                      TextBlock.text progress
                                      TextBlock.foreground p.Accent
                                      TextBlock.fontSize 11.
                                      TextBlock.fontWeight FontWeight.SemiBold
                                  ]
                              )
                          ]
                          StackPanel.create [
                              StackPanel.orientation Orientation.Horizontal
                              StackPanel.spacing 6.
                              StackPanel.children [
                                  TextBlock.create [
                                      TextBlock.text "计划"
                                      TextBlock.foreground p.Accent
                                      TextBlock.fontSize 11.5
                                      TextBlock.fontWeight FontWeight.SemiBold
                                      TextBlock.verticalAlignment VerticalAlignment.Center
                                  ]
                                  TextBlock.create [
                                      TextBlock.text surface.Title
                                      TextBlock.foreground p.Text
                                      TextBlock.fontSize 13.5
                                      TextBlock.fontWeight FontWeight.SemiBold
                                      TextBlock.isVisible (surface.Title <> "")
                                      TextBlock.verticalAlignment VerticalAlignment.Center
                                  ]
                              ]
                          ]
                      ]
                  ]
                  |> iview
                  Grid.create [
                      Grid.height 4.
                      Grid.isVisible (not steps.IsEmpty)
                      Grid.children [
                          Border.create [
                              Border.background p.SurfaceAlt
                              Border.cornerRadius 2.
                          ]
                          ProgressBar.create [
                              ProgressBar.minimum 0.
                              ProgressBar.maximum 1.
                              ProgressBar.value ratio
                              ProgressBar.height 4.
                              ProgressBar.foreground p.Accent
                              ProgressBar.background Brushes.Transparent
                          ]
                      ]
                  ]
                  |> iview ]
                @ (steps |> List.collect (planStepRow p)))
        ])

let private activityVerb (surface: ItemSurface) =
    match surface.Role with
    | Thought -> "推理"
    | CommandLine -> "执行"
    | FileEdit -> "编辑"
    | ToolUse -> "工具"
    | Compact -> "压缩"
    | ApprovalView -> "审批"
    | _ -> roleLabel surface

let statusText = function
    | "Running" | "InProgress" -> "执行中"
    | "Pending" -> "待处理"
    | "Queued" -> "已排队"
    | "Completed" -> "已完成"
    | "Failed" -> "失败"
    | "Aborted" -> "已停止"
    | "Unknown" -> "状态未知"
    | "Unverified" -> "未核实"
    | "ReviewNeeded" -> "核验汇总"
    | "Applied" -> "已应用"
    | "Accepted" -> "已允许"
    | "AcceptedForTurn" -> "本轮已允许同类操作"
    | "ThreadGrant" -> "复用对话授权"
    | "TurnGrant" -> "复用本轮授权"
    | "ModeGrant" -> "模式默认授权"
    | "FullAccess" -> "完全访问"
    | "AcceptedForSession" -> "已在此对话中允许"
    | "AutoApproved" | "AssistApproved" -> "已自动批准"
    | "Declined" -> "已拒绝"
    | "Not active" -> "已失效"
    | value -> value

let private activityGlyph (p: Theme.Palette) (surface: ItemSurface) : Geometry * IBrush =
    match surface.Status with
    | "Running" | "InProgress" | "Pending" -> Icons.statusGlyph, (p.RunningDot :> IBrush)
    | "Unverified" -> Icons.ring, (p.Warning :> IBrush)
    | "Failed" | "Declined" | "Not active" -> Icons.close, (p.Danger :> IBrush)
    | "Completed" | "Applied" | "Accepted" | "AcceptedForSession" | "AcceptedForTurn" | "ThreadGrant" | "TurnGrant" | "ModeGrant" | "FullAccess" | "AutoApproved" | "AssistApproved" -> Icons.check, (p.Success :> IBrush)
    | _ -> Icons.ring, (p.Muted :> IBrush)

let private activityHeaderTitle (surface: ItemSurface) =
    match surface.Role with
    | Thought ->
        let first =
            surface.Detail.Replace("\r", "").Split('\n')
            |> Array.tryHead
            |> Option.defaultValue "Reasoning"
            |> fun s -> s.Trim()
        if first = "" then "Reasoning" else first
    | Compact ->
        if String.IsNullOrWhiteSpace surface.Detail then "Compacted conversation"
        else (surface.Detail.Replace("\r", "").Split('\n')[0]).Trim()
    | _ ->
        if String.IsNullOrWhiteSpace surface.Title then roleLabel surface
        else surface.Title.Replace("\r", "").Replace("\n", " ").Trim()

let private activityBody (p: Theme.Palette) (surface: ItemSurface) (onCopy: string -> unit) =
    match surface.Role with
    | FileEdit ->
        DiffView.render p surface.Detail
    | CommandLine | ToolUse ->
        let hasArgs = not (String.IsNullOrWhiteSpace surface.Kind)
        let hasOut = not (String.IsNullOrWhiteSpace surface.Detail)
        let copyPayload =
            if hasOut then surface.Detail
            elif hasArgs then surface.Title + " " + surface.Kind
            else surface.Title
        Border.create [
            Border.background p.CodeBg
            Border.borderBrush p.Line
            Border.borderThickness (Thickness 1.)
            Border.cornerRadius 7.
            Border.padding (Thickness(10., 8.))
            Border.child (
                StackPanel.create [
                    StackPanel.spacing 5.
                    StackPanel.children [
                        DockPanel.create [
                            DockPanel.children [
                                Button.create [
                                    DockPanel.dock Dock.Right
                                    Button.classes [ "btn-ghost" ]
                                    Button.content "复制"
                                    Button.fontSize 10.5
                                    Button.padding (Thickness(6., 2.))
                                    Button.onClick ((fun _ -> onCopy copyPayload), SubPatchOptions.OnChangeOf copyPayload)
                                ]
                                SelectableTextBlock.create [
                                    SelectableTextBlock.text (if hasArgs then surface.Title + " " + surface.Kind else surface.Title)
                                    SelectableTextBlock.fontFamily Theme.mono
                                    SelectableTextBlock.fontSize 11.5
                                    SelectableTextBlock.foreground p.Text
                                    SelectableTextBlock.textWrapping TextWrapping.Wrap
                                ]
                            ]
                        ]
                        ScrollViewer.create [
                            ScrollViewer.maxHeight 220.
                            ScrollViewer.horizontalScrollBarVisibility Primitives.ScrollBarVisibility.Auto
                            ScrollViewer.verticalScrollBarVisibility Primitives.ScrollBarVisibility.Auto
                            ScrollViewer.isVisible hasOut
                            ScrollViewer.content (
                                SelectableTextBlock.create [
                                    SelectableTextBlock.text surface.Detail
                                    SelectableTextBlock.fontFamily Theme.mono
                                    SelectableTextBlock.fontSize 11.5
                                    SelectableTextBlock.foreground p.TextSecondary
                                ]
                            )
                        ]
                    ]
                ]
            )
        ]
        |> iview
    | Thought | Compact | ApprovalView | _ ->
        Border.create [
            Border.borderBrush p.LineStrong
            Border.borderThickness (Thickness(2., 0., 0., 0.))
            Border.padding (Thickness(10., 2., 0., 2.))
            Border.child (
                SelectableTextBlock.create [
                    SelectableTextBlock.text (if String.IsNullOrWhiteSpace surface.Detail then surface.Title else surface.Detail)
                    SelectableTextBlock.foreground p.Muted
                    SelectableTextBlock.fontSize 12.5
                    SelectableTextBlock.textWrapping TextWrapping.Wrap
                ]
            )
        ]
        |> iview

let private collapsibleActivity (p: Theme.Palette) (surface: ItemSurface) (statusOverride: string option) (expanded: bool) (onToggle: string -> unit) (onCopy: string -> unit) =
    let effectiveStatus =
        match statusOverride with
        | Some s -> s
        | None -> TurnActivity.displayStatus surface
    let surfaceWithStatus = { surface with Status = effectiveStatus }
    let glyph, glyphBrush = activityGlyph p surfaceWithStatus
    let isRunning = effectiveStatus = "Running" || effectiveStatus = "InProgress"
    let showBody = expanded || isRunning
    let hasBody =
        not (String.IsNullOrWhiteSpace surface.Detail)
        || (surface.Role = ToolUse && not (String.IsNullOrWhiteSpace surface.Kind))
    let chevron = if showBody then Icons.chevronDown else Icons.forward
    StackPanel.create [
        StackPanel.spacing 4.
        StackPanel.children [
            Button.create [
                Button.horizontalAlignment HorizontalAlignment.Stretch
                Button.horizontalContentAlignment HorizontalAlignment.Stretch
                Button.classes [ "btn-ghost" ]
                Button.cornerRadius 6.
                Button.padding (Thickness(6., 4.))
                Button.isHitTestVisible hasBody
                Button.onClick ((fun _ -> if hasBody then onToggle surface.Id), SubPatchOptions.OnChangeOf (surface.Id, hasBody))
                Button.content (
                    Grid.create [
                        Grid.columnDefinitions "16,Auto,*,Auto,Auto,14"
                        Grid.children [
                            Icons.viewSemantic glyph glyphBrush |> View.withAttrs [ Grid.column 0 ]
                            TextBlock.create [
                                Grid.column 1
                                TextBlock.text (activityVerb surfaceWithStatus)
                                TextBlock.foreground p.Muted
                                TextBlock.fontSize 12.
                                TextBlock.fontWeight FontWeight.Medium
                                TextBlock.margin (Thickness(0., 0., 6., 0.))
                                TextBlock.verticalAlignment VerticalAlignment.Center
                            ]
                            TextBlock.create [
                                Grid.column 2
                                TextBlock.text (activityHeaderTitle surfaceWithStatus)
                                TextBlock.foreground p.TextSecondary
                                TextBlock.fontSize 12.
                                TextBlock.fontFamily (if surface.Role = CommandLine || surface.Role = FileEdit then Theme.mono else Theme.ui)
                                TextBlock.maxLines 1
                                TextBlock.textWrapping TextWrapping.NoWrap
                                TextBlock.textTrimming TextTrimming.CharacterEllipsis
                                TextBlock.verticalAlignment VerticalAlignment.Center
                            ]
                            if surface.Role = FileEdit then
                                DiffView.badge p (DiffView.stats surface.Detail) |> View.withAttrs [ Grid.column 3 ]
                            TextBlock.create [
                                Grid.column 4
                                TextBlock.text (statusText effectiveStatus)
                                TextBlock.foreground p.Muted
                                TextBlock.fontSize 11.
                                TextBlock.margin (Thickness(8., 0., 0., 0.))
                                TextBlock.isVisible (effectiveStatus <> "" && effectiveStatus <> "Completed" && effectiveStatus <> "Applied")
                                TextBlock.verticalAlignment VerticalAlignment.Center
                            ]
                            if hasBody then Icons.view chevron |> View.withAttrs [ Grid.column 5 ]
                        ]
                    ]
                )
            ]
            Border.create [
                Border.margin (Thickness(8., 0., 0., 4.))
                Border.borderBrush p.LineStrong
                Border.borderThickness (Thickness(1., 0., 0., 0.))
                Border.padding (Thickness(12., 1., 0., 3.))
                Border.isVisible (showBody && hasBody)
                Border.child (activityBody p surfaceWithStatus onCopy)
            ]
        ]
    ]
    |> iview

let viewStyledWithFiles onFile (onAcceptForTurn: string -> unit)
    (p: Theme.Palette)
    (expanded: bool)
    (onToggle: string -> unit)
    (onCopy: string -> unit)
    (block: Block)
    (onAccept: string -> unit)
    (onDecline: string -> unit)
    (onAcceptForSession: string -> unit)
    : IView =
    let surface = block.Surface
    match surface.Role with
    | UserText ->
        StackPanel.create [
            StackPanel.horizontalAlignment HorizontalAlignment.Right
            StackPanel.background Brushes.Transparent
            StackPanel.spacing 2.
            StackPanel.classes [ "user-message" ]
            StackPanel.children [
                Border.create [
                    Border.horizontalAlignment HorizontalAlignment.Right
                    Border.maxWidth 620.
                    Border.background p.UserBubble
                    Border.borderBrush p.BorderHairline
                    Border.borderThickness (Thickness 1.)
                    Border.cornerRadius Theme.RadiusBubble
                    Border.child (
                        SelectableTextBlock.create [
                            SelectableTextBlock.text surface.Detail
                            SelectableTextBlock.padding (Thickness(14., 10.))
                            SelectableTextBlock.background Brushes.Transparent
                            SelectableTextBlock.foreground p.Text
                            SelectableTextBlock.fontSize Theme.typeScaleBody.Size
                            SelectableTextBlock.lineHeight Theme.typeScaleBody.LineHeight
                            SelectableTextBlock.textWrapping TextWrapping.Wrap
                        ]
                    )
                ]
                |> iview
                StackPanel.create [
                    StackPanel.horizontalAlignment HorizontalAlignment.Right
                    StackPanel.orientation Orientation.Horizontal
                    StackPanel.spacing 4.
                    StackPanel.margin (Thickness(0., 0., 2., 0.))
                    StackPanel.children [
                        Button.create [
                            Button.content (Icons.viewSized 14. Icons.copyGlyph)
                            Button.classes [ "btn-icon"; "user-message-action" ]
                            Design.Controls.automationName<Button> "复制消息"
                            Control.tip "复制消息"
                            Button.onClick ((fun _ -> onCopy surface.Detail), SubPatchOptions.OnChangeOf surface.Detail)
                        ]
                        |> iview
                    ]
                ]
                |> iview
            ]
        ]
        |> iview
    | AgentText ->
        Border.create [
            Border.background Brushes.Transparent
            Border.padding (Thickness(0., 2.))
            Border.child (MarkdownView.renderWithFiles onFile p onCopy surface.Detail)
        ]
        |> iview
    | ApprovalView when block.Pending ->
        pendingApproval p surface onAccept onDecline onAcceptForTurn onAcceptForSession |> iview
    | ApprovalView when surface.Status = "Not active" ->
        collapsibleActivity p surface (Some "Not active") expanded onToggle onCopy
    | ApprovalView ->
        collapsibleActivity p surface None expanded onToggle onCopy
    | PlanView ->
        planView p surface block.PlanSteps |> iview
    | Thought | CommandLine | FileEdit | ToolUse | Compact ->
        collapsibleActivity p surface None expanded onToggle onCopy

let viewStyled = viewStyledWithFiles None ignore

let view (block: Block) (onAccept: string -> unit) (onDecline: string -> unit) (onAcceptForSession: string -> unit) =
    viewStyled (Theme.current ()) false ignore ignore block onAccept onDecline onAcceptForSession
