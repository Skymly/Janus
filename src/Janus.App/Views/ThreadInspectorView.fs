module Janus.App.ThreadInspectorView

open Avalonia
open Avalonia.Controls
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Layout
open Avalonia.Media
open Janus.Ahp
open Janus.App.Design.Controls
open Janus.App.ShellModel

let inspectorChildren (model: Model) (p: Theme.Palette) dispatch (thread: Thread) =
    let session = model.Client.Snapshot
    let files = Inspector.files session thread.Id
    let planDetails = Inspector.planDetails thread
    let totals = Inspector.diffTotals files

    let fileViews =
        if files.IsEmpty then
            [ Border.create [
                  Border.background p.SurfaceRaised
                  Border.borderBrush p.BorderHairline
                  Border.borderThickness (Thickness 1.)
                  Border.cornerRadius Theme.RadiusMd
                  Border.padding 12.
                  Border.child (
                      TextBlock.create [
                          TextBlock.text "当前对话还没有文件变更。"
                          TextBlock.foreground p.Muted
                          TextBlock.fontSize Theme.typeScaleCaption.Size
                      ]
                  )
              ]
              |> iview ]
        else
            files
            |> List.map (fun file ->
                let key = Inspector.fileKey file
                let expanded = List.contains key model.Workbench.ExpandedPatches
                Border.create [
                    Border.background p.SurfaceRaised
                    Border.borderBrush p.BorderHairline
                    Border.borderThickness (Thickness 1.)
                    Border.cornerRadius Theme.RadiusMd
                    Border.padding 8.
                    Border.child (
                        StackPanel.create [
                            StackPanel.spacing 6.
                            StackPanel.children [
                                Button.create [
                                    Button.horizontalAlignment HorizontalAlignment.Stretch
                                    Button.horizontalContentAlignment HorizontalAlignment.Stretch
                                    Button.classes [ "btn-ghost" ]
                                    Button.padding (Thickness(4., 3.))
                                    Control.tip file.Path
                                    Button.onClick ((fun _ -> dispatch (TogglePatch key)), SubPatchOptions.OnChangeOf key)
                                    Button.content (
                                        Grid.create [
                                            Grid.columnDefinitions "*,Auto,Auto"
                                            Grid.children [
                                                TextBlock.create [
                                                    Grid.column 0
                                                    TextBlock.text file.Path
                                                    TextBlock.foreground p.Text
                                                    TextBlock.fontFamily Theme.mono
                                                    TextBlock.fontSize Theme.typeScaleMicro.Size
                                                    TextBlock.maxLines 1
                                                    TextBlock.textWrapping TextWrapping.NoWrap
                                                    TextBlock.textTrimming TextTrimming.CharacterEllipsis
                                                    TextBlock.verticalAlignment VerticalAlignment.Center
                                                ]
                                                DiffView.badge p (DiffView.stats file.Patch) |> View.withAttrs [ Grid.column 1 ]
                                                Icons.viewSized 12. (if expanded then Icons.chevronDown else Icons.forward) |> View.withAttrs [ Grid.column 2 ]
                                            ]
                                        ]
                                    )
                                ]
                                if expanded then DiffView.render p file.Patch
                            ]
                        ]
                    )
                ]
                |> iview)

    let changesHeader =
        DockPanel.create [
            DockPanel.children [
                if not files.IsEmpty then
                    StackPanel.create [
                        DockPanel.dock Dock.Right
                        StackPanel.orientation Orientation.Horizontal
                        StackPanel.spacing 4.
                        StackPanel.children [
                            Button.create [
                                Button.classes [ "btn-ghost" ]
                                Button.content "全部展开"
                                Button.fontSize Theme.typeScaleMicro.Size
                                Button.padding (Thickness(6., 2.))
                                let keys = files |> List.map Inspector.fileKey
                                Button.onClick ((fun _ -> dispatch (ExpandAllPatches keys)), SubPatchOptions.OnChangeOf keys)
                            ]
                            Button.create [
                                Button.classes [ "btn-ghost" ]
                                Button.content "收起"
                                Button.fontSize Theme.typeScaleMicro.Size
                                Button.padding (Thickness(6., 2.))
                                Button.onClick (fun _ -> dispatch CollapseAllPatches)
                            ]
                        ]
                    ]
                StackPanel.create [
                    StackPanel.orientation Orientation.Horizontal
                    StackPanel.spacing 6.
                    StackPanel.children [
                        TextBlock.create [
                            TextBlock.text "文件变更"
                            TextBlock.fontWeight FontWeight.SemiBold
                            TextBlock.foreground p.Text
                            TextBlock.verticalAlignment VerticalAlignment.Center
                        ]
                        DiffView.badge p totals
                    ]
                ]
            ]
        ]
        |> iview

    let subagents = Inspector.subagents session thread.Id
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
                Button.onClick ((fun _ -> dispatch (SelectThread sub.Id)), SubPatchOptions.OnChangeOf sub.Id)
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
                    let readyHint = TaskBoard.readinessSummary plan.Steps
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
                                                  TextBlock.text plan.Title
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
                                      match readyHint with
                                      | Some hint ->
                                          TextBlock.create [
                                              TextBlock.text hint
                                              TextBlock.foreground p.Accent
                                              TextBlock.fontSize Theme.typeScaleMicro.Size
                                          ]
                                          |> iview
                                      | None -> () ]
                                    @ (let showReadiness = TaskBoard.hasDependencies plan.Steps
                                       plan.Steps
                                       |> List.map (fun step ->
                                           let readiness = TaskBoard.evaluateStep plan.Steps step
                                           let linked = TaskBoard.linkSubagents step subagents
                                           let marker, markerBrush : Geometry * IBrush =
                                               match readiness with
                                               | TaskBoard.Done -> Icons.check, (p.Success :> IBrush)
                                               | TaskBoard.Active -> Icons.runningGlyph, (p.RunningDot :> IBrush)
                                               | TaskBoard.Ready ->
                                                   Icons.ring, (if showReadiness then (p.Accent :> IBrush) else (p.Muted :> IBrush))
                                               | TaskBoard.DepBlocked _ | TaskBoard.Blocked -> Icons.blockedGlyph, (p.Warning :> IBrush)
                                               | TaskBoard.Failed -> Icons.close, (p.Danger :> IBrush)
                                               | TaskBoard.WaitingOn _ -> Icons.ring, (p.Muted :> IBrush)
                                           let metaText =
                                               match readiness with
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
    | Chrome.Changes -> changesHeader :: fileViews
    | Chrome.Plan -> planViews
    | Chrome.Files | Chrome.Browser -> []
