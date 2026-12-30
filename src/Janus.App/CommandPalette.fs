module Janus.App.CommandPalette

open Avalonia
open Avalonia.Controls
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Input
open Avalonia.Layout
open Avalonia.Media
open Avalonia.Threading

let view (p: Theme.Palette) query selectedIndex focus change move close run =
    let commands = CommandMenu.filtered query
    let index = CommandMenu.clampSelection selectedIndex commands.Length
    let row i (item: CommandMenu.Item) =
        let group, title = CommandMenu.display item
        let active = i = index
        [ if i = 0 || fst (CommandMenu.display commands[i - 1]) <> group then
              TextBlock.create [
                  TextBlock.text group
                  TextBlock.fontSize 11.
                  TextBlock.foreground p.Muted
                  TextBlock.margin (Thickness(10., 8., 0., 4.))
              ] :> IView
          Button.create [
              Button.horizontalAlignment HorizontalAlignment.Stretch
              Button.horizontalContentAlignment HorizontalAlignment.Stretch
              Button.classes [ if active then "nav-row-active" else "nav-row" ]
              Button.padding (Thickness(10., 7.))
              Button.onClick (fun _ -> run item.Id)
              if active then
                  Button.onLoaded (fun e ->
                      match e.Source with
                      | :? Button as button -> Dispatcher.UIThread.Post(fun () -> button.BringIntoView())
                      | _ -> ())
              Button.content (DockPanel.create [
                  DockPanel.children [
                      if item.Keys <> "" then
                          Border.create [
                              DockPanel.dock Dock.Right
                              Border.background p.SurfaceAlt
                              Border.borderBrush p.Line
                              Border.borderThickness 1.
                              Border.cornerRadius 4.
                              Border.padding (Thickness(5., 1.))
                              Border.child (TextBlock.create [
                                  TextBlock.text item.Keys
                                  TextBlock.fontFamily Theme.mono
                                  TextBlock.foreground p.TextSecondary
                                  TextBlock.fontSize 11.
                              ])
                          ]
                      TextBlock.create [
                          TextBlock.text title
                          TextBlock.foreground p.Text
                          TextBlock.verticalAlignment VerticalAlignment.Center
                      ]
                  ]
              ])
          ] |> View.withKey (item.Id + string active) :> IView ]
    Border.create [
        Border.background p.Scrim
        Border.onPointerPressed (fun _ -> close ())
        Border.child (Border.create [
            Border.horizontalAlignment HorizontalAlignment.Center
            Border.verticalAlignment VerticalAlignment.Top
            Border.margin (Thickness(16., 48., 16., 12.))
            Border.width 520.
            Border.background p.SurfaceOverlay
            Border.borderBrush p.BorderSubtle
            Border.borderThickness 1.
            Border.cornerRadius Theme.cardRadius
            Border.clipToBounds true
            Border.classes [ "shadow-overlay" ]
            Border.padding 0.
            Border.onPointerPressed (fun e -> e.Handled <- true)
            Border.child (Grid.create [
                Grid.rowDefinitions "Auto,*"
                Grid.children [
                    Border.create [
                        Border.borderBrush p.BorderHairline
                        Border.borderThickness (Thickness(0., 0., 0., 1.))
                        Border.padding (Thickness(14., 10.))
                        Border.child (DockPanel.create [
                            DockPanel.children [
                                Icons.viewSemanticSized 16. Icons.search p.Muted |> View.withAttrs [ DockPanel.dock Dock.Left; Control.margin (Thickness(2., 0., 10., 0.)) ]
                                TextBox.create [
                                    TextBox.classes [ "composer-input" ]
                                    TextBox.fontSize Theme.typeScaleBody.Size
                                    focus
                                    TextBox.placeHolderText "搜索命令或快捷键…"
                                    TextBox.text query
                                    TextBox.onTextChanged change
                                    TextBox.onKeyDown ((fun e ->
                                        match e.Key with
                                        | Key.Escape -> e.Handled <- true; close ()
                                        | Key.Up -> e.Handled <- true; move -1
                                        | Key.Down -> e.Handled <- true; move 1
                                        | Key.Enter when not commands.IsEmpty -> e.Handled <- true; run commands[index].Id
                                        | _ -> ()), SubPatchOptions.OnChangeOf (query, index))
                                ]
                            ]
                        ])
                    ]
                    ScrollViewer.create [
                        Grid.row 1
                        ScrollViewer.maxHeight 360.
                        ScrollViewer.padding (Thickness(8., 6., 8., 8.))
                        ScrollViewer.content (StackPanel.create [
                            StackPanel.children (
                                if commands.IsEmpty then
                                    [ TextBlock.create [ TextBlock.text "没有匹配的命令"; TextBlock.margin 10.; TextBlock.foreground p.Muted ] :> IView ]
                                else commands |> List.mapi row |> List.concat)
                        ])
                    ]
                ]
            ])
        ])
    ]
