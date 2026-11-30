module Janus.App.ItemView

open System
open Avalonia
open Avalonia.Controls
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Layout
open Avalonia.Media
open Janus.Ahp

let private iview (value: IView) = value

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

let private framed (backgroundBrush: IBrush) (borderBrush: IBrush) (thickness: Thickness) (radius: float) (padding: Thickness) (child: IView) =
    Border.create [
        Border.background backgroundBrush
        Border.borderBrush borderBrush
        Border.borderThickness thickness
        Border.cornerRadius radius
        Border.padding padding
        Border.child child
    ]

let private approvalActions (p: Theme.Palette) (surface: ItemSurface) onAccept onDecline onAcceptForThread =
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
                Button.margin (Thickness(0., 0., 8., 4.))
                Button.onClick ((fun _ -> onAccept surface.ApprovalId), approvalSubscription)
            ]
            Button.create [
                Button.content "Accept for thread"
                Button.classes [ "subtle" ]
                Button.padding (Thickness(11., 7.))
                Button.margin (Thickness(0., 0., 8., 4.))
                Button.onClick ((fun _ -> onAcceptForThread surface.ApprovalId), approvalSubscription)
            ]
            Button.create [
                Button.content "Decline"
                Button.classes [ "danger" ]
                Button.foreground p.Danger
                Button.padding (Thickness(11., 7.))
                Button.margin (Thickness(0., 0., 0., 4.))
                Button.onClick ((fun _ -> onDecline surface.ApprovalId), approvalSubscription)
            ]
        ]
    ]

let private pendingApproval (p: Theme.Palette) (surface: ItemSurface) onAccept onDecline onAcceptForThread =
    let badge =
        if String.IsNullOrWhiteSpace surface.Kind then "Action required"
        else surface.Kind + " · Action required"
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
                            Border.background p.SurfaceAlt
                            Border.cornerRadius 99.
                            Border.padding (Thickness(8., 2.))
                            Border.child (
                                TextBlock.create [
                                    TextBlock.text badge
                                    TextBlock.foreground p.ApprovalBorder
                                    TextBlock.fontSize 11.
                                    TextBlock.fontWeight FontWeight.SemiBold
                                ]
                            )
                        ]
                        TextBlock.create [
                            TextBlock.text (roleLabel surface)
                            TextBlock.foreground p.ApprovalBorder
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
                approvalActions p surface onAccept onDecline onAcceptForThread
            ]
        ])

let private stepStatusText status =
    match status with
    | PlanStepStatus.InProgress -> "In progress"
    | PlanStepStatus.Completed -> "Done"
    | PlanStepStatus.Pending -> "Pending"

let private stepMarker (p: Theme.Palette) status =
    match status with
    | PlanStepStatus.InProgress -> "●", (p.RunningDot :> IBrush)
    | PlanStepStatus.Completed -> "✓", (p.Accent :> IBrush)
    | PlanStepStatus.Pending -> "○", (p.Muted :> IBrush)

let private planStepRow (p: Theme.Palette) (step: PlanStep) =
    let marker, markerBrush = stepMarker p step.Status
    let textBrush : IBrush =
        match step.Status with
        | PlanStepStatus.Completed -> p.Muted :> IBrush
        | _ -> p.Text :> IBrush
    Grid.create [
        Grid.columnDefinitions "18,*,Auto"
        Grid.children [
            TextBlock.create [
                Grid.column 0
                TextBlock.text marker
                TextBlock.foreground markerBrush
                TextBlock.fontSize 12.
                TextBlock.verticalAlignment VerticalAlignment.Center
            ]
            SelectableTextBlock.create [
                Grid.column 1
                SelectableTextBlock.text step.Label
                SelectableTextBlock.foreground textBrush
                SelectableTextBlock.fontSize 13.
                SelectableTextBlock.textWrapping TextWrapping.Wrap
                SelectableTextBlock.verticalAlignment VerticalAlignment.Center
            ]
            TextBlock.create [
                Grid.column 2
                TextBlock.text (stepStatusText step.Status)
                TextBlock.foreground p.Muted
                TextBlock.fontSize 11.
                TextBlock.margin (Thickness(10., 0., 0., 0.))
                TextBlock.verticalAlignment VerticalAlignment.Center
            ]
        ]
    ]
    |> iview
    |> List.singleton

let private planView (p: Theme.Palette) (surface: ItemSurface) (steps: PlanStep list) =
    let completed = steps |> List.filter (fun step -> step.Status = PlanStepStatus.Completed) |> List.length
    let progress =
        if steps.IsEmpty then ""
        else sprintf "%d / %d done" completed steps.Length
    let ratio =
        if steps.IsEmpty then 0.
        else float completed / float steps.Length
    framed
        p.Card
        p.Line
        (Thickness 1.)
        10.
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
                                      TextBlock.text "Plan"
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
    | Thought -> "Thought"
    | CommandLine -> "Ran"
    | FileEdit -> "Edited"
    | ToolUse -> "Tool"
    | Compact -> "Compacted"
    | ApprovalView -> "Approval"
    | _ -> roleLabel surface

let private activityGlyph (p: Theme.Palette) (surface: ItemSurface) : string * IBrush =
    match surface.Status with
    | "Running" | "InProgress" | "Pending" -> "●", (p.RunningDot :> IBrush)
    | "Failed" | "Declined" | "Not active" -> "✕", (p.Danger :> IBrush)
    | "Completed" | "Applied" | "Accepted" | "AcceptedForSession" | "AutoApproved" | "AssistApproved" -> "✓", (p.Accent :> IBrush)
    | _ -> "◇", (p.Muted :> IBrush)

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
                                    Button.content "Copy"
                                    Button.fontSize 10.5
                                    Button.padding (Thickness(6., 2.))
                                    Button.onClick (fun _ -> onCopy copyPayload)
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
        | None -> surface.Status
    let surfaceWithStatus = { surface with Status = effectiveStatus }
    let glyph, glyphBrush = activityGlyph p surfaceWithStatus
    let isRunning = effectiveStatus = "Running" || effectiveStatus = "InProgress"
    let showBody = expanded || isRunning
    let diffStats =
        if surface.Role = FileEdit then DiffView.formatStats (DiffView.stats surface.Detail)
        else ""
    let hasBody =
        not (String.IsNullOrWhiteSpace surface.Detail)
        || (surface.Role = ToolUse && not (String.IsNullOrWhiteSpace surface.Kind))
    let chevron = if not hasBody then "" elif showBody then "▾" else "▸"
    StackPanel.create [
        StackPanel.spacing 4.
        StackPanel.children [
            Button.create [
                Button.horizontalAlignment HorizontalAlignment.Stretch
                Button.horizontalContentAlignment HorizontalAlignment.Stretch
                Button.background Brushes.Transparent
                Button.borderThickness 0.
                Button.cornerRadius 6.
                Button.padding (Thickness(6., 4.))
                Button.onClick (fun _ -> if hasBody then onToggle surface.Id)
                Button.content (
                    Grid.create [
                        Grid.columnDefinitions "16,Auto,*,Auto,Auto,14"
                        Grid.children [
                            TextBlock.create [
                                Grid.column 0
                                TextBlock.text glyph
                                TextBlock.foreground glyphBrush
                                TextBlock.fontSize 11.
                                TextBlock.verticalAlignment VerticalAlignment.Center
                            ]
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
                            TextBlock.create [
                                Grid.column 3
                                TextBlock.text diffStats
                                TextBlock.foreground p.Accent
                                TextBlock.fontFamily Theme.mono
                                TextBlock.fontSize 11.
                                TextBlock.margin (Thickness(8., 0., 0., 0.))
                                TextBlock.isVisible (diffStats <> "")
                                TextBlock.verticalAlignment VerticalAlignment.Center
                            ]
                            TextBlock.create [
                                Grid.column 4
                                TextBlock.text effectiveStatus
                                TextBlock.foreground p.Muted
                                TextBlock.fontSize 11.
                                TextBlock.margin (Thickness(8., 0., 0., 0.))
                                TextBlock.isVisible (effectiveStatus <> "" && effectiveStatus <> "Completed" && effectiveStatus <> "Applied")
                                TextBlock.verticalAlignment VerticalAlignment.Center
                            ]
                            TextBlock.create [
                                Grid.column 5
                                TextBlock.text chevron
                                TextBlock.foreground p.Muted
                                TextBlock.fontSize 11.
                                TextBlock.horizontalAlignment HorizontalAlignment.Right
                                TextBlock.verticalAlignment VerticalAlignment.Center
                            ]
                        ]
                    ]
                )
            ]
            Border.create [
                Border.margin (Thickness(18., 0., 0., 4.))
                Border.isVisible (showBody && hasBody)
                Border.child (activityBody p surfaceWithStatus onCopy)
            ]
        ]
    ]
    |> iview

let viewStyled
    (p: Theme.Palette)
    (expanded: bool)
    (onToggle: string -> unit)
    (onCopy: string -> unit)
    (block: Block)
    (onAccept: string -> unit)
    (onDecline: string -> unit)
    (onAcceptForThread: string -> unit)
    : IView =
    let surface = block.Surface
    match surface.Role with
    | UserText ->
        Border.create [
            Border.horizontalAlignment HorizontalAlignment.Right
            Border.maxWidth 640.
            Border.background p.UserBubble
            Border.borderBrush p.UserBubbleBorder
            Border.borderThickness (Thickness 1.)
            Border.cornerRadius 14.
            Border.padding (Thickness(14., 10.))
            Border.child (
                SelectableTextBlock.create [
                    SelectableTextBlock.text surface.Detail
                    SelectableTextBlock.foreground p.Text
                    SelectableTextBlock.fontSize 14.
                    SelectableTextBlock.lineHeight 21.
                    SelectableTextBlock.textWrapping TextWrapping.Wrap
                ]
            )
        ]
        |> iview
    | AgentText ->
        Border.create [
            Border.background Brushes.Transparent
            Border.padding (Thickness(0., 4.))
            Border.child (
                StackPanel.create [
                    StackPanel.spacing 6.
                    StackPanel.children [
                        DockPanel.create [
                            DockPanel.children [
                                Button.create [
                                    DockPanel.dock Dock.Right
                                    Button.content "Copy"
                                    Button.fontSize 11.
                                    Button.padding (Thickness(7., 2.))
                                    Button.foreground p.Muted
                                    Control.tip "Copy response"
                                    Button.onClick (fun _ -> onCopy surface.Detail)
                                ]
                                StackPanel.create [
                                    StackPanel.orientation Orientation.Horizontal
                                    StackPanel.spacing 6.
                                    StackPanel.children [
                                        Border.create [
                                            Border.width 7.
                                            Border.height 7.
                                            Border.cornerRadius 4.
                                            Border.background p.Accent
                                            Border.verticalAlignment VerticalAlignment.Center
                                        ]
                                        TextBlock.create [
                                            TextBlock.text (roleLabel surface)
                                            TextBlock.foreground p.Accent
                                            TextBlock.fontSize 11.5
                                            TextBlock.fontWeight FontWeight.SemiBold
                                            TextBlock.verticalAlignment VerticalAlignment.Center
                                        ]
                                    ]
                                ]
                            ]
                        ]
                        MarkdownView.render p onCopy surface.Detail
                    ]
                ]
            )
        ]
        |> iview
    | ApprovalView when block.Pending ->
        pendingApproval p surface onAccept onDecline onAcceptForThread |> iview
    | ApprovalView when surface.Status = string ApprovalStatus.Pending ->
        collapsibleActivity p surface (Some "Not active") expanded onToggle onCopy
    | ApprovalView ->
        collapsibleActivity p surface None expanded onToggle onCopy
    | PlanView ->
        planView p surface block.PlanSteps |> iview
    | Thought | CommandLine | FileEdit | ToolUse | Compact ->
        collapsibleActivity p surface None expanded onToggle onCopy

let view (block: Block) (onAccept: string -> unit) (onDecline: string -> unit) (onAcceptForThread: string -> unit) =
    viewStyled (Theme.current ()) false ignore ignore block onAccept onDecline onAcceptForThread
