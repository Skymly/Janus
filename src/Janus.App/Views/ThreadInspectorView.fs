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
open Janus.App.ShellQueries
open Janus.App.ShellServices

let inspectorChildren (model: Model) (p: Theme.Palette) dispatch (thread: Thread) =
    let busy = thread.ActiveTurn.IsSome
    let session = model.Client.Snapshot
    let files = Inspector.files session thread.Id
    let bindings = Inspector.mcpSummary thread
    let planDetails = Inspector.planDetails thread
    let grants = ThreadGrants.live thread |> List.ofSeq
    let totals = Inspector.diffTotals files

    let fileViews =
        if files.IsEmpty then
            [ Border.create [
                  Border.background p.Card
                  Border.borderBrush p.Line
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
                    Border.background p.Card
                    Border.borderBrush p.Line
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
                                Button.content "全部展开"
                                Button.fontSize Theme.typeScaleMicro.Size
                                Button.padding (Thickness(6., 2.))
                                let keys = files |> List.map Inspector.fileKey
                                Button.onClick ((fun _ -> dispatch (ExpandAllPatches keys)), SubPatchOptions.OnChangeOf keys)
                            ]
                            Button.create [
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

    let planViews =
        if planDetails.IsEmpty then
            [ Border.create [
                  Border.background p.Card
                  Border.borderBrush p.Line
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
                Border.create [
                    Border.background p.Card
                    Border.borderBrush p.Line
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
                                  |> iview ]
                                @ (plan.Steps
                                   |> List.map (fun step ->
                                       let marker, markerBrush : Geometry * IBrush =
                                           match step.Status with
                                           | PlanStepStatus.Completed -> Icons.check, (p.RunningDot :> IBrush)
                                           | PlanStepStatus.InProgress -> Icons.statusGlyph, (p.RunningDot :> IBrush)
                                           | PlanStepStatus.Pending -> Icons.ring, (p.Muted :> IBrush)
                                       Grid.create [
                                           Grid.columnDefinitions "16,*"
                                           Grid.children [
                                               Icons.viewSemantic marker markerBrush |> View.withAttrs [ Grid.column 0 ]
                                               TextBlock.create [
                                                   Grid.column 1
                                                   TextBlock.text step.Label
                                                   TextBlock.foreground (if step.Status = PlanStepStatus.Completed then (p.Muted :> IBrush) else (p.Text :> IBrush))
                                                   TextBlock.fontSize Theme.typeScaleCaption.Size
                                                   TextBlock.textWrapping TextWrapping.Wrap
                                               ]
                                           ]
                                       ]
                                       |> iview)))
                        ]
                    )
                ]
                |> iview)

    let mcpListViews =
        if thread.McpBindings.IsEmpty then
            [ TextBlock.create [
                  TextBlock.text "尚未连接 MCP 服务。"
                  TextBlock.foreground p.Muted
                  TextBlock.fontSize Theme.typeScaleCaption.Size
              ]
              |> iview ]
        else
            List.zip thread.McpBindings bindings
            |> List.map (fun (binding, summary) ->
                let preview =
                    match currentMcpReview model with
                    | Some review when review.ThreadId = thread.Id && review.Name = binding.Name && review.DefinitionId = binding.DefinitionId -> Some review.Preview
                    | _ -> None
                Border.create [
                    Border.background p.SurfaceAlt
                    Border.borderBrush p.Line
                    Border.borderThickness (Thickness 1.)
                    Border.cornerRadius Theme.RadiusSm
                    Border.padding (Thickness(8., 5.))
                    Border.child (
                        StackPanel.create [
                            StackPanel.children [
                                yield DockPanel.create [
                                    DockPanel.children [
                                        Button.create [
                                            DockPanel.dock Dock.Right
                                            Button.content (Icons.viewSized 12. Icons.close)
                                            Button.fontSize Theme.typeScaleCaption.Size
                                            Button.padding (Thickness(6., 1.))
                                            Control.tip (Strings.detachMcp binding.Name)
                                            automationName<Button> (Strings.detachMcp binding.Name)
                                            Button.onClick ((fun _ -> dispatch (DetachMcpByName binding.Name)), SubPatchOptions.OnChangeOf binding.Name)
                                        ]
                                        TextBlock.create [
                                            TextBlock.text summary
                                            TextBlock.foreground p.Text
                                            TextBlock.fontSize Theme.typeScaleMicro.Size
                                            TextBlock.fontFamily Theme.mono
                                            TextBlock.textWrapping TextWrapping.Wrap
                                            TextBlock.verticalAlignment VerticalAlignment.Center
                                        ]
                                    ]
                                ]
                                match binding.Trust with
                                | McpTrust.Pending ->
                                    yield subtleButton ("查看启动命令 · " + binding.Name) [
                                        Button.content "查看启动命令"
                                        Button.onClick ((fun _ -> dispatch (ReviewThreadMcp(thread.Id, binding.Name, binding.DefinitionId))), SubPatchOptions.OnChangeOf (thread.Id, binding.Name, binding.DefinitionId))
                                    ]
                                    match preview with
                                    | Some text ->
                                        yield TextBlock.create [
                                            TextBlock.text text
                                            TextBlock.foreground p.Text
                                            TextBlock.textWrapping TextWrapping.Wrap
                                        ]
                                        yield primaryButton ("信任并启动 · " + binding.Name) [
                                            Button.content "信任并启动"
                                            Button.onClick ((fun _ -> dispatch (SetThreadMcpTrust(thread.Id, binding.Name, binding.DefinitionId, true))), SubPatchOptions.OnChangeOf (thread.Id, binding.Name, binding.DefinitionId))
                                        ]
                                    | None -> ()
                                | McpTrust.Trusted ->
                                    yield dangerButton ("撤销信任 · " + binding.Name) [
                                        Button.content "撤销信任"
                                        Button.onClick ((fun _ -> dispatch (SetThreadMcpTrust(thread.Id, binding.Name, binding.DefinitionId, false))), SubPatchOptions.OnChangeOf (thread.Id, binding.Name, binding.DefinitionId))
                                    ]
                                | McpTrust.Missing ->
                                    yield TextBlock.create [
                                        TextBlock.text "定义缺失，请重新登记。"
                                        TextBlock.foreground p.Muted
                                        TextBlock.textWrapping TextWrapping.Wrap
                                    ]
                            ]
                        ]
                    )
                ]
                |> iview)

    let threadTab =
        [ Border.create [
              Border.background p.Card
              Border.borderBrush p.Line
              Border.borderThickness (Thickness 1.)
              Border.cornerRadius Theme.RadiusMd
              Border.padding 10.
              Border.child (
                  StackPanel.create [
                      StackPanel.spacing 7.
                      StackPanel.children [
                          TextBlock.create [
                              TextBlock.text "工作区"
                              TextBlock.foreground p.Text
                              TextBlock.fontSize Theme.typeScaleCaption.Size
                              TextBlock.fontWeight FontWeight.SemiBold
                          ]
                          TextBox.create [
                              TextBox.classes [ "field-input" ]
                              TextBox.text model.Workspace
                              TextBox.fontSize Theme.typeScaleCaption.Size
                              TextBox.onTextChanged (WorkspaceChanged >> dispatch)
                          ]
                          StackPanel.create [
                              StackPanel.orientation Orientation.Horizontal
                              StackPanel.spacing 6.
                              StackPanel.children [
                                  Button.create [
                                      Button.content "选择文件夹…"
                                      Button.classes [ "btn-subtle" ]
                                      Button.fontSize Theme.typeScaleCaption.Size
                                      Button.isEnabled (not busy)
                                      Button.onClick (fun _ -> pickWorkspaceFolder (fun path -> dispatch (ApplyWorkspaceFolder path)))
                                  ]
                                  Button.create [
                                      Button.content "应用工作区"
                                      Button.classes [ "btn-subtle" ]
                                      Button.fontSize Theme.typeScaleCaption.Size
                                      Button.isEnabled (not busy)
                                      Button.onClick (fun _ -> dispatch SetWorkspace)
                                  ]
                              ]
                          ]
                      ]
                  ]
              )
          ]
          |> iview
          Border.create [
              Border.background p.Card
              Border.borderBrush p.Line
              Border.borderThickness (Thickness 1.)
              Border.cornerRadius Theme.RadiusMd
              Border.padding 10.
              Border.child (
                  StackPanel.create [
                      StackPanel.spacing 7.
                      StackPanel.children [
                          DockPanel.create [
                              DockPanel.children [
                                  Button.create [
                                      DockPanel.dock Dock.Right
                                      Button.content "撤销授权"
                                      Button.classes [ "btn-subtle" ]
                                      Button.fontSize Theme.typeScaleMicro.Size
                                      Button.padding (Thickness(7., 3.))
                                      Button.isEnabled (not grants.IsEmpty)
                                      Button.onClick (fun _ -> dispatch ForgetGrant)
                                  ]
                                  TextBlock.create [
                                      TextBlock.text "此对话的授权"
                                      TextBlock.foreground p.Text
                                      TextBlock.fontSize Theme.typeScaleCaption.Size
                                      TextBlock.fontWeight FontWeight.SemiBold
                                      TextBlock.verticalAlignment VerticalAlignment.Center
                                  ]
                              ]
                          ]
                          if grants.IsEmpty then
                              TextBlock.create [
                                  TextBlock.text "此对话暂无持续授权。"
                                  TextBlock.foreground p.Muted
                                  TextBlock.fontSize Theme.typeScaleCaption.Size
                              ]
                              |> iview
                          else
                              WrapPanel.create [
                                  WrapPanel.orientation Orientation.Horizontal
                                  WrapPanel.children (
                                      grants
                                      |> List.map (fun g ->
                                          Border.create [
                                              Border.background p.AccentSoft
                                              Border.cornerRadius Theme.RadiusSm
                                              Border.padding (Thickness(7., 3.))
                                              Border.margin (Thickness(0., 0., 5., 5.))
                                              Border.child (
                                                  TextBlock.create [
                                                      TextBlock.text g
                                                      TextBlock.foreground p.Accent
                                                      TextBlock.fontSize Theme.typeScaleMicro.Size
                                                      TextBlock.fontWeight FontWeight.Medium
                                                  ]
                                              )
                                          ]
                                          |> iview)
                                  )
                              ]
                              |> iview
                      ]
                  ]
              )
          ]
          |> iview
          Border.create [
              Border.background p.Card
              Border.borderBrush p.Line
              Border.borderThickness (Thickness 1.)
              Border.cornerRadius Theme.RadiusMd
              Border.padding 10.
              Border.child (
                  StackPanel.create [
                      StackPanel.spacing 7.
                      StackPanel.children (
                          [ TextBlock.create [
                                TextBlock.text "MCP 服务"
                                TextBlock.fontWeight FontWeight.SemiBold
                                TextBlock.foreground p.Text
                                TextBlock.fontSize Theme.typeScaleCaption.Size
                            ]
                            |> iview ]
                          @ mcpListViews
                          @ [ TextBox.create [
                                  TextBox.classes [ "field-input" ]
                                  TextBox.text model.Workbench.McpName
                                  TextBox.placeHolderText "服务名称"
                                  TextBox.fontSize Theme.typeScaleCaption.Size
                                  TextBox.onTextChanged (McpNameChanged >> dispatch)
                              ]
                              |> iview
                              TextBox.create [
                                  TextBox.classes [ "field-input" ]
                                  TextBox.text model.Workbench.McpCommand
                                  TextBox.placeHolderText Strings.menuMcpCommand
                                  TextBox.fontSize Theme.typeScaleCaption.Size
                                  TextBox.onTextChanged (McpCommandChanged >> dispatch)
                              ]
                              |> iview
                              TextBox.create [
                                  TextBox.classes [ "field-input" ]
                                  TextBox.text model.Workbench.McpArgs
                                  TextBox.placeHolderText Strings.menuMcpArguments
                                  TextBox.fontSize Theme.typeScaleCaption.Size
                                  TextBox.onTextChanged (McpArgsChanged >> dispatch)
                              ]
                              |> iview
                              WrapPanel.create [
                                  WrapPanel.orientation Orientation.Horizontal
                                  WrapPanel.children [
                                      Button.create [
                                          Button.content "登记 MCP"
                                          Button.classes [ "btn-primary" ]
                                          Button.fontSize Theme.typeScaleCaption.Size
                                          Button.margin (Thickness(0., 0., 6., 4.))
                                          Button.onClick (fun _ -> dispatch Attach)
                                      ]
                                      Button.create [
                                          Button.content "断开 MCP"
                                          Button.classes [ "btn-subtle" ]
                                          Button.fontSize Theme.typeScaleCaption.Size
                                          Button.margin (Thickness(0., 0., 6., 4.))
                                          Button.onClick (fun _ -> dispatch Detach)
                                      ]
                                      Button.create [
                                          Button.content "清空 MCP"
                                          Button.classes [ "btn-subtle" ]
                                          Button.fontSize Theme.typeScaleCaption.Size
                                          Button.margin (Thickness(0., 0., 0., 4.))
                                          Button.onClick (fun _ -> dispatch ClearMcp)
                                      ]
                                  ]
                              ]
                              |> iview ])
                  ]
              )
          ]
          |> iview ]

    match model.Chrome.WorkspaceTab with
    | Chrome.Changes -> changesHeader :: fileViews
    | Chrome.Plan -> planViews
    | Chrome.Thread -> threadTab
    | _ -> []

