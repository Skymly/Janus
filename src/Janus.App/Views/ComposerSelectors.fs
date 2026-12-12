module Janus.App.ComposerSelectors

open System
open Avalonia
open Avalonia.Controls
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Layout
open Janus.Ahp
open Janus.App.Design.Controls
open Janus.App.ShellModel

let pickers (model: Model) (p: Theme.Palette) dispatch (selected: Thread option) =
    let workModePicker =
        match selected with
        | Some thread when String.Equals(thread.Mode, "coding", StringComparison.OrdinalIgnoreCase) ->
            let current = ComposerBar.effectiveWorkMode thread
            let items =
                ComposerBar.workModeChoices
                |> List.map (fun choice ->
                    MenuItem.create [
                        MenuItem.header choice.Label
                        Control.tip choice.Description
                        MenuItem.isEnabled (choice.Id <> current.Id)
                        MenuItem.onClick (
                            (fun _ -> dispatch (SetWorkMode(thread.Id, choice.Id))),
                            SubPatchOptions.OnChangeOf (thread.Id, choice.Id))
                    ] |> iview)
            [ Button.create [
                Button.classes [ "btn-subtle"; "composer-capsule" ]
                Control.tip (current.Description + " (Shift+Tab)")
                Button.content (
                    Icons.trailing Icons.chevronDown current.Label)
                Button.flyout (MenuFlyout.create [ MenuFlyout.viewItems items ])
              ] |> iview ]
        | _ -> []

    let approvalPolicyPicker =
        match selected with
        | Some thread when thread.Mode <> "external" ->
            let current = ComposerBar.effectiveApprovalPolicy thread
            let items =
                ComposerBar.approvalPolicyChoices
                |> List.map (fun choice ->
                    MenuItem.create [
                        MenuItem.header choice.Label
                        Control.tip choice.Description
                        MenuItem.isEnabled (choice.Id <> current.Id)
                        MenuItem.onClick (
                            (fun _ -> dispatch (SetApprovalPolicy(thread.Id, choice.Id))),
                            SubPatchOptions.OnChangeOf (thread.Id, choice.Id))
                    ] |> iview)
            [ Button.create [
                Button.classes ([ "btn-subtle"; "composer-capsule" ] @ (if current.IsElevated then [ "approval-elevated" ] else []))
                Control.tip current.Description
                Button.content (
                    Icons.trailing Icons.chevronDown current.Label)
                Button.flyout (MenuFlyout.create [ MenuFlyout.viewItems items ])
              ] |> iview ]
        | _ -> []

    let modelPicker =
        match selected with
        | Some thread when thread.Mode <> "external" ->
            let current, choices = ComposerBar.modelChoices thread.Model model.Catalog.ModelCatalog
            let label = ComposerBar.modelChoiceLabel model.Catalog.ModelDescriptors
            let defaultModel = model.Catalog.ModelDescriptors |> List.tryFind (fun descriptor -> descriptor.IsDefault)
            let name, detail =
                match current.Id, defaultModel with
                | None, Some descriptor -> descriptor.DisplayName, "默认 · " + descriptor.Id
                | _ -> label current, defaultArg current.Id "默认"
            let menuItems =
                choices
                |> List.map (fun choice ->
                    MenuItem.create [
                        MenuItem.header (label choice)
                        Control.tip (choice.Id |> Option.defaultValue "默认模型")
                        MenuItem.isEnabled (choice.Available && choice.Id <> current.Id)
                        MenuItem.onClick (
                            (fun _ -> dispatch (SetModel(thread.Id, choice.Id))),
                            SubPatchOptions.OnChangeOf (thread.Id, choice.Id))
                    ] |> iview)
            [ Button.create [
                  Button.classes [ "btn-subtle"; "composer-capsule" ]
                  Control.tip detail
                  automationName<Button> ("选择模型：" + name)
                  Button.content (
                      Icons.trailing Icons.chevronDown name
                      |> View.withAttrs [ DockPanel.maxWidth 230. ])
                  Button.onClick (fun _ -> dispatch RefreshModelCatalog)
                  Button.flyout (
                      MenuFlyout.create [
                          MenuFlyout.viewItems (
                              menuItems
                              @ [ MenuItem.create [
                                      MenuItem.header "管理提供商"
                                      MenuItem.onClick (fun _ -> dispatch (OpenSettings SettingsContract.Providers))
                                  ] |> iview ]
                          )
                      ])
              ] |> iview ]
        | _ -> []

    let modelCapabilityControls =
        match selected with
        | Some thread when thread.Mode <> "external" ->
            let controls = ComposerBar.modelControlState thread model.Catalog.ModelDescriptors
            let thinkingBtn =
                match controls.ThinkingLevels, controls.EffectiveThinking with
                | [], _ -> []
                | levels, current ->
                    let activeLabel = current |> Option.map ComposerBar.thinkingLevelLabel |> Option.defaultValue "默认"
                    let items =
                        [ MenuItem.create [
                              MenuItem.header "跟随模型默认"
                              MenuItem.isEnabled thread.ThinkingLevel.IsSome
                              MenuItem.onClick (
                                  (fun _ -> dispatch (ResetThinkingLevel thread.Id)),
                                  SubPatchOptions.OnChangeOf thread.Id)
                          ] |> iview
                          for level in levels do
                            MenuItem.create [
                                MenuItem.header (ComposerBar.thinkingLevelLabel level)
                                MenuItem.isEnabled (thread.ThinkingLevel <> Some level)
                                MenuItem.onClick (
                                    (fun _ -> dispatch (SetThinkingLevel(thread.Id, level))),
                                    SubPatchOptions.OnChangeOf (thread.Id, level))
                            ] |> iview ]
                    [ Button.create [
                        Button.classes [ "btn-subtle"; "composer-capsule" ]
                        Control.tip "思考级别"
                        Button.content (
                            Icons.trailing Icons.chevronDown ("思考 · " + activeLabel))
                        Button.flyout (MenuFlyout.create [ MenuFlyout.viewItems items ])
                      ] |> iview ]
            let contextControl =
                match controls.ContextOptions with
                | [] -> []
                | [ single ] ->
                    [ Border.create [
                        Border.background p.SurfaceAlt
                        Border.cornerRadius Theme.RadiusSm
                        Border.height 28.
                        Border.borderBrush p.Line
                        Border.borderThickness 1.
                        Border.padding (Thickness(9., 0.))
                        Control.tip "固定上下文长度"
                        Border.child (
                            TextBlock.create [
                                TextBlock.text single.Label
                                TextBlock.foreground p.TextSecondary
                                TextBlock.fontSize Theme.typeScaleCaption.Size
                                TextBlock.verticalAlignment VerticalAlignment.Center
                            ])
                      ] |> iview ]
                | options ->
                    let active = defaultArg controls.EffectiveContext options.Head
                    let items =
                        options
                        |> List.map (fun opt ->
                            let label =
                                match opt.Hint with
                                | null | "" -> opt.Label
                                | hint -> opt.Label + " · " + hint
                            MenuItem.create [
                                MenuItem.header label
                                MenuItem.isEnabled (opt.Tokens <> active.Tokens)
                                MenuItem.onClick (
                                    (fun _ -> dispatch (SetContextWindow(thread.Id, opt.Tokens))),
                                    SubPatchOptions.OnChangeOf (thread.Id, opt.Tokens))
                            ] |> iview)
                    [ Button.create [
                        Button.classes [ "btn-subtle"; "composer-capsule" ]
                        Control.tip "上下文长度"
                        Button.content (
                            Icons.trailing Icons.chevronDown active.Label)
                        Button.flyout (MenuFlyout.create [ MenuFlyout.viewItems items ])
                      ] |> iview ]
            let fastToggle =
                if controls.FastSupported then
                    let tipText =
                        match controls.FastHint with
                        | Some hint -> "Fast 模式（" + hint + "）"
                        | None -> "Fast 模式"
                    [ Button.create [
                        Button.classes [ "btn-subtle"; "composer-capsule" ]
                        Control.tip tipText
                        Button.content (
                            Icons.labelStatus Icons.bolt (if controls.EffectiveFast then p.RunningDot else p.Muted) "Fast")
                        Button.onClick (
                            (fun _ -> dispatch (ToggleFastMode thread.Id)),
                            SubPatchOptions.OnChangeOf thread.Id)
                      ] |> iview ]
                else []
            thinkingBtn @ contextControl @ fastToggle
        | _ -> []

    workModePicker, approvalPolicyPicker, modelPicker, modelCapabilityControls
