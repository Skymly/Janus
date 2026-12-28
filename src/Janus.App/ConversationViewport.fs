module Janus.App.ConversationViewport

open Avalonia
open Avalonia.Automation
open Avalonia.Controls
open Avalonia.Controls.Primitives
open Avalonia.FuncUI.Builder
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Layout
open System.Collections.Generic
open System.Runtime.CompilerServices

let nearBottom extent viewport offset = extent - viewport - offset <= 24.

// A window owns only an item key and distances, never a second copy of Turn.Items.
type Position =
    { Anchor: string option
      Top: float
      Offset: float
      Following: bool }

let private windows = ConditionalWeakTable<TopLevel, Dictionary<string, Position>>()

let positions (control: Control) =
    windows.GetOrCreateValue(nonNull (TopLevel.GetTopLevel control))

let capture (scroll: ScrollViewer) (rows: seq<string * Control>) =
    let visible =
        rows
        |> Seq.tryPick (fun (key,row) ->
            match row.TranslatePoint(Point(),scroll) with
            | point when point.HasValue && point.Value.Y + row.Bounds.Height > 0. && point.Value.Y < scroll.Viewport.Height ->
                Some(key,point.Value.Y)
            | _ -> None)
    { Anchor = Option.map fst visible
      Top = visible |> Option.map snd |> Option.defaultValue 0.
      Offset = scroll.Offset.Y
      Following = nearBottom scroll.Extent.Height scroll.Viewport.Height scroll.Offset.Y }

let restore (scroll: ScrollViewer) position (rows: seq<string * Control>) =
    if position.Following then scroll.ScrollToEnd()
    else
        let offset =
            rows
            |> Seq.tryPick (fun (key,row) ->
                if Some key <> position.Anchor then None
                else
                    // Two size notifications can precede the next arrange. Absolute content
                    // coordinates avoid applying the same change in height twice.
                    match scroll.Content with
                    | :? StackPanel as stack ->
                        let point = row.TranslatePoint(Point(),stack)
                        if point.HasValue then Some(stack.Margin.Top + point.Value.Y - position.Top) else None
                    | _ ->
                        let point = row.TranslatePoint(Point(), scroll)
                        if point.HasValue then Some(scroll.Offset.Y + point.Value.Y - position.Top) else None)
            |> Option.defaultValue position.Offset
        scroll.Offset <- Vector(0.,max 0. offset)

let viewWithPalette sessionKey (content: IView) =
    let attach (grid: Grid) =
        let scroll = grid.Children[0] :?> ScrollViewer
        let pill = grid.Children[1] :?> Border
        let jump = nonNull pill.Child :?> Button
        let cache = positions grid
        let key = "dialog:" + sessionKey
        let rows () =
            seq {
                match scroll.Content with
                | :? StackPanel as stack ->
                    for turn in stack.Children do
                        match turn with
                        | :? StackPanel as panel ->
                            for row in panel.Children do
                                match row.Tag with
                                | :? string as id -> yield id, row
                                | _ -> ()
                        | _ -> ()
                | _ -> ()
            }
        let remember () =
            let current = capture scroll (rows())
            cache[key] <- current
            pill.IsVisible <- not current.Following
        let resume () =
            match cache.TryGetValue key with
            | true, position ->
                pill.IsVisible <- not position.Following
                restore scroll position (rows())
            | _ -> scroll.ScrollToEnd()
        jump.Click.Add(fun _ ->
            scroll.ScrollToEnd()
            remember())
        scroll.ScrollChanged.Add(fun e ->
            if scroll.IsEffectivelyVisible && scroll.Viewport.Height > 0. then
                // The jump row itself changes the viewport. Preserve the same text on reflow.
                if e.ExtentDelta.Y <> 0. || e.ViewportDelta.X <> 0. || e.ViewportDelta.Y <> 0. then
                    resume()
                else remember())
        resume()
    Grid.create [
        Grid.rowDefinitions "*,Auto"
        Grid.children [
            ScrollViewer.create [
                Grid.row 0
                Design.Controls.automationName<ScrollViewer> "对话正文"
                ScrollViewer.horizontalScrollBarVisibility ScrollBarVisibility.Disabled
                ScrollViewer.content content
            ]
            Border.create [
                Grid.row 1
                Border.cornerRadius Theme.RadiusBubble
                Border.classes [ "shadow-overlay" ]
                Border.isVisible false
                Border.horizontalAlignment HorizontalAlignment.Right
                Border.verticalAlignment VerticalAlignment.Bottom
                Border.margin (Thickness(0., 0., 24., 8.))
                Border.child (Button.create [
                    Button.classes [ "btn-subtle" ]
                    Design.Controls.automationName<Button> ("回到底部")
                    Button.content (Icons.labelSized 12. Icons.down "回到底部")
                    Button.cornerRadius Theme.RadiusBubble
                    Button.padding (Thickness(12., 6.))
                ])
            ]
        ]
    ]
    |> View.withKey sessionKey
    |> View.withOutlet (fun grid ->
        let mutable initialized = false
        grid.Loaded.Add(fun _ ->
            if not initialized then
                initialized <- true
                attach grid))

let view sessionKey content = viewWithPalette sessionKey content
