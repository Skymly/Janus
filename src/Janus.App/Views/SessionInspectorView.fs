module Janus.App.SessionInspectorView

open Avalonia
open Avalonia.Controls
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Layout
open Avalonia.Media
open Janus.Ahp
open Janus.App.Design.Controls
open Janus.App.ShellModel

let inspectorChildren (model: Model) (p: Theme.Palette) dispatch (session: Session) =
    let hostState = model.Client.Snapshot
    let planDetails = Inspector.planDetails session
    let currentPlan = Inspector.latestPlan session
    let scope = GoalProgress.current session
    let subagents = Inspector.subagents hostState session.Id
    let planViews =
        let renderSubagentChip (sub: Inspector.SubagentRow) =
            let detail =
                sub.OutputSummary
                |> Option.defaultValue sub.ProgressText
            Button.create [
                Button.horizontalAlignment HorizontalAlignment.Stretch
                Button.horizontalContentAlignment HorizontalAlignment.Stretch
                Button.classes [ "btn-ghost" ]
                Button.padding (Thickness(6., 3.))
                Design.Controls.automationName<Button> ("计划子代理 · " + sub.Id)
                Control.tip ("进入子对话：" + sub.Title)
                Button.onClick ((fun _ -> dispatch (SelectSession sub.Id)), SubPatchOptions.OnChangeOf sub.Id)
                Button.content (
                    StackPanel.create [
                        StackPanel.spacing 1.
                        StackPanel.children [
                            DockPanel.create [
                                DockPanel.children [
                                    TextBlock.create [
                                        DockPanel.dock Dock.Right
                                        TextBlock.text "查看 →"
                                        TextBlock.foreground p.Muted
                                        TextBlock.fontSize Theme.typeScaleMicro.Size
                                    ]
                                    TextBlock.create [
                                        TextBlock.text (
                                            sprintf "%s%s · %s"
                                                sub.Role
                                                (sub.TaskId |> Option.map (sprintf " (%s)") |> Option.defaultValue "")
                                                sub.Status)
                                        TextBlock.foreground (if sub.Status = "Running" then p.RunningDot else p.TextSecondary)
                                        TextBlock.fontSize Theme.typeScaleMicro.Size
                                        TextBlock.fontWeight FontWeight.Medium
                                        TextBlock.textTrimming TextTrimming.CharacterEllipsis
                                    ]
                                ]
                            ]
                            if not (System.String.IsNullOrWhiteSpace detail) then
                                TextBlock.create [
                                    TextBlock.text detail
                                    TextBlock.foreground p.Muted
                                    TextBlock.fontSize Theme.typeScaleMicro.Size
                                    TextBlock.maxLines 2
                                    TextBlock.textWrapping TextWrapping.Wrap
                                ]
                        ]
                    ]
                )
            ]
            |> View.withKey ("plan-sub:" + sub.Id)
            |> iview
        let cards =
            if planDetails.IsEmpty then
                [ Border.create [
                      Border.background p.SurfaceRaised
                      Border.borderBrush p.BorderHairline
                      Border.borderThickness (Thickness 1.)
                      Border.cornerRadius Theme.RadiusMd
                      Border.padding 12.
                      Border.child (
                          TextBlock.create [
                              TextBlock.text "当前对话还没有计划。"
                              TextBlock.foreground p.Muted
                              TextBlock.fontSize Theme.typeScaleCaption.Size
                          ]
                      )
                  ]
                  |> iview ]
            else
                planDetails
                |> List.map (fun plan ->
                    let ratio =
                        if plan.TotalCount = 0 then 0.
                        else float plan.CompletedCount / float plan.TotalCount
                    let current = currentPlan |> Option.exists (fun cur -> cur.TurnNumber=plan.TurnNumber && cur.PlanId=plan.PlanId)
                    let running = current && session.ActiveTurn.IsSome
                    let readyHint = if running then TaskBoard.readinessSummary plan.Steps else None
                    let caption =
                        if current then
                            if scope.NeedsReview then "当前局部计划 · 原目标待核验"
                            elif running then "当前计划"
                            else "最近任务快照"
                        else "历史计划"
                    Border.create [
                        Border.background p.SurfaceRaised
                        Border.borderBrush p.BorderHairline
                        Border.borderThickness (Thickness 1.)
                        Border.cornerRadius Theme.RadiusMd
                        Border.padding 10.
                        Border.child (
                            StackPanel.create [
                                StackPanel.spacing 6.
                                StackPanel.children (
                                    [ DockPanel.create [
                                          DockPanel.children [
                                              TextBlock.create [
                                                  DockPanel.dock Dock.Right
                                                  TextBlock.text (sprintf "%d/%d" plan.CompletedCount plan.TotalCount)
                                                  TextBlock.foreground p.Accent
                                                  TextBlock.fontSize Theme.typeScaleMicro.Size
                                                  TextBlock.fontWeight FontWeight.SemiBold
                                                  TextBlock.verticalAlignment VerticalAlignment.Center
                                              ]
                                              TextBlock.create [
                                                  TextBlock.text (sprintf "第 %d 轮 · %s · %s" plan.TurnNumber caption plan.Title)
                                                  TextBlock.foreground p.Text
                                                  TextBlock.fontSize Theme.typeScaleControl.Size
                                                  TextBlock.fontWeight FontWeight.SemiBold
                                                  TextBlock.textWrapping TextWrapping.Wrap
                                              ]
                                          ]
                                      ]
                                      |> iview
                                      ProgressBar.create [
                                          ProgressBar.minimum 0.
                                          ProgressBar.maximum 1.
                                          ProgressBar.value ratio
                                          ProgressBar.height 4.
                                          ProgressBar.foreground p.Accent
                                          ProgressBar.background p.SurfaceAlt
                                      ]
                                      |> iview
                                      match if current then GoalProgress.deliveryStatus session else None with
                                      | Some status ->
                                          TextBlock.create [
                                              TextBlock.text status
                                              TextBlock.foreground p.TextSecondary
                                              TextBlock.textWrapping TextWrapping.Wrap
                                              TextBlock.fontSize Theme.typeScaleCaption.Size
                                          ] |> iview
                                      | None -> ()
                                      match readyHint with
                                      | Some hint ->
                                          TextBlock.create [
                                              TextBlock.text hint
                                              TextBlock.foreground p.Accent
                                              TextBlock.fontSize Theme.typeScaleMicro.Size
                                          ]
                                          |> iview
                                      | None -> () ]
                                    @ (let showReadiness = running && TaskBoard.hasDependencies plan.Steps
                                       plan.Steps
                                       |> List.map (fun step ->
                                           let readiness = TaskBoard.evaluateStep plan.Steps step
                                           let linked = TaskBoard.linkSubagents step (subagents |> List.filter (fun s -> s.ParentTurnId = session.Turns[plan.TurnNumber-1].Id))
                                           let marker, markerBrush : Geometry * IBrush =
                                               match readiness with
                                               | TaskBoard.Done -> Icons.check, (p.Success :> IBrush)
                                               | TaskBoard.Active when not running -> Icons.ring, (p.Muted :> IBrush)
                                               | TaskBoard.Active -> Icons.runningGlyph, (p.RunningDot :> IBrush)
                                               | TaskBoard.Ready ->
                                                   Icons.ring, (if showReadiness then (p.Accent :> IBrush) else (p.Muted :> IBrush))
                                               | TaskBoard.DepBlocked _ | TaskBoard.Blocked -> Icons.blockedGlyph, (p.Warning :> IBrush)
                                               | TaskBoard.Failed -> Icons.close, (p.Danger :> IBrush)
                                               | TaskBoard.WaitingOn _ -> Icons.ring, (p.Muted :> IBrush)
                                           let metaText =
                                               match readiness with
                                               | TaskBoard.Active when not running -> Some "快照时正在处理"
                                               | TaskBoard.Ready when showReadiness -> Some "可执行"
                                               | TaskBoard.WaitingOn deps -> Some ("等待 " + String.concat ", " deps)
                                               | TaskBoard.DepBlocked deps -> Some ("前置受阻 · " + String.concat ", " deps)
                                               | _ -> step.Note
                                           Grid.create [
                                               Grid.columnDefinitions "16,*"
                                               Grid.children [
                                                   Icons.viewSemantic marker markerBrush |> View.withAttrs [ Grid.column 0; Control.verticalAlignment VerticalAlignment.Top ]
                                                   StackPanel.create [
                                                       Grid.column 1
                                                       StackPanel.spacing 2.
                                                       StackPanel.children (
                                                           [ TextBlock.create [
                                                                 TextBlock.text step.Label
                                                                 TextBlock.foreground (if step.Status = PlanStepStatus.Completed then (p.Muted :> IBrush) else (p.Text :> IBrush))
                                                                 TextBlock.fontSize Theme.typeScaleCaption.Size
                                                                 TextBlock.textWrapping TextWrapping.Wrap
                                                             ]
                                                             |> iview ]
                                                           @ (match metaText with
                                                              | Some m when not (System.String.IsNullOrWhiteSpace m) ->
                                                                  [ TextBlock.create [
                                                                        TextBlock.text m
                                                                        TextBlock.foreground (if showReadiness && readiness = TaskBoard.Ready then (p.Accent :> IBrush) else (p.Muted :> IBrush))
                                                                        TextBlock.fontSize Theme.typeScaleMicro.Size
                                                                        TextBlock.textWrapping TextWrapping.Wrap
                                                                    ]
                                                                    |> iview ]
                                                              | _ -> [])
                                                           @ (linked |> List.map renderSubagentChip))
                                                   ]
                                               ]
                                           ]
                                           |> iview)))
                            ]
                        )
                    ]
                    |> iview)
        let subagentSection =
            if subagents.IsEmpty then []
            else
                [ Border.create [
                      Border.background p.SurfaceRaised
                      Border.borderBrush p.BorderHairline
                      Border.borderThickness (Thickness 1.)
                      Border.cornerRadius Theme.RadiusMd
                      Border.padding 10.
                      Border.child (
                          StackPanel.create [
                              StackPanel.spacing 6.
                              StackPanel.children (
                                  [ DockPanel.create [
                                        DockPanel.children [
                                            TextBlock.create [
                                                DockPanel.dock Dock.Right
                                                TextBlock.text (TaskBoard.subagentSummaryLine subagents)
                                                TextBlock.foreground p.Muted
                                                TextBlock.fontSize Theme.typeScaleMicro.Size
                                            ]
                                            TextBlock.create [
                                                TextBlock.text (sprintf "子代理 (%d)" subagents.Length)
                                                TextBlock.foreground p.Text
                                                TextBlock.fontSize Theme.typeScaleControl.Size
                                                TextBlock.fontWeight FontWeight.SemiBold
                                            ]
                                        ]
                                    ]
                                    |> iview ]
                                  @ (subagents |> List.map renderSubagentChip))
                          ]
                      )
                  ]
                  |> iview ]
        cards @ subagentSection

    match model.Chrome.WorkspaceTab with
    | Chrome.Changes -> ChangeReviewView.view model p dispatch session
    | Chrome.Plan -> planViews
    | Chrome.Files | Chrome.Browser -> []
