module Janus.App.ConversationViewport

open Avalonia
open Avalonia.Controls
open Avalonia.Controls.Primitives
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Layout

let nearBottom extent viewport offset = extent - viewport - offset <= 24.

// The ScrollViewer and its follow state belong to this Thread's visual tree.
let view threadKey (content: IView) =
    let attach (grid: Grid) =
        let scroll = grid.Children[0] :?> ScrollViewer
        let jump = grid.Children[1] :?> Button
        let mutable following = true
        jump.Click.Add(fun _ ->
            following <- true
            scroll.ScrollToEnd())
        scroll.ScrollChanged.Add(fun e ->
            if following && (e.ExtentDelta.Y <> 0. || e.ViewportDelta.Y <> 0.) then
                scroll.ScrollToEnd()
            else
                following <- nearBottom scroll.Extent.Height scroll.Viewport.Height scroll.Offset.Y
            jump.IsVisible <- not following)
        scroll.ScrollToEnd()
    Grid.create [
        Grid.children [
            ScrollViewer.create [
                ScrollViewer.horizontalScrollBarVisibility ScrollBarVisibility.Disabled
                ScrollViewer.content content
            ]
            Button.create [
                Button.classes [ "subtle" ]
                Button.content "回到底部"
                Button.isVisible false
                Button.horizontalAlignment HorizontalAlignment.Center
                Button.verticalAlignment VerticalAlignment.Bottom
                Button.margin (Thickness(0., 0., 0., 8.))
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
