module Janus.App.TitleBarView

open System
open Avalonia
open Avalonia.Controls
open Avalonia.FuncUI.DSL
open Avalonia.Input
open Avalonia.Layout
open Avalonia.Media
open Janus.Ahp
open Janus.App.Design.Controls
open Janus.App.ShellModel
open Janus.App.ShellServices

let view (model: Model) (p: Theme.Palette) dispatch (selected: Session option) (changeCount: int) =
    let headerInfo = Chrome.header selected
    let displayTitle = Strings.displaySessionTitle headerInfo.Title
    let traceTotal = selected |> Option.map Inspector.traceCount |> Option.defaultValue 0
    let headerMenuFlyout =
        MenuFlyout.create [
            MenuFlyout.viewItems (
                match selected with
                | None -> []
                | Some session ->
                    let busy = session.ActiveTurn.IsSome
                    [ MenuItem.create [
                          MenuItem.header Strings.menuRenameSession
                          MenuItem.onClick (fun _ -> dispatch EditTitle)
                      ]
                      |> iview
                      MenuItem.create [
                          MenuItem.header (SessionRail.pinLabel session.Pinned)
                          MenuItem.onClick ((fun _ -> dispatch (SetPinned(session.Id, not session.Pinned))), SubPatchOptions.OnChangeOf (session.Id, session.Pinned))
                      ]
                      |> iview
                      MenuItem.create [
                          MenuItem.header (SessionRail.archiveLabel session.Archived)
                          MenuItem.onClick ((fun _ -> dispatch (SetArchived(session.Id, not session.Archived))), SubPatchOptions.OnChangeOf (session.Id, session.Archived))
                      ]
                      |> iview
                      Separator.create [] |> iview
                      yield! SessionMenu.items session.Id session.Title session.Workspace dispatch
                      Separator.create [] |> iview
                      match Inspector.lastCompleted session with
                      | Some lastCompleted ->
                          MenuItem.create [
                              MenuItem.header Strings.menuForkLastTurn
                              MenuItem.isEnabled (not busy)
                              MenuItem.onClick ((fun _ -> dispatch (Fork(session.Id, lastCompleted.Id))), SubPatchOptions.OnChangeOf (session.Id, lastCompleted.Id))
                          ]
                          |> iview
                      | None -> ()
                      MenuItem.create [
                          MenuItem.header Strings.menuRollbackOne
                          MenuItem.isEnabled (not busy && not session.Turns.IsEmpty)
                          MenuItem.onClick ((fun _ -> dispatch (Rollback session.Id)), SubPatchOptions.OnChangeOf session.Id)
                      ]
                      |> iview
                      MenuItem.create [
                          MenuItem.header Strings.menuRollbackTwo
                          MenuItem.isEnabled (not busy && session.Turns.Length >= 2)
                          MenuItem.onClick ((fun _ -> dispatch (RollbackTwo session.Id)), SubPatchOptions.OnChangeOf session.Id)
                      ]
                      |> iview
                      MenuItem.create [
                          MenuItem.header Strings.menuCompact
                          MenuItem.isEnabled (not busy && not session.Turns.IsEmpty)
                          MenuItem.onClick ((fun _ -> dispatch (Compact session.Id)), SubPatchOptions.OnChangeOf session.Id)
                      ]
                      |> iview
                      MenuItem.create [
                          MenuItem.header Strings.menuRevokeGrant
                          MenuItem.isEnabled (not (List.isEmpty (SessionGrants.effective session)))
                          MenuItem.onClick (fun _ -> dispatch ForgetGrant)
                      ]
                      |> iview
                      MenuItem.create [
                          MenuItem.header "管理此对话授权与 Customizations"
                          MenuItem.onClick (fun _ -> dispatch (OpenSettings SettingsContract.Customizations))
                      ]
                      |> iview
                      MenuItem.create [
                          MenuItem.header Strings.menuPickWorkspace
                          MenuItem.isEnabled (not busy)
                          MenuItem.onClick (fun _ -> pickWorkspaceFolder (fun path -> dispatch (ApplyWorkspaceFolder path)))
                      ]
                      |> iview
                      Separator.create [] |> iview
                      MenuItem.create [
                          MenuItem.header Strings.menuDeleteSession
                          MenuItem.foreground p.Danger
                          MenuItem.isEnabled (not busy)
                          MenuItem.onClick ((fun _ -> dispatch (Delete session.Id)), SubPatchOptions.OnChangeOf session.Id)
                      ]
                      |> iview ]
            )
        ]

    let actionsKey =
        match selected with
        | Some session -> "thread-actions:" + session.Id
        | None -> "no-thread-actions"

    let headerActions =
        StackPanel.create [
            DockPanel.dock Dock.Right
            StackPanel.orientation Orientation.Horizontal
            StackPanel.spacing 4.
            StackPanel.verticalAlignment VerticalAlignment.Center
            StackPanel.children [
                Button.create [
                    Button.content "⋯"
                    Button.contentTemplate (Icons.template Icons.more)
                    Design.Controls.automationName<Button> "对话操作"
                    Button.classes [ "btn-icon" ]
                    Button.isEnabled selected.IsSome
                    Control.tip (if selected.IsSome then "对话操作" else "请选择对话")
                    Button.flyout headerMenuFlyout
                ]
                |> View.withKey actionsKey
                |> iview
                Button.create [
                    Button.content (Icons.viewSized 16. Icons.terminal)
                    Design.Controls.automationName<Button> "终端"
                    Button.classes [ if model.Chrome.BottomOpen then "icon-toggle-active" else "icon-toggle" ]
                    Control.tip "终端 (Ctrl+J / Ctrl+`)"
                    Button.onClick (fun _ -> dispatch ToggleBottom)
                ]
                |> iview
                Button.create [
                    Button.content (StackPanel.create [
                        StackPanel.orientation Orientation.Horizontal
                        StackPanel.spacing 4.
                        StackPanel.children [
                            WorkspacePanel.toggleIcon
                            if changeCount > 0 then
                                TextBlock.create [
                                    TextBlock.text (string changeCount)
                                    TextBlock.foreground p.Accent
                                    TextBlock.fontSize Theme.typeScaleMicro.Size
                                    TextBlock.verticalAlignment VerticalAlignment.Center
                                ]
                        ]
                    ])
                    Design.Controls.automationName<Button> "工作台"
                    Button.classes [ if model.Chrome.WorkspaceOpen then "icon-toggle-active" else "icon-toggle" ]
                    Control.tip (sprintf "工作台 (Ctrl+Alt+B) · 历史涉及 %d 个路径" changeCount)
                    Button.onClick (fun _ -> dispatch ToggleWorkspace)
                ]
                |> iview
            ]
        ]
        |> iview

    let railVisible = fst (Chrome.visibleWidths model.Chrome.WindowWidth model.Chrome) > 0.
    let railToggleBtn =
        Button.create [
            DockPanel.dock Dock.Left
            Button.content (Icons.viewSized 16. Icons.rail)
            Button.classes [ if railVisible then "btn-icon" else "icon-toggle-active" ]
            Button.margin (Thickness(0., 0., 8., 0.))
            Control.tip "对话侧栏 (Ctrl+B)"
            Design.Controls.automationName<Button> "对话侧栏"
            Button.verticalAlignment VerticalAlignment.Center
            Button.onClick (fun _ -> dispatch ToggleRail)
        ]
        |> iview

    let backToParentBtn =
        match selected |> Option.bind (fun t -> t.Parent) with
        | None -> []
        | Some parentRef ->
            let parentTitle =
                model.Client.Snapshot.TrySession parentRef.ParentSessionId
                |> Option.map (fun pt -> Strings.displaySessionTitle pt.Title)
                |> Option.defaultValue "父对话"
            [ Button.create [
                  DockPanel.dock Dock.Left
                  Button.classes [ "btn-ghost" ]
                  Button.content "← 返回父对话"
                  Button.fontSize Theme.typeScaleCaption.Size
                  Button.padding (Thickness(6., 3.))
                  Button.margin (Thickness(0., 0., 6., 0.))
                  Button.verticalAlignment VerticalAlignment.Center
                  Control.tip ("返回父对话：" + parentTitle)
                  Design.Controls.automationName<Button> "顶栏返回父对话"
                  Button.onClick ((fun _ -> dispatch (SelectSession parentRef.ParentSessionId)), SubPatchOptions.OnChangeOf parentRef.ParentSessionId)
              ]
              |> iview ]

    let titleContent =
        if headerInfo.Empty then
            TextBlock.create [
                TextBlock.text "尚未选择对话"
                TextBlock.foreground p.Muted
                TextBlock.fontSize Theme.typeScaleTitle.Size
                TextBlock.fontWeight FontWeight.Medium
                TextBlock.verticalAlignment VerticalAlignment.Center
            ]
            |> iview
        else
            let titleEditor =
                if model.RailUi.EditingTitle then
                    TextBox.create [
                        TextBox.classes [ "field-input" ]
                        automationName<TextBox> "编辑对话标题"
                        TextBox.text model.RailUi.TitleDraft
                        TextBox.fontSize Theme.typeScaleTitle.Size
                        focusOnLoad true
                        TextBox.minWidth 0.
                        TextBox.padding (Thickness(6., 2.))
                        TextBox.onTextChanged (TitleDraftChanged >> dispatch)
                        TextBox.onKeyDown (fun args ->
                            if args.Key = Key.Enter && args.KeyModifiers = KeyModifiers.None then
                                args.Handled <- true
                                dispatch SetTitle
                            elif args.Key = Key.Escape then
                                args.Handled <- true
                                dispatch CancelRename)
                    ]
                    |> iview
                else
                    TextBlock.create [
                        automationName<TextBlock> "对话标题"
                        TextBlock.text displayTitle
                        Control.tip displayTitle
                        TextBlock.margin (Thickness(4., 2.))
                        TextBlock.horizontalAlignment HorizontalAlignment.Left
                        TextBlock.verticalAlignment VerticalAlignment.Center
                        TextBlock.foreground p.Text
                        TextBlock.fontSize Theme.typeScaleTitle.Size
                        TextBlock.fontWeight FontWeight.SemiBold
                        TextBlock.maxLines 1
                        TextBlock.textWrapping TextWrapping.NoWrap
                        TextBlock.textTrimming TextTrimming.CharacterEllipsis
                    ]
                    |> iview
            let wsLeaf = SessionRail.workspaceName headerInfo.Workspace headerInfo.Mode
            Grid.create [
                Grid.columnDefinitions "*,Auto,Auto,Auto"
                Grid.columnSpacing 6.
                Grid.horizontalAlignment (if model.RailUi.EditingTitle then HorizontalAlignment.Stretch else HorizontalAlignment.Left)
                Grid.verticalAlignment VerticalAlignment.Center
                Grid.children [
                    titleEditor
                    TextBlock.create [
                        Grid.column 1
                        TextBlock.text (SessionRail.modeLabel headerInfo.Mode)
                        TextBlock.foreground p.Muted
                        TextBlock.fontSize Theme.typeScaleCaption.Size
                        TextBlock.verticalAlignment VerticalAlignment.Center
                    ]
                    TextBlock.create [
                        Grid.column 2
                        TextBlock.text "·"
                        TextBlock.foreground p.TextDisabled
                        TextBlock.fontSize Theme.typeScaleCaption.Size
                        TextBlock.verticalAlignment VerticalAlignment.Center
                    ]
                    Button.create [
                        Grid.column 3
                        Button.maxWidth 140.
                        Button.isEnabled (selected |> Option.forall (fun t -> t.ActiveTurn.IsNone))
                        Button.content (Icons.label Icons.folderGlyph wsLeaf)
                        Button.classes [ "btn-ghost" ]
                        Button.fontSize Theme.typeScaleCaption.Size
                        Button.padding (Thickness(6., 2.))
                        Button.verticalAlignment VerticalAlignment.Center
                        Control.tip (if selected |> Option.exists (fun t -> t.ActiveTurn.IsSome) then "本轮结束后可更改工作区"
                                     elif selected.IsNone then "选择新对话的工作区"
                                     else "更改当前对话和新对话的工作区 · " + headerInfo.Workspace)
                        Button.onClick (fun _ -> pickWorkspaceFolder (fun path -> dispatch (ApplyWorkspaceFolder path)))
                    ]
                ]
            ]
            |> iview

    let winRightSafe =
        if OperatingSystem.IsWindows() && not model.Chrome.WorkspaceOpen then Theme.windowsCaptionInset else Theme.Space3
    let macLeftSafe =
        if OperatingSystem.IsMacOS() && not railVisible then 72. else 12.

    let viewTabRow =
        match selected with
        | Some session when not session.Turns.IsEmpty || model.Chrome.CenterView = Chrome.Trace || model.Chrome.WorkspaceOpen ->
            let dialogActive = model.Chrome.CenterView = Chrome.Dialog
            let traceActive = model.Chrome.CenterView = Chrome.Trace
            let traceLabel = if traceTotal > 0 then sprintf "轨迹 %d" traceTotal else "轨迹"
            [ Border.create [
                  Border.height 32.
                  Border.background p.CanvasBg
                  Border.borderBrush p.BorderHairline
                  Border.borderThickness (Thickness(0., 0., 0., 1.))
                  Border.padding (Thickness(18., 0.))
                  Border.child (
                      StackPanel.create [
                          StackPanel.orientation Orientation.Horizontal
                          StackPanel.spacing 14.
                          StackPanel.verticalAlignment VerticalAlignment.Stretch
                          StackPanel.children [
                              Button.create [
                                  Button.classes ([ "tab-underline" ] @ if dialogActive then [ "tab-underline-active" ] else [])
                                  Button.content "对话"
                                  Button.fontSize Theme.typeScaleControl.Size
                                  Button.padding (Thickness(2., 0.))
                                  Design.Controls.automationName<Button> "对话视图"
                                  Button.onClick (fun _ -> dispatch (SelectCenterView Chrome.Dialog))
                              ]
                              Button.create [
                                  Button.classes ([ "tab-underline" ] @ if traceActive then [ "tab-underline-active" ] else [])
                                  Button.content traceLabel
                                  Button.fontSize Theme.typeScaleControl.Size
                                  Button.padding (Thickness(2., 0.))
                                  Design.Controls.automationName<Button> "轨迹视图"
                                  Button.onClick (fun _ -> dispatch (SelectCenterView Chrome.Trace))
                              ]
                          ]
                      ]
                  )
              ]
              |> iview ]
        | _ -> []

    StackPanel.create [
        DockPanel.dock Dock.Top
        StackPanel.children (
            [ Border.create [
                  Border.background p.CanvasBg
                  Border.height Theme.headerHeight
                  Border.padding (Thickness(macLeftSafe, 4., winRightSafe, 4.))
                  windowDragRegion
                  Border.child (
                      DockPanel.create [
                          DockPanel.children (
                              [ railToggleBtn ]
                              @ backToParentBtn
                              @ [ headerActions; titleContent ])
                      ]
                  )
              ]
              |> iview ]
            @ viewTabRow)
    ]
