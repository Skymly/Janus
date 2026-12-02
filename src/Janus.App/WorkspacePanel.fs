module Janus.App.WorkspacePanel

open System.IO
open Avalonia
open Avalonia.Automation
open Avalonia.Controls
open Avalonia.Controls.Shapes
open Avalonia.FuncUI.Builder
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Layout
open Avalonia.Media

let private paneGlyph = PathGeometry.Parse("M1,2 H15 V14 H1 Z M10,2 V14")
let private changesGlyph = PathGeometry.Parse("M3,1 H13 V15 H3 Z M5,6 H11 M8,3 V9 M5,12 H11")
let private terminalGlyph = PathGeometry.Parse("M1,2 H15 V14 H1 Z M4,6 L7,8 4,10 M9,11 H12")
let private globeGlyph = PathGeometry.Parse("M15,8 A7,7 0 1 1 1,8 A7,7 0 1 1 15,8 Z M1,8 H15 M8,1 C4,4 4,12 8,15 C12,12 12,4 8,1")

let private icon (geometry: Geometry) (brush: IBrush) =
    Path.create [
        Path.data geometry
        Path.stroke brush
        Path.strokeThickness 1.35
        Path.width 16.
        Path.height 16.
        Path.verticalAlignment VerticalAlignment.Center
    ]

let toggleIcon (p: Theme.Palette) = icon paneGlyph p.TextSecondary

let private title = function Chrome.Thread -> "对话设置" | tab -> Chrome.tabLabel tab

let private home (p: Theme.Palette) (root: string) changeCount select =
    let tile index tab =
        let label = title tab
        let glyph =
            match tab with
            | Chrome.Changes -> changesGlyph
            | Chrome.Terminal -> terminalGlyph
            | Chrome.Files -> Theme.folderGlyph
            | _ -> globeGlyph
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
                            icon glyph p.TextSecondary
                            |> View.withAttrs [ Path.horizontalAlignment HorizontalAlignment.Left ]
                        ]
                    ]
                    TextBlock.create [ TextBlock.text label; TextBlock.foreground p.Text; TextBlock.fontSize 13. ]
                ]
            ])
        ] :> IView
    StackPanel.create [
        Grid.row 1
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
        Grid.rowDefinitions "Auto,*"
        Grid.children [
            Border.create [
                Border.borderBrush p.Line
                Border.borderThickness (Thickness(0., 0., 0., 1.))
                Border.padding (Thickness(8., 5.))
                Border.child (DockPanel.create [
                    DockPanel.children [
                        Button.create [
                            DockPanel.dock Dock.Right
                            Button.content (toggleIcon p)
                            Button.padding 7.
                            Control.tip "收起工作面板 (Ctrl+Alt+B)"
                            AttrBuilder<Button>.CreateProperty(AutomationProperties.NameProperty, "收起工作面板", ValueNone)
                            Button.onClick (fun _ -> collapse ())
                        ]
                        if tab <> Chrome.Home then
                            Button.create [
                                DockPanel.dock Dock.Left
                                Button.content "‹"
                                Button.fontSize 18.
                                Button.padding (Thickness(6., 0.))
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
            WorkspaceToolsPane.view context
            if active && tab = Chrome.Home then
                home p (Map.find context.CurrentId context.Workspaces) changeCount select
            elif active && context.Tool.IsNone then
                ScrollViewer.create [
                    Grid.row 1
                    ScrollViewer.content (StackPanel.create [
                        StackPanel.margin 12.
                        StackPanel.spacing 10.
                        StackPanel.children (details ())
                    ])
                ]
        ]
    ]
