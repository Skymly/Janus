module Janus.App.SidebarView

open System
open Avalonia
open Avalonia.Controls
open Avalonia.Controls.Primitives
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Input
open Avalonia.Layout
open Avalonia.Media
open Janus.App.Design.Controls
open Janus.App.ShellModel
open Janus.App.ShellQueries
open Janus.App.ShellServices
open Janus.App.SidebarRowsView
open Janus.App.SidebarOptionsView

let rail (model: Model) (p: Theme.Palette) dispatch session =
    let hasFilterOrArchive = hasRailFilter model || model.RailUi.ShowArchived
    let workspaces = workspaceChoicesFor session model
    let workspaceLabel key = workspaces |> List.tryFind (fst >> (=) key) |> Option.map snd |> Option.defaultValue key
    let rangeLabel range = ThreadRail.timeRanges |> List.find (fst >> (=) range) |> snd
    let activeFilters =
        [ if model.RailUi.RailFilter.Trim() <> "" then "搜索 · " + model.RailUi.RailFilter.Trim(), RailFilterChanged ""
          if model.RailUi.ShowArchived then "已归档", ToggleArchivedView
          match model.RailUi.ModeFilter with
          | Some mode -> ThreadRail.modeLabel mode, SetModeFilter None
          | None -> ()
          match model.RailUi.WorkspaceFilter with
          | Some key -> workspaceLabel key, SetWorkspaceFilter None
          | None -> ()
          if model.RailUi.StatusFilter <> ThreadRail.AllStatus then ThreadRail.statusFilterLabel model.RailUi.StatusFilter, SetStatusFilter ThreadRail.AllStatus
          if model.RailUi.CreatedFilter <> ThreadRail.AnyTime then "创建 · " + rangeLabel model.RailUi.CreatedFilter, SetCreatedFilter ThreadRail.AnyTime
          if model.RailUi.UpdatedFilter <> ThreadRail.AnyTime then "更新 · " + rangeLabel model.RailUi.UpdatedFilter, SetUpdatedFilter ThreadRail.AnyTime ]
    let railOptionsFlyout = railOptions model p dispatch workspaces rangeLabel activeFilters.Length

    let railModeFlyout =
        MenuFlyout.create [
            MenuFlyout.viewItems [
                for m in ThreadRail.modes do
                    let active = String.Equals(model.Preferences.Mode, m.Id, StringComparison.OrdinalIgnoreCase)
                    MenuItem.create [
                        MenuItem.header m.Label
                        MenuItem.toggleType MenuItemToggleType.Radio
                        MenuItem.isChecked active
                        MenuItem.onClick ((fun _ -> dispatch (ModeChanged m.Id)), SubPatchOptions.OnChangeOf m.Id)
                    ]
                    |> iview
            ]
        ]

    let activeFilterChips =
        [ for label, clear in activeFilters do
              Button.create [
                  Button.content (Icons.trailing Icons.close label)
                  Button.classes [ "btn-subtle" ]
                  Button.maxWidth (model.Chrome.RailWidth - 24.)
                  Button.fontSize Theme.typeScaleMicro.Size
                  Button.padding (Thickness(6., 2.))
                  Button.margin (Thickness(0., 0., 4., 4.))
                  Control.tip ("移除筛选 · " + label)
                  Button.onClick ((fun _ -> dispatch clear), SubPatchOptions.OnChangeOf clear)
              ]
              |> iview
          if hasFilterOrArchive then
              Button.create [
                  Button.content "清空筛选"
                  Button.classes [ "btn-icon" ]
                  Button.fontSize Theme.typeScaleMicro.Size
                  Button.padding (Thickness(5., 2.))
                  Button.margin (Thickness(0., 0., 0., 4.))
                  Button.onClick (fun _ -> dispatch ResetRailFilters)
              ]
              |> iview ]

    let rail =
        Border.create [
            Border.background p.Surface
            Border.child (
                DockPanel.create [
                    DockPanel.margin (Thickness(10., 0., 10., 10.))
                    DockPanel.children [
                        StackPanel.create [
                            DockPanel.dock Dock.Top
                            StackPanel.spacing 8.
                            StackPanel.children [
                                Border.create [
                                    Border.height Theme.headerHeight
                                    Border.margin (Thickness(-10., 0., -10., 0.))
                                    Border.padding (Thickness(10., 0.))
                                    Border.borderBrush p.Line
                                    Border.borderThickness (Thickness(0., 0., 0., 1.))
                                    Border.child (
                                        DockPanel.create [
                                            DockPanel.children [
                                                StackPanel.create [
                                                    DockPanel.dock Dock.Right
                                                    StackPanel.orientation Orientation.Horizontal
                                                    StackPanel.spacing 2.
                                                    StackPanel.children [
                                                        if model.Chrome.CompactRailOpen then
                                                            Button.create [
                                                                Button.content (Icons.label Icons.back "返回对话")
                                                                Button.onClick (fun _ -> dispatch ToggleRail)
                                                            ] |> iview
                                                        Button.create [
                                                            Button.classes [ if model.RailUi.SearchOpen then "icon-toggle-active" else "icon-toggle" ]
                                                            Button.content (Icons.viewSized 16. Icons.search)
                                                            Button.fontSize Theme.typeScaleControl.Size
                                                            Button.padding (Thickness(6., 3.))
                                                            Control.tip "搜索对话 (Ctrl+Shift+F)"
                                                            Button.onClick (fun _ -> dispatch ToggleSearch)
                                                        ]
                                                        Button.create [
                                                            Button.classes [ "btn-icon" ]
                                                            Button.padding (Thickness(6., 3.))
                                                            Design.Controls.automationName<Button> ("对话视图选项")
                                                            Control.tip "视图与筛选选项"
                                                            Button.flyout railOptionsFlyout
                                                            Button.content (
                                                                StackPanel.create [
                                                                    StackPanel.orientation Orientation.Horizontal
                                                                    StackPanel.spacing 3.
                                                                    StackPanel.children [
                                                                        Icons.viewSized 16. Icons.more
                                                                        if hasFilterOrArchive then
                                                                            Border.create [
                                                                                Border.width 5.
                                                                                Border.height 5.
                                                                                Border.cornerRadius Theme.RadiusFull
                                                                                Border.background p.Accent
                                                                                Border.verticalAlignment VerticalAlignment.Top
                                                                            ]
                                                                    ]
                                                                ]
                                                            )
                                                        ]
                                                    ]
                                                ]
                                                StackPanel.create [
                                                    StackPanel.orientation Orientation.Horizontal
                                                    StackPanel.spacing 7.
                                                    StackPanel.children [
                                                        Border.create [
                                                            Border.width 8.
                                                            Border.height 8.
                                                            Border.cornerRadius Theme.RadiusXs
                                                            Border.background p.Accent
                                                            Border.verticalAlignment VerticalAlignment.Center
                                                        ]
                                                        TextBlock.create [
                                                            TextBlock.text "对话"
                                                            TextBlock.foreground p.Text
                                                            TextBlock.fontFamily Theme.display
                                                            TextBlock.fontSize Theme.typeScaleSection.Size
                                                            TextBlock.fontWeight FontWeight.SemiBold
                                                            TextBlock.verticalAlignment VerticalAlignment.Center
                                                        ]
                                                    ]
                                                ]
                                            ]
                                        ]
                                    )
                                ]
                                Grid.create [
                                    Grid.columnDefinitions "*,Auto"
                                    Grid.children [
                                        subtleButton "新对话" [
                                            Grid.column 0
                                            Button.height 34.
                                            Button.content (Icons.label Icons.plus "新对话")
                                            Button.horizontalAlignment HorizontalAlignment.Stretch
                                            Button.horizontalContentAlignment HorizontalAlignment.Left
                                            Button.padding (Thickness(10., 0.))
                                            Button.fontSize Theme.typeScaleControl.Size
                                            Button.fontWeight FontWeight.Medium
                                            Control.tip "新建对话 (Ctrl+N)"
                                            Button.onClick (fun _ -> dispatch NewThread)
                                        ]
                                        subtleButton "选择默认模式" [
                                            Grid.column 1
                                            Button.height 34.
                                            Button.cornerRadius Theme.RadiusMd
                                            Button.margin (Thickness(6., 0., 0., 0.))
                                            Button.padding (Thickness(9., 0.))
                                            Button.fontSize Theme.typeScaleControl.Size
                                            Control.tip (Chrome.modeShell + " · 下一条新对话的默认模式")
                                            Button.content (Icons.trailing Icons.chevronDown (ThreadRail.modeLabel model.Preferences.Mode))
                                            Button.flyout railModeFlyout
                                        ]
                                    ]
                                ]
                                if model.RailUi.SearchOpen || not (String.IsNullOrEmpty model.RailUi.RailFilter) then
                                    DockPanel.create [
                                        DockPanel.children [
                                            if not (String.IsNullOrEmpty model.RailUi.RailFilter) then
                                                Button.create [
                                                    DockPanel.dock Dock.Right
                                                    Button.classes [ "btn-icon" ]
                                                    Button.content (Icons.viewSized 12. Icons.close)
                                                    Button.fontSize Theme.typeScaleCaption.Size
                                                    Button.padding (Thickness(6., 2.))
                                                    Button.onClick (fun _ -> dispatch (RailFilterChanged ""))
                                                ]
                                            TextBox.create [
                                                TextBox.classes [ "railSearch"; "field-input" ]
                                                focusOnLoad false
                                                TextBox.placeHolderText "搜索对话、工作区或内容…"
                                                TextBox.fontSize Theme.typeScaleCaption.Size
                                                TextBox.minHeight 28.
                                                TextBox.text model.RailUi.RailFilter
                                                TextBox.onTextChanged (RailFilterChanged >> dispatch)
                                                TextBox.onKeyDown ((fun args ->
                                                    if args.Key = Key.Escape then
                                                        args.Handled <- true
                                                        if model.RailUi.SearchOpen then dispatch ToggleSearch
                                                        else dispatch (RailFilterChanged "")), SubPatchOptions.OnChangeOf model.RailUi.SearchOpen)
                                            ]
                                            |> View.withOutlet (registerFocusTargetOnAttach RailSearch)
                                        ]
                                    ]
                                    |> iview
                                if not activeFilterChips.IsEmpty then
                                    WrapPanel.create [
                                        WrapPanel.orientation Orientation.Horizontal
                                        WrapPanel.children activeFilterChips
                                    ]
                                    |> iview
                            ]
                        ]
                        Border.create [
                            DockPanel.dock Dock.Bottom
                            Border.borderBrush p.Line
                            Border.borderThickness (Thickness(0., 1., 0., 0.))
                            Border.padding (Thickness(0., 8., 0., 0.))
                            Border.margin (Thickness(0., 6., 0., 0.))
                            Border.child (
                                DockPanel.create [
                                    DockPanel.children [
                                        for glyph, label, action in [
                                            Icons.keyboard, "命令面板 (Ctrl+K)", ToggleCommandMenu
                                            (if model.Preferences.ThemeMode = Theme.Dark then Icons.sun else Icons.moon), "切换深浅主题", ToggleTheme
                                        ] do
                                            Button.create [
                                                DockPanel.dock Dock.Right
                                                Button.classes [ "btn-icon" ]
                                                Button.content (Icons.viewSized 16. glyph)
                                                Button.padding 7.
                                                Control.tip label
                                                Design.Controls.automationName<Button> (label)
                                                Button.onClick ((fun _ -> dispatch action), SubPatchOptions.OnChangeOf action)
                                            ] |> iview
                                        Button.create [
                                            Button.horizontalContentAlignment HorizontalAlignment.Left
                                            Button.content (Icons.label Icons.settings "设置")
                                            Control.tip "打开设置 (Ctrl+,)"
                                            Button.onClick (fun _ -> dispatch (OpenSettings SettingsContract.General))
                                        ] |> iview
                                    ]
                                ]
                            )
                        ]
                        ScrollViewer.create [
                            ScrollViewer.horizontalScrollBarVisibility Primitives.ScrollBarVisibility.Disabled
                            ScrollViewer.content (
                                StackPanel.create [
                                    StackPanel.spacing 2.
                                    StackPanel.margin (Thickness(0., 8., 0., 0.))
                                    StackPanel.children (railRows model p dispatch session)
                                ]
                            )
                        ]
                    ]
                ]
            )
        ]

    rail
