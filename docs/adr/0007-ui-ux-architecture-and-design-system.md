# 重构桌面 UI/UX 架构：静谧画布、中性设计系统与模块化 FuncUI 边界

**Status**：Accepted · 延续 [ADR-0001](0001-ahp-host-acp-adapters.md)、[ADR-0002](0002-thread-turn-item.md)、[ADR-0003](0003-one-runtime-two-modes.md)、[ADR-0004](0004-maf-fsharp-not-fork-codex.md) 与 [ADR-0006](0006-customizations-declarative-plugins-and-primitives.md) 的架构边界；取代早期 [2026-09-02 Codex 布局调研](../research/2026-09-02-codex-ui-layout.md) 及 0.83–0.86 切片中关于面板分工与检查器形态的阶段性假设。

详细设计规范见 [UI/UX 架构与设计系统规范](../ui-architecture.md)，分阶段迁移路径见 [UI 架构重构路线图](../plans/ui-redesign-roadmap.md)。

## Context

`Janus.App`（Avalonia 12 + F# FuncUI + Elmish）在 0.81–0.92 迭代中逐步补齐了多工作区侧栏、Markdown/Diff 渲染、工作模式（`Code`/`Plan`/`Ask`）、审批策略、模型能力档位、嵌入式 PTY 终端、内置浏览器、文件预览以及 Customizations 设置页。随着能力密度大幅上升，对照行业优秀桌面 Agent 界面（尤其是 ChatGPT 桌面端与 DeepSeek Harness 的视觉克制与过程叙事，以及 Devin Desktop 的变更浮标），当前 UI/UX 与前端工程架构暴露出四类结构性问题：

1. **视觉噪音与边框墙**：
   - 使用系统原生标题栏，与暗色画布割裂；深色主题整体带有偏绿冷灰底色（`#0E1114`/`#14181D`）和高饱和绿边/绿底选中态（`#2E8B6E`/`#1D352D`），各区域用 1px 实线硬切。
   - 左侧栏顶部 `● 对话` 标题 + 并排双框按钮（`+ 新对话` 与 `Coding v`）占用高度，且每条 `Thread` 默认渲染两行（含 4 个辅助图标与文本属性），扫描效率低。
   - 主画布顶部堆积 5 种视觉权重不一的控件（带绿底高亮的侧栏按钮、`模式 · Coding` 边框胶囊、工作区边框胶囊、`⋯`、`>_`、工作面板按钮）；每条助手回复前重复渲染冗余的 `● Janus` 标签，底部常驻纯文字 `复制 / Fork / 重试` 按钮。
   - 输入框底栏演变为“胶囊墙”：最多 6 个带边框的下拉/静态胶囊（含冗余的 `模型 · ` 前缀和不可点击的 `[1M]` 框）与最多 5 个右侧按钮挤在同一行。
2. **过程叙事违背时间线真相**：
   - `Shell.fs` 中的 `renderTurnSection` 将同一 `Turn` 内的全部 `Item` 按角色重新分桶：先把所有 `Reasoning`、`CommandExecution`、`FileChange`、`ToolCall`、`Compaction` 抽离并塞进同一个带边框的大卡片（`执行记录 · N 个步骤`），再统一渲染 `Plan` 和所有 `AgentMessage`。多步 Agent 循环中“说明意图 → 执行工具 → 汇报发现 → 修改文件 → 总结”的真实时间顺序被彻底打碎。
3. **次表面职责倒置与历史债并存**：
   - 真实的交互式 PTY 终端（`TerminalPane`）被挤在窄幅右侧 `WorkspacePanel` 中，而底部可拖拽抽屉（`Ctrl+J` 控制台）却仅展示与对话区重复的只读命令/工具日志卡片。
   - 右侧 `WorkspacePanel` 额外保留 2×2 `Home` 瓷砖启动页、6 个纯图标标签，以及 `Thread` 页签中的旧版手动 MCP 登记表单（`服务名称 / 启动命令 / MCP args`），与 [ADR-0006](0006-customizations-declarative-plugins-and-primitives.md) 确立的 Customizations 统一管理面冲突；而 Customizations 与提供商配置反而深藏在“设置”内部。
4. **前端单文件膨胀与样式失治**：
   - `src/Janus.App/Shell.fs` 已膨胀至 **4,201 行**（占 `Janus.App` 代码总量约 41%），承载 57 个扁平 `Model` 字段与 116 个扁平 `Msg` 分支；输入区每次按键、30 秒时钟刷新或 `Snapshot` 推送均重算整棵 1,456 行 `view`。
   - 声明式 FuncUI 与命令式 Avalonia 控件并存，后者依赖 `Theme.livePalette` 原地突变；`Theme.livePalette.Elevation` 切换浅色主题时不更新，`paneSplitter`、`keyedSwitch` 等内联属性覆盖 Avalonia 伪类选择器导致悬停态失效，图标分散于 `Theme.fs` 与 `Icons.fs`。
   - 存在三套割裂的通知通道（底中 `statusToast`、顶中 `CopiedNotice`、`SettingsPage` 字符串前缀横幅），并残留中英混杂文案（`Delete thread`、`Pin`/`Unpin`、`Archive`/`Unarchive`、`MCP args`、未翻译的 `HostCommand` 英文状态）。

## Considered Options

* **在现有 `Shell.fs` 与 `Theme.fs` 上继续局部打补丁**：改动面小，但无法解决 4,200 行单文件耦合、时间线分桶失真、底部/右侧面板职责倒置以及样式优先级冲突，后续每加一项能力都会进一步恶化视觉和代码熵。
* **放弃 Avalonia FuncUI，转向 WebView / Electron / MAUI Blazor**：前端样式表达自由，但违背 [ADR-0004](0004-maf-fsharp-not-fork-codex.md)“本地优先、F# 持有纯状态、轻量零重型前端运行时”的架构基调，且会大幅增加内存占用、构建链复杂度与本地 PTY/窗口集成成本。
* **保留 Avalonia 12 + F# FuncUI + Elmish 技术栈，重构 UI/UX 信息架构、中性设计系统与前端模块边界（采纳）**：以“静谧画布 + 单侧栏统一导航 + 时间交错叙事与 `对话 | 轨迹` 双投影 + 面板职责复位 + 强设计令牌与模块化边界”形成仓库级长期约束，零协议破坏、分阶段平滑落地。

## Decision

### 1. 空间架构：集成标题栏 + 单侧栏统一骨架 + 四区清晰分工

延续“对话永远是主表面，辅助工具按需浮现”的桌面 Agent 定位，锁定以下窗口与区域结构：

* **集成无边框标题栏**：窗口启用 `ExtendClientAreaToDecorationsHint`，将标题栏与主画布/侧栏融为一体，消除割裂的 OS 灰条。
* **左侧单侧栏（默认展开，可 `Ctrl+B` 折叠）**：采用 DeepSeek Harness 风格的单栏统一导航，而非双轨图标栏，最大化阅读画布宽度：
  1. 顶部品牌标识 + 搜索/视图选项轻图标；
  2. 全宽主按钮 **`+ 新对话`**（新建默认 `Mode` 收纳于轻量分体下拉或设置中，不再与新建按钮并排形成双框按钮）；
  3. 顶层快捷入口：**Customizations** 与 **提供商**（带异常/待确认信任轻量圆点），将 [ADR-0006](0006-customizations-declarative-plugins-and-primitives.md) 核心能力提升为一等直达入口；
  4. **工作区 / 对话树**：每条 `Thread` 默认**单行渲染**（标题 + 仅在运行/待审批/排队/失败时出现的右侧轻状态徽标），移除默认常驻的多图标第二行属性条（保留为侧栏设置中的显式可选项）；
  5. 底部精简操作区：**设置**（`Ctrl+,`）、主题切换与命令面板（`Ctrl+K`）。
* **中央主画布**：
  * 极简双层顶栏：第一行承载可编辑 `Thread` 标题、轻量化 `模式` / 工作区指示与右侧面板开关；第二行提供轻量下划线视图切换 **`对话` | `轨迹`**。
  * 居中阅读列（最大宽度 760px）+ 贴靠输入框上方的轻量变更条 + 居中浮动输入框 + 输入框下方微型遥测栏。
* **底部抽屉（`Ctrl+J` / `Ctrl+\``，默认折叠）**：**唯一承载交互式 PTY 终端（`TerminalPane`）**，不再承载只读命令日志；按 `(ThreadId, Workspace)` 保持进程存活。
* **右侧工作台（`Ctrl+Alt+B`，默认折叠）**：聚焦**结果审阅与工作区产物**，仅设四个清晰页签：**变更（Changes）**、**文件（Files）**、**计划（Plan）**、**浏览器（Browser）**。
  * 废弃 `Home` 2×2 瓷砖中转页（打开面板直接进入上次页签，首次有变更默认进 `变更`，否则进 `文件`）。
  * 废弃右侧 `Thread` 页签及其旧版手动 MCP 登记表单墙；工作区切换保留于顶栏与 `⋯` 菜单，授权与 MCP/Hook/Skill/Plugin 管理统一收口至 Customizations。

### 2. 视觉设计系统：纯净中性炭黑 + 冷静蓝点缀 + 层级代替边框

* **去绿灰、去边框墙**：深色主题采用纯净中性炭黑阶梯（`Canvas #151619`、`Sidebar #111214`、`Raised #1E2025`、`Hover #252830`、`Selected #262A34`），浅色主题采用纯净中性纸白阶梯（`Canvas #FFFFFF`、`Sidebar #F7F7F9`、`Raised #FFFFFF`），通过**低对比度表面明度差**区分层级，而非 1px 强边框盒。
* **单一克制主强调色**：主强调色采用冷静蓝（深色 `#3B82F6` / 浅色 `#2563EB`），严格限定于主发送按钮、激活下划线、焦点环与关键交互高亮；禁止在用户气泡、侧栏选中行、标题圆点大面积铺设高饱和强调色。
* **单一令牌真源与样式优先级约束**：所有颜色、字体、字号、圆角、间距、阴影由统一 `Design/Tokens.fs` 定义，所有控件交互态由 `Design/Styles.fs` 通过 `DynamicResourceExtension` 与伪类选择器治理；**禁止**在业务视图上写死十六进制色值、孤立圆角/字号或用内联 `Background`/`BorderBrush` 覆盖有状态控件的 `:pointerover`/`:pressed` 规则；命令式原生控件必须绑定动态资源，切换深浅主题时 `Elevation` 阴影同步刷新。

### 3. 对话叙事与双视图投影（`对话` | `轨迹`）

严格遵循 [ADR-0002](0002-thread-turn-item.md) 与 [ADR-0004](0004-maf-fsharp-not-fork-codex.md)（**禁止建立第二份 transcript**）：

* **时间顺序神圣不可破坏**：`对话` 视图必须严格按 `Turn.Items` 的产生顺序分段渲染，禁止将全部活动项抽离到所有回复文本之上。相邻的静默过程项（`Reasoning`、`CommandExecution`、`FileChange`、`ToolCall`、`Compaction`、已决 `Approval`）在两个叙事锚点（`UserMessage` / `AgentMessage` / `Plan`）之间自动折叠为**静默活动节拍（Activity Beat）**——以单行低视觉权重摘要呈现（如 `已完成推理`、`已读取文件并执行了命令`、`已修改 2 个文件 (+14 -4)`），进行中时展示实时状态与耗时，点击可原地展开详情。
* **纯净对话表达**：移除每条助手回复前冗余的 `● Janus` 标签；`Turn` 尾部的 `复制` / `Fork` / `重试` 改为悬停显现的轻量图标操作条；待决 `Approval` 仍作为最高优先级交互卡片锚定于输入框上方并支持键盘快捷响应。
* **`轨迹`（Trace）作为纯投影视图**：顶栏 `轨迹` 页签直接投影同一条 `Thread` 的权威 AHP `Turn`/`Item` 列表，提供按类型筛选（命令 / 文件 / 工具 / 推理 / 审批 / Customizations）与完整参数/输出/Diff 检查，彻底取代原有底部只读控制台。

### 4. 输入区、变更浮标与微型遥测栏

* **无框幽灵控件**：输入框内部工具栏彻底消除带边框胶囊墙；左侧以无框轻按钮承载 `+`（`/skill` 及快捷插入）、工作模式（`Code`/`Plan`/`Ask`，仅 `Coding` 显示）与审批策略（仅高权限 `完全访问` 使用克制警示色文本）；右侧将模型、思考级别、上下文窗口与 `Fast` 收敛为**统一紧凑选择器**（去除 `模型 · ` 冗余前缀）。
* **单一圆形主动作按钮**：右侧主操作收敛为 32×32 圆形按钮（空闲为 `↑` 发送；运行中无输入为 `■` 停止，有输入时切换为 `↑` 追加 / `Steer`，保留 [CONTEXT.md](../../CONTEXT.md) 语义与 `Ctrl+Enter` 排队能力）。
* **输入框上方轻量变更条**：当当前 `Thread` 存在 `Changeset` 文件改动时，在输入框正上方贴靠显示一行可收起摘要条（`N 个文件已变更  +X -Y` + `查看变更` 快捷打开右侧 `变更` 页签）。
* **输入框下方微型遥测栏**：在输入框外部正下方居中呈现 11px 低存在感遥测行：前期基于既有 AHP 数据展示 `轮次 / 步骤 / 当前耗时 / 上下文上限`（零 Host 改动），后续可选阶段在 Host/AHP 扩展只读遥测字段后平滑叠加 `tok/s`、Token 计数、缓存命中率与上下文占比环。

### 5. 前端模块化边界、统一反馈与术语纯洁性

* **拆分 `Shell.fs` 上帝文件**：将 4,201 行 `Shell.fs` 按职责拆分为 `Design/`（Tokens/Styles/Icons/Controls）、`Copy/`（统一文案与状态映射）、`State/`（按领域嵌套的 `Model`/`Msg`/`Update`）与 `Views/`（TitleBar/Sidebar/Conversation/Trace/Composer/Workbench/Feedback），使 `Shell.fs` 退化为 ≤ 250 行的薄组合根；单个 `.fs` 视图文件软上限 500 行、硬上限 800 行，并对高频子树引入渲染隔离边界，避免每次按键重算整棵视图树。
* **单一反馈通道**：合并 `statusToast`、`CopiedNotice` 与 `SettingsPage` 字符串前缀横幅为统一的结构化 `FeedbackState`（瞬态提示 / 可关闭错误 / 内联确认），不再通过字符串前缀推断提示级别。
* **严格遵守 [CONTEXT.md](../../CONTEXT.md) 术语与中文外壳**：界面统一使用自然中文外壳（禁用 `Delete thread`、`Pin`/`Unpin`、`Archive`/`Unarchive`、`MCP args` 等残留英文），并严格保留领域约定——`Thread` 译为「对话」（**禁止译为「会话」**）、`Steer` 译为「追加」、`Mode` 译为「模式」、`Coding`/`CoWork`/`External` 与 `Fork`/`Skill`/`Rule`/`Hook`/`MCP`/`Memory`/`Plugin` 保持英文。

### 6. 硬性禁令（代码审查与 Agent 门禁）

以下行为视为违反本 ADR，不得合入：

1. 禁止向 `Shell.fs` 继续堆砌新视图区块或扁平字段；新增页面/面板必须落在独立 `Views/` 与 `State/` 模块。
2. 禁止在 UI 中维护第二份对话消息副本、直接订阅 `RuntimeEvent` 或在视图层扫描文件系统/执行 Hook（延续 ADR-0001 / ADR-0004 / ADR-0006）。
3. 禁止破坏 `Turn.Items` 时间顺序将所有活动项抽离到单独大盒子，禁止恢复 `● Janus` 助手前缀或输入框边框胶囊墙。
4. 禁止在业务视图中硬编码十六进制色值、使用内联背景覆盖有状态按钮样式、或在命令式控件中快照静态画刷。
5. 禁止把 `Thread` 称为「会话」或 `Session`，禁止把 `Runtime` 称为 `Harness`。
6. 禁止破坏已有原生控件保留机制（折叠面板或切到设置页时不得销毁正在运行的 PTY 终端或 WebView 导航历史）。

## Consequences

* **`Janus.App`**：进入分阶段重构（详见 [UI 架构重构路线图](../plans/ui-redesign-roadmap.md)）；Phase 1–4 完全在 `Janus.App` 与 `Janus.App.Tests` 内完成，不改 `Janus.Ahp`、`Janus.Host`、`Janus.Runtime`、`Janus.Protocols.Acp` 与 `rollout.jsonl`。
* **`Janus.App.Tests`**：高耦合 DOM 结构断言（如硬编码 `Content = ">_"`、固定 6 个 `tabButton`、2 列旧 Composer 布局）随各阶段迁往基于 `AutomationProperties.Name` 与纯投影模块的稳定契约；全部 `ShellWalkthroughTests` 与 `CustomizationsTests` 的业务语义及无障碍名称契约持续保持绿色。
* **`Janus.Host` / `Janus.Ahp` / `Janus.Runtime`**：Phase 1–4 零改动；仅在可选 Phase 5 引入实时 Token / 缓存命中 / 吞吐遥测时，以向后兼容的只读字段扩展 `Turn` 投影，不改变既有 `rollout.jsonl` 兼容性与 ACP v1 契约。
* **仓库治理**：根目录 [AGENTS.md](../../AGENTS.md) 将本 ADR 与 [docs/ui-architecture.md](../ui-architecture.md) 登记为 UI 开发的强制约束入口。
