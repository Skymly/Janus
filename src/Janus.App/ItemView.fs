module Janus.App.ItemView

open Avalonia
open Avalonia.Controls
open Avalonia.FuncUI.DSL
open Avalonia.Layout
open Avalonia.Media
open Janus.Ahp

type Block =
    { Surface: ItemSurface
      Pending: bool }

let block (item: Item) actionable : Block =
    let surface = Item.surface item
    { Surface = surface
      Pending =
        actionable
        && surface.Role = ApprovalView
        && surface.Status = string ApprovalStatus.Pending
        && surface.ApprovalId <> "" }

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

let cardBrush (block: Block) =
    if block.Pending then Theme.approval
    else
        match block.Surface.Role with
        | UserText -> Theme.user
        | AgentText -> Theme.agent
        | Thought -> Theme.thought
        | CommandLine -> Theme.command
        | FileEdit -> Theme.file
        | ToolUse -> Theme.tool
        | PlanView -> Theme.plan
        | Compact -> Theme.compact
        | ApprovalView -> Theme.approvalMuted

let private isCode (role: ItemRole) =
    match role with
    | CommandLine | FileEdit | ToolUse -> true
    | _ -> false

let view (block: Block) (onAccept: string -> unit) (onDecline: string -> unit) (onAcceptForThread: string -> unit) =
    let surface = block.Surface
    // FuncUI can reuse the button for a card with a different approval ID.
    let approvalSubscription = SubPatchOptions.OnChangeOf surface.ApprovalId
    Border.create [
        Border.background (cardBrush block)
        Border.borderBrush (if block.Pending then Theme.approvalLine else Theme.line)
        Border.borderThickness (if block.Pending then 1.5 else 1.)
        Border.cornerRadius 10.
        Border.padding (Thickness 12.)
        Border.child (
            StackPanel.create [
                StackPanel.spacing 6.
                StackPanel.children [
                    DockPanel.create [
                        DockPanel.children [
                            TextBlock.create [
                                DockPanel.dock Dock.Right
                                TextBlock.text surface.Status
                                TextBlock.foreground Theme.muted
                                TextBlock.fontSize 11.
                                TextBlock.isVisible (surface.Status <> "")
                            ]
                            TextBlock.create [
                                TextBlock.text (roleLabel surface)
                                TextBlock.foreground Theme.accent
                                TextBlock.fontSize 12.
                                TextBlock.fontWeight FontWeight.SemiBold
                            ]
                        ]
                    ]
                    TextBlock.create [
                        TextBlock.text surface.Title
                        TextBlock.foreground Theme.text
                        TextBlock.fontWeight FontWeight.Medium
                        TextBlock.textWrapping TextWrapping.Wrap
                        TextBlock.isVisible (
                            match surface.Role with
                            | UserText | AgentText | Thought | ApprovalView -> false
                            | _ -> surface.Title <> "")
                    ]
                    TextBlock.create [
                        TextBlock.text surface.Detail
                        TextBlock.foreground Theme.text
                        TextBlock.textWrapping TextWrapping.Wrap
                        TextBlock.fontFamily (if isCode surface.Role then Theme.mono else FontFamily.Default)
                        TextBlock.isVisible (surface.Detail <> "")
                    ]
                    StackPanel.create [
                        StackPanel.orientation Orientation.Horizontal
                        StackPanel.spacing 8.
                        StackPanel.margin (Thickness(0., 6., 0., 0.))
                        StackPanel.isVisible block.Pending
                        StackPanel.children [
                            Button.create [
                                Button.content "Accept"
                                Button.onClick ((fun _ -> onAccept surface.ApprovalId), approvalSubscription)
                            ]
                            Button.create [
                                Button.content "Decline"
                                Button.onClick ((fun _ -> onDecline surface.ApprovalId), approvalSubscription)
                            ]
                            Button.create [
                                Button.content "Accept for thread"
                                Button.onClick ((fun _ -> onAcceptForThread surface.ApprovalId), approvalSubscription)
                            ]
                        ]
                    ]
                ]
            ]
        )
    ]
