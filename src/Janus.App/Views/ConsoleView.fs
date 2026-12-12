module Janus.App.ConsoleView

open System
open Avalonia
open Avalonia.Controls
open Avalonia.Controls.Primitives
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Layout
open Avalonia.Media
open Avalonia.VisualTree
open Janus.Ahp
open Janus.App.Design.Controls
open Janus.App.ShellModel

let bottomSlot (model: Model) (p: Theme.Palette) dispatch (selected: Thread option) =
    let consoleEntries =
        match selected with
        | Some t -> Inspector.consoleEntries t
        | None -> []

    let bottomSlot =
        Border.create [
            DockPanel.dock Dock.Bottom
            Border.height (if model.Chrome.BottomOpen then model.Chrome.ConsoleHeight else 0.)
            Border.clipToBounds true
            Border.background p.Surface
            Border.borderBrush p.Line
            Border.borderThickness (Thickness(0., 1., 0., 0.))
            Border.child (
                DockPanel.create [
                    DockPanel.isVisible model.Chrome.BottomOpen
                    DockPanel.children [
                        Thumb.create [
                            DockPanel.dock Dock.Top
                            Thumb.height 5.
                            Thumb.classes [ "splitter-h" ]
                            Control.tip "拖动调整控制台高度"
                            Thumb.onDragDelta (fun e ->
                                match e.Source with
                                | :? Control as handle ->
                                    match handle.FindAncestorOfType<Border>(true), TopLevel.GetTopLevel handle with
                                    | NonNull frame, NonNull window ->
                                        dispatch (ResizeConsole (Chrome.consoleHeight window.Bounds.Height (frame.Bounds.Height - e.Vector.Y)))
                                    | _ -> ()
                                | _ -> ())
                        ]
                        Border.create [
                            DockPanel.dock Dock.Top
                            Border.background p.SurfaceAlt
                            Border.borderBrush p.Line
                            Border.borderThickness (Thickness(0., 0., 0., 1.))
                            Border.padding (Thickness(12., 5.))
                            Border.child (
                                DockPanel.create [
                                    DockPanel.children [
                                        Button.create [
                                            DockPanel.dock Dock.Right
                                            Button.content (Icons.viewSized 12. Icons.close)
                                            Button.fontSize Theme.typeScaleControl.Size
                                            Button.padding (Thickness(6., 1.))
                                            Control.tip "收起控制台 (Ctrl+J)"
                                            Button.onClick (fun _ -> dispatch ToggleBottom)
                                        ]
                                        StackPanel.create [
                                            StackPanel.orientation Orientation.Horizontal
                                            StackPanel.spacing 8.
                                            StackPanel.children [
                                                TextBlock.create [
                                                    TextBlock.text "控制台"
                                                    TextBlock.foreground p.Text
                                                    TextBlock.fontSize Theme.typeScaleCaption.Size
                                                    TextBlock.fontWeight FontWeight.SemiBold
                                                    TextBlock.verticalAlignment VerticalAlignment.Center
                                                ]
                                                TextBlock.create [
                                                    TextBlock.text (sprintf "%d 条记录" consoleEntries.Length)
                                                    TextBlock.foreground p.Muted
                                                    TextBlock.fontSize Theme.typeScaleMicro.Size
                                                    TextBlock.verticalAlignment VerticalAlignment.Center
                                                ]
                                            ]
                                        ]
                                    ]
                                ]
                            )
                        ]
                        ScrollViewer.create [
                            ScrollViewer.padding (Thickness(12., 8.))
                            ScrollViewer.content (
                                if consoleEntries.IsEmpty then
                                    TextBlock.create [
                                        TextBlock.text "此对话的命令和工具输出会显示在这里。"
                                        TextBlock.foreground p.Muted
                                        TextBlock.fontSize Theme.typeScaleCaption.Size
                                    ]
                                    |> iview
                                else
                                    StackPanel.create [
                                        StackPanel.spacing 8.
                                        StackPanel.children (
                                            consoleEntries
                                            |> List.map (fun entry ->
                                                Border.create [
                                                    Border.background p.CodeBg
                                                    Border.borderBrush p.Line
                                                    Border.borderThickness (Thickness 1.)
                                                    Border.cornerRadius Theme.RadiusMd
                                                    Border.padding (Thickness(10., 6.))
                                                    Border.child (
                                                        StackPanel.create [
                                                            StackPanel.spacing 4.
                                                            StackPanel.children [
                                                                DockPanel.create [
                                                                    DockPanel.children [
                                                                        StackPanel.create [
                                                                            DockPanel.dock Dock.Right
                                                                            StackPanel.orientation Orientation.Horizontal
                                                                            StackPanel.spacing 6.
                                                                            StackPanel.children [
                                                                                let background, foreground =
                                                                                    match entry.Status with
                                                                                    | "Failed" | "Declined" -> p.DangerSoft, p.Danger
                                                                                    | "Running" | "InProgress" -> p.RunningSoft, p.RunningDot
                                                                                    | "Pending" | "Queued" -> p.QueuedSoft, p.Warning
                                                                                    | _ -> p.SurfaceAlt, p.TextSecondary
                                                                                Border.create [
                                                                                    Border.background background
                                                                                    Border.cornerRadius Theme.RadiusSm
                                                                                    Border.padding (Thickness(6., 2.))
                                                                                    Border.child (TextBlock.create [
                                                                                        TextBlock.text (ItemView.statusText entry.Status)
                                                                                        TextBlock.foreground foreground
                                                                                        TextBlock.fontSize Theme.typeScaleMicro.Size
                                                                                    ])
                                                                                ]
                                                                                let payload = if String.IsNullOrWhiteSpace entry.Output then entry.Title else entry.Output
                                                                                Button.create [
                                                                                    Button.content "复制"
                                                                                    Design.Controls.automationName<Button> ("复制控制台输出 · " + entry.Id)
                                                                                    Button.fontSize Theme.typeScaleMicro.Size
                                                                                    Button.padding (Thickness(6., 1.))
                                                                                    Button.onClick (
                                                                                        (fun _ -> dispatch (CopyText payload)),
                                                                                        SubPatchOptions.OnChangeOf payload)
                                                                                ]
                                                                            ]
                                                                        ]
                                                                        TextBlock.create [
                                                                            TextBlock.text ((if entry.Kind = "Command" then "命令" else "工具") + " · " + entry.Title)
                                                                            TextBlock.foreground p.Text
                                                                            TextBlock.fontFamily Theme.mono
                                                                            TextBlock.fontSize Theme.typeScaleMicro.Size
                                                                            TextBlock.fontWeight FontWeight.SemiBold
                                                                        ]
                                                                    ]
                                                                ]
                                                                if not (String.IsNullOrWhiteSpace entry.Output) then
                                                                    SelectableTextBlock.create [
                                                                        SelectableTextBlock.text entry.Output
                                                                        SelectableTextBlock.foreground p.TextSecondary
                                                                        SelectableTextBlock.fontFamily Theme.mono
                                                                        SelectableTextBlock.fontSize Theme.typeScaleMicro.Size
                                                                        SelectableTextBlock.textWrapping TextWrapping.Wrap
                                                                    ]
                                                                    |> iview
                                                            ]
                                                        ]
                                                    )
                                                ]
                                                |> iview)
                                        )
                                    ]
                                    |> iview
                            )
                        ]
                    ]
                ]
            )
        ]

    bottomSlot
