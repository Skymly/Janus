module Janus.App.ConversationViewport

open Avalonia
open Avalonia.Automation
open Avalonia.Controls
open Avalonia.Controls.Primitives
open Avalonia.FuncUI.Builder
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Layout

let nearBottom extent viewport offset = extent - viewport - offset <= 24.

// The ScrollViewer and its follow state belong to this Thread's visual tree.
let viewWithPalette (p: Theme.Palette) threadKey (content: IView) =
    let attach (grid: Grid) =
        let scroll = grid.Children[0] :?> ScrollViewer
        let pill = grid.Children[1] :?> Border
        let jump = nonNull pill.Child :?> Button
        let mutable following = true
        jump.Click.Add(fun _ ->
            following <- true
            scroll.ScrollToEnd())
        scroll.ScrollChanged.Add(fun e ->
            if following && (e.ExtentDelta.Y <> 0. || e.ViewportDelta.Y <> 0.) then
                scroll.ScrollToEnd()
            else
                following <- nearBottom scroll.Extent.Height scroll.Viewport.Height scroll.Offset.Y
            pill.IsVisible <- not following)
        scroll.ScrollToEnd()
    Grid.create [
        Grid.children [
            ScrollViewer.create [
                ScrollViewer.horizontalScrollBarVisibility ScrollBarVisibility.Disabled
                ScrollViewer.content content
            ]
            Border.create [
                Border.cornerRadius 16.
                Border.boxShadow p.Elevation
                Border.isVisible false
                Border.horizontalAlignment HorizontalAlignment.Right
                Border.verticalAlignment VerticalAlignment.Bottom
                Border.margin (Thickness(0., 0., 24., 8.))
                Border.child (Button.create [
                    Button.classes [ "subtle" ]
                    AttrBuilder<Button>.CreateProperty(AutomationProperties.NameProperty, "回到底部", ValueNone)
                    Button.content (Icons.labelSized 12. Icons.down p.TextSecondary "回到底部")
                    Button.cornerRadius 16.
                    Button.padding (Thickness(12., 6.))
                ])
            ]
        ]
    ]
    |> View.withKey threadKey
    |> View.withOutlet (fun grid ->
        let mutable initialized = false
        grid.Loaded.Add(fun _ ->
            if not initialized then
                initialized <- true
                attach grid))

let view threadKey content = viewWithPalette (Theme.palette Theme.activeMode) threadKey content
