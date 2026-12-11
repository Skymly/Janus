# Janus UI/UX 架构重构分阶段路线图

> **依据**：[ADR-0007](../adr/0007-ui-ux-architecture-and-design-system.md) 与 [UI/UX 架构与设计系统规范](../ui-architecture.md)。  
> **实施原则**：按依赖拓扑拆分为 5 个可独立合入、每阶段 CI 全绿的垂直切片。**Phase 1–4 严格限定于 `Janus.App` 与 `Janus.App.Tests`，零 `Janus.Ahp` / `Janus.Host` / `Janus.Runtime` / `Janus.Protocols.Acp` / `rollout.jsonl` 改动。**

---

## 阶段总览

| 阶段 | 主题 | 触及工程 | 核心里程碑 |
| :--- | :--- | :--- | :--- |
| **Phase 1** | 设计系统地基、样式纠偏与 `Shell.fs` 拆壳 | `Janus.App`, `Janus.App.Tests` | 中性炭黑/纸白 + 冷静蓝令牌、修复全部样式/主题 Bug、统一反馈与文案、`Shell.fs` 拆分至 ≤ 250 行（外部交互行为零回归） |
| **Phase 2** | 集成标题栏、单侧栏瘦身与面板职责复位 | `Janus.App`, `Janus.App.Tests` | 无边框集成标题栏、DeepSeek 风格单侧栏（单行对话 + Customizations/提供商直达）、底部回归 PTY 终端、右侧精简为 4 页签工作台 |
| **Phase 3** | 时间交错对话流与 `对话 \| 轨迹` 双投影 | `Janus.App`, `Janus.App.Tests` | `ConversationTimeline.fs` 按时间分段活动节拍、移除 `● Janus` 与常驻文字操作、新增 `轨迹` 视图并退役旧只读控制台 |
| **Phase 4** | 静谧输入区、变更浮标与 AHP 微型遥测栏 | `Janus.App`, `Janus.App.Tests` | 无框幽灵输入控件、统一模型+思考选择器、32×32 圆形 `↑`/`■` 主按钮、输入框上方变更摘要条、输入框下方微型遥测栏（AHP 派生指标） |
| **Phase 5** | （可选）实时 Runtime 遥测与 `@file` 引用 | `Runtime`, `Host`, `Ahp`, `App`, `*Tests` | 只读非破坏性 Turn Token / 缓存命中 / 吞吐 / 上下文占用环投影；输入框 `@file` 补全 |

---

## Phase 1 — 设计系统地基、样式纠偏与 `Shell.fs` 拆壳

### 产品句
不改变用户核心工作流与 AHP 状态语义的前提下，将 `Janus.App` 切换至纯净中性炭黑/纸白 + 冷静蓝视觉令牌，消灭全部内联样式覆盖与浅色主题阴影/硬编码色值缺陷，统一三套通知通道与中英文文案，并将 4,201 行 `Shell.fs` 拆分为清晰的 `Design/`、`Copy/`、`State/`、`Views/` 模块结构。

### 架构竖切
```text
Janus.App        ← 唯一代码热区：建立 Design/*, Copy/*, State/*, Views/*；精简 Shell.fs 与 Program.fs；更新 Theme/Settings/Provider/WorkspaceFiles 动态资源绑定
Janus.App.Tests  ← 保持全部既有 walkthrough 与功能测试通过；新增令牌完整性与文案本地化单测
其他全部项目      ← 不改
```

### 必须有
1. **建立 `Design/` 四件套**：
   - `Design/Tokens.fs`：落地 `docs/ui-architecture.md` §3.1–3.3 全量深/浅语义色彩、排版、间距、圆角与动态刷新 `BoxShadow`（修复 `Elevation` 切换浅色主题不更新缺陷）；移除 `Theme.fs` 尾部未使用的静态浅色导出。
   - `Design/Icons.fs`：合并原 `Theme.fs` 与 `Icons.fs` 的全部矢量路径；修复 `Icons.template` 硬编码 `TextSecondary` 导致禁用按钮不置灰的缺陷。
   - `Design/Styles.fs`：从 `Program.fs` 迁出 `UiStyles`；建立 `btn-primary`/`btn-ghost`/`btn-subtle`/`btn-icon`/`btn-danger`/`nav-row`/`nav-row-active`/`tab-underline`/`splitter-v`/`splitter-h` 样式类；修复 `paneSplitter` 内联背景阻塞 `:pointerover`、全局 `TextBox` 污染、以及 `SettingsPage.keyedSwitch` 悬停着色冲突。
   - `Design/Controls.fs`：封装通用无状态控件原语与 `automationName` 辅助，消除 15+ 处裸 `AttrBuilder<T>.CreateProperty` 样板代码。
2. **命令式控件动态主题绑定**：
   - 清理 `McpCredentialEditor.fs` 中硬编码 `Brushes.IndianRed` 并补齐 `Window.Background` / `FontFamily`；
   - 清理 `ProviderEditor.badge` 一次性色值快照，改用语义动态资源；
   - 补齐 `WorkspaceFiles.Pane`、`WorkspaceToolsPane` 动态资源绑定。
3. **统一反馈与文案收口**：
   - 新增 `Copy/Strings.fs`，收口所有 `HostCommand` 状态翻译与右键/顶栏菜单文案（消除 `"Delete thread"`、`"Pin"`/`"Unpin"`、`"Archive"`/`"Unarchive"`、`"MCP args"` 等残留英文，严格保留 `CONTEXT.md` 英文领域词）。
   - 合并 `statusToast`、`CopiedNotice`、`SettingsPage` 字符串前缀横幅为结构化 `FeedbackState` + `Views/FeedbackView.fs`。
4. **拆分 `Shell.fs`（纯重构）**：
   - 拆分出 `State/ShellModel.fs`（嵌套子状态记录，清理死字段 `HeaderMenuOpen`/`ComposerMenuOpen`）、`State/ShellUpdate.fs` 及 `Views/*` 模块，`Shell.fs` 收敛至 ≤ 250 行；补齐遗漏的 `SubPatchOptions.OnChangeOf` 防止闭包陈旧。
   - 统一快捷键入口，移除 `hiddenHotkeys` 5 个不可见 `0×0` 按钮重复绑定。

### 非目标
- 本阶段不改动窗口无边框标题栏、侧栏单行信息架构、对话时间线分段算法、输入框控件重排或底部/右侧面板分工（留给 Phase 2–4，确保 Phase 1 拆壳与视觉纠偏风险可控）。

### 测试迁移与验收
- `ShellWalkthroughTests.fs`（42 条）、`CustomizationsTests.fs`、`UiEnhancementTests.fs` 全部保持绿色。
- 若 `ThreadDeleteInteractionTests.fs` 中存在依赖 `"Delete"` / `"Delete thread"` 英文旧标签或 `SettingsPage.noticeTone` 字符串前缀的断言，在本阶段同步更新为 `Copy/Strings.fs` 与结构化 `FeedbackTone` 契约，并保留完整行为覆盖。
- 验收：`dotnet test Janus.slnx --nologo --filter "FullyQualifiedName!~MiniMax&FullyQualifiedName!~LmStudio"` 全绿；人工 `$env:JANUS_FAKE="1"` 启动验证深/浅双主题切换无阴影/对比度/悬停态异常。

---

## Phase 2 — 集成标题栏、单侧栏瘦身与面板职责复位

### 产品句
桌面窗口切换为集成无边框标题栏；左侧单侧栏采用极简单行对话项与 Customizations / 提供商顶层直达入口；底部抽屉（`Ctrl+J` / ``Ctrl+` ``）回归交互式 PTY 终端，右侧工作台（`Ctrl+Alt+B`）收敛为「变更 / 文件 / 计划 / 浏览器」四页签并退役旧 `Home` 瓷砖页与手动 MCP 表单墙。

### 架构竖切
```text
Janus.App        ← Program.fs (集成标题栏), Chrome.fs, RailState.fs, Views/TitleBarView.fs, Views/SidebarView.fs, Views/WorkbenchView.fs, CommandMenu.fs
Janus.App.Tests  ← 更新 ChromeTests / WorkbenchTests / ThreadDeleteInteractionTests 中关于旧 6 页签、Home 页签与旧 ">_" 按钮的结构断言
其他全部项目      ← 不改
```

### 必须有
1. **集成无边框标题栏**：`MainWindow` 启用 `ExtendClientAreaToDecorationsHint` 与 `40px` 标题栏高度带，处理 Windows 右上角与 macOS 左上角系统按钮安全区及空白拖拽区。
2. **单侧栏统一结构（`Views/SidebarView.fs`）**：
   - 顶部品牌字标 + 搜索/视图选项轻图标；移除 `● 对话` 18px 大标题。
   - 全宽 `+ 新对话` 按钮（附轻量默认 `Mode` 分体下拉，消除双框按钮墙）。
   - 顶层直达快捷入口：`Customizations`（含待确认信任/诊断圆点）与 `提供商`（含无可用模型提示点）。
   - **单行对话项为默认**：`RailState.defaults.VisibleProperties` 改为 `Set.empty`（旧 `ui-rail.json` 中显式保存的用户自定义仍兼容保留）；选中态使用 `SurfaceSelected` 柔和圆角，去掉绿边与左侧 3px 竖条；仅非空闲状态在右侧显示轻状态微标。
3. **顶栏瘦身（`Views/TitleBarView.fs`）**：
   - 侧栏按钮不再常驻选中底色；`模式` 与工作区叶名去边框化，改为轻量文本与悬停轻按钮；统一 `AutomationProperties.Name`（`对话操作`、`终端`、`工作台`）。
4. **面板职责复位（`Views/WorkbenchView.fs` + `Chrome.fs`）**：
   - 底部抽屉（`Ctrl+J` / ``Ctrl+` ``）承载 `WorkspaceToolsPane.TerminalPane`，按 `(ThreadId, Workspace)` 保活 PTY。
   - 右侧工作台收敛为 4 个带文字+图标的分段页签：`变更`、`文件`、`计划`、`浏览器`；移除 `Chrome.Home` 与 `Chrome.Thread` 表单墙；首次打开默认落入 `变更`（有改动时）或 `文件`。
   - 顶栏 `⋯` 菜单补充「管理此对话授权与 Customizations」快捷入口，历史 `ThreadMcpAttached` 待确认信任仍可在 `Settings → Customizations` 中完整审查与启停（不丢失 ADR-0006 迁移兼容能力）。
   - 补齐 `设置 → 快捷键` 中缺失的 `Ctrl+Alt+P`、`Ctrl+1–9` 与 ``Ctrl+` `` 说明。

### 非目标
- 不改对话流 `Turn` 内渲染顺序（留给 Phase 3）；旧只读控制台记录待 Phase 3 `轨迹` 视图就绪后统一迁入（Phase 2 可临时在右侧或命令菜单保留查看路径，或与 Phase 3 连续合入）。

### 测试迁移与验收
- 更新 `WorkbenchTests.fs`（6 个纯图标 `tabButton` → 4 个具名工作台页签）、`ChromeTests.fs`（`Chrome.defaults.WorkspaceTab`、默认宽度 `248`/`400`、`CommandMenu` 更新）及 `ThreadDeleteInteractionTests.fs`（按 `AutomationProperties.Name` 定位顶栏按钮）。
- 保留 `CustomizationsTests.fs` 全部无障碍名称与安全闸门验证。
- 验收：窄窗（`540px`）与宽窗（`1440px`）响应式切换正常；折叠底部终端或切入设置页后 PTY 进程与浏览器导航历史不丢失；CI 等价测试全绿。

---

## Phase 3 — 时间交错对话流与 `对话 | 轨迹` 双投影

### 产品句
对话流按 `Turn.Items` 真实产生顺序交错呈现正文与静默活动节拍，彻底消除“所有步骤被抽成大盒子压在回复上面”的割裂感；顶栏新增 `对话` | `轨迹` 下划线切换，由 `轨迹` 视图承接全量命令、工具、推理、Diff、审批与 Customizations 可观测明细，彻底退役旧只读控制台。

### 架构竖切
```text
Janus.App        ← 新增 Domain/ConversationTimeline.fs 与 Views/TraceView.fs；重构 Views/ConversationView.fs、ItemView.fs、Views/TitleBarView.fs；清理旧底部只读日志视图
Janus.App.Tests  ← 新增 ConversationTimeline 分段与语义摘要单测、TraceView 筛选投影单测；更新 DesktopSurfaceTests / UiEnhancementTests
其他全部项目      ← 不改
```

### 必须有
1. **纯分段投影模块 `Domain/ConversationTimeline.fs`**：
   - 输入 `ItemView.Block list`，严格保序切分为 `NarrativeAnchor`（`UserText` / `AgentText` / `PlanView`）与连续折叠的 `ActivityBeat`（`Thought` / `CommandLine` / `FileEdit` / `ToolUse` / `Compact` / 已决 `ApprovalView`）。
   - 实现语义摘要生成（含 `customizations` 工具专用友好文案、混合步骤聚合文案、`FileEdit` 内联 `+N -M` 汇总、运行中实时脉冲状态）。
2. **重构对话流（`Views/ConversationView.fs`）**：
   - 居中阅读列 `max-width: 760px`；用户消息采用无硬边圆角气泡 + 悬停辅助操作；
   - **移除 `● Janus` 助手前缀**；
   - 渲染静默活动节拍单行摘要（无外框大卡片），点击原地展开简洁左竖线明细，并支持 `在轨迹中查看 →` 跳转；
   - `Turn` 尾部 `复制` / `Fork` / `重试` 改为悬停显现的轻量图标操作条。
3. **新增 `轨迹` 视图（`Views/TraceView.fs`）与顶栏下划线页签**：
   - 顶栏第二行增加 `对话` | `轨迹` 轻量下划线切换（本窗口态 `CenterView = Dialog | Trace`）；
   - `轨迹` 视图提供类型筛选胶囊（全部 / 推理 / 命令 / 文件变更 / 工具 / 审批 / Customizations）与结构化时间轴，完整展示命令、JSON 参数、截断输出、Diff、审批结果与复制按钮。
   - 清理旧只读控制台代码（`Inspector.consoleEntries` 演进/整合为 `Trace` 投影）。

### 非目标
- 不改输入框控件布局与变更浮标（留给 Phase 4）；不改 AHP `Item` 类型定义。

### 测试迁移与验收
- 为 `ConversationTimeline` 编写完备单测：验证“User → Reasoning → Command → Agent → FileChange → Command → Agent”多阶段交替时保持 100% 原始顺序且相邻过程项准确合并为两个独立节拍。
- 验证 `TraceView` 与 `对话` 视图共享同一 AHP `Session` 快照，无第二份状态副本；待决 `Approval` 在两个视图下均锚定于输入框上方可正常审批。
- 验收：CI 等价测试全绿；假模型及真实多步工具调用演示下叙事流畅清晰。

---

## Phase 4 — 静谧输入区、变更浮标与 AHP 微型遥测栏

### 产品句
输入区彻底告别边框胶囊墙，演进为居中悬浮卡片 + 无框幽灵控件 + 统一模型与思考选择器 + 32×32 圆形主动作按钮；当对话存在 `Changeset` 文件改动时在输入框正上方呈现一行轻量变更摘要条；在输入框正下方呈现基于 AHP 数据的低干扰微型遥测行。

### 架构竖切
```text
Janus.App        ← Views/ComposerView.fs, Domain/ComposerBar.fs, Views/ConversationView.fs (衔接审批与变更条)
Janus.App.Tests  ← 新增变更条显示/折叠、圆形按钮状态机（空闲发送 / 运行空输入停止 / 运行有输入追加）、统一模型选择器与微型遥测派生单测；更新 ThreadDeleteInteractionTests 中旧 Composer 按钮文本断言
其他全部项目      ← 不改
```

### 必须有
1. **轻量变更摘要条（Changeset Summary Strip）**：
   - 当当前 `Thread` 存在 `Changeset` 文件且未手动收起时，贴靠于浮动输入框正上方展示 `N 个文件已变更  +X -Y`、`查看变更`（直达右侧 `变更` 页签）与收起 `×`。当后续产生新 `FileChange` 时自动重新显现。
2. **浮动输入框与无框工具栏（`Views/ComposerView.fs`）**：
   - 浮动卡片 `max-width: 760px`、`RadiusComposer = 18px`、`:focus-within` 冷静蓝焦点环。
   - 左侧无框幽灵控件：`+`（`/skill` 与快捷菜单）、`Code/Plan/Ask`（仅 `Coding`）、审批策略（仅 `完全访问` 轻警示文字色）。
   - 右侧统一模型与能力选择器：去除 `模型 · ` 前缀，主标签展示 `<DisplayName>`（及有效思考级别）；下拉菜单聚合模型切换、思考级别、多档上下文窗口、`Fast` 开关与「管理提供商…」。移除无交互的 `[1M]` 静态框。
   - **32×32 圆形主动作按钮**：空闲 `↑` 发送、运行中空输入 `■` 停止、运行中有输入 `↑` 追加（`Steer`）；次要 `⋯` 仅收纳排队与停止/强制中断区分；保留 `Shift+Tab`、`Enter`/`Ctrl+Enter`、`↑` 历史恢复与 `切到 Code 执行`。
3. **微型遥测栏（AHP 派生首版）**：
   - 居中置于输入框外部下方，11px `TextMuted`，按当前 `Thread` 实时展示 `N 轮 · M 步`、运行中秒级计时、生效上下文窗口上限（如 `1M 上下文`）。

### 非目标
- 不改 `Janus.Runtime` / `Janus.Host` / `Janus.Ahp`（实时 Token 计数与缓存命中留给 Phase 5）。

### 测试迁移与验收
- `ThreadDeleteInteractionTests.fs` 与 `UiEnhancementTests.fs` 中旧 `"发送"` 文本按钮查找迁移至 `AutomationProperties.Name`（如 `"发送"` / `"追加"` / `"停止当前轮次"`）。
- 验证 `ComposerBar` 全部既有单测（`EnterToSend`、`Steer`、`Queue`、`WorkMode`、`ApprovalPolicy`、`ModelCapabilityRegistry`、不可用模型保留）全绿。
- 验收：CI 等价测试全绿；视觉复核输入区单行整洁、无截断拥挤。

---

## Phase 5 — （可选跨层切片）实时 Runtime 遥测与 `@file` 引用

> **前置条件**：Phase 1–4 稳定运行后按需立项，与 `0.93+` 执行面计划协同推进。

### 目标
在不破坏既有 `rollout.jsonl` 与 ACP v1 兼容性的前提下，为微型遥测栏补齐 DeepSeek Harness 级别的实时资源可观测性，并在输入区引入工作区 `@file` 引用补全：

1. **只读遥测事件与投影（`Runtime` → `Host` → `Ahp` → `App`）**：
   - `RuntimeEvent` 新增可选 `TurnUsageEvent`（输入 Token、输出 Token、缓存读取 Token、流式首字/吞吐速率、最近估算上下文占用）；
   - `Janus.Ahp.Turn` 扩展可选只读 `Usage: TurnUsage option` 字段（`Codec.fs` 默认缺失向后兼容旧 `rollout.jsonl`）；
   - `Views/ComposerView.fs` 微型遥测栏在 `Usage.IsSome` 时自动渲染 `tok/s`、Token 总量、缓存命中率与上下文占比微型环，无数据时保持 Phase 4 优雅降级。
2. **输入区 `@file` 引用补全**：
   - 由 Host 提供有界只读工作区文件索引查询（严禁 UI 层自行扫描磁盘，延续 ADR-0001 / ADR-0006），在输入区输入 `@` 时复用 `/skill` 弹出列表框架选择工作区相对路径。

---

## 回归与验收总闸

每个 Phase 完成前均须满足：

1. **自动化验证**：
   ```powershell
   dotnet test Janus.slnx --nologo --filter "FullyQualifiedName!~MiniMax&FullyQualifiedName!~LmStudio"
   ```
2. **交互走查（假模型）**：
   ```powershell
   $env:JANUS_FAKE = "1"
   dotnet run --project src/Janus.App -- C:\path\to\workspace
   ```
   覆盖：新建对话、深/浅主题切换、窄/宽窗口缩放、审批弹窗、流内活动节拍折叠与 `轨迹` 切换、底部 PTY 终端保活、右侧 4 页签切换、变更摘要条跳转、Customizations 信任审查与多窗口 AHP 同步。
3. **审查门禁**：逐项核对 [docs/ui-architecture.md §6 强制审查清单](../ui-architecture.md#6-强制审查清单pr-与-agent-自检门禁)。
