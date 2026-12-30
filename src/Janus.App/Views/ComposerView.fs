module Janus.App.ComposerView

open System
open Avalonia
open Avalonia.Controls
open Avalonia.FuncUI.Builder
open Avalonia.FuncUI.DSL
open Avalonia.Controls.Primitives
open Avalonia.FuncUI.Types
open Avalonia.Input
open Avalonia.Layout
open Avalonia.Media
open Janus.Ahp
open Janus.App.Design.Controls
open Janus.App.ShellModel
open Janus.App.ShellServices

/// DockPanel supplies the actual remaining height after the title bar and terminal.
/// Reserve reading space after measuring the input, actions and telemetry at their true size.
type ComposerLayout() =
    inherit StackPanel()
    override this.MeasureOverride(available) =
        if this.Children.Count > 0 then
            let extras = this.Children[0]
            let mutable used = this.Spacing * float (this.Children.Count - 1)
            for i in 1 .. this.Children.Count-1 do
                let child = this.Children[i]
                child.Measure(Size(available.Width, Double.PositiveInfinity))
                used <- used + child.DesiredSize.Height
            let room = max 0. (available.Height - used)
            let reserve = min 184. (max 0. (room - 88.))
            extras.MaxHeight <- max 0. (room - reserve)
        base.MeasureOverride(available)

let private changesetSummaryStrip (model: Model) (p: Theme.Palette) dispatch (selected: Session option) =
    match selected with
    | None -> []
    | Some session ->
        let files = Inspector.files model.Client.Snapshot session.Id
        let dismissed = Map.tryFind session.Id model.Workbench.DismissedChangesetFingerprints
        match Inspector.changesetStrip files dismissed with
        | None -> []
        | Some strip ->
            let present =
                match WorkbenchActions.currentReview model session.Id with
                | Some r when r.ExistingRecorded.HasValue ->
                    Some r.ExistingRecorded.Value
                | _ ->
                    model.Workbench.ExistingFiles
                    |> Option.bind (fun (key,count) -> if Some key = WorkbenchActions.fileCheck model.Client.Snapshot session then count else None)
            let history = if files |> List.exists (fun f -> f.SessionId <> session.Id) then "历史含子代理" else "历史"
            let sameRoot = session.Turns |> List.forall (fun t -> isNull t.PreviousWorkspaceOrNull || t.PreviousWorkspaceOrNull = session.Workspace)
            let current =
                match present with
                | Some n when sameRoot && session.ActiveTurn.IsNone -> sprintf "现存 %d 个" n
                | _ -> "现存未知"
            [ Border.create [
                  Border.horizontalAlignment HorizontalAlignment.Stretch
                  Border.maxWidth 760.
                  Border.margin (Thickness(24., 2., 24., 0.))
                  Border.background p.SurfaceRaised
                  Border.borderBrush p.BorderHairline
                  Border.borderThickness (Thickness 1.)
                  Border.cornerRadius Theme.RadiusLg
                  Border.padding (Thickness(14., 5.))
                  Border.child (
                      DockPanel.create [
                          DockPanel.children [
                              Button.create [
                                  DockPanel.dock Dock.Right
                                  Button.classes [ "btn-icon" ]
                                  Button.height 24.
                                  Button.minWidth 24.
                                  Button.padding (Thickness 2.)
                                  Button.content (Icons.viewSized 11. Icons.close)
                                  Control.tip "收起变更摘要"
                                  automationName<Button> "收起变更摘要"
                                  Button.onClick (
                                      (fun _ -> dispatch (DismissChangesetStrip(session.Id, strip.Fingerprint))),
                                      SubPatchOptions.OnChangeOf (session.Id, strip.Fingerprint))
                              ]
                              Button.create [
                                  DockPanel.dock Dock.Right
                                  Button.classes [ "btn-ghost" ]
                                  Button.content "查看变更"
                                  Button.fontSize Theme.typeScaleMicro.Size
                                  Button.padding (Thickness(8., 2.))
                                  Button.margin (Thickness(4., 0.))
                                  automationName<Button> "查看变更"
                                  Button.onClick (fun _ -> dispatch (SelectWorkspaceTab Chrome.Changes))
                              ]
                              StackPanel.create [
                                  StackPanel.orientation Orientation.Horizontal
                                  StackPanel.spacing 6.
                                  StackPanel.verticalAlignment VerticalAlignment.Center
                                  StackPanel.children [
                                      Icons.viewSemanticSized 13. Icons.file (p.Muted :> IBrush)
                                      TextBlock.create [
                                          TextBlock.text (sprintf "%s %d 个路径 · %s · 补丁合计" history strip.FileCount current)
                                          TextBlock.foreground p.TextSecondary
                                          TextBlock.fontSize Theme.typeScaleCaption.Size
                                          TextBlock.verticalAlignment VerticalAlignment.Center
                                      ]
                                      DiffView.badge p strip.Stats
                                  ]
                              ]
                          ]
                      ]
                  )
              ]
              |> iview ]

let private primaryCtaButton enterToSend (action: ComposerBar.PrimaryAction) dispatch =
    match action with
    | ComposerBar.StopActiveTurn ->
        Button.create [
            Button.classes [ "btn-cta-circle" ]
            Button.content (Icons.viewSized 12. Icons.stop)
            Control.tip "停止当前轮次（更多操作可强制中断）"
            automationName<Button> "停止当前轮次"
            Button.onClick (fun _ -> dispatch StopTurn)
        ]
        |> iview
    | ComposerBar.SteerPrompt ->
        Button.create [
            Button.classes [ "btn-cta-circle" ]
            Button.content (Icons.viewSized 15. Icons.up)
            Control.tip (ComposerBar.steerHint enterToSend)
            automationName<Button> "追加"
            Button.onClick (fun _ -> dispatch Send)
        ]
        |> iview
    | ComposerBar.SendPrompt ->
        Button.create [
            Button.classes [ "btn-cta-circle" ]
            Button.content (Icons.viewSized 15. Icons.up)
            Control.tip "发送"
            automationName<Button> "发送"
            Button.isEnabled true
            Button.onClick (fun _ -> dispatch Send)
        ]
        |> iview
    | ComposerBar.DisabledSend ->
        Button.create [
            Button.classes [ "btn-cta-circle" ]
            Button.content (Icons.viewSized 15. Icons.up)
            Control.tip "输入内容后发送"
            automationName<Button> "发送"
            Button.isEnabled false
            Button.onClick (fun _ -> dispatch Send)
        ]
        |> iview

let composer (model: Model) (p: Theme.Palette) dispatch (selected: Session option) (pendingOverlay: IView list) =
    let primary = ComposerBar.primary selected
    let action = ComposerBar.primaryAction selected model.Composer.Text
    let queued = ComposerBar.queued selected
    let quickInsertButton, workModePicker, approvalPolicyPicker, modelPicker =
        ComposerSelectors.pickers model p dispatch selected

    let aboveInput, footerModes =
        match selected with
        | Some session when Reducer.canSwitchModeInPlace session && not workModePicker.IsEmpty ->
            [ ComposerSelectors.newSessionSelectors model session dispatch workModePicker ], []
        | _ -> [], workModePicker

    let contextStrip =
        if not (ComposerBar.canStop selected) && queued.IsEmpty then []
        else
            [ Border.create [
                  Border.background (if queued.IsEmpty then p.RunningSoft else p.QueuedSoft)
                  Border.padding (Thickness(12., 4.))
                  Border.cornerRadius Theme.RadiusSm
                  Border.child (DockPanel.create [
                      DockPanel.children [
                          if not queued.IsEmpty then
                              for label, queueAction in [ "移除首条", DropQueue; "清空", ClearQueue ] do
                                  Button.create [
                                      DockPanel.dock Dock.Right
                                      Button.classes [ "btn-ghost" ]
                                      Button.content label
                                      Button.fontSize Theme.typeScaleMicro.Size
                                      Button.padding (Thickness(6., 2.))
                                      Button.onClick ((fun _ -> dispatch queueAction), SubPatchOptions.OnChangeOf queueAction)
                                  ] |> iview
                          TextBlock.create [
                              TextBlock.text (
                                  if not queued.IsEmpty then sprintf "排队 %d 条 · %s" queued.Length queued.Head
                                  elif not pendingOverlay.IsEmpty then "等待审批 · 可追加指令"
                                  else
                                      selected |> Option.bind _.ActiveTurn |> Option.map (TurnActivity.currentAt model.RailUi.NowUtcMs)
                                      |> Option.defaultValue "执行中" |> fun state -> state + " · 可追加指令")
                              TextBlock.foreground (if queued.IsEmpty then p.RunningDot else p.Warning)
                              TextBlock.textTrimming TextTrimming.CharacterEllipsis
                              TextBlock.verticalAlignment VerticalAlignment.Center
                              TextBlock.fontSize Theme.captionSize
                          ] |> iview
                      ]
                  ])
              ] |> iview ]

    let input =
        let canQueue = ComposerBar.canQueue selected model.Composer.Text
        let empty = String.IsNullOrWhiteSpace model.Composer.Text
        TextBox.create [
            TextBox.classes [ "composer-input" ]
            TextBox.placeHolderText (ComposerBar.inputHint model.Preferences.EnterToSend selected)
            TextBox.text model.Composer.Text
            TextBox.fontSize Theme.typeScaleBody.Size
            TextBox.minHeight 42.
            TextBox.maxHeight (
                if not (Chrome.shortCanvas model.Chrome) then 168.
                elif model.Chrome.BottomOpen then 46.
                else 78.)
            automationName<TextBox> "输入消息"
            TextBox.padding (Thickness 4.)
            TextBox.acceptsReturn true
            TextBox.textWrapping TextWrapping.Wrap
            TextBox.isEnabled (ComposerBar.sendEnabled primary)
            TextBox.onTextChanged (ComposerChanged >> dispatch)
            TextBox.onKeyDown ((fun args ->
                if args.Key = Input.Key.Escape && model.Composer.ChoosingSkill then
                    args.Handled <- true
                    dispatch (ChooseSkill false)
                elif args.Key = Input.Key.Tab && args.KeyModifiers = Input.KeyModifiers.Shift then
                    args.Handled <- true
                    dispatch CycleWorkMode
                else
                    match ComposerBar.keyAction model.Preferences.EnterToSend canQueue
                        args.Key args.KeyModifiers with
                    | Some ComposerBar.Submit ->
                        args.Handled <- true
                        dispatch Send
                    | Some ComposerBar.QueueNext ->
                        args.Handled <- true
                        dispatch Queue
                    | None when args.Key = Input.Key.Up && args.KeyModifiers = Input.KeyModifiers.None
                                && empty ->
                        args.Handled <- true
                        dispatch RestorePrompt
                    | None -> ()), SubPatchOptions.OnChangeOf (model.Preferences.EnterToSend, canQueue, empty, model.Composer.ChoosingSkill))
        ]
        |> View.withOutlet (registerFocusTargetOnAttach Composer)
        |> iview

    let skillPicker =
        let query = if model.Composer.ChoosingSkill then "/skill " else model.Composer.Text
        if (ComposerBar.skillQuery query).IsNone then []
        else
            let suggestions = ComposerBar.skillSuggestions query model.Catalog.Knowledge
            [ Border.create [
                  Border.horizontalAlignment HorizontalAlignment.Stretch
                  Border.maxWidth 760.
                  Border.margin (Thickness(24., 2., 24., 2.))
                  Border.background p.SurfaceOverlay
                  Border.borderBrush p.BorderSubtle
                  Border.borderThickness (Thickness 1.)
                  Border.cornerRadius Theme.RadiusLg
                  Border.padding 8.
                  Border.classes [ "shadow-overlay" ]
                  Border.child (
                      StackPanel.create [
                          StackPanel.spacing 3.
                          StackPanel.children [
                              DockPanel.create [
                                  DockPanel.margin (Thickness(4., 0., 0., 2.))
                                  DockPanel.children [
                                      if model.Composer.ChoosingSkill then
                                          Button.create [
                                              DockPanel.dock Dock.Right
                                              Button.classes [ "btn-icon" ]
                                              Button.height 24.
                                              Button.minWidth 24.
                                              Button.padding (Thickness 2.)
                                              Button.content (Icons.viewSized 12. Icons.close)
                                              Control.tip "取消选择 Skill"
                                              automationName<Button> "取消选择 Skill"
                                              Button.onClick (fun _ -> dispatch (ChooseSkill false))
                                          ] |> iview
                                      TextBlock.create [
                                          TextBlock.text "可用 Skill"
                                          TextBlock.foreground p.Muted
                                          TextBlock.fontSize Theme.typeScaleMicro.Size
                                          TextBlock.fontWeight FontWeight.SemiBold
                                          TextBlock.verticalAlignment VerticalAlignment.Center
                                      ] |> iview
                                  ]
                              ] |> iview
                              for skill in suggestions do
                                  Button.create [
                                      Button.classes [ "nav-row" ]
                                      Button.horizontalAlignment HorizontalAlignment.Stretch
                                      Button.horizontalContentAlignment HorizontalAlignment.Left
                                      Button.padding (Thickness(8., 6.))
                                      Button.content (
                                          StackPanel.create [
                                              StackPanel.spacing 2.
                                              StackPanel.children [
                                                  TextBlock.create [
                                                      TextBlock.text ("/skill " + skill.Id)
                                                      TextBlock.foreground p.Text
                                                      TextBlock.fontFamily Theme.mono
                                                      TextBlock.fontSize Theme.typeScaleCaption.Size
                                                  ]
                                                  if not (String.IsNullOrWhiteSpace skill.Description) then
                                                      TextBlock.create [
                                                          TextBlock.text skill.Description
                                                          TextBlock.foreground p.Muted
                                                          TextBlock.fontSize Theme.typeScaleMicro.Size
                                                          TextBlock.textWrapping TextWrapping.Wrap
                                                          TextBlock.maxHeight 36.
                                                      ]
                                              ]
                                          ])
                                      automationName<Button> ("选择 Skill · " + skill.Id)
                                      Button.onClick ((fun _ -> dispatch (ComposerChanged (ComposerBar.selectSkill skill.Id model.Composer.Text)); focusComposerEnd ()), SubPatchOptions.OnChangeOf (skill.Id, model.Composer.Text))
                                  ] |> iview
                              if suggestions.IsEmpty then
                                  TextBlock.create [
                                      TextBlock.text (model.Catalog.KnowledgeError |> Option.defaultValue "没有匹配的 Skill，可在 Customizations 中添加或重载。")
                                      TextBlock.foreground p.Muted
                                      TextBlock.fontSize Theme.typeScaleCaption.Size
                                      TextBlock.margin (Thickness(6., 4.))
                                      TextBlock.textWrapping TextWrapping.Wrap
                                  ] |> iview
                          ]
                      ])
              ] |> iview ]

    let composerFlyout =
        MenuFlyout.create [
            MenuFlyout.viewItems [
                MenuItem.create [
                    MenuItem.header ("排队下一条 (" + ComposerBar.queueShortcut model.Preferences.EnterToSend + ")")
                    MenuItem.isEnabled (ComposerBar.canQueue selected model.Composer.Text)
                    MenuItem.onClick (fun _ -> dispatch Queue)
                ]
                MenuItem.create [
                    MenuItem.header "停止当前轮次"
                    MenuItem.isEnabled (ComposerBar.canStop selected)
                    MenuItem.onClick (fun _ -> dispatch StopTurn)
                ]
                MenuItem.create [
                    MenuItem.header "中断当前轮次"
                    MenuItem.isEnabled (ComposerBar.canStop selected)
                    MenuItem.onClick ((fun _ ->
                        match model.SelectedSessionId with
                        | Some sessionId -> dispatch (Cancel sessionId)
                        | None -> ()), SubPatchOptions.OnChangeOf (model.SelectedSessionId |> Option.defaultValue ""))
                ]
            ]
        ]

    let footer =
        Grid.create [
            Grid.columnDefinitions "*,Auto"
            Grid.columnSpacing 10.
            Grid.children [
                WrapPanel.create [
                    Grid.column 0
                    WrapPanel.verticalAlignment VerticalAlignment.Center
                    WrapPanel.itemSpacing 6.
                    WrapPanel.lineSpacing 4.
                    WrapPanel.children (quickInsertButton @ footerModes @ approvalPolicyPicker)
                ]
                StackPanel.create [
                    Grid.column 1
                    StackPanel.orientation Orientation.Horizontal
                    StackPanel.verticalAlignment VerticalAlignment.Center
                    StackPanel.spacing 6.
                    StackPanel.children (
                        modelPicker
                        @ [ if ComposerBar.canImplementPlan selected then
                                match selected with
                                | Some session ->
                                    subtleButton "切到 Code 执行" [
                                        Button.content "切到 Code 执行"
                                        Button.fontSize Theme.typeScaleCaption.Size
                                        Button.height 28.
                                        Button.padding (Thickness(9., 0.))
                                        Control.tip "切到 Code 并执行计划"
                                        Button.onClick ((fun _ -> dispatch (ImplementPlan session.Id)), SubPatchOptions.OnChangeOf session.Id)
                                    ]
                                    |> iview
                                | None -> ()
                            if ComposerBar.canQueue selected model.Composer.Text then
                                Button.create [
                                    Button.classes [ "btn-ghost"; "composer-capsule" ]
                                    Button.content "排队"
                                    automationName<Button> "排队"
                                    Control.tip ("当前轮次结束后执行 (" + ComposerBar.queueShortcut model.Preferences.EnterToSend + ")")
                                    Button.onClick (fun _ -> dispatch Queue)
                                ]
                                |> iview
                            primaryCtaButton model.Preferences.EnterToSend action dispatch
                            iconButton "更多输入操作" [
                                Button.content (Icons.viewSized 15. Icons.more)
                                Button.height 28.
                                Button.minWidth 28.
                                Button.padding (Thickness(5., 0.))
                                Control.tip "更多输入操作"
                                Button.flyout composerFlyout
                            ]
                            |> iview ])
                ]
            ]
        ]
        |> iview

    let taskBoardOverlay = TaskBoardCard.view model p dispatch selected
    let changesStrip = changesetSummaryStrip model p dispatch selected
    let telemetryFooter =
        match selected with
        | None -> []
        | Some session ->
            let resolvedContext =
                session.ContextWindowTokens
                |> Option.orElseWith (fun () ->
                    model.Catalog.ModelDescriptors
                    |> List.tryFind (fun d ->
                        match session.Model with
                        | Some m -> String.Equals(d.Id, m, StringComparison.OrdinalIgnoreCase)
                        | None -> d.IsDefault)
                    |> Option.bind (fun d ->
                        if d.Capabilities.DefaultContextWindowTokens > 0 then Some d.Capabilities.DefaultContextWindowTokens
                        else None))
            let elapsedMs =
                session.ActiveTurn
                |> Option.bind (fun active -> Map.tryFind active.Id model.Timeline.ActiveTurnStartedUtcMs)
                |> Option.map (fun started -> max 0L (model.RailUi.NowUtcMs - started))
            match TaskBoardCard.telemetrySummaryWithElapsed session resolvedContext elapsedMs with
            | None -> []
            | Some line ->
                let key = "usage:" + session.Id
                let expanded = model.Timeline.ExpandedTurnActivities.Contains key
                [ Button.create [
                      Button.classes [ "btn-ghost" ]
                      Button.horizontalAlignment HorizontalAlignment.Center
                      Button.margin (Thickness(16., 0., 16., (if expanded then 2. else 4.)))
                      Button.padding (Thickness(8., 2.))
                      automationName<Button> "切换本轮用量详情"
                      Control.tip "查看本轮模型、输入缓存、上下文和含子代理的对话用量"
                      Button.onClick ((fun _ -> dispatch (ToggleTurnActivity key)), SubPatchOptions.OnChangeOf key)
                      Button.content (
                          TextBlock.create [
                              TextBlock.text line
                              TextBlock.foreground p.Muted
                              TextBlock.fontSize Theme.typeScaleMicro.Size
                              TextBlock.textWrapping TextWrapping.Wrap
                              automationName<TextBlock> "微型遥测栏"
                          ])
                  ] |> iview
                  if expanded then
                      Border.create [
                          Border.horizontalAlignment HorizontalAlignment.Stretch
                          Border.maxWidth 760.
                          Border.margin (Thickness(24., 0., 24., 6.))
                          Border.background p.SurfaceRaised
                          Border.borderBrush p.BorderHairline
                          Border.borderThickness (Thickness 1.)
                          Border.cornerRadius Theme.RadiusMd
                          Border.padding (Thickness(12., 8.))
                          Border.child (
                              ScrollViewer.create [
                                  ScrollViewer.maxHeight (if Chrome.shortCanvas model.Chrome then 112. else 280.)
                                  ScrollViewer.horizontalScrollBarVisibility ScrollBarVisibility.Disabled
                                  ScrollViewer.verticalScrollBarVisibility ScrollBarVisibility.Auto
                                  ScrollViewer.content (SelectableTextBlock.create [
                                      SelectableTextBlock.text (TaskBoard.telemetryWithSubagents model.Client.Snapshot session)
                                      SelectableTextBlock.textWrapping TextWrapping.Wrap
                                      SelectableTextBlock.foreground p.TextSecondary
                                      SelectableTextBlock.fontSize Theme.typeScaleCaption.Size
                                      automationName<SelectableTextBlock> "本轮用量详情"
                                  ])
                              ])
                      ] |> iview ]

    let compact = model.Chrome.BottomOpen || not pendingOverlay.IsEmpty
    let extraViews = pendingOverlay @ skillPicker @ taskBoardOverlay @ (if compact then changesStrip else [])
    ViewBuilder.Create<ComposerLayout> [
        DockPanel.dock Dock.Bottom
        StackPanel.spacing 4.
        StackPanel.children (
            [ ScrollViewer.create [
                  ScrollViewer.isVisible (not extraViews.IsEmpty)
                  ScrollViewer.horizontalScrollBarVisibility ScrollBarVisibility.Disabled
                  ScrollViewer.verticalScrollBarVisibility ScrollBarVisibility.Auto
                  automationName<ScrollViewer> "任务与审批"
                  ScrollViewer.content (
                      StackPanel.create [
                          StackPanel.spacing 4.
                          StackPanel.children extraViews
                      ])
              ] |> View.withKey (sprintf "extras:%A:%b" model.SelectedSessionId pendingOverlay.IsEmpty) |> iview ]
            @ (if compact then [] else changesStrip)
            @ aboveInput
            @ [ Border.create [
                    Border.horizontalAlignment HorizontalAlignment.Stretch
                    Border.maxWidth 760.
                    Border.margin (Thickness(24., 4., 24., if telemetryFooter.IsEmpty then 14. else 4.))
                    Border.classes [ "composer-frame" ]
                    Border.borderThickness (Thickness 1.)
                    Border.cornerRadius Theme.RadiusComposer
                    Border.padding (Thickness(16., 12., 14., 10.))
                    Border.child (
                        StackPanel.create [
                            StackPanel.spacing 8.
                            StackPanel.children (
                                contextStrip @ [ input; footer ])
                        ]
                    )
                ]
                |> View.withKey "composer-frame" |> iview ]
            @ telemetryFooter)
    ]
