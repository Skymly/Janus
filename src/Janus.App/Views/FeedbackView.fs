module Janus.App.FeedbackView

open Avalonia
open Avalonia.Controls
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Layout
open Avalonia.Media
open Janus.App.Design.Controls
open Janus.App.FeedbackState
open Janus.App.ShellModel

let private toneColors tone (p: Theme.Palette) =
    match tone with
    | FeedbackTone.Success -> p.SuccessSoft, p.Success
    | FeedbackTone.Warning -> p.WarningSoft, p.Warning
    | FeedbackTone.Error -> p.DangerSoft, p.Danger
    | FeedbackTone.Info -> p.InfoSoft, p.Info

let view (state: State) (p: Theme.Palette) (dispatch: Msg -> unit) : IView =
    StackPanel.create [
        StackPanel.horizontalAlignment HorizontalAlignment.Center
        StackPanel.verticalAlignment VerticalAlignment.Top
        StackPanel.margin (Thickness(12., 56., 12., 0.))
        StackPanel.isHitTestVisible (not state.Visible.IsEmpty)
        StackPanel.spacing 6.
        automationName<StackPanel> "反馈通知"
        StackPanel.children [
            for notice in state.Visible do
                let _, foreground = toneColors notice.Tone p
                Border.create [
                    Border.maxWidth 560.
                    Border.padding (Thickness(10., 6., 4., 6.))
                    Border.cornerRadius Theme.RadiusMd
                    Border.background p.SurfaceOverlay
                    Border.borderBrush p.BorderSubtle
                    Border.borderThickness 1.
                    Border.classes [ "shadow-overlay" ]
                    automationName<Border> ("反馈 · " + notice.Message)
                    Border.child (
                        DockPanel.create [
                            DockPanel.children [
                                Border.create [
                                    DockPanel.dock Dock.Left
                                    Border.width 3.
                                    Border.cornerRadius 2.
                                    Border.background foreground
                                    Border.margin (Thickness(0., 2., 8., 2.))
                                ]
                                Button.create [
                                    DockPanel.dock Dock.Right
                                    Button.content (Icons.viewSized 12. Icons.close)
                                    Button.classes [ "btn-icon" ]
                                    Button.padding 4.
                                    automationName<Button> ("关闭通知 · " + string notice.Id)
                                    Control.tip "关闭通知"
                                    Button.onClick ((fun _ -> dispatch (DismissFeedback notice.Id)), SubPatchOptions.OnChangeOf notice.Id)
                                ]
                                TextBlock.create [
                                    TextBlock.text notice.Message
                                    TextBlock.foreground p.TextPrimary
                                    TextBlock.fontSize Theme.captionSize
                                    TextBlock.margin (Thickness(0., 0., 6., 0.))
                                    TextBlock.verticalAlignment VerticalAlignment.Center
                                    TextBlock.maxLines 2
                                    TextBlock.textWrapping TextWrapping.Wrap
                                    TextBlock.textTrimming TextTrimming.CharacterEllipsis
                                    Control.tip notice.Message
                                ]
                            ]
                        ])
                ]
                |> View.withKey (string notice.Id)
                :> IView
        ]
    ] |> iview
