module Janus.App.ComposerView

open System
open Avalonia
open Avalonia.Controls
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Input
open Avalonia.Layout
open Avalonia.Media
open Janus.Ahp
open Janus.App.Design.Controls
open Janus.App.ShellModel
open Janus.App.ShellServices
open Janus.App.ComposerSelectors

let composer (model: Model) (p: Theme.Palette) dispatch (selected: Thread option) (pendingOverlay: IView list) =
    let primary = ComposerBar.primary selected
    let queued = ComposerBar.queued selected
    let workModePicker, approvalPolicyPicker, modelPicker, modelCapabilityControls = ComposerSelectors.pickers model p dispatch selected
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
                              for label, action in [ "移除首条", DropQueue; "清空", ClearQueue ] do
                                  Button.create [
                                      DockPanel.dock Dock.Right
                                      Button.content label
                                      Button.fontSize Theme.typeScaleMicro.Size
                                      Button.padding (Thickness(6., 2.))
                                      Button.onClick ((fun _ -> dispatch action), SubPatchOptions.OnChangeOf action)
                                  ] |> iview
                          TextBlock.create [
                              TextBlock.text (if queued.IsEmpty then "执行中 · 可追加指令" else sprintf "排队 %d 条 · %s" queued.Length queued.Head)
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
            TextBox.minHeight 44.
            TextBox.maxHeight 160.
            TextBox.padding (Thickness 4.)
            TextBox.acceptsReturn true
            TextBox.textWrapping TextWrapping.Wrap
            TextBox.isEnabled (ComposerBar.sendEnabled primary)
            TextBox.onTextChanged (ComposerChanged >> dispatch)
            TextBox.onKeyDown ((fun args ->
                if args.Key = Input.Key.Tab && args.KeyModifiers = Input.KeyModifiers.Shift then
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
                    | None -> ()), SubPatchOptions.OnChangeOf (model.Preferences.EnterToSend, canQueue, empty))
        ]
        |> View.withOutlet (registerFocusTargetOnAttach Composer)
        |> iview
    let skillPicker =
        if (ComposerBar.skillQuery model.Composer.Text).IsNone then []
        else
            [ StackPanel.create [
                  StackPanel.spacing 3.
                  StackPanel.children [
                      for skill in ComposerBar.skillSuggestions model.Composer.Text model.Catalog.Knowledge do
                          Button.create [
                              Button.classes [ "btn-subtle" ]
                              Button.horizontalContentAlignment HorizontalAlignment.Left
                              Button.content (
                                  TextBlock.create [
                                      TextBlock.text (skill.Id + " · " + skill.Description)
                                      TextBlock.textWrapping TextWrapping.Wrap
                                      TextBlock.maxHeight 42.
                                  ])
                              Design.Controls.automationName<Button> ("选择 Skill · " + skill.Id)
                              Button.onClick ((fun _ -> dispatch (ComposerChanged (ComposerBar.selectSkill skill.Id model.Composer.Text)); focusComposerEnd ()), SubPatchOptions.OnChangeOf (skill.Id, model.Composer.Text))
                          ] |> iview
                      if (ComposerBar.skillSuggestions model.Composer.Text model.Catalog.Knowledge).IsEmpty then
                          TextBlock.create [ TextBlock.text (model.Catalog.KnowledgeError |> Option.defaultValue "没有匹配的 Skill，可在 Customizations 中添加或重载。")
                                             TextBlock.foreground p.Muted; TextBlock.textWrapping TextWrapping.Wrap ] |> iview
                  ]
              ] |> iview ]
    let composerFlyout =
        MenuFlyout.create [
            MenuFlyout.viewItems [
                MenuItem.create [
                    MenuItem.header (
                        if model.Preferences.EnterToSend then "排队下一条 (Ctrl+Enter)"
                        else "排队下一条 (Ctrl+Shift+Enter)")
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
                        match model.SelectedThreadId with
                        | Some threadId -> dispatch (Cancel threadId)
                        | None -> ()), SubPatchOptions.OnChangeOf (model.SelectedThreadId |> Option.defaultValue ""))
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
                    WrapPanel.verticalAlignment VerticalAlignment.Bottom
                    WrapPanel.itemSpacing 6.
                    WrapPanel.lineSpacing 6.
                    WrapPanel.children (workModePicker @ approvalPolicyPicker @ modelPicker @ modelCapabilityControls)
                ]
                StackPanel.create [
                    Grid.column 1
                    StackPanel.orientation Orientation.Horizontal
                    StackPanel.verticalAlignment VerticalAlignment.Bottom
                    StackPanel.spacing 6.
                    StackPanel.children [
                          if ComposerBar.canImplementPlan selected then
                              match selected with
                              | Some thread ->
                                  subtleButton "切到 Code 执行" [
                                      Button.content "切到 Code 执行"
                                      Button.fontSize Theme.typeScaleCaption.Size
                                      Button.height 32.
                                      Button.padding (Thickness(9., 0.))
                                      Control.tip "切到 Code 并执行计划"
                                      Button.onClick ((fun _ -> dispatch (ImplementPlan thread.Id)), SubPatchOptions.OnChangeOf thread.Id)
                                  ]
                                  |> iview
                              | None -> ()
                          if ComposerBar.canQueue selected model.Composer.Text then
                              subtleButton "排队" [
                                  Button.content "排队"
                                  Button.fontSize Theme.typeScaleCaption.Size
                                  Button.height 32.
                                  Button.padding (Thickness(9., 0.))
                                  Control.tip (
                                      if model.Preferences.EnterToSend then "当前轮次结束后执行 (Ctrl+Enter)"
                                      else "当前轮次结束后执行 (Ctrl+Shift+Enter)")
                                  Button.onClick (fun _ -> dispatch Queue)
                              ]
                              |> iview
                          if ComposerBar.canStop selected then
                              dangerButton "停止" [
                                  Button.content (Icons.label Icons.stop "停止")
                                  Button.fontSize Theme.typeScaleCaption.Size
                                  Button.height 32.
                                  Button.padding (Thickness(9., 0.))
                                  Control.tip "中断正在执行的轮次"
                                  Button.onClick ((fun _ ->
                                      match model.SelectedThreadId with
                                      | Some threadId -> dispatch (Cancel threadId)
                                      | None -> ()), SubPatchOptions.OnChangeOf (model.SelectedThreadId |> Option.defaultValue ""))
                              ]
                              |> iview
                          primaryButton (if primary = ComposerBar.Steer then "追加" else "发送") [
                              Button.content (if primary = ComposerBar.Steer then "追加" else "发送")
                              Button.minWidth 72.
                              Button.height 32.
                              Button.cornerRadius Theme.RadiusMd
                              Button.fontWeight FontWeight.SemiBold
                              Button.padding (Thickness(12., 0.))
                              Button.isEnabled (ComposerBar.sendEnabled primary)
                              Button.onClick (fun _ -> dispatch Send)
                          ]
                          |> iview
                          iconButton "更多输入操作" [
                              Button.content (Icons.viewSized 16. Icons.more)
                              Button.height 32.
                              Button.padding (Thickness(6., 0.))
                              Control.tip "更多输入操作"
                              Button.flyout composerFlyout
                          ]
                          |> iview
                    ]
                ]
            ]
        ]
        |> iview
    StackPanel.create [
        DockPanel.dock Dock.Bottom
        StackPanel.spacing 4.
        StackPanel.children (
            pendingOverlay
            @ [ Border.create [
                    Border.horizontalAlignment HorizontalAlignment.Stretch
                    Border.maxWidth 820.
                    Border.margin (Thickness(24., 4., 24., 14.))
                    Border.classes [ "composer-frame" ]
                    Border.borderThickness (Thickness 1.)
                    Border.cornerRadius Theme.RadiusComposer
                    Border.padding (Thickness(14., 10., 14., 10.))
                    Border.child (
                        StackPanel.create [
                            StackPanel.spacing 8.
                            StackPanel.children (
                                contextStrip @ skillPicker @ [ input; footer ])
                        ]
                    )
                ]
                |> iview ])
    ]

