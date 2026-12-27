module Janus.App.DiffView

open System
open Avalonia
open Avalonia.Controls
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Media
open Janus.App.Design.Controls


type DiffLineKind =
    | Added
    | Removed
    | Hunk
    | Context

type DiffLine =
    { Kind: DiffLineKind
      Text: string }

type DiffStats =
    { Added: int
      Removed: int
      Partial: bool }

let parse (patch: string) : DiffLine list =
    if String.IsNullOrEmpty patch then
        []
    else
        let mutable inHunk = false
        patch.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n')
        |> Array.map (fun line ->
            let kind =
                if line.StartsWith("@@", StringComparison.Ordinal) then
                    inHunk <- true
                    Hunk
                elif not inHunk && (line.StartsWith("+++", StringComparison.Ordinal)
                                    || line.StartsWith("---", StringComparison.Ordinal)) then
                    Context
                elif line.StartsWith("+", StringComparison.Ordinal) then
                    Added
                elif line.StartsWith("-", StringComparison.Ordinal) then
                    Removed
                else
                    Context
            { Kind = kind; Text = line })
        |> Array.toList

let private computeStats (patch: string) : DiffStats =
    let lines = parse patch
    let mutable added = 0
    let mutable removed = 0
    for line in lines do
        match line.Kind with
        | Added -> added <- added + 1
        | Removed -> removed <- removed + 1
        | _ -> ()
    { Added = added; Removed = removed
      Partial = patch.TrimEnd().EndsWith("... (diff truncated)", StringComparison.Ordinal) }

let private statsByPatch = System.Runtime.CompilerServices.ConditionalWeakTable<string, DiffStats>()
let stats (patch: string) =
    if System.String.IsNullOrEmpty patch then { Added=0; Removed=0; Partial=false }
    else statsByPatch.GetValue(patch, fun text -> computeStats text)

let formatStats (s: DiffStats) =
    let counts =
        match s.Added, s.Removed with
        | 0, 0 -> ""
        | a, 0 -> sprintf "+%d" a
        | 0, r -> sprintf "-%d" r
        | a, r -> sprintf "+%d -%d" a r
    if s.Partial then counts + "（补丁已截断，仅计可见行）" else counts

let badge (p: Theme.Palette) stats =
    StackPanel.create [
        StackPanel.orientation Layout.Orientation.Horizontal
        StackPanel.verticalAlignment Layout.VerticalAlignment.Center
        StackPanel.spacing 5.
        StackPanel.margin (Thickness(5., 0.))
        StackPanel.children [
            for count, sign, color in [ stats.Added, "+", p.DiffAddText; stats.Removed, "−", p.DiffDelText ] do
                if count > 0 then
                    TextBlock.create [
                        TextBlock.text (sign + string count)
                        TextBlock.foreground color
                        TextBlock.fontFamily Theme.mono
                        TextBlock.fontSize 11.5
                    ]
        ]
    ]

let render (p: Theme.Palette) (patch: string) : IView =
    let lines = parse patch
    if lines.IsEmpty then
        TextBlock.create [
            TextBlock.text "暂无差异内容。"
            TextBlock.foreground p.Muted
            TextBlock.fontSize 11.5
        ]
        |> iview
    else
        Border.create [
            Border.background p.CodeBg
            Border.borderBrush p.Line
            Border.borderThickness (Thickness 1.)
            Border.cornerRadius 7.
            Border.child (
                ScrollViewer.create [
                    ScrollViewer.maxHeight 340.
                    ScrollViewer.horizontalScrollBarVisibility Primitives.ScrollBarVisibility.Auto
                    ScrollViewer.verticalScrollBarVisibility Primitives.ScrollBarVisibility.Auto
                    ScrollViewer.padding (Thickness(0., 4.))
                    ScrollViewer.content (
                        StackPanel.create [
                            StackPanel.spacing 0.
                            StackPanel.children (
                                lines
                                |> List.map (fun line ->
                                    let bg, fg =
                                        match line.Kind with
                                        | Added -> (p.DiffAddBg :> IBrush), (p.DiffAddText :> IBrush)
                                        | Removed -> (p.DiffDelBg :> IBrush), (p.DiffDelText :> IBrush)
                                        | Hunk -> (p.InfoSoft :> IBrush), (p.Info :> IBrush)
                                        | Context -> (Brushes.Transparent :> IBrush), (p.Muted :> IBrush)
                                    Border.create [
                                        Border.background bg
                                        Border.padding (Thickness(10., (if line.Kind = Hunk then 5. else 1.)))
                                        Border.child (
                                            SelectableTextBlock.create [
                                                SelectableTextBlock.text line.Text
                                                SelectableTextBlock.fontFamily Theme.mono
                                                SelectableTextBlock.fontSize 12.
                                                SelectableTextBlock.lineHeight 18.
                                                SelectableTextBlock.foreground fg
                                            ]
                                        )
                                    ]
                                    |> iview)
                            )
                        ]
                    )
                ]
            )
        ]
        |> iview
