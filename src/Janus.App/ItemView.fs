module Janus.App.ItemView

open Avalonia
open Avalonia.Controls
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Layout
open Avalonia.Media
open Janus.Ahp

let private iview (value: Avalonia.FuncUI.Types.IView) = value

type Block =
    { Surface: ItemSurface
      Pending: bool
      PlanSteps: PlanStep list }

let block (item: Item) actionable : Block =
    let surface = Item.surface item
    { Surface = surface
      Pending =
        actionable
        && surface.Role = ApprovalView
        && surface.Status = string ApprovalStatus.Pending
        && surface.ApprovalId <> ""
      PlanSteps =
        match item with
        | Item.Plan(_, _, steps) -> steps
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

let private isCode (role: ItemRole) =
    match role with
    | CommandLine | FileEdit | ToolUse -> true
    | _ -> false

let private headerRow (surface: ItemSurface) status (tint: IBrush) =
    DockPanel.create [
        DockPanel.children [
            TextBlock.create [
                DockPanel.dock Dock.Right
                TextBlock.text status
                TextBlock.foreground Theme.muted
                TextBlock.fontSize 11.
                TextBlock.margin (Thickness(10., 0., 0., 0.))
                TextBlock.isVisible (status <> "")
            ]
            TextBlock.create [
                TextBlock.text (roleLabel surface)
                TextBlock.foreground tint
                TextBlock.fontSize 11.
                TextBlock.fontWeight FontWeight.SemiBold
                TextBlock.verticalAlignment VerticalAlignment.Center
            ]
        ]
    ]

let private titleText (surface: ItemSurface) size weight =
    TextBlock.create [
        TextBlock.text surface.Title
        TextBlock.foreground Theme.text
        TextBlock.fontSize size
        TextBlock.fontWeight weight
        TextBlock.textWrapping TextWrapping.Wrap
        TextBlock.isVisible (
            surface.Title <> ""
            && not (surface.Role = Thought && surface.Title = roleLabel surface))
    ]

let private detailText (surface: ItemSurface) size (color: IBrush) =
    TextBlock.create [
        TextBlock.text surface.Detail
        TextBlock.foreground color
        TextBlock.fontSize size
        TextBlock.textWrapping TextWrapping.Wrap
        TextBlock.fontFamily (if isCode surface.Role then Theme.mono else Theme.ui)
        TextBlock.isVisible (surface.Detail <> "" && not (surface.Role = ApprovalView && surface.Detail = surface.Title))
    ]

let private framed (backgroundBrush: IBrush) (borderBrush: IBrush) (thickness: Thickness) (radius: float) (padding: Thickness) (child: IView) =
    Border.create [
        Border.background backgroundBrush
        Border.borderBrush borderBrush
        Border.borderThickness thickness
        Border.cornerRadius radius
        Border.padding padding
        Border.child child
    ]

let private approvalActions (surface: ItemSurface) onAccept onDecline onAcceptForThread =
    let approvalSubscription = SubPatchOptions.OnChangeOf surface.ApprovalId
    WrapPanel.create [
        WrapPanel.orientation Orientation.Horizontal
        WrapPanel.margin (Thickness(0., 8., 0., 0.))
        WrapPanel.isVisible (surface.ApprovalId <> "")
        WrapPanel.children [
            Button.create [
                Button.content "Accept"
                Button.classes [ "evergreen" ]
                Button.padding (Thickness(14., 7.))
                Button.margin (Thickness(0., 0., 8., 6.))
                Button.onClick ((fun _ -> onAccept surface.ApprovalId), approvalSubscription)
            ]
            Button.create [
                Button.content "Decline"
                Button.classes [ "danger" ]
                Button.foreground Theme.danger
                Button.margin (Thickness(0., 0., 8., 6.))
                Button.onClick ((fun _ -> onDecline surface.ApprovalId), approvalSubscription)
            ]
            Button.create [
                Button.content "Accept for thread"
                Button.foreground Theme.muted
                Button.opacity 0.92
                Button.margin (Thickness(0., 0., 0., 6.))
                Button.onClick ((fun _ -> onAcceptForThread surface.ApprovalId), approvalSubscription)
            ]
        ]
    ]

let private pendingApproval (surface: ItemSurface) onAccept onDecline onAcceptForThread =
    framed
        Theme.approval
        Theme.approvalLine
        (Thickness 1.4)
        10.
        (Thickness(14., 12.))
        (StackPanel.create [
            StackPanel.spacing 6.
            StackPanel.children [
                headerRow surface "Action required" Theme.approvalLine
                titleText surface 15.5 FontWeight.SemiBold
                detailText surface 13. Theme.text
                approvalActions surface onAccept onDecline onAcceptForThread
            ]
        ])

let private stepStatusText status =
    match status with
    | PlanStepStatus.InProgress -> "In progress"
    | PlanStepStatus.Completed -> "Done"
    | PlanStepStatus.Pending -> "Pending"

let private stepMarker status =
    match status with
    | PlanStepStatus.InProgress -> "●", Theme.accent
    | PlanStepStatus.Completed -> "✓", Theme.ok
    | PlanStepStatus.Pending -> "○", Theme.muted

let private planStepRow (step: PlanStep) =
    let marker, markerBrush = stepMarker step.Status
    Grid.create [
        Grid.columnDefinitions "16,*,Auto"
        Grid.children [
            TextBlock.create [
                Grid.column 0
                TextBlock.text marker
                TextBlock.foreground markerBrush
                TextBlock.fontSize 11.
                TextBlock.verticalAlignment VerticalAlignment.Center
            ]
            TextBlock.create [
                Grid.column 1
                TextBlock.text step.Label
                TextBlock.foreground Theme.text
                TextBlock.fontSize 13.5
                TextBlock.textWrapping TextWrapping.Wrap
                TextBlock.verticalAlignment VerticalAlignment.Center
            ]
            TextBlock.create [
                Grid.column 2
                TextBlock.text (stepStatusText step.Status)
                TextBlock.foreground Theme.muted
                TextBlock.fontSize 11.
                TextBlock.margin (Thickness(10., 0., 0., 0.))
                TextBlock.verticalAlignment VerticalAlignment.Center
            ]
        ]
    ]
    |> iview
    |> List.singleton

let private planView (surface: ItemSurface) (steps: PlanStep list) =
    let completed = steps |> List.filter (fun step -> step.Status = PlanStepStatus.Completed) |> List.length
    let progress =
        if steps.IsEmpty then ""
        else sprintf "%d / %d done" completed steps.Length
    framed
        Brushes.Transparent
        Theme.line
        (Thickness(2., 0., 0., 0.))
        0.
        (Thickness(10., 2., 0., 2.))
        (StackPanel.create [
            StackPanel.spacing 5.
            StackPanel.children (
                [ headerRow surface progress Theme.muted
                  titleText surface 14. FontWeight.SemiBold ]
                @ (steps |> List.collect planStepRow))
        ])

let private compactRow (surface: ItemSurface) (statusOverride: string option) =
    let status =
        match statusOverride with
        | Some value -> value
        | None -> surface.Status
    framed
        Brushes.Transparent
        Theme.line
        (Thickness(2., 0., 0., 0.))
        0.
        (Thickness(10., 2., 0., 2.))
        (StackPanel.create [
            StackPanel.spacing 4.
            StackPanel.children [
                headerRow surface status Theme.muted
                titleText surface 12.5 FontWeight.Medium
                detailText surface 12. Theme.muted
            ]
        ])

let view (block: Block) (onAccept: string -> unit) (onDecline: string -> unit) (onAcceptForThread: string -> unit) =
    let surface = block.Surface
    match surface.Role with
    | UserText ->
        Border.create [
            Border.horizontalAlignment HorizontalAlignment.Right
            Border.maxWidth 620.
            Border.background Theme.user
            Border.cornerRadius 12.
            Border.padding (Thickness(13., 9.))
            Border.child (
                StackPanel.create [
                    StackPanel.spacing 4.
                    StackPanel.children [
                        TextBlock.create [
                            TextBlock.text (roleLabel surface)
                            TextBlock.foreground Theme.muted
                            TextBlock.fontSize 11.
                            TextBlock.fontWeight FontWeight.SemiBold
                        ]
                        detailText surface 14. Theme.text
                    ]
                ]
            )
        ]
    | AgentText ->
        Border.create [
            Border.background Brushes.Transparent
            Border.padding (Thickness(0., 2.))
            Border.child (
                StackPanel.create [
                    StackPanel.spacing 5.
                    StackPanel.children [
                        TextBlock.create [
                            TextBlock.text (roleLabel surface)
                            TextBlock.foreground Theme.accent
                            TextBlock.fontSize 11.
                            TextBlock.fontWeight FontWeight.SemiBold
                        ]
                        detailText surface 15.5 Theme.text
                    ]
                ]
            )
        ]
    | ApprovalView when block.Pending ->
        pendingApproval surface onAccept onDecline onAcceptForThread
    | ApprovalView when surface.Status = string ApprovalStatus.Pending ->
        compactRow surface (Some "Not active")
    | ApprovalView ->
        compactRow surface None
    | PlanView ->
        planView surface block.PlanSteps
    | Thought | CommandLine | FileEdit | ToolUse | Compact ->
        compactRow surface None
