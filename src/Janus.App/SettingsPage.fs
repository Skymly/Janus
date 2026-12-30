module Janus.App.SettingsPage

open Avalonia
open Avalonia.Automation
open Avalonia.Controls
open Avalonia.Controls.Primitives
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Layout
open Avalonia.Media
open Janus.Runtime
open Janus.Host
open Janus.App.Design.Controls
open Janus.App.SettingsContract

type State =
    { Section: Section
      Support: Support.State
      Directory: Janus.Ahp.HostState
      HostBuild: Janus.Ahp.JanusBuild option
      Theme: Theme.Mode
      DefaultMode: string
      EnterToSend: bool
      Rail: RailState.Persisted
      ShowArchived: bool
      ModelIds: string list
      Descriptors: ModelDescriptor list
      Routes: ModelRoutes option
      ModelError: string option
      Customizations: McpDiscoveryResult option
      Plugins: PluginDiscovery option
      PluginsError: string option
      Knowledge: KnowledgeDiscovery option
      KnowledgeError: string option
      CustomizationsError: string option
      CustomizationReview: CustomizationReview option }


let private title section =
    match section with
    | General -> "常规"
    | Sidebar -> "侧栏"
    | Models -> "模型"
    | Providers -> "提供商"
    | Customizations -> "Customizations"
    | Shortcuts -> "快捷键"
    | Monitor -> "运行监控与帮助"

let private settingRow (p: Theme.Palette) label help (control: IView) =
    Border.create [
        Border.borderBrush p.BorderHairline
        Border.borderThickness (Thickness(0., 1., 0., 0.))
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

let private keyedSwitch label isOn enabled key onClick =
    Button.create [
        Button.width 42.
        Button.height 24.
        Button.padding (Thickness 3.)
        Button.classes [ if isOn then "switch-on" else "switch-off" ]
        Button.cornerRadius Theme.RadiusFull
        Button.horizontalContentAlignment (if isOn then HorizontalAlignment.Right else HorizontalAlignment.Left)
        Button.isEnabled enabled
        Button.content (
            Border.create [
                Border.classes [ "switch-thumb" ]
                Border.width 16.
                Border.height 16.
                Border.cornerRadius Theme.RadiusFull
            ])
        Design.Controls.automationName<Button> (label + (if isOn then "，已开启" else "，已关闭"))
        Button.onClick ((fun _ -> onClick ()), SubPatchOptions.OnChangeOf (isOn, key))
    ] |> iview

let private switch label isOn enabled onClick = keyedSwitch label isOn enabled () onClick

let private picker (p: Theme.Palette) label selected options dispatch =
    Button.create [
        Button.classes [ "btn-subtle" ]
        Button.minWidth 112.
        Button.horizontalContentAlignment HorizontalAlignment.Right
        Button.maxWidth 320.
        Button.content (
            Icons.trailing Icons.chevronDown selected)
        Button.fontSize 12.
        Button.padding (Thickness(10., 5.))
        Design.Controls.automationName<Button> (label + "：" + selected)
        Button.flyout (
            MenuFlyout.create [
                MenuFlyout.viewItems [
                    for text, active, action in options do
                        MenuItem.create [
                            MenuItem.header (text: string)
                            MenuItem.toggleType MenuItemToggleType.Radio
                            MenuItem.isChecked active
                            MenuItem.isEnabled (not active)
                            MenuItem.onClick ((fun _ -> dispatch action), SubPatchOptions.OnChangeOf action)
                        ] |> iview
                ]
            ])
    ] |> iview

let private group (p: Theme.Palette) heading detail rows =
    Border.create [
        Border.background p.Card
        Border.borderBrush p.BorderHairline
        Border.borderThickness 1.
        Border.cornerRadius Theme.cardRadius
        Border.padding (Thickness(18., 14., 18., 6.))
        Border.margin (Thickness(0., 0., 0., 12.))
        Border.child (
            StackPanel.create [
                StackPanel.spacing 6.
                StackPanel.children (
                    [ TextBlock.create [
                          TextBlock.text heading
                          TextBlock.foreground p.TextSecondary
                          TextBlock.fontSize 12.
                          TextBlock.fontWeight FontWeight.SemiBold
                      ]
                      TextBlock.create [
                          TextBlock.text detail
                          TextBlock.foreground p.Muted
                          TextBlock.fontSize 11.5
                          TextBlock.textWrapping TextWrapping.Wrap
                          TextBlock.margin (Thickness(0., 0., 0., 4.))
                      ] ]
                    @ rows)
            ]
        )
    ] |> iview

let private about hostBuild (p: Theme.Palette) dispatch =
    let client = JanusBuildInfo.Current
    let diagnostics =
        "当前客户端：" + BuildDisplay.details client + "\n已连接 Host："
        + (hostBuild |> Option.map BuildDisplay.details |> Option.defaultValue "未知")
    let buildRow label action (build: Janus.Ahp.JanusBuild) =
        settingRow p label (BuildDisplay.summary build) (
            if System.String.IsNullOrWhiteSpace build.Commit then
                TextBlock.create [ TextBlock.text "无提交号"; TextBlock.foreground p.Muted ] |> iview
            else
                subtleButton action [
                    Button.content build.Commit[..8]
                    Button.fontFamily Theme.mono
                    Button.fontSize Theme.typeScaleCaption.Size
                    Control.tip (build.Commit + "\n" + action)
                    Button.onClick ((fun _ -> dispatch (CopyBuildText build.Commit)), SubPatchOptions.OnChangeOf build.Commit)
                ] |> iview)
    group p "关于 Janus" "Host 负责执行任务。点击短提交号可复制完整提交号。" [
        buildRow "当前客户端" "复制客户端完整提交号" client
        match hostBuild with
        | Some host ->
            buildRow "已连接 Host" "复制 Host 完整提交号" host
            if BuildDisplay.differs client host then
                TextBlock.create [
                    TextBlock.text "客户端与 Host 的构建不同。新一轮对话将使用上方的 Host 构建。"
                    TextBlock.foreground p.Warning
                    TextBlock.fontSize Theme.typeScaleCaption.Size
                    TextBlock.textWrapping TextWrapping.Wrap
                ] |> iview
        | None ->
            settingRow p "已连接 Host" "此 Host 未提供构建信息。" (
                TextBlock.create [ TextBlock.text "未知"; TextBlock.foreground p.Muted ] |> iview)
        subtleButton "复制诊断信息" [
            Button.content "复制诊断信息"
            Button.horizontalAlignment HorizontalAlignment.Right
            Button.margin (Thickness(0., 4., 0., 9.))
            Button.onClick ((fun _ -> dispatch (CopyBuildText diagnostics)), SubPatchOptions.OnChangeOf diagnostics)
        ] |> iview
    ]

let private general (state: State) p dispatch =
    [ group p "外观" "选择整个桌面界面的配色。" [
          settingRow p "主题" "立即切换 Janus 的颜色。" (
              picker p "主题" (if state.Theme = Theme.Dark then "深色" else "浅色")
                  [ "深色", state.Theme = Theme.Dark, SetTheme Theme.Dark
                    "浅色", state.Theme = Theme.Light, SetTheme Theme.Light ] dispatch)
      ]
      group p "新对话" "这些选项仅影响之后新建的对话；已有对话保持原样。" [
          settingRow p "默认模式" "新对话使用的初始模式，也可在侧栏切换；更改会保留到下次启动。" (
              picker p "默认模式" (SessionRail.modeLabel state.DefaultMode)
                  [ for mode in SessionRail.modes ->
                      mode.Label, state.DefaultMode = mode.Id, SetDefaultMode mode.Id ] dispatch)
      ]
      group p "输入方式" "只改变本机输入框的键盘行为。" [
          settingRow p "按 Enter 发送"
              (if state.EnterToSend then "Shift+Enter 换行；对话运行时 Ctrl+Enter 排队下一条。"
               else "Enter 换行，Ctrl+Enter 发送或追加；运行时 Ctrl+Shift+Enter 排队。")
              (switch "按 Enter 发送" state.EnterToSend true (fun () -> dispatch (SetEnterToSend (not state.EnterToSend))))
      ]
      about state.HostBuild p dispatch ]

let private sidebar (state: State) p dispatch =
    let rail = state.Rail
    [ group p "排列" "选择对话在侧栏中的组织方式。" [
          settingRow p "排序" "决定工作区内对话的显示顺序。" (
              picker p "排序" (SessionRail.sortOrderLabel rail.SortOrder)
                  [ for order in [ SessionRail.UpdatedDesc; SessionRail.CreatedDesc; SessionRail.TitleAsc ] ->
                      SessionRail.sortOrderLabel order, rail.SortOrder = order, SetSortOrder order ] dispatch)
          settingRow p "按工作区分组" "将对话按工作区归类。" (
              switch "按工作区分组" rail.GroupByWorkspace true (fun () -> dispatch (SetWorkspaceGrouping (not rail.GroupByWorkspace))))
          settingRow p "紧凑视图" "在侧栏中展示更多对话。" (
              switch "紧凑视图" rail.CompactView true (fun () -> dispatch ToggleCompactRail))
      ]
      group p "显示" "下列选项会保存到本机，下次启动仍会保留。" [
          settingRow p "显示最近对话" "在按工作区分组时，展示折叠工作区里的最近对话。" (
              switch "显示最近对话" rail.ShowRecentSection rail.GroupByWorkspace (fun () -> dispatch ToggleRecentSection))
          settingRow p "显示 Fork 对话" "在列表中显示从其他对话派生的对话。" (
              switch "显示 Fork 对话" rail.ShowForks true (fun () -> dispatch ToggleForks))
      ]
      group p "对话属性" "控制对话行里显示的辅助信息。" [
          for prop, _, label in SessionRail.properties do
              settingRow p label "" (
                  keyedSwitch label (rail.VisibleProperties.Contains prop) true rail.VisibleProperties (fun () ->
                      let next =
                          if rail.VisibleProperties.Contains prop then Set.remove prop rail.VisibleProperties
                          else Set.add prop rail.VisibleProperties
                      dispatch (SetVisibleProperties next)))
      ]
      group p "当前窗口" "以下选项只影响正在使用的窗口。" [
          settingRow p "查看已归档对话" "打开后，侧栏改为显示已归档对话。" (
              switch "查看已归档对话" state.ShowArchived true (fun () -> dispatch ToggleArchivedView))
      ]
      Button.create [
          Button.classes [ "btn-subtle" ]
          Button.content "恢复默认列表设置"
          Button.fontSize 12.
          Control.tip "保留已添加和置顶的工作区，重置侧栏布局与筛选"
          Button.onClick (fun _ -> dispatch ResetRailView)
      ] |> iview ]

let private models (state: State) p dispatch =
    let descriptors = state.Descriptors |> List.map (fun d -> d.Id, d) |> Map.ofList
    let visionModels =
        state.ModelIds |> List.filter (fun id ->
            id.Contains('/') && (Map.tryFind id descriptors |> Option.exists (fun d -> d.Capabilities.ImageInput)))
    let routeRow role label help inherited selected =
        let choices = if role = "vision" then visionModels else state.ModelIds
        let value = Option.ofObj selected
        let current =
            match value with
            | Some id when role = "vision" && id = ModelRoutes.VisionOff -> "关闭"
            | Some id when not (List.contains id choices) -> id + "（不可用）"
            | Some id -> id
            | None -> inherited
        settingRow p label help (
            picker p label current
                [ yield inherited, value.IsNone, SetModelRoute(role, None)
                  if role = "vision" then
                      yield "关闭", value = Some ModelRoutes.VisionOff, SetModelRoute(role, Some ModelRoutes.VisionOff)
                  for id in choices -> id, value = Some id, SetModelRoute(role, Some id) ] dispatch)
    let visionHelp =
        "默认跟随本轮支持图像的模型，单独发起检查，不附带对话历史。每张图均需确认。"
        + (if visionModels.IsEmpty then "要指定其他模型，请先在「提供商」中启用其图像输入。" else "")
    [ match state.ModelError with
      | Some error ->
          TextBlock.create [
              TextBlock.text error
              TextBlock.foreground p.Danger
              TextBlock.textWrapping TextWrapping.Wrap
          ] |> iview
      | None -> ()
      settingRow p $"可用模型（{state.ModelIds.Length}）" "" (
          Button.create [
              Button.classes [ "btn-subtle" ]
              Button.content "刷新"
              Button.onClick (fun _ -> dispatch RefreshModels)
          ] |> iview)
      if state.ModelIds.IsEmpty && state.ModelError.IsNone then
          settingRow p "当前 Host 没有可用模型" "在提供商设置中保存连接和模型后，返回这里刷新。" (
              Button.create [
                  Button.classes [ "btn-subtle" ]
                  Button.content "配置提供商"
                  Button.onClick (fun _ -> dispatch (SelectSection Providers))
              ] |> iview)
      for id in state.ModelIds do
          let descriptor = Map.tryFind id descriptors
          let detail =
              [ match descriptor with
                | Some d when d.DisplayName <> id -> d.DisplayName
                | _ -> ()
                if descriptor |> Option.exists (fun d -> d.IsDefault) then "主模型" ]
              |> String.concat " · "
          Grid.create [
              Grid.columnDefinitions "*,Auto"
              Grid.margin (Thickness(0., 2.))
              Grid.children [
                  TextBlock.create [
                      TextBlock.text id
                      TextBlock.foreground p.Text
                      TextBlock.fontFamily Theme.mono
                      TextBlock.fontSize 12.
                      TextBlock.textWrapping TextWrapping.Wrap
                  ]
                  TextBlock.create [
                      Grid.column 1
                      TextBlock.text detail
                      TextBlock.foreground p.TextSecondary
                      TextBlock.fontSize 12.
                      TextBlock.margin (Thickness(12., 0., 0., 0.))
                  ]
              ]
          ] |> iview
      match state.Routes with
      | Some routes ->
          Border.create [
              Border.margin (Thickness(0., 16., 0., 0.))
              Border.child (group p "按场景选择模型" "选择从下一轮开始生效。" [
                  routeRow "main" "主模型" "输入区选择「默认」的对话从下一轮开始使用此模型。" "Host 默认" routes.Main
                  routeRow "compaction" "上下文压缩" "为较早的对话内容生成摘要。" "跟随主模型" routes.Compaction
                  routeRow "approval" "辅助审批" "在辅助审批模式下评估工具操作。" "跟随主模型" routes.Approval
                  routeRow "vision" "独立视觉检查" visionHelp "跟随当前模型" routes.Vision
              ])
          ] |> iview
      | None -> () ]

let private customizations (state: State) (p: Theme.Palette) dispatch =
    let text (content: string) (color: IBrush) =
        TextBlock.create [ TextBlock.text content; TextBlock.foreground color
                           TextBlock.fontSize 12.; TextBlock.textWrapping TextWrapping.Wrap ] |> iview
    let button (label: string) enabled action =
        Button.create [
            Button.classes [ "btn-subtle" ]
            Button.content label
            Button.isEnabled enabled
            Design.Controls.automationName<Button> (label)
            Button.onClick ((fun _ -> dispatch action), SubPatchOptions.OnChangeOf action)
        ] |> iview
    let sourceLabel = function
        | McpDefinitionSource.Global -> "全局"
        | McpDefinitionSource.Workspace -> "工作区"
        | McpDefinitionSource.Environment -> "环境变量"
        | _ -> "对话绑定"
    let scopeLabel = function KnowledgeScope.Global -> "全局" | _ -> "工作区"
    let reasonLabel (row: McpDefinitionInfo) =
        match row.Reason with
        | McpAvailability.Overridden -> "被更高优先级的同名定义覆盖"
        | McpAvailability.UnsupportedRuntime -> "当前模式不支持 MCP"
        | McpAvailability.ReadOnlyWorkMode -> "Ask / Plan 不提供 MCP 工具"
        | McpAvailability.ModeExcluded -> "不适用于当前模式"
        | McpAvailability.DisabledForSession -> "已在当前对话禁用"
        | McpAvailability.DisabledAtSource -> "已在来源中禁用"
        | McpAvailability.TrustRequired -> "等待信任确认"
        | McpAvailability.Missing -> "定义缺失，请重新绑定"
        | McpAvailability.CredentialMissing -> "缺少凭据，请保存本机凭据或设置引用的环境变量"
        | _ -> "下一轮可用"
    [ match state.CustomizationsError with
      | Some error -> text error p.Danger
      | None -> ()
      match state.Customizations with
      | None -> text "选择一个对话，以查看它的全局、工作区和对话配置。" p.Muted
      | Some discovery ->
          group p "本地配置" "配置由 Host 管理。修改文件后可重载；普通更改和启停从下一轮生效，撤销信任会立即阻止新调用。" [
              WrapPanel.create [
                  WrapPanel.itemSpacing 8.
                  WrapPanel.lineSpacing 6.
                  WrapPanel.children [
                      button "重载 Customizations" true RefreshCustomizations
                      button "打开全局配置目录" true (OpenCustomizationsDirectory false)
                      button "打开工作区配置目录" (discovery.WorkspaceDirectory <> "") (OpenCustomizationsDirectory true)
                  ]
              ] |> iview
              text discovery.GlobalDirectory p.Muted
              text discovery.WorkspaceDirectory p.Muted
          ]
          group p "Plugins" "选择包含 plugin.json 的本地文件夹。安装后可查看包内容并启用。" [
              WrapPanel.create [
                  WrapPanel.itemSpacing 8.
                  WrapPanel.lineSpacing 6.
                  WrapPanel.children [
                      button "安装全局 Plugin" true (PickPluginFolder KnowledgeScope.Global)
                      button "安装工作区 Plugin" (discovery.WorkspaceDirectory <> "") (PickPluginFolder KnowledgeScope.Workspace)
                  ]
              ] |> iview
              match state.PluginsError with
              | Some error -> text error p.Danger
              | None -> ()
              match state.Plugins with
              | None -> ()
              | Some catalog ->
                  if catalog.Plugins.IsEmpty then text "尚未安装 Plugin。" p.Muted
                  for plugin in catalog.Plugins do
                      let title = (Option.ofObj plugin.Name |> Option.defaultValue plugin.Id) + " · " + scopeLabel plugin.Scope
                      let availability =
                          match plugin.Availability with
                          | PluginAvailability.Ready -> "已启用"
                          | PluginAvailability.Overridden -> "被同 ID 的工作区 Plugin 覆盖"
                          | PluginAvailability.Changed -> "包已更改，等待重新启用"
                          | _ -> "已停用"
                      let help =
                          [ plugin.Location + " · " + plugin.Version + " · " + availability
                            match plugin.Description with
                            | null -> ()
                            | description -> description
                            for memberGroup in plugin.Members |> Seq.groupBy (fun memberInfo -> memberInfo.Kind) do
                                let kind, members = memberGroup
                                string kind + " · " + (members |> Seq.map (fun memberInfo -> memberInfo.Name) |> String.concat ", ") ]
                          |> String.concat "\n"
                      settingRow p title help (
                          keyedSwitch (plugin.Id + " · " + scopeLabel plugin.Scope + " Plugin") plugin.Enabled true (plugin.Scope, plugin.Revision)
                              (fun () -> dispatch (EnablePlugin(plugin, not plugin.Enabled))))
                  for conflict in catalog.Conflicts do
                      text ($"同名 {conflict.Kind} · {conflict.Name}\n" + System.String.Join("\n", conflict.Locations)) p.Warning
                  for diagnostic in catalog.Diagnostics do
                      text (scopeLabel diagnostic.Scope + " · " + diagnostic.Location + "\n" + diagnostic.Message) p.Warning
          ]
          if discovery.ExternalMode then
              text "External 模式会向支持 HTTP 或 SSE 的 ACP Agent 转发当前 Turn 已启用且受信任的 MCP 工具。Skills、Memory、Rules 和 Hooks 由内置 Runtime 使用。" p.TextSecondary
          elif not discovery.WorkModeAllowsMcp then
              text "当前为 Ask / Plan 工作模式，Turn 不会连接或调用 MCP。" p.Warning
          group p "Rules" "全局规则先于工作区规则注入。同一作用域内，Plugin 规则先于直接配置的规则。含 paths 的规则按文件路径加载。" [
              text (if not discovery.RuntimeSupported then "当前模式不注入本地 Rules。"
                    elif discovery.RuleCharacters = 0 then "尚未发现可注入的规则。"
                    else $"当前规则快照：{discovery.RuleCharacters} 个字符。") p.TextSecondary
              if discovery.RulesTruncated then text "规则已超出预算，低优先级内容已截断。" p.Warning
          ]
          if discovery.Definitions.IsEmpty then
              group p "MCP Servers" "在全局 customizations/mcp 或工作区 .janus/mcp 中添加 <name>.json。" [
                  text "尚未发现 MCP 定义。stdio 使用 command 和 args，HTTP / SSE 使用 transport 和 url。" p.Muted
              ]
          for row in discovery.Definitions do
              let isBinding = row.Source = McpDefinitionSource.SessionOverride
              let reviewed = state.CustomizationReview |> Option.filter (fun review -> review.DefinitionId = row.DefinitionId && review.ConfigHash = row.ConfigHash)
              let connection =
                  match row.Connection with
                  | McpConnectionState.Connected -> "已连接"
                  | McpConnectionState.Failed -> "连接失败；下轮可重试"
                  | _ -> "未连接"
              group p (row.Name + " · " + sourceLabel row.Source)
                  (row.Location + "\n" + row.Transport + " · " + reasonLabel row + " · " + connection) [
                  for credential in row.Credentials do
                      let reference =
                          [ if not (isNull credential.Local) then "本机引用：" + credential.Local
                            if not (isNull credential.Env) then "环境变量引用：" + credential.Env
                            if credential.Available then "已就绪" else "未配置"
                            if not discovery.CanStoreCredentials && not (isNull credential.Local) then "当前系统请使用环境变量引用" ]
                          |> String.concat " · "
                      settingRow p credential.Variable reference (
                          StackPanel.create [
                              StackPanel.orientation Orientation.Horizontal
                              StackPanel.spacing 6.
                              StackPanel.children [
                                  if not (isNull credential.Local) then
                                      button ("设置本机凭据 · " + credential.Variable) discovery.CanStoreCredentials (EditMcpCredential(row, credential.Variable))
                                      button ("移除本机凭据 · " + credential.Variable) (discovery.CanStoreCredentials && credential.Stored) (ForgetMcpCredential(row, credential.Variable))
                              ]
                          ] |> iview)
                  if not isBinding then
                      settingRow p "来源启用状态" "适用于该来源的定义；启用不会代替信任确认。" (
                          keyedSwitch (row.Name + " · " + sourceLabel row.Source) row.Enabled true (row.DefinitionId, row.ConfigHash)
                              (fun () -> dispatch (EnableMcp(row, not row.Enabled))))
                      if row.IsPreferred then
                          let label value = match value with McpOverride.Disable -> "禁用" | McpOverride.Enable -> "启用" | _ -> "继承"
                          settingRow p "当前对话" "继承来源设置，或为当前对话覆盖启用状态。" (
                              picker p (row.Name + " · 当前对话") (label row.Override)
                                  [ for value in [ McpOverride.Inherit; McpOverride.Disable; McpOverride.Enable ] ->
                                      label value, row.Override = value, OverrideMcp(row.Name, value) ] dispatch)
                  if row.Trusted || row.CanRevokeTrust then
                      button ("撤销信任 · " + row.Name) true (TrustMcp(row, false))
                  if not row.Trusted && row.Status <> McpDefinitionStatus.Missing then
                      button ("查看启动定义 · " + row.Name) true (ReviewMcp row)
                      match reviewed with
                      | Some review ->
                          TextBox.create [
                              TextBox.classes [ "field-input" ]
                              TextBox.text review.Preview
                              TextBox.isReadOnly true
                              TextBox.acceptsReturn true
                              TextBox.textWrapping TextWrapping.Wrap
                              TextBox.fontFamily Theme.mono
                              TextBox.minHeight 70.
                              TextBox.maxHeight 180.
                              Design.Controls.automationName<TextBox> ("MCP 启动定义")
                          ] |> iview
                          text "确认后允许 Host 在需要时启动或连接此 MCP Server。工具调用仍按当前审批策略处理。" p.Muted
                          button ("信任此定义 · " + row.Name) true (TrustMcp(row, true))
                      | None -> ()
              ]
          if not discovery.Diagnostics.IsEmpty then
              group p "诊断" "单个定义不可用时，其他可用工具仍可使用。" [
                  for diagnostic in discovery.Diagnostics do
                      text (sourceLabel diagnostic.Source + " · " + diagnostic.Location + "\n" + diagnostic.Message) p.Warning
              ]
      match state.KnowledgeError with
      | Some error -> text error p.Danger
      | None -> ()
      match state.Knowledge with
      | None -> ()
      | Some knowledge ->
          group p "Hooks" "在全局 customizations/hooks 或工作区 .janus/hooks 中添加 <name>.json。执行前需确认信任和审批，Ask / Plan 禁用 Hooks。" [
              for hook in knowledge.Hooks.Definitions do
                  let availability =
                      match hook.Availability with
                      | HookAvailability.Overridden -> "被更高优先级的同名定义覆盖"
                      | HookAvailability.UnsupportedRuntime -> "仅内置 Coding / CoWork 可用"
                      | HookAvailability.ReadOnlyWorkMode -> "Ask / Plan 禁用"
                      | HookAvailability.ModeExcluded -> "不适用于当前模式"
                      | HookAvailability.Disabled -> "已禁用"
                      | HookAvailability.TrustRequired -> "等待信任确认"
                      | HookAvailability.WorkspaceMissing -> "需要可用的工作区目录"
                      | HookAvailability.CommandMissing -> "找不到可执行文件"
                      | HookAvailability.CredentialMissing -> "缺少凭据"
                      | _ -> "下一轮可用"
                  let stage = string hook.Stage + (if isNull hook.Tool then "" else " · " + hook.Tool)
                  let label value = match value with HookOverride.Disable -> "禁用" | HookOverride.Enable -> "启用" | _ -> "继承"
                  settingRow p (hook.Name + " · " + scopeLabel hook.Scope) (hook.Location + "\n" + stage + " · " + availability) (
                      if hook.Availability = HookAvailability.Overridden then text "" p.Muted
                      else picker p (hook.Name + " · 当前对话") (label hook.Override)
                               [ for value in [ HookOverride.Inherit; HookOverride.Disable; HookOverride.Enable ] ->
                                   label value, hook.Override = value, OverrideHook(hook.Name, value) ] dispatch)
                  if hook.CanRevokeTrust then
                      button ("撤销 Hook 信任 · " + hook.Name) true (TrustHook(hook, false))
                  if not hook.Trusted then
                      button ("查看 Hook 定义 · " + hook.Name) true (ReviewHook hook)
                      match state.CustomizationReview with
                      | Some review when review.DefinitionId = hook.DefinitionId && review.ConfigHash = hook.ConfigHash ->
                          TextBox.create [
                              TextBox.classes [ "field-input" ]
                              TextBox.text review.Preview
                              TextBox.isReadOnly true
                              TextBox.acceptsReturn true
                              TextBox.textWrapping TextWrapping.Wrap
                              TextBox.fontFamily Theme.mono
                              TextBox.maxHeight 180.
                              Design.Controls.automationName<TextBox> ("Hook 启动定义")
                          ] |> iview
                          button ("信任此 Hook · " + hook.Name) true (TrustHook(hook, true))
                      | _ -> ()
              for diagnostic in knowledge.Hooks.Diagnostics do
                  text (scopeLabel diagnostic.Scope + " · " + diagnostic.Location + "\n" + diagnostic.Message) p.Warning
          ]
          group p "Skills" "启动时仅提供名称和描述，正文与引用资源按需读取。也可在输入区使用 /skill <id>。" [
              if knowledge.Skills.IsEmpty then text "在 skills/<name>/SKILL.md 中添加名称、描述和正文。" p.Muted
              for skill in knowledge.Skills do
                  settingRow p (skill.Name + " · " + scopeLabel skill.Scope)
                      (skill.Description + "\n" + skill.Location + (if skill.Applicable then "" else "\n不适用于当前模式"))
                      (button ("使用 Skill · " + skill.Id) skill.Applicable (UseSkill skill.Id))
              if knowledge.IndexTruncated then text "索引超过预算，部分条目未提供给模型；可用 /skill 指定。" p.Warning
          ]
          group p "Memory" "全局与工作区 Markdown 笔记共同提供上下文，正文按需读取或搜索；持久写入单独审批，Ask / Plan 只读。" [
              if knowledge.Memories.IsEmpty then text "尚无 Memory 笔记，可让 Janus 记住偏好或项目经验。" p.Muted
              for memory in knowledge.Memories do
                  text (memory.Title + " · " + scopeLabel memory.Scope + "\n" + memory.Id + " · " + memory.Location) p.TextSecondary
          ]
          group p "路径 Rules" "读取文件时自动加载；写入前先披露并重试。访问文件的命令可先调用 LoadPathRules。" [
              if knowledge.PathRules.IsEmpty then text "在 rules/*.md 的元数据中添加 paths 列表以按路径加载。" p.Muted
              for rule in knowledge.PathRules do
                  text (scopeLabel rule.Scope + " · " + rule.Location + "\n" + System.String.Join(", ", rule.Paths) +
                      (if rule.Applicable then "" else " · 不适用于当前模式")) p.TextSecondary
          ]
          if not knowledge.Diagnostics.IsEmpty then
              group p "知识配置诊断" "无效或越界的文件会跳过，其他条目仍可使用。" [
                  for diagnostic in knowledge.Diagnostics do
                      text (scopeLabel diagnostic.Scope + " · " + diagnostic.Location + "\n" + diagnostic.Message) p.Warning
              ] ]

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
          "切换工作台", "Ctrl+Alt+B"
          "切换终端", "Ctrl+J / Ctrl+`"
          "下一个 / 上一个对话", "Ctrl+Tab / Ctrl+Shift+Tab"
          "跳转可见对话", "Ctrl+1–9"
          "置顶 / 取消置顶对话", "Ctrl+Alt+P"
          "打开重命名菜单", "Ctrl+Alt+R"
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

let private settingsContent (state: State) (p: Theme.Palette) description content =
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
                          TextBlock.text description
                          TextBlock.foreground p.Muted
                          TextBlock.fontSize 12.
                          TextBlock.textWrapping TextWrapping.Wrap
                          TextBlock.margin (Thickness(0., 0., 0., 24.))
                      ] |> iview ]
                    @ content)
            ])
    ] |> iview

let view (state: State) (p: Theme.Palette) dispatch refreshAndCheck : IView =
    let sections =
        [ General, Icons.settings
          Sidebar, Icons.rail
          Models, Icons.modelGlyph
          Providers, Icons.providerGlyph
          Customizations, Icons.customizationsGlyph
          Monitor, Icons.statusGlyph
          Shortcuts, Icons.keyboard ]
    let sectionContent = settingsContent state p
    let content =
        match state.Section with
        | Monitor -> sectionContent "查看本机对话与子任务。诊断只读，修复需单独确认。"
                        (SupportView.content p state.Directory state.Support (SupportEvent >> dispatch))
        | General -> sectionContent "让 Janus 按你的习惯工作。更改立即生效，并保存在本机。" (general state p dispatch)
        | Sidebar -> sectionContent "调整对话列表的排列和显示内容。" (sidebar state p dispatch)
        | Models -> sectionContent "查看当前 Host 的模型目录，为对话和辅助任务选择模型。" (models state p dispatch)
        | Customizations -> sectionContent "查看当前对话的 Customizations，管理来源、信任和启用状态。" (customizations state p dispatch)
        | Providers ->
            Border.create [
                Border.maxWidth 1000.
                Border.margin (Thickness(34., 32., 34., 32.))
            ]
            |> View.withOutlet (ProviderSetup.attach refreshAndCheck)
            |> iview
        | Shortcuts -> sectionContent "当前可用的键盘操作。快捷键暂不支持自定义。" (shortcuts state p)

    let macLeftInset = if System.OperatingSystem.IsMacOS() then 72. else 18.
    let winRightSafe = if System.OperatingSystem.IsWindows() then Theme.windowsCaptionInset else 28.

    Grid.create [
        Grid.columnDefinitions "228,*"
        Grid.children [
            Border.create [
                Grid.column 0
                Border.background p.SidebarBg
                Border.borderBrush p.BorderHairline
                Border.borderThickness (Thickness(0., 0., 1., 0.))
                Border.child (
                    DockPanel.create [
                        DockPanel.children [
                            Border.create [
                                DockPanel.dock Dock.Top
                                Border.height Theme.headerHeight
                                Border.background Brushes.Transparent
                                Border.padding (Thickness(macLeftInset, 0., 12., 0.))
                                windowDragRegion
                                Border.child (
                                    StackPanel.create [
                                        StackPanel.orientation Orientation.Horizontal
                                        StackPanel.spacing 8.
                                        StackPanel.verticalAlignment VerticalAlignment.Center
                                        StackPanel.children [
                                            TextBlock.create [
                                                TextBlock.text "Janus"
                                                TextBlock.fontFamily Theme.display
                                                TextBlock.fontWeight FontWeight.SemiBold
                                                TextBlock.fontSize Theme.typeScaleTitle.Size
                                                TextBlock.foreground p.Text
                                                TextBlock.verticalAlignment VerticalAlignment.Center
                                            ]
                                            TextBlock.create [
                                                TextBlock.text "设置"
                                                TextBlock.fontSize Theme.typeScaleCaption.Size
                                                TextBlock.foreground p.Muted
                                                TextBlock.verticalAlignment VerticalAlignment.Center
                                            ]
                                        ]
                                    ]
                                )
                            ]
                            Button.create [
                                DockPanel.dock Dock.Bottom
                                Button.classes [ "btn-subtle" ]
                                Button.horizontalAlignment HorizontalAlignment.Stretch
                                Button.horizontalContentAlignment HorizontalAlignment.Left
                                Button.content (Icons.label Icons.back "返回对话")
                                Button.margin (Thickness(12., 10., 12., 14.))
                                Design.Controls.automationName<Button> "返回对话"
                                Button.onClick (fun _ -> dispatch Close)
                            ]
                            ScrollViewer.create [
                                ScrollViewer.horizontalScrollBarVisibility ScrollBarVisibility.Disabled
                                ScrollViewer.content (
                                    StackPanel.create [
                                        StackPanel.spacing 4.
                                        StackPanel.margin (Thickness(12., 10., 12., 0.))
                                        StackPanel.children [
                                            for section, glyph in sections do
                                                let active = state.Section = section
                                                Button.create [
                                                    Button.classes [ if active then "nav-row-active" else "nav-row" ]
                                                    Button.height 34.
                                                    Button.horizontalAlignment HorizontalAlignment.Stretch
                                                    Button.horizontalContentAlignment HorizontalAlignment.Left
                                                    Button.padding (Thickness(10., 0.))
                                                    Button.content (Icons.label glyph (title section))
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
                Border.background p.CanvasBg
                Border.child (
                    DockPanel.create [
                        DockPanel.children [
                            Border.create [
                                DockPanel.dock Dock.Top
                                Border.height Theme.headerHeight
                                Border.background p.CanvasBg
                                Border.borderBrush p.BorderHairline
                                Border.borderThickness (Thickness(0., 0., 0., 1.))
                                Border.padding (Thickness(28., 0., winRightSafe, 0.))
                                windowDragRegion
                                Border.child (
                                    TextBlock.create [
                                        TextBlock.text ("设置  /  " + title state.Section)
                                        TextBlock.foreground p.Muted
                                        TextBlock.fontSize 11.5
                                        TextBlock.verticalAlignment VerticalAlignment.Center
                                    ]
                                )
                            ]
                            content
                        ]
                    ])
            ]
        ]
    ] |> iview
