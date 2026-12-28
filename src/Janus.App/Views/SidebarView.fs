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
open Janus.Ahp
open Janus.App.Design.Controls
open Janus.App.ShellModel
open Janus.App.ShellQueries
open Janus.App.ShellServices
open Janus.App.SidebarRowsView
open Janus.App.SidebarOptionsView

let rail (model: Model) (p: Theme.Palette) dispatch (hostState: HostState) =
    let hasFilterOrArchive = hasRailFilter model || model.RailUi.ShowArchived
    let workspaces = workspaceChoicesFor hostState model
    let workspaceLabel key = workspaces |> List.tryFind (fst >> (=) key) |> Option.map snd |> Option.defaultValue key
    let rangeLabel range = SessionRail.timeRanges |> List.find (fst >> (=) range) |> snd
    let activeFilters =
        [ if model.RailUi.RailFilter.Trim() <> "" then "搜索 · " + model.RailUi.RailFilter.Trim(), RailFilterChanged ""
          if model.RailUi.ShowArchived then "已归档", ToggleArchivedView
          match model.RailUi.ModeFilter with
          | Some mode -> SessionRail.modeLabel mode, SetModeFilter None
          | None -> ()
          match model.RailUi.WorkspaceFilter with
          | Some key -> workspaceLabel key, SetWorkspaceFilter None
          | None -> ()
          if model.RailUi.StatusFilter <> SessionRail.AllStatus then SessionRail.statusFilterLabel model.RailUi.StatusFilter, SetStatusFilter SessionRail.AllStatus
          if model.RailUi.CreatedFilter <> SessionRail.AnyTime then "创建 · " + rangeLabel model.RailUi.CreatedFilter, SetCreatedFilter SessionRail.AnyTime
          if model.RailUi.UpdatedFilter <> SessionRail.AnyTime then "更新 · " + rangeLabel model.RailUi.UpdatedFilter, SetUpdatedFilter SessionRail.AnyTime ]
    let railOptionsFlyout = railOptions model p dispatch workspaces rangeLabel activeFilters.Length

    let hasCustomizationAlert =
        customizationAlert model.Catalog
        || (hostState.Sessions
            |> List.exists (fun t ->
                t.Parent.IsNone
                && t.McpBindings |> List.exists (fun b -> b.Trust <> McpTrust.Trusted)))
    let hasProviderAlert =
        model.Catalog.ModelDescriptors.IsEmpty && model.Catalog.ModelCatalog.IsEmpty

    let railModeFlyout =
        MenuFlyout.create [
            MenuFlyout.viewItems [
                for m in SessionRail.modes do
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

    let quickNavRow (glyph: Geometry) (label: string) (tip: string) (alertBrush: IBrush option) (section: SettingsContract.Section) =
        Button.create [
            Button.classes [ "nav-row" ]
            Button.height 30.
            Button.horizontalAlignment HorizontalAlignment.Stretch
            Button.horizontalContentAlignment HorizontalAlignment.Stretch
            Button.padding (Thickness(8., 0.))
            Control.tip tip
            Design.Controls.automationName<Button> label
            Button.onClick ((fun _ -> dispatch (OpenSettings section)), SubPatchOptions.OnChangeOf section)
            Button.content (
                DockPanel.create [
                    DockPanel.children [
                        match alertBrush with
                        | Some brush ->
                            Border.create [
                                DockPanel.dock Dock.Right
                                Border.width 6.
                                Border.height 6.
                                Border.cornerRadius Theme.RadiusFull
                                Border.background brush
                                Border.verticalAlignment VerticalAlignment.Center
                            ] |> iview
                        | None -> ()
                        StackPanel.create [
                            StackPanel.orientation Orientation.Horizontal
                            StackPanel.spacing 8.
                            StackPanel.verticalAlignment VerticalAlignment.Center
                            StackPanel.children [
                                Icons.viewSemanticSized 14. glyph p.TextSecondary
                                TextBlock.create [
                                    TextBlock.text label
                                    TextBlock.foreground p.Text
                                    TextBlock.fontSize Theme.typeScaleControl.Size
                                    TextBlock.verticalAlignment VerticalAlignment.Center
                                ]
                            ]
                        ] |> iview
                    ]
                ]
            )
        ]
        |> iview

    let macLeftInset = if OperatingSystem.IsMacOS() then 72. else 10.
    let rightInset = if OperatingSystem.IsWindows() && model.Chrome.CompactRailOpen then Theme.windowsCaptionInset else 10.

    Border.create [
        Border.background p.SidebarBg
        Border.child (
            DockPanel.create [
                DockPanel.margin (Thickness(10., 0., 10., 8.))
                DockPanel.children [
                    StackPanel.create [
                        DockPanel.dock Dock.Top
                        StackPanel.spacing 6.
                        StackPanel.children [
                            Border.create [
                                Border.height Theme.headerHeight
                                Border.margin (Thickness(-10., 0., -10., 0.))
                                Border.padding (Thickness(macLeftInset, 0., rightInset, 0.))
                                Border.background Brushes.Transparent
                                windowDragRegion
                                Border.child (
                                    DockPanel.create [
                                        DockPanel.children [
                                            StackPanel.create [
                                                DockPanel.dock Dock.Right
                                                StackPanel.orientation Orientation.Horizontal
                                                StackPanel.spacing 2.
                                                StackPanel.verticalAlignment VerticalAlignment.Center
                                                StackPanel.children [
                                                    if model.Chrome.CompactRailOpen then
                                                        Button.create [
                                                            Button.classes [ "btn-ghost" ]
                                                            Button.content (Icons.label Icons.back "返回对话")
                                                            Button.onClick (fun _ -> dispatch ToggleRail)
                                                        ] |> iview
                                                ]
                                            ]
                                            TextBlock.create [
                                                TextBlock.text "Janus"
                                                TextBlock.foreground p.Text
                                                TextBlock.fontFamily Theme.display
                                                TextBlock.fontSize Theme.typeScaleTitle.Size
                                                TextBlock.fontWeight FontWeight.SemiBold
                                                TextBlock.verticalAlignment VerticalAlignment.Center
                                            ]
                                        ]
                                    ]
                                )
                            ]
                            Border.create [
                                Border.background p.SurfaceHover
                                Border.borderBrush p.BorderSubtle
                                Border.borderThickness (Thickness 1.)
                                Border.cornerRadius Theme.RadiusMd
                                Border.height 34.
                                Border.child (
                                    Grid.create [
                                        Grid.columnDefinitions "*,1,Auto"
                                        Grid.children [
                                            Button.create [
                                                Grid.column 0
                                                Button.classes [ "btn-subtle" ]
                                                Button.height 32.
                                                Button.cornerRadius (CornerRadius(Theme.RadiusMd, 0., 0., Theme.RadiusMd))
                                                Button.horizontalAlignment HorizontalAlignment.Stretch
                                                Button.horizontalContentAlignment HorizontalAlignment.Left
                                                Button.padding (Thickness(10., 0.))
                                                Button.fontSize Theme.typeScaleControl.Size
                                                Button.fontWeight FontWeight.Medium
                                                Design.Controls.automationName<Button> "新对话"
                                                Control.tip ("新建对话 (Ctrl+N) · 当前默认 " + SessionRail.modeLabel model.Preferences.Mode)
                                                Button.content (Icons.label Icons.plus "新对话")
                                                Button.onClick (fun _ -> dispatch NewSession)
                                            ]
                                            Border.create [
                                                Grid.column 1
                                                Border.background p.BorderSubtle
                                                Border.margin (Thickness(0., 6.))
                                            ]
                                            Button.create [
                                                Grid.column 2
                                                Button.classes [ "btn-subtle" ]
                                                Button.height 32.
                                                Button.width 28.
                                                Button.cornerRadius (CornerRadius(0., Theme.RadiusMd, Theme.RadiusMd, 0.))
                                                Button.padding (Thickness(0.))
                                                Design.Controls.automationName<Button> "选择默认模式"
                                                Control.tip (Chrome.modeShell + " · " + SessionRail.modeLabel model.Preferences.Mode)
                                                Button.content (Icons.viewSized 12. Icons.chevronDown)
                                                Button.flyout railModeFlyout
                                            ]
                                        ]
                                    ]
                                )
                            ]
                            StackPanel.create [
                                StackPanel.spacing 2.
                                StackPanel.margin (Thickness(0., 2., 0., 2.))
                                StackPanel.children [
                                    quickNavRow Icons.groupsGlyph "Customizations" "管理 Rules、Skills、Memory、MCP、Hooks 与 Plugins" (if hasCustomizationAlert then Some (p.Warning :> IBrush) else None) SettingsContract.Customizations
                                    quickNavRow Icons.modeGlyph "提供商" "配置模型提供商、凭据与额度" (if hasProviderAlert then Some (p.Accent :> IBrush) else None) SettingsContract.Providers
                                    quickNavRow Icons.clockGlyph "运行监控与帮助" "查看任务、诊断和离线 Wiki" None SettingsContract.Monitor
                                ]
                            ]
                            Border.create [
                                Border.height 1.
                                Border.background p.BorderHairline
                                Border.margin (Thickness(2., 2.))
                            ]
                            DockPanel.create [
                                DockPanel.children [
                                    StackPanel.create [
                                        DockPanel.dock Dock.Right
                                        StackPanel.orientation Orientation.Horizontal
                                        StackPanel.spacing 2.
                                        StackPanel.children [
                                            Button.create [
                                                Button.classes [ if model.RailUi.SearchOpen then "icon-toggle-active" else "icon-toggle" ]
                                                Button.content (Icons.viewSized 15. Icons.search)
                                                Button.padding (Thickness(6., 4.))
                                                Design.Controls.automationName<Button> "搜索对话"
                                                Control.tip "搜索工作区和对话 (Ctrl+Shift+F)"
                                                Button.onClick (fun _ -> dispatch ToggleSearch)
                                            ]
                                            Button.create [
                                                Button.classes [ "btn-icon" ]
                                                Button.padding (Thickness(6., 4.))
                                                Design.Controls.automationName<Button> "对话视图选项"
                                                Control.tip "排序、筛选与视图选项"
                                                Button.flyout railOptionsFlyout
                                                Button.content (
                                                    StackPanel.create [
                                                        StackPanel.orientation Orientation.Horizontal
                                                        StackPanel.spacing 3.
                                                        StackPanel.children [
                                                            Icons.viewSized 15. Icons.settings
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
                                            iconButton "添加工作区" [
                                                Button.content (Icons.viewSized 15. Icons.folderPlus)
                                                Button.padding (Thickness(6., 4.))
                                                Control.tip "添加工作区"
                                                Button.onClick (fun _ -> dispatch (RunCommand "add-workspace"))
                                            ]
                                        ]
                                    ]
                                    TextBlock.create [
                                        TextBlock.text "工作区"
                                        TextBlock.margin (Thickness(8., 0., 0., 0.))
                                        TextBlock.fontSize Theme.typeScaleCaption.Size
                                        TextBlock.foreground p.TextSecondary
                                        TextBlock.verticalAlignment VerticalAlignment.Center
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
                        Border.borderBrush p.BorderHairline
                        Border.borderThickness (Thickness(0., 1., 0., 0.))
                        Border.padding (Thickness(0., 6., 0., 0.))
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
                                            Button.content (Icons.viewSized 15. glyph)
                                            Button.padding 6.
                                            Control.tip label
                                            Design.Controls.automationName<Button> label
                                            Button.onClick ((fun _ -> dispatch action), SubPatchOptions.OnChangeOf action)
                                        ] |> iview
                                    Button.create [
                                        Button.classes [ "btn-ghost" ]
                                        Button.horizontalContentAlignment HorizontalAlignment.Left
                                        Button.content (Icons.label Icons.settings "设置")
                                        Design.Controls.automationName<Button> "设置"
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
                                StackPanel.margin (Thickness(0., 4., 0., 0.))
                                StackPanel.children (railRows model p dispatch hostState)
                            ]
                        )
                    ]
                ]
            ]
        )
    ]
