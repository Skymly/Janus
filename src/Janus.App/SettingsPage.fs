module Janus.App.SettingsPage

open Avalonia
open Avalonia.Automation
open Avalonia.Controls
open Avalonia.Controls.Primitives
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Layout
open Avalonia.Media

type Section = General | Sidebar | Providers | Shortcuts

type Action =
    | SelectSection of Section
    | Close
    | SetTheme of Theme.Mode
    | SetDefaultMode of string
    | SetEnterToSend of bool
    | SetWorkspaceGrouping of bool
    | SetSortOrder of ThreadRail.SortOrder
    | ToggleCompactRail
    | ToggleRecentSection
    | ToggleForks
    | SetVisibleProperties of Set<ThreadRail.RowProperty>
    | ToggleArchivedView
    | ResetRailView
    | OpenProviderSetup
    | RefreshModels

type State =
    { Section: Section
      Theme: Theme.Mode
      DefaultMode: string
      EnterToSend: bool
      Rail: RailState.Persisted
      ShowArchived: bool
      ModelCount: int
      Status: string }

let private iview (view: IView) = view

let private title section =
    match section with
    | General -> "常规"
    | Sidebar -> "侧栏"
    | Providers -> "模型与提供商"
    | Shortcuts -> "快捷键"

let private description section =
    match section with
    | General -> "让 Janus 按你的习惯工作。更改立即生效，并保存在本机。"
    | Sidebar -> "调整对话列表的排列和显示内容。"
    | Providers -> "管理本机模型连接；密钥不保存在界面设置中。"
    | Shortcuts -> "当前可用的键盘操作。快捷键暂不支持自定义。"

let private settingRow (p: Theme.Palette) label help (control: IView) =
    Border.create [
        Border.borderBrush p.Line
        Border.borderThickness (Thickness(0., 0., 0., 1.))
        Border.padding (Thickness(0., 13., 0., 13.))
        Border.child (
            Grid.create [
                Grid.columnDefinitions "*,Auto"
                Grid.children [
                    StackPanel.create [
                        Grid.column 0
                        StackPanel.spacing 4.
                        StackPanel.margin (Thickness(0., 0., 22., 0.))
                        StackPanel.children [
                            TextBlock.create [
                                TextBlock.text label
                                TextBlock.foreground p.Text
                                TextBlock.fontSize 13.
                                TextBlock.fontWeight FontWeight.Medium
                            ]
                            if help <> "" then
                                TextBlock.create [
                                    TextBlock.text help
                                    TextBlock.foreground p.Muted
                                    TextBlock.fontSize 11.5
                                    TextBlock.textWrapping TextWrapping.Wrap
                                ]
                        ]
                    ]
                    Border.create [
                        Grid.column 1
                        Border.verticalAlignment VerticalAlignment.Center
                        Border.child control
                    ]
                ]
            ])
    ] |> iview

let private switch (p: Theme.Palette) label isOn enabled onClick =
    Button.create [
        Button.width 46.
        Button.height 25.
        Button.padding (Thickness 3.)
        Button.background (if isOn then (p.Accent :> IBrush) else (p.SurfaceAlt :> IBrush))
        Button.borderBrush (if isOn then (p.Accent :> IBrush) else (p.LineStrong :> IBrush))
        Button.borderThickness (Thickness 1.)
        Button.cornerRadius 13.
        Button.horizontalContentAlignment (if isOn then HorizontalAlignment.Right else HorizontalAlignment.Left)
        Button.isEnabled enabled
        Button.content (
            Border.create [
                Border.width 17.
                Border.height 17.
                Border.cornerRadius 9.
                Border.background (if isOn then (Brushes.White :> IBrush) else (p.Text :> IBrush))
            ])
        Avalonia.FuncUI.Builder.AttrBuilder<Button>.CreateProperty(
            AutomationProperties.NameProperty, label + (if isOn then "，已开启" else "，已关闭"), ValueNone)
        Button.onClick ((fun _ -> onClick ()), SubPatchOptions.OnChangeOf isOn)
    ] |> iview

let private picker (p: Theme.Palette) label selected options dispatch =
    Button.create [
        Button.classes [ "subtle" ]
        Button.minWidth 112.
        Button.horizontalContentAlignment HorizontalAlignment.Right
        Button.content (selected + "  ▾")
        Button.fontSize 12.
        Button.padding (Thickness(10., 5.))
        Avalonia.FuncUI.Builder.AttrBuilder<Button>.CreateProperty(
            AutomationProperties.NameProperty, label + "：" + selected, ValueNone)
        Button.flyout (
            MenuFlyout.create [
                MenuFlyout.viewItems [
                    for text, active, action in options do
                        MenuItem.create [
                            MenuItem.header ((if active then "✓  " else "    ") + text)
                            MenuItem.isEnabled (not active)
                            MenuItem.onClick ((fun _ -> dispatch action), SubPatchOptions.OnChangeOf action)
                        ] |> iview
                ]
            ])
    ] |> iview

let private group (p: Theme.Palette) heading detail rows =
    StackPanel.create [
        StackPanel.spacing 6.
        StackPanel.margin (Thickness(0., 0., 0., 23.))
        StackPanel.children (
            [ TextBlock.create [
                  TextBlock.text heading
                  TextBlock.foreground p.TextSecondary
                  TextBlock.fontSize 12.
                  TextBlock.fontWeight FontWeight.SemiBold
              ] |> iview
              TextBlock.create [
                  TextBlock.text detail
                  TextBlock.foreground p.Muted
                  TextBlock.fontSize 11.5
                  TextBlock.textWrapping TextWrapping.Wrap
                  TextBlock.margin (Thickness(0., 0., 0., 4.))
              ] |> iview ]
            @ rows)
    ] |> iview

let private general (state: State) p dispatch =
    [ group p "外观" "选择整个桌面界面的配色。" [
          settingRow p "主题" "立即切换 Janus 的颜色。" (
              picker p "主题" (if state.Theme = Theme.Dark then "深色" else "浅色")
                  [ "深色", state.Theme = Theme.Dark, SetTheme Theme.Dark
                    "浅色", state.Theme = Theme.Light, SetTheme Theme.Light ] dispatch)
      ]
      group p "新对话" "这些选项仅影响之后新建的对话；已有对话保持原样。" [
          settingRow p "默认模式" "新对话使用的初始模式，也可在侧栏切换；更改会保留到下次启动。" (
              picker p "默认模式" (ThreadRail.modeLabel state.DefaultMode)
                  [ for mode in ThreadRail.modes ->
                      mode.Label, state.DefaultMode = mode.Id, SetDefaultMode mode.Id ] dispatch)
      ]
      group p "输入方式" "只改变本机输入框的键盘行为。" [
          settingRow p "按 Enter 发送"
              (if state.EnterToSend then "Shift+Enter 换行；对话运行时 Ctrl+Enter 排队下一条。"
               else "Enter 换行，Ctrl+Enter 发送或追加；运行时 Ctrl+Shift+Enter 排队。")
              (switch p "按 Enter 发送" state.EnterToSend true (fun () -> dispatch (SetEnterToSend (not state.EnterToSend))))
      ] ]

let private sidebar (state: State) p dispatch =
    let rail = state.Rail
    [ group p "排列" "选择对话在侧栏中的组织方式。" [
          settingRow p "排序" "决定工作区内对话的显示顺序。" (
              picker p "排序" (ThreadRail.sortOrderLabel rail.SortOrder)
                  [ for order in [ ThreadRail.UpdatedDesc; ThreadRail.CreatedDesc; ThreadRail.TitleAsc ] ->
                      ThreadRail.sortOrderLabel order, rail.SortOrder = order, SetSortOrder order ] dispatch)
          settingRow p "按工作区分组" "将对话按工作区归类。" (
              switch p "按工作区分组" rail.GroupByWorkspace true (fun () -> dispatch (SetWorkspaceGrouping (not rail.GroupByWorkspace))))
          settingRow p "紧凑视图" "在侧栏中展示更多对话。" (
              switch p "紧凑视图" rail.CompactView true (fun () -> dispatch ToggleCompactRail))
      ]
      group p "显示" "下列选项会保存到本机，下次启动仍会保留。" [
          settingRow p "显示最近对话" "在按工作区分组时，展示折叠工作区里的最近对话。" (
              switch p "显示最近对话" rail.ShowRecentSection rail.GroupByWorkspace (fun () -> dispatch ToggleRecentSection))
          settingRow p "显示分支对话" "在列表中显示从其他对话派生的对话。" (
              switch p "显示分支对话" rail.ShowForks true (fun () -> dispatch ToggleForks))
      ]
      group p "对话属性" "控制对话行里显示的辅助信息。" [
          for prop, _, label in ThreadRail.properties do
              settingRow p label "" (
                  switch p label (rail.VisibleProperties.Contains prop) true (fun () ->
                      let next =
                          if rail.VisibleProperties.Contains prop then Set.remove prop rail.VisibleProperties
                          else Set.add prop rail.VisibleProperties
                      dispatch (SetVisibleProperties next)))
      ]
      group p "当前窗口" "以下选项只影响正在使用的窗口。" [
          settingRow p "查看已归档对话" "打开后，侧栏改为显示已归档对话。" (
              switch p "查看已归档对话" state.ShowArchived true (fun () -> dispatch ToggleArchivedView))
      ]
      Button.create [
          Button.classes [ "subtle" ]
          Button.content "恢复默认列表设置"
          Button.fontSize 12.
          Control.tip "保留已添加和置顶的工作区，重置侧栏布局与筛选"
          Button.onClick (fun _ -> dispatch ResetRailView)
      ] |> iview ]

let private providers (state: State) p dispatch =
    [ group p "模型来源" "模型目录来自当前连接的 Host，凭证仅在本机配置。" [
          settingRow p "已发现的模型" "在对话顶部的模型选择器中切换模型。" (
              TextBlock.create [
                  TextBlock.text (string state.ModelCount)
                  TextBlock.foreground p.TextSecondary
                  TextBlock.fontSize 13.
              ] |> iview)
          settingRow p "模型列表" "重新向 Host 查询可用模型。" (
              Button.create [
                  Button.classes [ "subtle" ]
                  Button.content "刷新"
                  Button.fontSize 12.
                  Button.onClick (fun _ -> dispatch RefreshModels)
              ] |> iview)
      ]
      Border.create [
          Border.background p.Surface
          Border.borderBrush p.Line
          Border.borderThickness (Thickness 1.)
          Border.cornerRadius 10.
          Border.padding (Thickness 18.)
          Border.child (
              StackPanel.create [
                  StackPanel.spacing 10.
                  StackPanel.children [
                      TextBlock.create [
                          TextBlock.text "连接模型提供商"
                          TextBlock.fontSize 14.
                          TextBlock.fontWeight FontWeight.SemiBold
                          TextBlock.foreground p.Text
                      ]
                      TextBlock.create [
                          TextBlock.text "验证和保存 OpenAI、DeepSeek 或 OpenCode Go 的密钥。保存密钥不会改变已有对话的模型。"
                          TextBlock.fontSize 12.
                          TextBlock.foreground p.Muted
                          TextBlock.textWrapping TextWrapping.Wrap
                      ]
                      Button.create [
                          Button.classes [ "evergreen" ]
                          Button.content "管理提供商…"
                          Button.horizontalAlignment HorizontalAlignment.Left
                          Button.onClick (fun _ -> dispatch OpenProviderSetup)
                      ]
                  ]
              ])
      ] |> iview ]

let private shortcuts (state: State) p =
    let send = if state.EnterToSend then "Enter" else "Ctrl+Enter"
    let newline = if state.EnterToSend then "Shift+Enter" else "Enter"
    let queue = if state.EnterToSend then "Ctrl+Enter" else "Ctrl+Shift+Enter"
    let entries =
        [ "打开设置", "Ctrl+,"
          "命令面板", "Ctrl+K / Ctrl+Shift+P"
          "新对话", "Ctrl+N"
          "搜索对话", "Ctrl+Shift+F"
          "切换侧栏", "Ctrl+B"
          "切换工作区", "Ctrl+Alt+B"
          "切换控制台", "Ctrl+J"
          "下一个 / 上一个对话", "Ctrl+Tab / Ctrl+Shift+Tab"
          "重命名对话", "Ctrl+Alt+R"
          "切换工作模式（在输入框中）", "Shift+Tab"
          "发送或追加", send
          "输入换行", newline
          "排队下一条（运行时）", queue ]
    [ group p "键盘操作" "输入框的快捷键会随“按 Enter 发送”选项更新。" [
          for label, keys in entries do
              settingRow p label "" (
                  Border.create [
                      Border.background p.SurfaceAlt
                      Border.borderBrush p.Line
                      Border.borderThickness (Thickness 1.)
                      Border.cornerRadius 5.
                      Border.padding (Thickness(8., 4.))
                      Border.child (
                          TextBlock.create [
                              TextBlock.text keys
                              TextBlock.foreground p.TextSecondary
                              TextBlock.fontFamily Theme.mono
                              TextBlock.fontSize 11.
                          ])
                  ] |> iview)
      ] ]

let view (state: State) (p: Theme.Palette) dispatch : IView =
    let sections = [ General, "常规", "◈"; Sidebar, "侧栏", "▤"; Providers, "模型", "◇"; Shortcuts, "快捷键", "⌘" ]
    let content =
        match state.Section with
        | General -> general state p dispatch
        | Sidebar -> sidebar state p dispatch
        | Providers -> providers state p dispatch
        | Shortcuts -> shortcuts state p

    Grid.create [
        Grid.columnDefinitions "206,*"
        Grid.children [
            Border.create [
                Grid.column 0
                Border.background p.Surface
                Border.borderBrush p.Line
                Border.borderThickness (Thickness(0., 0., 1., 0.))
                Border.child (
                    DockPanel.create [
                        DockPanel.margin (Thickness(12., 18., 12., 14.))
                        DockPanel.children [
                            Button.create [
                                DockPanel.dock Dock.Bottom
                                Button.classes [ "subtle" ]
                                Button.horizontalAlignment HorizontalAlignment.Stretch
                                Button.horizontalContentAlignment HorizontalAlignment.Left
                                Button.content "←  返回对话"
                                Button.margin (Thickness(0., 10., 0., 0.))
                                Button.onClick (fun _ -> dispatch Close)
                            ]
                            StackPanel.create [
                                DockPanel.dock Dock.Top
                                StackPanel.spacing 4.
                                StackPanel.margin (Thickness(8., 2., 0., 24.))
                                StackPanel.children [
                                    TextBlock.create [
                                        TextBlock.text "JANUS  /  PREFERENCES"
                                        TextBlock.fontSize 9.5
                                        TextBlock.fontWeight FontWeight.SemiBold
                                        TextBlock.foreground p.Accent
                                    ]
                                    TextBlock.create [
                                        TextBlock.text "设置"
                                        TextBlock.fontFamily Theme.display
                                        TextBlock.fontWeight FontWeight.SemiBold
                                        TextBlock.fontSize 22.
                                        TextBlock.foreground p.Text
                                    ]
                                ]
                            ]
                            ScrollViewer.create [
                                ScrollViewer.horizontalScrollBarVisibility ScrollBarVisibility.Disabled
                                ScrollViewer.content (
                                    StackPanel.create [
                                        StackPanel.spacing 4.
                                        StackPanel.children [
                                            for section, label, glyph in sections do
                                                let active = state.Section = section
                                                Button.create [
                                                    Button.classes [ if active then "railRowSelected" else "railRow" ]
                                                    Button.horizontalAlignment HorizontalAlignment.Stretch
                                                    Button.horizontalContentAlignment HorizontalAlignment.Left
                                                    Button.padding (Thickness(10., 9.))
                                                    Button.background (if active then (p.Selected :> IBrush) else (Brushes.Transparent :> IBrush))
                                                    Button.content (glyph + "    " + label)
                                                    Button.onClick ((fun _ -> dispatch (SelectSection section)),
                                                        SubPatchOptions.OnChangeOf section)
                                                ] |> iview
                                        ]
                                    ])
                            ]
                        ]
                    ])
            ]
            Border.create [
                Grid.column 1
                Border.background p.Background
                Border.child (
                    DockPanel.create [
                        DockPanel.children [
                            Border.create [
                                DockPanel.dock Dock.Top
                                Border.borderBrush p.Line
                                Border.borderThickness (Thickness(0., 0., 0., 1.))
                                Border.padding (Thickness(28., 13.))
                                Border.child (
                                    DockPanel.create [
                                        DockPanel.children [
                                            Button.create [
                                                DockPanel.dock Dock.Right
                                                Button.classes [ "subtle" ]
                                                Button.content "返回对话  ×"
                                                Button.fontSize 11.5
                                                Button.padding (Thickness(8., 4.))
                                                Button.onClick (fun _ -> dispatch Close)
                                            ]
                                            TextBlock.create [
                                                TextBlock.text ("设置  /  " + title state.Section)
                                                TextBlock.foreground p.Muted
                                                TextBlock.fontSize 11.5
                                                TextBlock.verticalAlignment VerticalAlignment.Center
                                            ]
                                        ]
                                    ])
                            ]
                            ScrollViewer.create [
                                ScrollViewer.horizontalScrollBarVisibility ScrollBarVisibility.Disabled
                                ScrollViewer.verticalScrollBarVisibility ScrollBarVisibility.Auto
                                ScrollViewer.content (
                                    StackPanel.create [
                                        StackPanel.horizontalAlignment HorizontalAlignment.Stretch
                                        StackPanel.maxWidth 800.
                                        StackPanel.margin (Thickness(34., 32., 34., 40.))
                                        StackPanel.spacing 8.
                                        StackPanel.children (
                                            [ TextBlock.create [
                                                  TextBlock.text (title state.Section)
                                                  TextBlock.foreground p.Text
                                                  TextBlock.fontFamily Theme.display
                                                  TextBlock.fontSize 25.
                                                  TextBlock.fontWeight FontWeight.SemiBold
                                              ] |> iview
                                              TextBlock.create [
                                                  TextBlock.text (description state.Section)
                                                  TextBlock.foreground p.Muted
                                                  TextBlock.fontSize 12.
                                                  TextBlock.textWrapping TextWrapping.Wrap
                                                  TextBlock.margin (Thickness(0., 0., 0., 24.))
                                              ] |> iview ]
                                            @ (if state.Status.StartsWith("设置已应用") then
                                                   [ Border.create [
                                                         Border.background p.DangerSoft
                                                         Border.cornerRadius 6.
                                                         Border.padding (Thickness(10., 8.))
                                                         Border.child (
                                                             TextBlock.create [
                                                                 TextBlock.text state.Status
                                                                 TextBlock.foreground p.Danger
                                                                 TextBlock.fontSize 12.
                                                                 TextBlock.textWrapping TextWrapping.Wrap
                                                             ])
                                                     ] |> iview ]
                                               else [])
                                            @ content)
                                    ])
                            ]
                        ]
                    ])
            ]
        ]
    ] |> iview
