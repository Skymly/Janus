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
        Grid.column 0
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
        let compact = model.RailUi.Rail.CompactView
        let details = ThreadRail.rowDetails model.RailUi.NowUtcMs compact properties row
        let meta = details |> List.map (fun detail -> detail.Value) |> String.concat " · "
        let displayTitle = Strings.displayThreadTitle row.Title
        let tipText =
            [ displayTitle; row.Workspace; meta
              match row.LastBuild with
              | Some build -> "最近一轮 · " + BuildDisplay.details build
              | None -> () ]
            |> List.filter (String.IsNullOrWhiteSpace >> not)
            |> String.concat "\n"
        let liveStatus : (string * IBrush) option =
            if row.HasPendingApproval then Some ("待审批", p.Warning :> IBrush)
            elif row.Running then Some ("运行中", p.RunningDot :> IBrush)
            elif row.Queued then Some ("排队", p.QueuedDot :> IBrush)
            elif row.LastTurnFailed then Some ("失败", p.Danger :> IBrush)
            elif row.Stopped then Some ("已停止", p.Muted :> IBrush)
            elif row.NeedsReview then Some ("待核验", p.Warning :> IBrush)
            else None
        Button.create [
            automationName<Button> ("对话 · " + displayTitle)
            Button.classes [ (if row.Selected then "nav-row-active" else "nav-row") ]
            Button.horizontalAlignment HorizontalAlignment.Stretch
            Button.horizontalContentAlignment HorizontalAlignment.Stretch
            Button.margin (Thickness((if keyPrefix = "" && model.RailUi.Rail.GroupByWorkspace then 12. else 0.), 1., 0., 1.))
            let inset = if compact then 3. else 5.
            Button.padding (Thickness(8., inset, 6., inset))
            Control.tip tipText
            Button.onClick ((fun _ -> dispatch (SelectThread row.Id)), SubPatchOptions.OnChangeOf row.Id)
            Button.contextMenu (threadRowMenu row dispatch)
            Button.content (
                Grid.create [
                    Grid.columnDefinitions "*,Auto"
                    Grid.rowDefinitions "Auto,Auto"
                    Grid.children [
                        TextBlock.create [
                            Grid.column 0
                            TextBlock.text displayTitle
                            TextBlock.foreground (if row.Selected then p.Text else p.TextSecondary)
                            TextBlock.fontSize Theme.typeScaleControl.Size
                            TextBlock.fontWeight (if row.Selected then FontWeight.Medium else FontWeight.Normal)
                            TextBlock.verticalAlignment VerticalAlignment.Center
                            TextBlock.textTrimming TextTrimming.CharacterEllipsis
                            TextBlock.maxLines 1
                        ]
                        match liveStatus with
                        | Some (statusLabel, brush) ->
                            StackPanel.create [
                                Grid.column 1
                                StackPanel.classes [ "hide-on-hover" ]
                                StackPanel.orientation Orientation.Horizontal
                                StackPanel.spacing 4.
                                StackPanel.margin (Thickness(6., 0., 0., 0.))
                                StackPanel.verticalAlignment VerticalAlignment.Center
                                StackPanel.children [
                                    Border.create [
                                        Border.width 6.
                                        Border.height 6.
                                        Border.cornerRadius Theme.RadiusFull
                                        Border.background brush
                                        Border.verticalAlignment VerticalAlignment.Center
                                    ]
                                    TextBlock.create [
                                        TextBlock.text statusLabel
                                        TextBlock.foreground brush
                                        TextBlock.fontSize Theme.typeScaleMicro.Size
                                        TextBlock.verticalAlignment VerticalAlignment.Center
                                    ]
                                ]
                            ] |> iview
                        | None -> ()
                        if not details.IsEmpty then
                            railPropertyStrip p compact details
                        Button.create [
                            Grid.row 0
                            Grid.column 0
                            Grid.columnSpan 2
                            Button.horizontalAlignment HorizontalAlignment.Right
                            Button.verticalAlignment VerticalAlignment.Center
                            Button.classes [ "btn-icon"; "hover-accessory" ]
                            Button.height 22.
                            Button.minWidth 24.
                            Button.content (Icons.viewSized 15. Icons.more)
                            Button.fontSize Theme.typeScaleMicro.Size
                            Button.padding (Thickness(4., 0.))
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
        Grid.create [
            Grid.classes [ "workspace-row" ]
            Grid.margin (Thickness(2., 6., 2., 1.))
            Grid.children [
                Button.create [
                    Button.classes [ "nav-row" ]
                    Button.horizontalAlignment HorizontalAlignment.Stretch
                    Button.horizontalContentAlignment HorizontalAlignment.Stretch
                    Button.padding (Thickness(4., 3., 6., 3.))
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
                                        Border.classes [ "hide-on-hover" ]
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
                                        TextBlock.classes [ "hide-on-hover" ]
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
                StackPanel.create [
                    StackPanel.horizontalAlignment HorizontalAlignment.Right
                    StackPanel.verticalAlignment VerticalAlignment.Center
                    StackPanel.orientation Orientation.Horizontal
                    StackPanel.spacing 1.
                    StackPanel.margin (Thickness(0., 0., 2., 0.))
                    StackPanel.children [
                        Button.create [
                            Button.classes [ "btn-icon"; "hover-accessory" ]
                            Button.height 24.
                            Button.minWidth 24.
                            Button.content (Icons.viewSized 15. Icons.more)
                            Button.fontSize Theme.typeScaleMicro.Size
                            Button.padding (Thickness(4., 0.))
                            Control.tip "工作区操作"
                            Button.flyout (workspaceGroupFlyout model dispatch group previous following)
                        ]
                        Button.create [
                            Button.classes [ "btn-icon"; "hover-accessory" ]
                            Button.height 24.
                            Button.minWidth 24.
                            Button.content (Icons.viewSized 13. Icons.plus)
                            Button.fontSize Theme.typeScaleCaption.Size
                            Button.padding (Thickness(4., 0.))
                            Control.tip ("在此新建对话: " + group.Name)
                            Button.onClick ((fun _ -> dispatch (NewThreadInWorkspace targetWs)), SubPatchOptions.OnChangeOf targetWs)
                        ]
                    ]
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
