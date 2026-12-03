module Janus.App.WorkspacePanel

open System.IO
open Avalonia
open Avalonia.Automation
open Avalonia.Controls
open Avalonia.Controls.Primitives
open Avalonia.Controls.Shapes
open Avalonia.FuncUI.Builder
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Layout
open Avalonia.Media

let toggleIcon (p: Theme.Palette) = Icons.viewSized 15. Icons.pane p.TextSecondary

let private glyph = function
    | Chrome.Home -> Icons.pane
    | Chrome.Changes -> Icons.changes
    | Chrome.Terminal -> Icons.terminal
    | Chrome.Files -> Theme.folderGlyph
    | Chrome.Browser -> Icons.globe
    | Chrome.Plan -> Icons.plan
    | Chrome.Thread -> Icons.settings

let private title = function Chrome.Thread -> "对话设置" | tab -> Chrome.tabLabel tab

let private home (p: Theme.Palette) (root: string) changeCount select =
    let tile index tab =
        let label = title tab
        Button.create [
            Grid.row (index / 2)
            Grid.column (index % 2)
            Button.margin 3.
            Button.padding 12.
            Button.cornerRadius 8.
            Button.horizontalAlignment HorizontalAlignment.Stretch
            Button.horizontalContentAlignment HorizontalAlignment.Stretch
            Button.background p.Card
            Button.borderBrush p.Line
            Button.borderThickness 1.
            AttrBuilder<Button>.CreateProperty(AutomationProperties.NameProperty, label, ValueNone)
            Button.onClick (fun _ -> select tab)
            Button.content (StackPanel.create [
                StackPanel.spacing 9.
                StackPanel.children [
                    DockPanel.create [
                        DockPanel.children [
                            if tab = Chrome.Changes && changeCount > 0 then
                                TextBlock.create [
                                    DockPanel.dock Dock.Right
                                    TextBlock.text (string changeCount)
                                    TextBlock.foreground p.Accent
                                    TextBlock.fontSize 11.
                                ]
                            Icons.view (glyph tab) p.TextSecondary
                            |> View.withAttrs [ Path.horizontalAlignment HorizontalAlignment.Left ]
                        ]
                    ]
                    TextBlock.create [ TextBlock.text label; TextBlock.foreground p.Text; TextBlock.fontSize 13. ]
                ]
            ])
        ] :> IView
    StackPanel.create [
        Grid.row 2
        StackPanel.margin 16.
        StackPanel.maxWidth 420.
        StackPanel.verticalAlignment VerticalAlignment.Center
        StackPanel.spacing 6.
        StackPanel.children [
            if not (System.String.IsNullOrWhiteSpace root) then
                TextBlock.create [
                    TextBlock.text (DirectoryInfo(root).Name)
                    TextBlock.fontWeight FontWeight.SemiBold
                    TextBlock.foreground p.TextSecondary
                    TextBlock.margin (Thickness(4., 0., 4., 4.))
                    TextBlock.textTrimming TextTrimming.CharacterEllipsis
                    Control.tip root
                ]
            Grid.create [
                Grid.columnDefinitions "*,*"
                Grid.rowDefinitions "Auto,Auto"
                Grid.children (Chrome.tools |> List.mapi tile)
            ]
            StackPanel.create [
                StackPanel.orientation Orientation.Horizontal
                StackPanel.children [
                    for tab in [Chrome.Plan; Chrome.Thread] do
                        Button.create [
                            Button.content (title tab)
                            Button.foreground p.Muted
                            Button.fontSize 12.
                            Button.onClick (fun _ -> select tab)
                        ]
                ]
            ]
        ]
    ]

let view (p: Theme.Palette) tab (context: WorkspaceToolsPane.Context) active changeCount select collapse (details: unit -> IView list) =
    Grid.create [
        Grid.background p.Surface
        Grid.rowDefinitions "Auto,Auto,*"
        Grid.children [
            Border.create [
                Border.height Theme.headerHeight
                Border.borderBrush p.Line
                Border.borderThickness (Thickness(0., 0., 0., 1.))
                Border.padding (Thickness(8., 5.))
                Border.child (DockPanel.create [
                    DockPanel.children [
                        Button.create [
                            DockPanel.dock Dock.Right
                            Button.classes [ "headerIcon" ]
                            Button.content (Icons.viewSized 12. Icons.close p.Muted)
                            Control.tip "收起工作面板 (Ctrl+Alt+B)"
                            AttrBuilder<Button>.CreateProperty(AutomationProperties.NameProperty, "收起工作面板", ValueNone)
                            Button.onClick (fun _ -> collapse ())
                        ]
                        if tab <> Chrome.Home then
                            Button.create [
                                DockPanel.dock Dock.Left
                                Button.classes [ "headerIcon" ]
                                Button.content (Icons.viewSized 15. Icons.back p.TextSecondary)
                                Control.tip "返回工作面板"
                                AttrBuilder<Button>.CreateProperty(AutomationProperties.NameProperty, "返回工作面板", ValueNone)
                                Button.onClick (fun _ -> select Chrome.Home)
                            ]
                        TextBlock.create [
                            TextBlock.text (title tab)
                            TextBlock.foreground p.Text
                            TextBlock.fontWeight FontWeight.SemiBold
                            TextBlock.margin (Thickness(4., 0.))
                            TextBlock.verticalAlignment VerticalAlignment.Center
                        ]
                    ]
                ])
            ]
            UniformGrid.create [
                Grid.row 1
                UniformGrid.rows 1
                UniformGrid.margin (Thickness(6., 4.))
                UniformGrid.children [
                    for target in Chrome.tools @ [ Chrome.Plan; Chrome.Thread ] do
                        Button.create [
                            Button.classes [ "tabButton" ]
                            Button.horizontalAlignment HorizontalAlignment.Stretch
                            Button.horizontalContentAlignment HorizontalAlignment.Center
                            Button.padding (Thickness(4., 6.))
                            Button.background (if tab = target then p.Selected :> IBrush else Brushes.Transparent)
                            Button.content (Icons.viewSized 15. (glyph target) (if tab = target then p.RunningDot else p.Muted))
                            Control.tip (title target)
                            AttrBuilder<Button>.CreateProperty(AutomationProperties.NameProperty, "切换到" + title target, ValueNone)
                            Button.onClick (fun _ -> select target)
                        ]
                ]
            ]
            WorkspaceToolsPane.view context
            if active && tab = Chrome.Home then
                home p (Map.find context.CurrentId context.Workspaces) changeCount select
            elif active && context.Tool.IsNone then
                ScrollViewer.create [
                    Grid.row 2
                    ScrollViewer.content (StackPanel.create [
                        StackPanel.margin 12.
                        StackPanel.spacing 10.
                        StackPanel.children (details ())
                    ])
                ]
        ]
    ]
