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
open Janus.App.ShellServices

let pickers (model: Model) (_p: Theme.Palette) dispatch (selected: Thread option) =
    let quickInsertButton =
        match selected with
        | None -> []
        | Some _ ->
            let items =
                [ MenuItem.create [
                      MenuItem.header "调用 Skill (/skill)"
                      MenuItem.onClick (fun _ ->
                          dispatch (ComposerChanged "/skill ")
                          focusComposerEnd ())
                  ] |> iview
                  MenuItem.create [
                      MenuItem.header "管理 Customizations…"
                      MenuItem.onClick (fun _ -> dispatch (OpenSettings SettingsContract.Customizations))
                  ] |> iview
                  Separator.create [] |> iview
                  MenuItem.create [
                      MenuItem.header Strings.menuPickWorkspace
                      MenuItem.onClick (fun _ -> pickWorkspaceFolder (ApplyWorkspaceFolder >> dispatch))
                  ] |> iview ]
            [ Button.create [
                  Button.classes [ "btn-ghost"; "composer-capsule" ]
                  Button.padding (Thickness(7., 0.))
                  Control.tip "调用 /skill、管理能力或切换工作区"
                  automationName<Button> "快捷插入与工作区"
                  Button.content (Icons.viewSized 14. Icons.plus)
                  Button.flyout (MenuFlyout.create [ MenuFlyout.viewItems items ])
              ] |> iview ]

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
                Button.classes [ "btn-ghost"; "composer-capsule" ]
                Control.tip (current.Description + " (Shift+Tab)")
                automationName<Button> "工作模式"
                Button.content (Icons.trailing Icons.chevronDown current.Label)
                Button.flyout (MenuFlyout.create [ MenuFlyout.viewItems items ])
              ] |> iview ]
        | _ -> []

    let approvalPolicyPicker =
        match selected with
        | Some thread when thread.Mode <> "external" ->
            let current = ComposerBar.effectiveApprovalPolicy thread
            let grants = Janus.Ahp.ThreadGrants.effective thread
            let revoke =
                grants |> List.map (fun kind ->
                    MenuItem.create [
                        MenuItem.header ("撤销 " + Janus.Ahp.ThreadGrants.description thread kind)
                        MenuItem.onClick ((fun _ -> dispatch (RevokeKind(thread.Id, kind))),
                            SubPatchOptions.OnChangeOf (thread.Id, kind))
                    ] |> iview)
            let label = if grants.IsEmpty then current.Label else sprintf "%s · 授权 %d" current.Label grants.Length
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
                Button.classes ([ "btn-ghost"; "composer-capsule" ] @ (if current.IsElevated then [ "approval-elevated" ] else []))
                Control.tip (String.concat "\n" (current.Description :: List.map (Janus.Ahp.ThreadGrants.description thread) grants))
                automationName<Button> "审批策略"
                Button.content (Icons.trailing Icons.chevronDown label)
                Button.flyout (MenuFlyout.create [ MenuFlyout.viewItems (items @ revoke) ])
              ] |> iview ]
        | _ -> []

    let modelPicker =
        match selected with
        | Some thread when thread.Mode <> "external" ->
            let current, choices = ComposerBar.modelChoices thread.Model model.Catalog.ModelCatalog
            let choiceLabel = ComposerBar.modelChoiceLabel model.Catalog.ModelDescriptors
            let buttonLabel, detail = ComposerBar.unifiedModelLabel thread model.Catalog.ModelDescriptors model.Catalog.ModelCatalog
            let controls = ComposerBar.modelControlState thread model.Catalog.ModelDescriptors

            let modelMenuItems =
                choices
                |> List.map (fun choice ->
                    MenuItem.create [
                        MenuItem.header (choiceLabel choice)
                        Control.tip (choice.Id |> Option.defaultValue "默认模型")
                        MenuItem.isEnabled (choice.Available && choice.Id <> current.Id)
                        MenuItem.onClick (
                            (fun _ -> dispatch (SetModel(thread.Id, choice.Id))),
                            SubPatchOptions.OnChangeOf (thread.Id, choice.Id))
                    ] |> iview)

            let thinkingMenuItem =
                match controls.ThinkingLevels with
                | [] -> []
                | levels ->
                    let activeLabel =
                        controls.EffectiveThinking
                        |> Option.map ComposerBar.thinkingLevelLabel
                        |> Option.defaultValue "默认"
                    let subItems =
                        [ MenuItem.create [
                              MenuItem.header (if thread.ThinkingLevel.IsNone then "✓ 跟随模型默认" else "跟随模型默认")
                              MenuItem.isEnabled thread.ThinkingLevel.IsSome
                              MenuItem.onClick (
                                  (fun _ -> dispatch (ResetThinkingLevel thread.Id)),
                                  SubPatchOptions.OnChangeOf thread.Id)
                          ] |> iview
                          for level in levels do
                              MenuItem.create [
                                  MenuItem.header ((if thread.ThinkingLevel = Some level then "✓ " else "") + ComposerBar.thinkingLevelLabel level)
                                  MenuItem.isEnabled (thread.ThinkingLevel <> Some level)
                                  MenuItem.onClick (
                                      (fun _ -> dispatch (SetThinkingLevel(thread.Id, level))),
                                      SubPatchOptions.OnChangeOf (thread.Id, level))
                              ] |> iview ]
                    [ MenuItem.create [
                          MenuItem.header ("思考级别 · " + activeLabel)
                          MenuItem.viewItems subItems
                      ] |> iview ]

            let contextMenuItem =
                match controls.ContextOptions with
                | [] | [ _ ] -> []
                | options ->
                    let active = defaultArg controls.EffectiveContext options.Head
                    let subItems =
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
                    [ MenuItem.create [
                          MenuItem.header ("上下文窗口 · " + active.Label)
                          MenuItem.viewItems subItems
                      ] |> iview ]

            let fastMenuItem =
                if controls.FastSupported then
                    let label =
                        let prefix = if controls.EffectiveFast then "✓ Fast 模式" else "Fast 模式"
                        match controls.FastHint with
                        | Some hint -> prefix + " · " + hint
                        | None -> prefix
                    [ MenuItem.create [
                          MenuItem.header label
                          MenuItem.onClick (
                              (fun _ -> dispatch (ToggleFastMode thread.Id)),
                              SubPatchOptions.OnChangeOf thread.Id)
                      ] |> iview ]
                else
                    []

            let capabilityItems = thinkingMenuItem @ contextMenuItem @ fastMenuItem
            let allMenuItems =
                (if capabilityItems.IsEmpty then [] else capabilityItems @ [ Separator.create [] |> iview ])
                @ modelMenuItems
                @ [ Separator.create [] |> iview
                    MenuItem.create [
                        MenuItem.header "管理提供商…"
                        MenuItem.onClick (fun _ -> dispatch (OpenSettings SettingsContract.Providers))
                    ] |> iview ]

            [ Button.create [
                  Button.classes [ "btn-ghost"; "composer-capsule" ]
                  Control.tip detail
                  automationName<Button> ("选择模型：" + buttonLabel)
                  Button.content (
                      Icons.trailing Icons.chevronDown buttonLabel
                      |> View.withAttrs [ DockPanel.maxWidth 240. ])
                  Button.onClick (fun _ -> dispatch RefreshModelCatalog)
                  Button.flyout (MenuFlyout.create [ MenuFlyout.viewItems allMenuItems ])
              ] |> iview ]
        | _ -> []

    quickInsertButton, workModePicker, approvalPolicyPicker, modelPicker
