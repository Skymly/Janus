module Janus.App.TurnOutcome

open System
open Avalonia
open Avalonia.Controls
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Layout
open Avalonia.Media
open Janus.Ahp
open Janus.App.Design.Controls
open Janus.App.ShellModel

let private reason (turn: Turn) =
    let detail = defaultArg turn.Error ""
    if detail = "leftover" then "Host 已重启，本轮已停止"
    elif turn.Status = Aborted then "本轮已停止"
    elif detail = Janus.Runtime.KiloGateway.InvalidTokenDetail then Janus.Runtime.KiloGateway.InvalidTokenSummary
    elif detail = Janus.Runtime.KiloGateway.RestrictedDetail then Janus.Runtime.KiloGateway.RestrictedSummary
    elif detail.Contains("ResponseEnded", StringComparison.OrdinalIgnoreCase) then "响应中断，本轮已结束"
    elif detail.Contains("iterations", StringComparison.OrdinalIgnoreCase) then "达到步数上限，本轮已结束"
    else "执行失败，本轮已结束"

let interrupted (model: Model) (p: Theme.Palette) dispatch (session: Session) (turn: Turn) =
    let error = turn.Error |> Option.map TurnDiagnostics.redact
    let key = "error:" + session.Id + ":" + turn.Id
    let expanded = Set.contains key model.Timeline.ExpandedItems
    let failed = turn.Status = Failed
    let label =
        let plan =
            if (List.last session.Turns).Id = turn.Id then Inspector.latestPlan session
            else None
        match plan with
        | Some board ->
            sprintf "%s · 已完成 %d 项，剩余 %d 项" (reason turn) board.CompletedCount (board.TotalCount-board.CompletedCount)
        | None -> reason turn
    Border.create [
        Border.background (if failed then p.DangerSoft else p.SurfaceAlt)
        Border.cornerRadius Theme.RadiusMd
        Border.padding (Thickness(10., 5.))
        Border.child (
            StackPanel.create [
                StackPanel.spacing 4.
                StackPanel.children [
                    DockPanel.create [
                        DockPanel.children [
                            if error.IsSome then
                                Button.create [
                                    DockPanel.dock Dock.Right
                                    Button.classes [ "btn-ghost" ]
                                    Button.content (if expanded then "收起详情" else "技术详情")
                                    Button.fontSize Theme.typeScaleCaption.Size
                                    Button.padding (Thickness(6.,2.))
                                    automationName<Button> "技术详情"
                                    Button.onClick ((fun _ -> dispatch (ToggleActivityItem key)), SubPatchOptions.OnChangeOf key)
                                ]
                                |> iview
                            TextBlock.create [
                                TextBlock.text label
                                TextBlock.foreground (if failed then p.Danger else p.TextSecondary)
                                TextBlock.fontSize Theme.typeScaleCaption.Size
                                TextBlock.verticalAlignment VerticalAlignment.Center
                                TextBlock.textWrapping TextWrapping.Wrap
                            ]
                            |> iview
                        ]
                    ]
                    |> iview
                    match error with
                    | Some text when expanded ->
                        subtleButton "查看诊断与帮助" [
                            Button.content "查看诊断与帮助"
                            Button.onClick ((fun _ -> dispatch (SupportAction (Support.Inspect session.Id))), SubPatchOptions.OnChangeOf session.Id)
                        ] |> iview
                        SelectableTextBlock.create [
                            SelectableTextBlock.text text
                            SelectableTextBlock.textWrapping TextWrapping.Wrap
                            SelectableTextBlock.foreground p.TextSecondary
                            SelectableTextBlock.fontSize Theme.typeScaleCaption.Size
                        ]
                        |> iview
                        Button.create [
                            Button.classes [ "btn-ghost" ]
                            Button.content "复制技术详情"
                            automationName<Button> "复制技术详情"
                            Button.onClick ((fun _ -> dispatch (CopyText text)), SubPatchOptions.OnChangeOf text)
                        ]
                        |> iview
                    | _ -> ()
                ]
            ]
        )
    ]
    |> iview

let reconciliation (p: Theme.Palette) (session: Session) =
    match Janus.Host.JanusHost.VerificationReconciliation session with
    | null -> []
    | note ->
        [ TextBlock.create [
              TextBlock.text note
              TextBlock.foreground p.TextSecondary
              TextBlock.textWrapping TextWrapping.Wrap
              TextBlock.fontSize Theme.typeScaleCaption.Size
          ] |> iview ]

let review (p: Theme.Palette) (session: Session) =
    let scope = GoalProgress.current session
    match Inspector.latestPlan session with
    | Some plan when scope.NeedsReview ->
        [ TextBlock.create [
              TextBlock.text (sprintf "本轮已结束 · 局部计划 %d/%d · 原目标待核验" plan.CompletedCount plan.TotalCount)
              TextBlock.fontSize Theme.typeScaleControl.Size
              TextBlock.fontWeight FontWeight.SemiBold
              TextBlock.foreground p.Warning
          ] |> iview
          SelectableTextBlock.create [
              SelectableTextBlock.text scope.Goal
              SelectableTextBlock.foreground p.Text
              SelectableTextBlock.textWrapping TextWrapping.Wrap
              SelectableTextBlock.fontSize Theme.typeScaleBody.Size
          ] |> iview ]
    | _ -> []
