module Janus.App.SidebarOptionsView

open Avalonia
open Avalonia.Controls
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Layout
open Avalonia.Media
open Janus.App.Design.Controls
open Janus.App.ShellModel
open Janus.App.ShellQueries

let railOptions model (p: Theme.Palette) dispatch workspaces rangeLabel filterCount =
    let rail = model.RailUi.Rail
    let separator () = Separator.create [] |> iview
    let action (label: string) enabled msg =
        MenuItem.create [
            MenuItem.header label
            MenuItem.isEnabled enabled
            MenuItem.onClick ((fun _ -> dispatch msg), SubPatchOptions.OnChangeOf msg)
        ] |> iview
    let check kind (label: string) selected msg =
        MenuItem.create [
            MenuItem.header label
            MenuItem.toggleType kind
            MenuItem.isChecked selected
            MenuItem.staysOpenOnClick (MenuItemToggleType.CheckBox = kind)
            MenuItem.onClick ((fun _ -> dispatch msg), SubPatchOptions.OnChangeOf msg)
        ] |> iview
    let toggle = check MenuItemToggleType.CheckBox
    let choice = check MenuItemToggleType.Radio
    let submenuWithIcon icon (label: string) (summary: string) items =
        MenuItem.create [
            Design.Controls.automationName<MenuItem> (label)
            match icon with
            | Some (geometry: Geometry) ->
                MenuItem.icon (
                    Icons.view geometry |> iview)
            | None -> ()
            MenuItem.header (
                Grid.create [
                    Grid.columnDefinitions "Auto,*"
                    Grid.width 152.
                    Grid.children [
                        TextBlock.create [ TextBlock.text label; TextBlock.verticalAlignment VerticalAlignment.Center ]
                        TextBlock.create [
                            Grid.column 1
                            TextBlock.text summary
                            TextBlock.foreground p.Muted
                            TextBlock.fontSize Theme.typeScaleCaption.Size
                            TextBlock.margin (Thickness(12., 0., 0., 0.))
                            TextBlock.horizontalAlignment HorizontalAlignment.Right
                            TextBlock.verticalAlignment VerticalAlignment.Center
                            TextBlock.textTrimming TextTrimming.CharacterEllipsis
                        ]
                    ]
                ] |> iview)
            MenuItem.viewItems items
        ] |> iview
    let submenu label summary items = submenuWithIcon None label summary items
    let timeMenu label range message =
        submenu label (rangeLabel range) [
            for value, text in SessionRail.timeRanges -> choice text (value = range) (message value)
        ]
    let workspaceLabel =
        workspaces |> List.tryPick (fun (key, label) -> if Some key = model.RailUi.WorkspaceFilter then Some label else None)
    let allProperties = SessionRail.properties |> List.map (fun (prop, _, _) -> prop) |> Set.ofList
    MenuFlyout.create [
        MenuFlyout.placement PlacementMode.BottomEdgeAlignedLeft
        MenuFlyout.viewItems [
            if rail.GroupByWorkspace then
                let sortLabel = function
                    | None -> "手动排序"
                    | Some SessionRail.TitleAsc -> "名称 A–Z"
                    | Some order -> SessionRail.sortOrderLabel order
                submenuWithIcon (Some Icons.folderGlyph) "工作区排序" (sortLabel rail.WorkspaceSort) [
                    for order in [ None; Some SessionRail.TitleAsc; Some SessionRail.UpdatedDesc; Some SessionRail.CreatedDesc ] ->
                        choice (sortLabel order) (rail.WorkspaceSort = order) (SetWorkspaceSort order)
                ]
            submenuWithIcon (Some Icons.sortGlyph) "排序" (SessionRail.sortOrderLabel rail.SortOrder) [
                for order in [ SessionRail.UpdatedDesc; SessionRail.CreatedDesc; SessionRail.TitleAsc ] ->
                    choice (SessionRail.sortOrderLabel order) (rail.SortOrder = order) (SetSortOrder order)
            ]
            submenuWithIcon (Some Icons.filtersGlyph) "筛选" (if filterCount = 0 then "全部" else string filterCount) [
                submenu "模式" (model.RailUi.ModeFilter |> Option.map SessionRail.modeLabel |> Option.defaultValue "全部") [
                    choice "全部" model.RailUi.ModeFilter.IsNone (SetModeFilter None)
                    for mode in SessionRail.modes do choice mode.Label (model.RailUi.ModeFilter = Some mode.Id) (SetModeFilter (Some mode.Id))
                ]
                submenu "状态" (SessionRail.statusFilterLabel model.RailUi.StatusFilter) [
                    for status in [ SessionRail.AllStatus; SessionRail.RunningOnly; SessionRail.PendingApprovalOnly
                                    SessionRail.QueuedOnly; SessionRail.FailedOnly; SessionRail.IdleOnly ] ->
                        choice (SessionRail.statusFilterLabel status) (model.RailUi.StatusFilter = status) (SetStatusFilter status)
                ]
                submenu "工作区" (defaultArg workspaceLabel "全部") [
                    choice "全部" model.RailUi.WorkspaceFilter.IsNone (SetWorkspaceFilter None)
                    for key, label in workspaces do
                        if not rail.GroupByWorkspace || not (rail.HiddenWorkspaces.Contains key) then
                            choice label (model.RailUi.WorkspaceFilter = Some key) (SetWorkspaceFilter (Some key))
                ]
                timeMenu "创建时间" model.RailUi.CreatedFilter SetCreatedFilter
                timeMenu "更新时间" model.RailUi.UpdatedFilter SetUpdatedFilter
                separator ()
                toggle "仅看已归档对话" model.RailUi.ShowArchived ToggleArchivedView
                action "清除筛选" (filterCount > 0) ResetRailFilters
            ]
            submenuWithIcon (Some Icons.groupsGlyph) "分组" (if rail.GroupByWorkspace then "工作区" else "不分组") [
                choice "按工作区分组" rail.GroupByWorkspace (SetWorkspaceGrouping true)
                choice "不分组" (not rail.GroupByWorkspace) (SetWorkspaceGrouping false)
                if rail.GroupByWorkspace then
                    separator ()
                    for key, label in workspaces do toggle label (not (rail.HiddenWorkspaces.Contains key)) (ToggleWorkspaceVisibility key)
                    if not rail.HiddenWorkspaces.IsEmpty then action "显示所有工作区" true RestoreHiddenWorkspaces
                    separator ()
                    toggle "显示折叠工作区的最近对话" rail.ShowRecentSection ToggleRecentSection
                    action "全部展开" (not rail.CollapsedWorkspaces.IsEmpty) ExpandAllWorkspaces
                    action "全部折叠" (not workspaces.IsEmpty) CollapseAllWorkspaces
            ]
            submenuWithIcon (Some Icons.propertiesGlyph) "显示属性" (string rail.VisibleProperties.Count) [
                for prop, _, label in SessionRail.properties do
                    toggle label (rail.VisibleProperties.Contains prop) (SetVisibleProperties (toggleSetKey prop rail.VisibleProperties))
                separator ()
                if rail.VisibleProperties.IsEmpty then action "全部显示" true (SetVisibleProperties allProperties)
                else action "全部隐藏" true (SetVisibleProperties Set.empty)
            ]
            separator ()
            toggle "紧凑视图" rail.CompactView ToggleCompactRail
            toggle "显示 Fork 对话" rail.ShowForks ToggleForks
            separator ()
            action "重置列表视图" true ResetRailView
        ]
    ]

