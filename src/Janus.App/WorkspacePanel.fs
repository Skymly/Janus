module Janus.App.WorkspacePanel

open System
open Avalonia
open Avalonia.Controls
open Avalonia.Controls.Primitives
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Input
open Avalonia.Layout
open Avalonia.Media

let private beginWindowDrag (args: PointerPressedEventArgs) =
    if not args.Handled && args.GetCurrentPoint(null).Properties.IsLeftButtonPressed then
        match args.Source with
        | :? Control as control ->
            match TopLevel.GetTopLevel control with
            | :? Window as window -> window.BeginMoveDrag(args)
            | _ -> ()
        | _ -> ()

let toggleIcon = Icons.viewSized 16. Icons.pane

let private glyph = function
    | Chrome.Changes -> Icons.changes
    | Chrome.Files -> Icons.folderGlyph
    | Chrome.Plan -> Icons.plan
    | Chrome.Browser -> Icons.globe

let view (p: Theme.Palette) tab (context: WorkspaceToolsPane.Context) active changeCount select collapse (details: unit -> IView list) =
    let winRightSafe = if OperatingSystem.IsWindows() then 152. else 10.
    Grid.create [
        Grid.background p.SidebarBg
        Grid.rowDefinitions "Auto,Auto,*"
        Grid.children [
            Border.create [
                Border.height Theme.headerHeight
                Border.borderBrush p.BorderHairline
                Border.borderThickness (Thickness(0., 0., 0., 1.))
                Border.padding (Thickness(10., 4., winRightSafe, 4.))
                Border.onPointerPressed beginWindowDrag
                Border.child (DockPanel.create [
                    DockPanel.children [
                        Button.create [
                            DockPanel.dock Dock.Right
                            Button.classes [ "btn-icon" ]
                            Button.content (Icons.viewSized 12. Icons.close)
                            Control.tip "收起工作台 (Ctrl+Alt+B)"
                            Design.Controls.automationName<Button> "收起工作台"
                            Button.onClick (fun _ -> collapse ())
                        ]
                        TextBlock.create [
                            TextBlock.text "工作台"
                            TextBlock.foreground p.Text
                            TextBlock.fontSize Theme.typeScaleSection.Size
                            TextBlock.fontWeight FontWeight.SemiBold
                            TextBlock.margin (Thickness(2., 0.))
                            TextBlock.verticalAlignment VerticalAlignment.Center
                        ]
                    ]
                ])
            ]
            Border.create [
                Grid.row 1
                Border.borderBrush p.BorderHairline
                Border.borderThickness (Thickness(0., 0., 0., 1.))
                Border.padding (Thickness(6., 0.))
                Border.child (
                    UniformGrid.create [
                        UniformGrid.rows 1
                        UniformGrid.children [
                            for target in Chrome.tools do
                                let label = Chrome.tabLabel target
                                let isActive = tab = target
                                Button.create [
                                    Button.classes ([ "tab-underline" ] @ if isActive then [ "tab-underline-active" ] else [])
                                    Button.horizontalAlignment HorizontalAlignment.Stretch
                                    Button.horizontalContentAlignment HorizontalAlignment.Center
                                    Button.padding (Thickness(4., 7.))
                                    Control.tip label
                                    Design.Controls.automationName<Button> ("切换到" + label)
                                    Button.onClick ((fun _ -> select target), SubPatchOptions.OnChangeOf target)
                                    Button.content (
                                        StackPanel.create [
                                            StackPanel.orientation Orientation.Horizontal
                                            StackPanel.spacing 4.
                                            StackPanel.verticalAlignment VerticalAlignment.Center
                                            StackPanel.children [
                                                Icons.viewSized 13. (glyph target)
                                                TextBlock.create [
                                                    TextBlock.text label
                                                    TextBlock.fontSize Theme.typeScaleCaption.Size
                                                    TextBlock.fontWeight (if isActive then FontWeight.SemiBold else FontWeight.Normal)
                                                    TextBlock.verticalAlignment VerticalAlignment.Center
                                                ]
                                                if target = Chrome.Changes && changeCount > 0 then
                                                    TextBlock.create [
                                                        TextBlock.text (string changeCount)
                                                        TextBlock.foreground p.Accent
                                                        TextBlock.fontSize Theme.typeScaleMicro.Size
                                                        TextBlock.verticalAlignment VerticalAlignment.Center
                                                    ]
                                            ]
                                        ]
                                    )
                                ]
                        ]
                    ]
                )
            ]
            WorkspaceToolsPane.view context
            if active && context.Tool.IsNone then
                ScrollViewer.create [
                    Grid.row 2
                    ScrollViewer.horizontalScrollBarVisibility ScrollBarVisibility.Disabled
                    ScrollViewer.content (StackPanel.create [
                        StackPanel.margin 12.
                        StackPanel.spacing 10.
                        StackPanel.children (details ())
                    ])
                ]
        ]
    ]
