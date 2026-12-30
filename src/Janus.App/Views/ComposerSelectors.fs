module Janus.App.ComposerSelectors

open System
open Avalonia
open Avalonia.Controls
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.FuncUI.VirtualDom
open Avalonia.Layout
open Janus.Ahp
open Janus.App.Design.Controls
open Janus.App.ShellModel
open Janus.App.ShellServices

let workspaceFlyout (paths: string list) (current: string) select add =
    let flyout = Flyout(Placement = PlacementMode.BottomEdgeAlignedLeft)
    let body = StackPanel(Width = 244., Spacing = 4.)
    let search = TextBox(PlaceholderText = "搜索工作区", MinHeight = 30.)
    Avalonia.Automation.AutomationProperties.SetName(search, "搜索工作区")
    search.Classes.Add "field-input"
    let list = StackPanel()
    let empty = TextBlock(Text = "没有匹配的工作区", Margin = Thickness(8.), IsVisible = false)
    let row label icon checkedPath click =
        Button.create [
            Button.classes [ "btn-ghost" ]
            Button.horizontalAlignment HorizontalAlignment.Stretch
            Button.horizontalContentAlignment HorizontalAlignment.Stretch
            Button.padding (Thickness(8., 6.))
            automationName<Button> label
            Button.content (DockPanel.create [
                DockPanel.children [
                    if checkedPath then
                        Icons.viewSized 13. Icons.check |> View.withAttrs [ DockPanel.dock Dock.Right ]
                    Icons.label icon label
                ]
            ])
            Button.onClick (fun _ -> flyout.Hide(); click ())
        ] |> VirtualDom.create
    let key path = SessionRail.workspaceKey path "coding"
    let labels = SessionRail.workspaceChoices [] paths |> Map.ofList
    let rows =
        paths |> List.map (fun path ->
            let button = row labels[key path] Icons.folderGlyph (key path = key current) (fun () -> select path)
            ToolTip.SetTip(button, path)
            list.Children.Add button
            path, button)
    let scroll = ScrollViewer(Content = list, MaxHeight = 264.)
    let filter () =
        let query = (string search.Text).Trim()
        for path, button in rows do
            button.IsVisible <- path.Contains(query, StringComparison.OrdinalIgnoreCase)
        empty.IsVisible <- not (rows |> List.exists (fun (_, button) -> button.IsVisible))
        scroll.Offset <- Vector()
    search.TextChanged.Add(fun _ -> filter ())
    search.KeyDown.Add(fun args ->
        if args.Key = Avalonia.Input.Key.Enter then
            match rows |> List.tryFind (fun (_, button) -> button.IsVisible) with
            | Some(path, _) ->
                args.Handled <- true
                flyout.Hide()
                select path
            | None -> ())
    body.Children.Add search
    body.Children.Add (Separator())
    body.Children.Add scroll
    body.Children.Add empty
    body.Children.Add (Separator())
    body.Children.Add (row "添加工作区…" Icons.plus false add)
    flyout.Content <- body
    flyout.Opened.Add(fun _ -> search.Focus() |> ignore)
    flyout

let newSessionSelectors (model: Model) (session: Session) dispatch modes =
    let key path = SessionRail.workspaceKey path "coding"
    let rail = model.RailUi.Rail
    let paths =
        [ yield session.Workspace
          yield model.Workspace
          yield! rail.SavedWorkspaces
          for item in model.Client.Snapshot.Sessions do
              if item.Parent.IsNone then yield item.Workspace ]
        |> List.filter (fun path -> not (String.IsNullOrWhiteSpace path) &&
                                    (key path = key session.Workspace || not (rail.HiddenWorkspaces.Contains(key path))))
        |> List.distinctBy key
        |> List.sortBy (fun path -> not (rail.PinnedWorkspaces.Contains(key path)), SessionRail.workspaceName path "coding")
        |> SessionRail.orderWorkspaces rail.WorkspaceOrder key
    let choose save path = dispatch (ChooseDraftWorkspace(session.Id, path, save))
    let workspace =
        Button.create [
            Button.classes [ "btn-ghost"; "composer-capsule" ]
            Button.maxWidth 208.
            automationName<Button> "选择工作区"
            Control.tip session.Workspace
            Button.content (DockPanel.create [
                DockPanel.children [
                    Icons.viewSized 12. Icons.chevronDown |> View.withAttrs [ DockPanel.dock Dock.Right; Control.margin (Thickness(5., 0., 0., 0.)) ]
                    Icons.label Icons.folderGlyph (SessionRail.workspaceName session.Workspace session.Mode)
                ]
            ])
            Button.onClick ((fun args ->
                match args.Source with
                | :? Button as button ->
                    let menu = workspaceFlyout paths session.Workspace (choose false) (fun () -> pickWorkspaceFolder (choose true))
                    menu.ShowAt button
                | _ -> ()), SubPatchOptions.OnChangeOf (session.Id, session.Workspace, paths))
        ] |> iview
    WrapPanel.create [
        WrapPanel.horizontalAlignment HorizontalAlignment.Stretch
        WrapPanel.maxWidth 760.
        WrapPanel.itemSpacing 6.
        WrapPanel.lineSpacing 4.
        WrapPanel.margin (Thickness(24., 0., 24., 0.))
        WrapPanel.children (workspace :: modes)
    ] |> iview

let pickers (model: Model) (_p: Theme.Palette) dispatch (selected: Session option) =
    let quickInsertButton =
        match selected with
        | None -> []
        | Some _ ->
            let items =
                [ MenuItem.create [
                      MenuItem.header "调用 Skill (/skill)"
                      MenuItem.onClick (fun _ ->
                          dispatch (ChooseSkill true)
                          focusComposerEnd ())
                  ] |> iview
                  MenuItem.create [
                      MenuItem.header "管理 Customizations…"
                      MenuItem.onClick (fun _ -> dispatch (OpenSettings SettingsContract.Customizations))
                  ] |> iview
                  Separator.create [] |> iview
                  MenuItem.create [
                      MenuItem.header Strings.menuPickWorkspace
                      MenuItem.isEnabled (selected |> Option.forall (fun t -> t.ActiveTurn.IsNone))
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
        | Some session ->
            match ComposerBar.currentComposerMode session with
            | None -> []
            | Some current ->
                let items =
                    ComposerBar.composerModes
                    |> List.map (fun choice ->
                        let creates = ComposerBar.crossesMode current.Id choice.Id && not (Reducer.canSwitchModeInPlace session)
                        let suffix = if creates then "（新对话）" else ""
                        MenuItem.create [
                            automationName<MenuItem> ("切换工作模式 " + choice.Id)
                            MenuItem.header (choice.Label + suffix)
                            MenuItem.toggleType MenuItemToggleType.Radio
                            MenuItem.isChecked (choice.Id = current.Id)
                            Control.tip choice.Description
                            MenuItem.onClick (
                                (fun _ -> dispatch (SetWorkMode(session.Id, choice.Id))),
                                SubPatchOptions.OnChangeOf (session.Id, choice.Id))
                        ] |> iview)
                let shortcut = if current.Id = "cowork" then "" else " (Shift+Tab)"
                [ Button.create [
                    Button.classes [ "btn-ghost"; "composer-capsule" ]
                    Control.tip (current.Description + shortcut)
                    automationName<Button> "工作模式"
                    Button.content (Icons.trailing Icons.chevronDown current.Label)
                    Button.flyout (MenuFlyout.create [ MenuFlyout.viewItems items ])
                  ] |> iview ]
        | None -> []

    let approvalPolicyPicker =
        match selected with
        | Some session when session.Mode <> "external" ->
            let current = ComposerBar.effectiveApprovalPolicy session
            let grants = Janus.Ahp.SessionGrants.effective session
            let revoke =
                grants |> List.map (fun kind ->
                    MenuItem.create [
                        automationName<MenuItem> ("撤销授权 " + kind)
                        MenuItem.header ("撤销 " + Janus.Ahp.SessionGrants.description session kind)
                        MenuItem.onClick ((fun _ -> dispatch (RevokeKind(session.Id, kind))),
                            SubPatchOptions.OnChangeOf (session.Id, kind))
                    ] |> iview)
            let label = if grants.IsEmpty then current.Label else sprintf "%s · 授权 %d" current.Label grants.Length
            let items =
                ComposerBar.approvalPolicyChoices
                |> List.map (fun choice ->
                    MenuItem.create [
                        MenuItem.header choice.Label
                        MenuItem.toggleType MenuItemToggleType.Radio
                        MenuItem.isChecked (choice.Id = current.Id)
                        Control.tip choice.Description
                        MenuItem.isEnabled (choice.Id <> current.Id)
                        MenuItem.onClick (
                            (fun _ -> dispatch (SetApprovalPolicy(session.Id, choice.Id))),
                            SubPatchOptions.OnChangeOf (session.Id, choice.Id))
                    ] |> iview)
            let revokeItems =
                if revoke.IsEmpty then [] else (Separator.create [] |> iview) :: revoke
            [ Button.create [
                Button.classes ([ "btn-ghost"; "composer-capsule" ] @ (if current.IsElevated then [ "approval-elevated" ] else []))
                Control.tip (String.concat "\n" (current.Description :: List.map (Janus.Ahp.SessionGrants.description session) grants))
                automationName<Button> "审批策略"
                Button.content (Icons.trailing Icons.chevronDown label)
                Button.flyout (MenuFlyout.create [ MenuFlyout.viewItems (items @ revokeItems) ])
              ] |> iview ]
        | _ -> []

    let modelPicker =
        match selected with
        | Some session when session.Mode <> "external" ->
            let current, choices = ComposerBar.modelChoices session.Model model.Catalog.ModelCatalog
            let choiceLabel = ComposerBar.modelChoiceLabel model.Catalog.ModelDescriptors
            let buttonLabel, detail = ComposerBar.unifiedModelLabel session model.Catalog.ModelDescriptors model.Catalog.ModelCatalog
            let controls = ComposerBar.modelControlState session model.Catalog.ModelDescriptors

            let modelMenuItems =
                choices
                |> List.map (fun choice ->
                    MenuItem.create [
                        MenuItem.header (choiceLabel choice)
                        MenuItem.toggleType MenuItemToggleType.Radio
                        MenuItem.isChecked (choice.Id = current.Id)
                        Control.tip (choice.Id |> Option.defaultValue "默认模型")
                        MenuItem.isEnabled (choice.Available && choice.Id <> current.Id)
                        MenuItem.onClick (
                            (fun _ -> dispatch (SetModel(session.Id, choice.Id))),
                            SubPatchOptions.OnChangeOf (session.Id, choice.Id))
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
                              MenuItem.header (if session.ThinkingLevel.IsNone then "✓ 跟随模型默认" else "跟随模型默认")
                              MenuItem.isEnabled session.ThinkingLevel.IsSome
                              MenuItem.onClick (
                                  (fun _ -> dispatch (ResetThinkingLevel session.Id)),
                                  SubPatchOptions.OnChangeOf session.Id)
                          ] |> iview
                          for level in levels do
                              MenuItem.create [
                                  MenuItem.header ((if session.ThinkingLevel = Some level then "✓ " else "") + ComposerBar.thinkingLevelLabel level)
                                  MenuItem.isEnabled (session.ThinkingLevel <> Some level)
                                  MenuItem.onClick (
                                      (fun _ -> dispatch (SetThinkingLevel(session.Id, level))),
                                      SubPatchOptions.OnChangeOf (session.Id, level))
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
                                MenuItem.toggleType MenuItemToggleType.Radio
                                MenuItem.isChecked (opt.Tokens = active.Tokens)
                                MenuItem.isEnabled (opt.Tokens <> active.Tokens)
                                MenuItem.onClick (
                                    (fun _ -> dispatch (SetContextWindow(session.Id, opt.Tokens))),
                                    SubPatchOptions.OnChangeOf (session.Id, opt.Tokens))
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
                              (fun _ -> dispatch (ToggleFastMode session.Id)),
                              SubPatchOptions.OnChangeOf session.Id)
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
