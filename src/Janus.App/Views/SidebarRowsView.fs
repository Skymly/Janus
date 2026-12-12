module Janus.App.SidebarRowsView

open System
open Avalonia
open Avalonia.Controls
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Input
open Avalonia.Layout
open Avalonia.Media
open Janus.App.Design.Controls
open Janus.App.ShellModel
open Janus.App.ShellQueries
open Janus.App.ShellServices

let threadMenuItems (row: ThreadRail.Row) dispatch : IView list =
    [ MenuItem.create [
          MenuItem.header (ThreadRail.pinLabel row.Pinned)
          MenuItem.onClick ((fun _ -> dispatch (SetPinned(row.Id, not row.Pinned))), SubPatchOptions.OnChangeOf (row.Id, row.Pinned))
      ]
      |> iview
      MenuItem.create [
          MenuItem.header (ThreadRail.archiveLabel row.Archived)
          MenuItem.onClick ((fun _ -> dispatch (SetArchived(row.Id, not row.Archived))), SubPatchOptions.OnChangeOf (row.Id, row.Archived))
      ]
      |> iview
      MenuItem.create [
          MenuItem.header Strings.menuRenameThread
          MenuItem.onClick ((fun _ -> dispatch (StartRename row.Id)), SubPatchOptions.OnChangeOf row.Id)
      ]
      |> iview
      MenuItem.create [
          MenuItem.header Strings.menuDelete
          MenuItem.isEnabled (ThreadRail.canDelete row)
          MenuItem.onClick ((fun _ -> dispatch (Delete row.Id)), SubPatchOptions.OnChangeOf row.Id)
      ]
      |> iview ]

let threadRowMenu (row: ThreadRail.Row) dispatch =
    ContextMenu.create [ ContextMenu.viewItems (threadMenuItems row dispatch) ]

let threadRowFlyout (row: ThreadRail.Row) dispatch =
    MenuFlyout.create [ MenuFlyout.viewItems (threadMenuItems row dispatch) ]

let workspaceGroupFlyout (model: Model) dispatch (group: ThreadRail.WorkspaceGroup) previous following =
    let targetWs = if String.IsNullOrWhiteSpace group.FullPath then group.Key else group.FullPath
    MenuFlyout.create [
        MenuFlyout.viewItems [
            MenuItem.create [
                MenuItem.header (Strings.menuPinWorkspace group.Pinned)
                MenuItem.onClick ((fun _ -> dispatch (TogglePinWorkspace group.Key)), SubPatchOptions.OnChangeOf group.Key)
            ]
            |> iview
            MenuItem.create [
                MenuItem.header Strings.menuNewThreadInWorkspace
                MenuItem.onClick ((fun _ -> dispatch (NewThreadInWorkspace targetWs)), SubPatchOptions.OnChangeOf targetWs)
            ]
            |> iview
            for label, neighbor in [ Strings.menuMoveWorkspaceUp, previous; Strings.menuMoveWorkspaceDown, following ] do
                MenuItem.create [
                    MenuItem.header label
                    MenuItem.isEnabled (Option.isSome neighbor)
                    MenuItem.onClick ((fun _ -> neighbor |> Option.iter (fun key -> dispatch (MoveWorkspace(group.Key, key)))),
                                      SubPatchOptions.OnChangeOf (group.Key, neighbor))
                ]
                |> iview
            if not group.IsEmpty then
                MenuItem.create [
                    MenuItem.header (Strings.menuArchiveWorkspaceAll model.RailUi.ShowArchived)
                    MenuItem.onClick ((fun _ -> dispatch (ArchiveWorkspace(group.Key, not model.RailUi.ShowArchived))), SubPatchOptions.OnChangeOf (group.Key, model.RailUi.ShowArchived))
                ]
                |> iview
            Separator.create [] |> iview
            MenuItem.create [
                MenuItem.header Strings.menuRemoveWorkspace
                MenuItem.onClick ((fun _ -> dispatch (RemoveWorkspaceGroup group.Key)), SubPatchOptions.OnChangeOf group.Key)
            ]
            |> iview
        ]
    ]

let railPropertyStrip (p: Theme.Palette) compact (details: ThreadRail.RowDetail list) =
    let glyph = function
        | ThreadRail.LastUpdated -> Icons.clockGlyph
        | ThreadRail.Status -> Icons.statusGlyph
        | ThreadRail.Mode -> Icons.modeGlyph
        | ThreadRail.Workspace -> Icons.folderGlyph
        | ThreadRail.Turns -> Icons.turnsGlyph
        | ThreadRail.ForkOrigin -> Icons.forkGlyph

    WrapPanel.create [
        Grid.row 1
        Grid.column 2
        Grid.columnSpan 2
        WrapPanel.itemSpacing 6.
        WrapPanel.lineSpacing 1.
        WrapPanel.margin (Thickness(0., (if compact then 1. else 3.), 0., 0.))
        WrapPanel.children [
            for detail in details do
                Grid.create [
                    Grid.columnDefinitions "Auto,*"
                    Grid.columnSpacing 2.5
                    Control.tip (detail.Label + " · " + detail.Value)
                    Grid.children [
                        Icons.viewSemanticSized 12. (glyph detail.Property) p.Muted
                        TextBlock.create [
                            Grid.column 1
                            TextBlock.text detail.Value
                            TextBlock.fontSize Theme.typeScaleMicro.Size
                            TextBlock.foreground p.Muted
                            TextBlock.textTrimming TextTrimming.CharacterEllipsis
                        ]
                    ]
                ] |> iview
        ]
    ]

let renderRailRow (model: Model) (p: Theme.Palette) dispatch (keyPrefix: string) (row: ThreadRail.Row) =
    let rowKey = keyPrefix + row.Id
    if model.RailUi.RenamingId = Some row.Id then
        TextBox.create [
            TextBox.classes [ "field-input" ]
            focusOnLoad true
            TextBox.text model.RailUi.TitleDraft
            TextBox.fontSize Theme.typeScaleControl.Size
            TextBox.onTextChanged (TitleDraftChanged >> dispatch)
            TextBox.onKeyDown (fun args ->
                if args.Key = Key.Enter && args.KeyModifiers = KeyModifiers.None then
                    args.Handled <- true
                    dispatch SetTitle
                elif args.Key = Key.Escape then
                    args.Handled <- true
                    dispatch CancelRename)
        ]
        |> View.withKey rowKey
        |> iview
    else
        let properties = model.RailUi.Rail.VisibleProperties
        let showStatus = properties.Contains ThreadRail.Status
        let dotBrush : IBrush =
            if showStatus && row.HasPendingApproval then p.ApprovalBorder
            elif showStatus && row.Running then p.RunningDot
            elif showStatus && row.Queued then p.QueuedDot
            elif showStatus && row.LastTurnFailed then p.Danger
            elif row.Selected then p.Accent
            else p.LineStrong
        let compact = model.RailUi.Rail.CompactView
        let details = ThreadRail.rowDetails model.RailUi.NowUtcMs compact properties row
        let meta = details |> List.map (fun detail -> detail.Value) |> String.concat " · "
        let displayTitle = Strings.displayThreadTitle row.Title
        let tipText = [ displayTitle; row.Workspace; meta ] |> List.filter (String.IsNullOrWhiteSpace >> not) |> String.concat "\n"
        Button.create [
            automationName<Button> ("对话 · " + displayTitle)
            Button.classes [ (if row.Selected then "nav-row-active" else "nav-row") ]
            Button.horizontalAlignment HorizontalAlignment.Stretch
            Button.horizontalContentAlignment HorizontalAlignment.Stretch
            Button.margin (Thickness((if keyPrefix = "" && model.RailUi.Rail.GroupByWorkspace then 12. else 0.), 1., 0., 1.))
            let inset = if compact then 3. else 6.
            Button.padding (Thickness(3., inset, 8., inset))
            Control.tip tipText
            Button.onClick ((fun _ -> dispatch (SelectThread row.Id)), SubPatchOptions.OnChangeOf row.Id)
            Button.contextMenu (threadRowMenu row dispatch)
            Button.content (
                Grid.create [
                    Grid.columnDefinitions "6,12,*,Auto"
                    Grid.rowDefinitions "Auto,Auto"
                    Grid.children [
                        if row.Selected then
                            Border.create [
                                Grid.rowSpan 2
                                Border.width 3.
                                Border.height 16.
                                Border.cornerRadius Theme.RadiusFull
                                Border.background p.Accent
                                Border.verticalAlignment VerticalAlignment.Center
                                Border.horizontalAlignment HorizontalAlignment.Left
                            ]
                        Border.create [
                            Grid.column 1
                            Border.width 6.
                            Border.height 6.
                            Border.cornerRadius Theme.RadiusFull
                            Control.tip (if row.HasPendingApproval then "待审批" elif row.Running then "执行中" elif row.Queued then "已排队" elif row.LastTurnFailed then "失败" else "空闲")
                            Border.background dotBrush
                            Border.verticalAlignment VerticalAlignment.Center
                            Border.horizontalAlignment HorizontalAlignment.Left
                        ]
                        TextBlock.create [
                            Grid.column 2
                            TextBlock.text displayTitle
                            TextBlock.foreground p.Text
                            TextBlock.fontSize Theme.typeScaleControl.Size
                            TextBlock.fontWeight (if row.Selected then FontWeight.SemiBold else FontWeight.Normal)
                            TextBlock.verticalAlignment VerticalAlignment.Center
                            TextBlock.textTrimming TextTrimming.CharacterEllipsis
                            TextBlock.maxLines 1
                        ]
                        if not details.IsEmpty then railPropertyStrip p compact details
                        Button.create [
                            Grid.column 3
                            Button.classes [ "btn-icon"; "hover-accessory" ]
                            Button.content (Icons.viewSized 16. Icons.more)
                            Button.fontSize Theme.typeScaleMicro.Size
                            Button.padding (Thickness(4., 1.))
                            Button.margin (Thickness(2., 0., 0., 0.))
                            Button.verticalAlignment VerticalAlignment.Center
                            Control.tip "对话操作"
                            Button.onClick (fun args -> args.Handled <- true)
                            Button.flyout (threadRowFlyout row dispatch)
                        ]
                    ]
                ]
            )
        ]
        |> View.withKey rowKey
        |> iview

let renderWorkspaceGroup (model: Model) (p: Theme.Palette) dispatch (group: ThreadRail.WorkspaceGroup) previous following =
    let collapsed = Set.contains group.Key model.RailUi.Rail.CollapsedWorkspaces
    let chevron = if collapsed then Icons.forward else Icons.chevronDown
    let targetWs = if String.IsNullOrWhiteSpace group.FullPath then group.Key else group.FullPath
    let groupHeader =
        DockPanel.create [
            DockPanel.classes [ "workspace-row" ]
            DockPanel.margin (Thickness(2., 6., 2., 1.))
            DockPanel.children [
                StackPanel.create [
                    DockPanel.dock Dock.Right
                    StackPanel.orientation Orientation.Horizontal
                    StackPanel.spacing 1.
                    StackPanel.verticalAlignment VerticalAlignment.Center
                    StackPanel.children [
                        Button.create [
                            Button.classes [ "btn-icon"; "hover-accessory" ]
                            Button.content (Icons.viewSized 16. Icons.more)
                            Button.fontSize Theme.typeScaleMicro.Size
                            Button.padding (Thickness(5., 1.))
                            Control.tip "工作区操作"
                            Button.flyout (workspaceGroupFlyout model dispatch group previous following)
                        ]
                        Button.create [
                            Button.classes [ "btn-icon"; "hover-accessory" ]
                            Button.content (Icons.viewSized 14. Icons.plus)
                            Button.fontSize Theme.typeScaleCaption.Size
                            Button.padding (Thickness(5., 1.))
                            Control.tip ("在此新建对话: " + group.Name)
                            Button.onClick ((fun _ -> dispatch (NewThreadInWorkspace targetWs)), SubPatchOptions.OnChangeOf targetWs)
                        ]
                    ]
                ]
                Button.create [
                    Button.classes [ "nav-row" ]
                    Button.horizontalAlignment HorizontalAlignment.Stretch
                    Button.horizontalContentAlignment HorizontalAlignment.Stretch
                    Button.padding (Thickness(4., 3.))
                    Control.tip (if String.IsNullOrWhiteSpace group.FullPath then group.Name else group.FullPath)
                    Button.onClick ((fun _ -> dispatch (ToggleWorkspaceGroup group.Key)), SubPatchOptions.OnChangeOf group.Key)
                    Button.content (
                        Grid.create [
                            Grid.columnDefinitions "18,*,Auto,Auto"
                            Grid.children [
                                Icons.viewSized 12. chevron
                                TextBlock.create [
                                    Grid.column 1
                                    TextBlock.text group.Name
                                    TextBlock.foreground p.TextSecondary
                                    TextBlock.fontSize Theme.typeScaleCaption.Size
                                    TextBlock.fontWeight FontWeight.SemiBold
                                    TextBlock.textTrimming TextTrimming.CharacterEllipsis
                                    TextBlock.verticalAlignment VerticalAlignment.Center
                                ]
                                if collapsed && (group.HasRunning || group.HasPendingApproval) then
                                    Border.create [
                                        Grid.column 2
                                        Border.width 6.
                                        Border.height 6.
                                        Border.cornerRadius Theme.RadiusFull
                                        Border.margin (Thickness(4., 0.))
                                        Border.background (if group.HasPendingApproval then p.ApprovalBorder else p.RunningDot)
                                        Border.verticalAlignment VerticalAlignment.Center
                                    ]
                                if not group.IsEmpty then
                                    TextBlock.create [
                                        Grid.column 3
                                        TextBlock.margin (Thickness(4., 0., 0., 0.))
                                        TextBlock.text (sprintf "%d" group.Rows.Length)
                                        TextBlock.foreground p.Muted
                                        TextBlock.fontSize Theme.typeScaleMicro.Size
                                        TextBlock.verticalAlignment VerticalAlignment.Center
                                    ]
                            ]
                        ]
                    )
                ]
            ]
        ]
        |> View.withKey ("workspace:" + group.Key)
        |> iview
    if collapsed then
        [ groupHeader ]
    elif group.IsEmpty then
        [ groupHeader
          TextBlock.create [
              TextBlock.text "暂无对话"
              TextBlock.foreground p.Muted
              TextBlock.fontSize Theme.typeScaleMicro.Size
              TextBlock.margin (Thickness(24., 3., 6., 4.))
          ]
          |> iview ]
    else
        groupHeader :: (group.Rows |> List.map (renderRailRow model p dispatch ""))

let railRows (model: Model) (p: Theme.Palette) dispatch session =
    let items = filteredRowsFor session model
    let emptyState () =
        [ TextBlock.create [
              TextBlock.text (if hasRailFilter model then "没有符合筛选条件的对话" elif model.RailUi.ShowArchived then "暂无已归档对话" else "暂无可见对话")
              TextBlock.foreground p.Muted
              TextBlock.fontSize Theme.typeScaleCaption.Size
              TextBlock.margin (Thickness(6., 10., 6., 0.))
          ] |> iview ]
    if not model.RailUi.Rail.GroupByWorkspace then
        if items.IsEmpty then emptyState ()
        else
            items |> List.map (renderRailRow model p dispatch "")
    else
        let layout = workspaceLayout model items
        let renderGroups (groups: ThreadRail.WorkspaceGroup list) =
            let keys = groups |> List.map (fun g -> g.Key) |> List.toArray
            groups |> List.mapi (fun i group ->
                let previous = if i = 0 then None else Some keys[i - 1]
                let following = if i + 1 = keys.Length then None else Some keys[i + 1]
                renderWorkspaceGroup model p dispatch group previous following)
            |> List.concat
        if layout.PinnedRows.IsEmpty && layout.PinnedWorkspaces.IsEmpty && layout.Workspaces.IsEmpty then
            emptyState ()
        else
            let pinnedSection =
                if layout.PinnedWorkspaces.IsEmpty && layout.PinnedRows.IsEmpty then
                    []
                else
                    [ TextBlock.create [
                          TextBlock.text "置顶"
                          TextBlock.foreground p.Muted
                          TextBlock.fontSize Theme.typeScaleMicro.Size
                          TextBlock.fontWeight FontWeight.SemiBold
                          TextBlock.margin (Thickness(6., 4., 6., 2.))
                      ]
                      |> iview ]
                    @ (renderGroups layout.PinnedWorkspaces)
                    @ (layout.PinnedRows |> List.map (renderRailRow model p dispatch ""))

            let recentSection =
                if layout.RecentRows.IsEmpty then
                    []
                else
                    [ TextBlock.create [
                          TextBlock.text "最近"
                          TextBlock.foreground p.Muted
                          TextBlock.fontSize Theme.typeScaleMicro.Size
                          TextBlock.fontWeight FontWeight.SemiBold
                          TextBlock.margin (Thickness(6., 10., 6., 2.))
                      ]
                      |> iview ]
                    @ (layout.RecentRows |> List.map (renderRailRow model p dispatch "recent:"))

            pinnedSection @ renderGroups layout.Workspaces @ recentSection

