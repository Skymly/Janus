module Janus.App.ConsoleView

open System
open System.IO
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
open Janus.App.ShellServices

let bottomSlot (model: Model) (p: Theme.Palette) dispatch (selected: Session option) =
    let hostState = model.Client.Snapshot
    let activeWorkspace =
        selected
        |> Option.map (fun t -> t.Workspace)
        |> Option.defaultValue model.Workspace
    let workspaceLeaf =
        if String.IsNullOrWhiteSpace activeWorkspace then "未选择工作区"
        else SessionRail.workspaceName activeWorkspace (selected |> Option.map (fun t -> t.Mode) |> Option.defaultValue model.Preferences.Mode)
    let shellLabel =
        if OperatingSystem.IsWindows() then "powershell"
        else
            match Environment.GetEnvironmentVariable "SHELL" with
            | NonNull shell when File.Exists shell -> Path.GetFileNameWithoutExtension shell
            | _ -> "sh"
    let hasValidDir = not (String.IsNullOrWhiteSpace activeWorkspace) && Directory.Exists activeWorkspace
    let terminalContext : WorkspaceToolsPane.TerminalContext =
        { Workspaces =
            hostState.Sessions
            |> Seq.map (fun t -> t.Id, t.Workspace)
            |> Map.ofSeq
            |> Map.add "" model.Workspace
          CurrentId = selected |> Option.map (fun t -> t.Id) |> Option.defaultValue ""
          Active = model.Chrome.BottomOpen && not model.Overlay.SettingsOpen }

    Border.create [
        DockPanel.dock Dock.Bottom
        Border.height (Chrome.effectiveConsoleHeight model.Chrome)
        Border.clipToBounds true
        Border.background p.SidebarBg
        Border.borderBrush p.BorderHairline
        Border.borderThickness (Thickness(0., 1., 0., 0.))
        Border.child (
            DockPanel.create [
                DockPanel.isVisible model.Chrome.BottomOpen
                DockPanel.children [
                    Thumb.create [
                        DockPanel.dock Dock.Top
                        Thumb.height 4.
                        Thumb.classes [ "splitter-h" ]
                        Control.tip "拖动调整终端高度"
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
                        Border.height 32.
                        Border.background p.SidebarBg
                        Border.borderBrush p.BorderHairline
                        Border.borderThickness (Thickness(0., 0., 0., 1.))
                        Border.padding (Thickness(12., 0.))
                        Border.child (
                            DockPanel.create [
                                DockPanel.children [
                                    StackPanel.create [
                                        DockPanel.dock Dock.Right
                                        StackPanel.orientation Orientation.Horizontal
                                        StackPanel.spacing 4.
                                        StackPanel.verticalAlignment VerticalAlignment.Center
                                        StackPanel.children [
                                            if not hasValidDir then
                                                Button.create [
                                                    Button.classes [ "btn-ghost" ]
                                                    Button.content "选择工作区"
                                                    Button.fontSize Theme.typeScaleMicro.Size
                                                    Button.padding (Thickness(6., 2.))
                                                    Button.onClick (fun _ -> pickWorkspaceFolder (ApplyWorkspaceFolder >> dispatch))
                                                ] |> iview
                                            Button.create [
                                                Button.classes [ "btn-icon" ]
                                                Button.content (Icons.viewSized 12. Icons.close)
                                                Button.padding (Thickness(6., 2.))
                                                Design.Controls.automationName<Button> "收起终端"
                                                Control.tip "收起终端 (Ctrl+J)"
                                                Button.onClick (fun _ -> dispatch ToggleBottom)
                                            ] |> iview
                                        ]
                                    ]
                                    StackPanel.create [
                                        StackPanel.orientation Orientation.Horizontal
                                        StackPanel.spacing 7.
                                        StackPanel.verticalAlignment VerticalAlignment.Center
                                        StackPanel.children [
                                            Icons.viewSemanticSized 14. Icons.terminal p.TextSecondary
                                            TextBlock.create [
                                                TextBlock.text "终端"
                                                TextBlock.foreground p.Text
                                                TextBlock.fontSize Theme.typeScaleCaption.Size
                                                TextBlock.fontWeight FontWeight.SemiBold
                                                TextBlock.verticalAlignment VerticalAlignment.Center
                                            ]
                                            TextBlock.create [
                                                TextBlock.text ("· " + shellLabel + " · " + workspaceLeaf)
                                                TextBlock.foreground p.Muted
                                                TextBlock.fontFamily Theme.mono
                                                TextBlock.fontSize Theme.typeScaleMicro.Size
                                                TextBlock.textTrimming TextTrimming.CharacterEllipsis
                                                TextBlock.verticalAlignment VerticalAlignment.Center
                                                Control.tip activeWorkspace
                                            ]
                                        ]
                                    ]
                                ]
                            ]
                        )
                    ]
                    WorkspaceToolsPane.terminalView terminalContext
                ]
            ]
        )
    ]
