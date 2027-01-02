# Janus 桌面 UI/UX 架构与设计系统规范

> **权威状态**：Normative · 配套 [ADR-0007](adr/0007-ui-ux-architecture-and-design-system.md)，约束 `src/Janus.App/` 及 `tests/Janus.App.Tests/` 的所有设计与实现。  
> **前置架构边界**：[CONTEXT.md](../CONTEXT.md)（领域术语）、[ADR-0001](adr/0001-ahp-host-acp-adapters.md)（AHP 权威真相）、[ADR-0002](adr/0002-thread-turn-item.md)（Session/Turn/Item）、[ADR-0003](adr/0003-one-runtime-two-modes.md)（单 Runtime 多 Mode）、[ADR-0004](adr/0004-maf-fsharp-not-fork-codex.md)（F# 纯状态 + FuncUI）、[ADR-0006](adr/0006-customizations-declarative-plugins-and-primitives.md)（Customizations 统一管理面）。

---

## 1. 核心设计原则与术语约束

### 1.1 五项核心原则

1. **画布优先（Canvas First）**：对话画布永远是视觉中心与阅读主体；导航、工作台、终端、设置均为可收起或低干扰的辅助层，绝不让按钮墙与边框盒抢占注意力。
2. **层级代替边框（Layering Over Borders）**：深色与浅色界面主要依靠低对比度的**表面明度阶梯**建立结构层次，仅在必要分割与聚焦态使用极细低透明边框（Hairline），禁止对列表项、按钮胶囊、过程卡片做多层嵌套描边。
3. **时间线叙事真实（Chronological Narrative Truth）**：`Turn` 内的输出必须严格按 `Item` 产生的时间顺序呈现；过程细节（推理、读文件、命令、工具调用）在相邻文本之间折叠为静默单行节拍，不破坏 Agent 边查边说、边改边验的叙事节奏。
4. **渐进披露（Progressive Disclosure）**：默认界面保持极简扫描密度（单行对话项、无框输入控件、悬停显现的操作图标、默认收起的终端与工作台）；完整执行明细由 `轨迹` 视图承载，结果与产物由右侧工作台承载。
5. **单一权威真相（Single Authoritative State）**：`Janus.App` 只是 AHP Client；`对话` 与 `轨迹` 视图、变更条、侧栏徽标均是从同一份 AHP `HostState` 快照派生的纯视图投影，严禁维护第二份消息副本、直接订阅 `RuntimeEvent` 或在 UI 层扫描文件系统。

### 1.2 术语与中文外壳契约

所有 UI 文案必须严格遵守 [CONTEXT.md](../CONTEXT.md)，并统一消灭历史中英混杂残留：

| 领域概念 | 界面显示文案 | 禁止写法 |
| :--- | :--- | :--- |
| `Session` | **对话**（如「+ 新对话」「重命名对话」「删除对话」） | 会话、Session、Chat、Delete thread |
| `Steer` | **追加**（运行中有输入时的发送意图） | 打断、Interrupt（仅用于中断操作） |
| `Mode` | **模式**；具体值保持英文 **`Coding`** / **`CoWork`** / **`External`** | 编码模式、协作模式、Plan/Default 混充 Mode |
| `WorkMode` | 保持英文短标签 **`Code`** / **`Plan`** / **`Ask`** | 与顶层 `Mode` 混淆 |
| `Pin` / `Archive` | **置顶** / **取消置顶**；**归档** / **取消归档** | Pin / Unpin / Archive / Unarchive |
| `Fork` / `Rollback` / `Compact` | **Fork** / **回退** / **压缩上下文** | 分叉指针、删除历史 |
| `Trace`（UI 投影） | **轨迹**（纯客户端投影，非领域持久化实体） | 控制台、Console（旧只读日志面板已退役） |
| `Customization` 原语 | **Customizations**、**Plugin**、**Rule**、**Skill**、**MCP**、**Hook**、**Memory** | 将 Customizations 等同于 Plugin |
| `Runtime` | 内部用 `Runtime`；界面面向用户无需暴露引擎词 | Harness（外部参考产品名除外） |
| 助手回复前缀 | **无前缀**（直接渲染正文） | `● Janus`、`Agent:`、`You:` |
| 模型选择器标签 | 直接显示模型名与精简思考级别（如 `DeepSeek V4.1 · High`） | `模型 · DeepSeek...` 冗余前缀 |

---

## 2. 空间架构与窗口骨架

### 2.1 窗口形态（集成无边框标题栏）

- 主窗口（`MainWindow`）启用 Avalonia 集成标题栏：
  - `ExtendClientAreaToDecorationsHint = true`
  - `ExtendClientAreaTitleBarHeightHint = 40.`（Windows / Linux / macOS 统一安全高度）
- 左侧栏顶部与主画布顶栏顶部共享同一 40px 标题栏高度带：
  - 主窗口保留任务栏标题，隐藏 Fluent 窗口装饰中的重复标题文字。左侧栏负责显示 Janus 品牌。
  - 顶栏只在鼠标按下事件冒泡且子控件未处理时启动窗口拖动，保证按钮和标题编辑框优先响应。
  - Windows 下靠右的顶栏（主画布、工作台或窄窗独占的侧栏）使用 `Theme.windowsCaptionInset` 预留 153 个逻辑像素，容纳最小化、最大化、关闭和间隔。macOS 左上角保留 72 个逻辑像素的交通灯安全区。
- 默认窗口尺寸：`1360 × 840`，最小尺寸：`640 × 560`。

### 2.2 四区空间布局图

```text
┌───────────────────────┬─────────────────────────────────────────────┬──────────────────────────┐
│ [Janus]       [🔍][⋯] │ [◧] 分析项目现状  Coding·Code  📁Janus  ⋯ ▸_ ◨ │ 变更 │ 文件 │ 计划 │ 浏览器 │
│ ┌───────────────────┐ │ 对话  轨迹(5)                               │──────────────────────────┤
│ │   + 新对话    ▾   │ │ ────                                        │  src/Janus.App/Shell.fs  │
│ └───────────────────┘ │                                             │  +42 -18               ▾ │
│  ❖ Customizations  •  │               ┌──────────────────────────┐  │  @@ -10,6 +10,12 @@      │
│  ◈ 提供商             │               │       点评以下当前项目     │  │  ...                     │
│ ───────────────────── │               └──────────────────────────┘  │                          │
│ 工作区         [⊕][⇅] │  ◎ 已完成分析                               │                          │
│ ▾ Janus               │  先核对当前仓结构与测试基线，再梳理问题。     │  (右侧工作台默认折叠)      │
│   ┌─────────────────┐ │  ⌘ 已读取文件并执行了命令 · 3 步             │  (Ctrl+Alt+B 开关)       │
│   │ 分析项目现状  ● │ │  结构已确认，正在补充设计约束文档。          │                          │
│   └─────────────────┘ │  ▸ 正在写入文档，耗时 8 秒…                  │                          │
│     修复 MCP 清理     │                                             │                          │
│ ▸ Maki                │          ┌───────────────────────────────┐  │                          │
│ ▸ CoWork              │          │ 📄 2 个文件已变更 +42 -18 查看 │  │  (仅存在 Changeset 时显) │
│                       │          ├───────────────────────────────┤  │                          │
│                       │          │ 描述任务，输入 /skill 调用技能…│  │                          │
│                       │          │                               │  │                          │
│                       │          │ +  Code▾  默认审批▾   Model▾ ↑│  │                          │
│                       │          └───────────────────────────────┘  │                          │
│                       │            1 轮 5 步 · 8 秒 · 1M 上下文     │  (微型遥测行)             │
│ ───────────────────── ├─────────────────────────────────────────────┤                          │
│ ⚙ 设置         [☀][⌘] │ 终端 · pwsh · C:\Code\Skymly\Janus    [↻][×]│  (底部 PTY 抽屉默认折叠)  │
│                       │ PS C:\Code\Skymly\Janus> _                  │  (Ctrl+J / Ctrl+` 开关)  │
└───────────────────────┴─────────────────────────────────────────────┴──────────────────────────┘
   左侧统一侧栏 (248px)              中央主画布 (flex, ≥520px)              右侧工作台 (400px, 可选)
```

### 2.3 区域尺寸、默认状态与响应式规则

| 区域 | 默认状态 | 默认尺寸 | 最小 / 最大约束 | 快捷键 | 状态作用域 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **左侧统一侧栏** | 展开 | `248px` | `200px` – `340px`（可拖） | `Ctrl+B` | 本窗口（持久化 `ui-rail.json`） |
| **中央主画布** | 常驻 | 弹性填满 | 最小宽度 `520px`；内容列最大 `760px` | — | — |
| **右侧工作台** | 折叠 | `400px` | `300px` – `560px`（可拖） | `Ctrl+Alt+B` | 本窗口 |
| **底部 PTY 终端** | 折叠 | `220px` | `120px` – `min(420px, 45% 窗高)`（可拖） | `Ctrl+J` 或 ``Ctrl+` `` | 本窗口 |

**响应式降级规则（窗口宽度 `W`）**：
- `W >= 1180px`：允许左栏 + 中央画布 + 右侧工作台三栏同屏。
- `820px <= W < 1180px`：若同时打开左栏与右栏导致中央宽度 `< 520px`，自动按比例收窄侧栏至最小宽，仍不足时优先收起未刚激活的另一侧栏。
- `W < 820px`（紧凑窗口模式）：打开侧栏或右侧工作台时以全宽覆盖层/单栏切换展示，确保输入区与阅读列永不被挤碎。
- **原生控件保活不变量**：折叠侧栏/右侧工作台/底部终端或切换至全屏 `设置` 视图时，**必须保留底层控件在视觉树中（以宽度/高度 0 或 `IsVisible = false` 隐藏）**，严禁销毁活跃的 `TerminalControl` PTY 进程或 `NativeWebView` 导航历史。

---

## 3. 视觉设计系统与令牌规范

### 3.1 语义色彩令牌（`Design/Tokens.fs` 唯一真源）

彻底移除旧版偏绿暗灰底色（`#0E1114`/`#14181D`）与大面积翡翠绿边框/选中填充（`#2E8B6E`/`#1D352D`），改为**纯净中性炭黑 / 纸白阶梯 + 冷静蓝主强调色**：

| 语义令牌 | 深色模式（Dark） | 浅色模式（Light） | 使用场景与约束 |
| :--- | :--- | :--- | :--- |
| `CanvasBg` | `#151619` | `#FFFFFF` | 主画布、对话流、标题栏背景 |
| `SidebarBg` | `#111214` | `#F7F7F9` | 左侧统一侧栏、右侧工作台、底部终端底板 |
| `SurfaceRaised` | `#1E2025` | `#FFFFFF` | 浮动输入框、代码卡片、表格容器、卡片底面 |
| `SurfaceHover` | `#252830` | `#EFEFF3` | 按钮/列表行/图标悬停态背景 |
| `SurfacePressed` | `#2D313B` | `#E4E6EC` | 按压态背景 |
| `SurfaceSelected` | `#262A34` | `#EAECEF` | 侧栏当前选中对话、激活分段页签背景（中性提亮，无绿底） |
| `SurfaceOverlay` | `#22252C` | `#FFFFFF` | Flyout、ContextMenu、CommandPalette、ToolTip、Modal |
| `CodeBg` | `#121317` | `#F5F6F8` | 代码块、Diff 区域、终端背景 |
| `InlineCodeBg` | `#262932` | `#EDEEF2` | 行内代码背景 |
| `BorderHairline` | `#22242B` | `#E7E8EC` | 区域间微弱分割线（极低存在感） |
| `BorderSubtle` | `#2B2E37` | `#DCDDE4` | 浮动输入框、代码框、审批卡片默认 1px 边界 |
| `BorderStrong` | `#3B404D` | `#C5C8D2` | 悬停态输入框、滚动条滑块、强调分割线 |
| `TextPrimary` | `#ECEEF2` | `#16181D` | 正文、标题、核心控件文本 |
| `TextSecondary` | `#A7AEBC` | `#4B5160` | 次级标签、摘要行、工作区组名 |
| `TextMuted` | `#727988` | `#7A8191` | 占位符、时间戳、微型遥测、未激活图标 |
| `TextDisabled` | `#4E5462` | `#B0B6C3` | 禁用控件文本与图标 |
| `TextOnAccent` | `#FFFFFF` | `#FFFFFF` | 强调色圆形主按钮内图标/文字 |
| `Accent` | `#3B82F6` | `#2563EB` | 冷静蓝：发送按钮、激活下划线、焦点环、进行中链接 |
| `AccentHover` | `#2563EB` | `#1D4ED8` | 主 CTA 悬停态 |
| `AccentSoft` | `#1A2740` | `#EBF2FF` | 轻强调胶囊（仅用于极少数信息型状态，禁大面积铺底） |
| `UserBubbleBg` | `#262932` | `#F0F2F6` | 用户消息气泡（无框或 `BorderHairline`，克制沉静） |
| `Success` / `SuccessSoft` | `#34D399` / `#132B24` | `#059669` / `#E6F7F0` | 运行成功、已信任、连通性正常 |
| `Running` / `RunningSoft` | `#60A5FA` / `#17253D` | `#2563EB` / `#EBF2FF` | 运行中脉冲指示、实时耗时文字 |
| `Warning` / `WarningSoft` | `#F59E0B` / `#2E2313` | `#B45309` / `#FEF3DC` | 待审批卡片、排队提示、待确认信任 |
| `ApprovalBg` / `ApprovalBorder` | `#261F14` / `#A16207` | `#FFF8E8` / `#D97706` | 待决审批高优先级卡片 |
| `Danger` / `DangerSoft` | `#F87171` / `#331B1E` | `#DC2626` / `#FEECEC` | 失败、拒绝、高危操作、删除 |
| `DiffAddBg` / `DiffAddText` | `#13291E` / `#4ADE80` | `#E6F7ED` / `#15803D` | Diff 新增行背景与 `+N` 统计 |
| `DiffDelBg` / `DiffDelText` | `#30171B` / `#F87171` | `#FDECEC` / `#B91C1C` | Diff 删除行背景与 `-M` 统计 |
| `Scrim` | `#80000000` | `#48000000` | 模态遮罩（命令面板、弹窗） |

> **阴影令牌（动态随主题更新）**：
> - `ShadowOverlay`：Dark `0 10 28 #66000000`；Light `0 8 24 #22101828`。
> - `ShadowComposer`：Dark `0 4 16 #38000000`；Light `0 2 12 #14101828`。
> - `FocusRing`：`Spread=2`, `Accent` at `22%` alpha。
> - **强制要求**：`Theme.applyToApplication` 切换深浅主题时，必须同步更新所有阴影资源，修复旧版 `livePalette.Elevation` 切换浅色不刷新的缺陷。

### 3.2 字体与排版阶梯

- **UI 字体栈**：`Segoe UI Variable Text, Inter, Segoe UI, Microsoft YaHei UI, sans-serif`
- **标题字体栈**：`Segoe UI Variable Display, Inter, Segoe UI, Microsoft YaHei UI, sans-serif`
- **等宽代码字体栈**：`Cascadia Code, JetBrains Mono, Consolas, Menlo, monospace`

| 层级 | 字号 | 字重 | 行高 | 用途 |
| :--- | ---: | :--- | ---: | :--- |
| `Display` | `24px` | SemiBold | `32px` | 空状态主标题 |
| `Title` | `15px` | SemiBold | `22px` | 顶栏当前对话标题、设置页分区主标题 |
| `Section` | `13px` | SemiBold | `18px` | 侧栏分组头、设置卡片头、工作台头 |
| `Body` | `14px` | Regular | `22px` | 对话正文、用户消息、输入框文本 |
| `Control` | `13px` | Medium / Regular | `18px` | 侧栏对话行、导航项、按钮、菜单项 |
| `Caption` | `12px` | Regular | `17px` | 过程活动节拍、输入框幽灵选择器、次级说明 |
| `Micro` | `11px` | Regular / Medium | `15px` | 微型遥测栏、状态徽标、Diff 行号/统计、快捷键标签 |
| `Mono` | `12px` | Regular | `18px` | 代码块、Diff 行、文件路径、命令/工具参数、终端（13px） |

### 3.3 间距与圆角阶梯（4px 基准栅格）

- **间距**：`Space1 = 4`、`Space2 = 8`、`Space3 = 12`、`Space4 = 16`、`Space5 = 20`、`Space6 = 24`。
- **圆角**：
  - `RadiusXs = 4`（快捷键 badge、极小标签）
  - `RadiusSm = 6`（图标按钮、下拉菜单行、状态胶囊）
  - `RadiusMd = 8`（侧栏对话行、常规按钮、工作台卡片、代码块）
  - `RadiusLg = 12`（审批卡片、设置卡片、命令面板容器）
  - `RadiusBubble = 16`（用户消息气泡）
  - `RadiusComposer = 18`（中央浮动输入框容器）
  - `RadiusFull = 999`（圆形发送/停止按钮、圆点状态指示、开关轨道）

### 3.4 图标系统规范（单一真源 `Design/Icons.fs`）

- 合并原分散在 `Theme.fs`（10 个）与 `Icons.fs`（25 个）的全部矢量路径至单一 `Design/Icons.fs`。
- 统一采用 `16 × 16` 逻辑画布、`StrokeThickness = 1.5`、`PenLineCap.Round`、`PenLineJoin.Round`。
- 规定四档标准渲染尺寸：`12px`（折叠箭头/行内微图标）、`14px`（输入框/列表辅助图标）、`16px`（顶栏/侧栏导航图标）、`18px`（主动作图标）。
- **颜色绑定禁令**：禁止像旧版 `Icons.template` 一样硬编码 `Theme.current().TextSecondary`；图标描边必须继承宿主 `Foreground` 或显式绑定语义 `DynamicResource`，确保按钮禁用（`:disabled`）与悬停态颜色正确联动。

### 3.5 Avalonia 样式优先级与控件类契约（`Design/Styles.fs`）

将原散落在 `Program.fs`（250 行）和 `Shell.fs` 内联属性中的样式统一收口至 `Design/Styles.fs`，并遵守三条铁律：

1. **禁止内联覆盖伪类**：凡通过样式类管理 `:pointerover` / `:pressed` / `:disabled` / `:focus-visible` 的控件（如按钮、分割条、开关、侧栏行），**严禁**在视图代码中使用内联 `Button.background` / `Border.background` 覆盖同一属性；状态切换只能通过切换语义 CSS 类（如 `nav-row` ↔ `nav-row-active`、`icon-toggle` ↔ `icon-toggle-active`）完成。
2. **禁止覆盖全局 `TextBox` 底色污染**：仅给标准表单输入框定义 `.field-input` 样式类，透明输入区使用 `.composer-input`，禁止用无差别 `OfType<TextBox>()` 强加 `SurfaceElevated` 导致卡片内输入框突兀。
3. **命令式控件动态资源绑定**：`WorkspaceFiles`、`WorkspaceToolsPane`、`ProviderEditor`、`ProviderSetup`、`ProviderUsageView`、`McpCredentialEditor` 等命令式 Avalonia 控件必须使用 `DynamicResourceExtension("Janus*Brush")` 绑定前景色、背景色、边框色与窗口背景，严禁在构造函数中读取一次性 `Color` 或硬编码 `Brushes.IndianRed` 等系统常量。

**标准样式类矩阵**：
`btn-primary`（蓝色实心主操作）、`btn-cta-circle`（32×32 圆形发送/停止）、`btn-ghost`（无框透明轻按钮，用于输入框和顶栏）、`btn-subtle`（轻填充无强框按钮，用于次要操作与 `+ 新对话`）、`btn-icon`（30×30 正方形图标按钮）、`btn-danger`（破坏性操作）、`nav-row` / `nav-row-active`（侧栏与设置导航行）、`hover-accessory`（父容器 `:pointerover`/`:focus-within` 显现）、`tab-underline` / `tab-underline-active`（顶栏下划线视图切换）、`splitter-v` / `splitter-h`（侧栏与底部拖拽条）。

---

## 4. 核心表面与组件交互规范

### 4.1 左侧统一侧栏（`Views/SidebarView.fs`）

对齐 DeepSeek Harness 的单侧栏信息架构，严格遵循 `CONTEXT.md` 术语：

1. **顶部品牌行（高度 40px，与窗口标题栏对齐）**：
   - 左：极简 `Janus` 标识字标（无绿点，无 18px 巨大“对话”标题）。
   - 窄窗展开侧栏时，右侧显示返回对话按钮。
2. **主创建区**：
   - 全宽圆角按钮 **`+ 新对话`**（`height: 34px`, `btn-subtle`, `Ctrl+N`）。
   - 若用户需要按 `Mode`（`Coding` / `CoWork` / `External`）新建，在按钮右侧以极轻分割竖线附带一个 28px 下拉触发区（或默认沿用首选 `Mode`，不拆成两个并排带框盒子）。
3. **顶层快捷导航区（最多 2–3 项，单行 30px，`nav-row`）**：
   - **`Customizations`**（点击直达 `Settings → Customizations`；若存在待确认 MCP/Hook 信任或配置诊断，右侧显示克制琥珀圆点）。
   - **`提供商`**（点击直达 `Settings → Providers`；若当前无可用模型，右侧显示轻量提示点）。
   - 底部通过一条极细 `BorderHairline` 与下方工作区树分隔。
4. **工作区与对话树区（可滚动）**：
   - 工作区列表上方固定显示「工作区」，右侧依次是搜索（`Ctrl+Shift+F`）、排序与筛选、添加工作区。工作区与对话可独立排序。侧栏添加文件夹只保存到列表，保留当前对话的工作区。
   - **搜索展开框与筛选条**：仅在点击搜索或激活筛选时展开，平时完全隐藏，保持零视觉干扰。
   - **工作区组头（height: 28px）**：折叠箭头（12px）+ 文件夹图标（13px）+ 文件夹叶名（12.5px `TextSecondary`）；仅在悬停时显现右侧 `+`（在此工作区新建对话）与 `⋯`（置顶/上下移动/归档全部/移除）；工作区折叠且内部有运行中或待审批对话时，右侧显示 6px 状态圆点。
   - **单行对话项（默认高度 30px，关键改造点！）**：
     - **默认仅渲染一行**：左侧 12px 缩进 + 对话标题（13px, 单行省略）+ 右侧按需状态（仅在运行中显示动画/蓝点「运行中」、待审批显示琥珀「待审批」、排队显示「排队」、失败显示红点「失败」；空闲对话**不显示任何徽标或圆点**！）。
     - 选中态使用 `SurfaceSelected` 圆角 8px 柔和填充，**移除旧版硬边框与左侧 3px 绿色竖条**。
     - 悬停时右侧浮现 `⋯` 按钮（替换状态徽标位置），右键支持完整菜单：`置顶 / 取消置顶`、`重命名`、`归档 / 取消归档`、`删除对话`。
     - 原有的多属性第二行（更新时间/模式/轮次/分支来源）改为**默认关闭**（`RailState.defaults.VisibleProperties = Set.empty`），保留为 `设置 → 侧栏` 中的进阶开关供重度用户按需开启。
   - 置顶与最近分区保持紧凑，仅在有内容时出现。
5. **底部操作区（height: 44px，顶部 `BorderHairline`）**：
   - 左：`⚙ 设置`（`btn-ghost`, `Ctrl+,`）；
   - 右：主题切换图标（深/浅）、命令面板图标（`Ctrl+K`）。

### 4.2 主画布顶栏与双视图切换（`Views/TitleBarView.fs`）

1. **主标题行（height: 40px，无硬底边框，融入主画布）**：
   - 左：
     - 侧栏开关图标（`Ctrl+B`，仅在侧栏收起或悬停时呈现背景，**禁止常驻绿底方块**）；
     - 只读的 `Session` 标题（15px SemiBold，超长截断，悬停显示全文）。通过「⋯ → 重命名对话」进入内联编辑；
     - 轻量化环境副标签（无边框、12px `TextMuted`）：`Coding`（或 `CoWork` / `External`）` · ` 可点击的工作区叶名按钮（hover 显现轻微背景，点击选择工作区文件夹）。
   - 右（Windows 预留窗口控制按钮安全间距）：
     - `⋯` 对话操作菜单（重命名、置顶、归档、从最近完成轮次 Fork、回退最近一轮/两轮、压缩上下文、管理此对话授权与 Customizations、选择工作区、删除对话）；
     - 底部 PTY 终端开关图标（`Ctrl+J` / ``Ctrl+` ``，`icon-toggle-active` 表示已展开）；
     - 右侧工作台开关图标（`Ctrl+Alt+B`，有文件变更时角标显示极小数字）。
2. **视图切换子行（height: 32px，仅在选中 `Session` 时显示，底部 1px `BorderHairline`）**：
   - 左对齐下划线页签（对齐 DeepSeek Harness）：
     - **`对话`**（默认激活，底部 2px `Accent` 下划线）
     - **`轨迹`**（当该 `Session` 存在过程项时后缀极轻数量如 `轨迹 12`）
   - 同一窗口内每个 `Session` 可在 `对话` 与 `轨迹` 间零延迟切换，视图状态仅活在本窗口（不进 AHP）。

### 4.3 对话流（`对话`）与轨迹视图（`轨迹`）

#### A. 对话流（`Views/ConversationView.fs` + `Views/ConversationTimeline.fs`）

- **居中阅读列**：`max-width: 760px`，左右留白 `24px–32px`，`Turn` 间距 `20px`，`Turn` 内段落间距 `10px`。
- **用户消息（`UserMessage`）**：
  - 右对齐圆角气泡（`max-width: 620px`, `RadiusBubble = 16px`, `UserBubbleBg`, 无边框或 `BorderHairline`, 内边距 `14px × 10px`）。
  - 气泡下方右侧在悬停时浮现极轻辅助行（复制图标 + 时间戳，若存在）。
- **助手正文（`AgentMessage`）**：
  - 直接平铺于主画布，**彻底移除 `● Janus` 圆点与标题栏**。
  - `MarkdownView` 延续支持 H1–H4、粗体/斜体/删除线/行内代码/安全 `http(s)` 链接、代码块（带语言标签与悬停复制按钮）、嵌套列表与任务清单、圆角暗底表格、引用块、分割线与流式未闭合围栏。
- **核心算法约束：按时间交错的静默活动节拍（Activity Beat）**：
  - `ConversationTimeline.segment (blocks: ItemView.Block list)` 严格按 `Turn.Items` 顺序扫描，**绝对禁止按角色重新排序**。
  - **叙事锚点**（独立渲染，打断相邻节拍合并）：`UserText`、`AgentText`、`PlanView`、未决 `ApprovalView`（锚定于输入框上方）。
  - **静默过程项**（相邻出现时合并为一个可折叠的 `ActivityBeat`）：`Thought`、`CommandLine`、`FileEdit`、`ToolUse`、`Compact`、已决 `ApprovalView`。
  - **单行静默摘要规则**（无外框大卡片，仅 12px `TextMuted` 图标 + 语义短句 + 悬停展开箭头）：
    - 单项 `Thought`：`已完成分析`（进行中：`正在思考…`）
    - 单项 `CommandLine`：`运行了命令 · <首段命令>`（进行中：`正在运行命令…`）
    - 单项 `FileEdit`：`修改了 <路径>` + 内联 `+N -M` 彩色微标
    - 单项 `ToolUse`（若 `server = "customizations"`）：语义化展示如 `已加载 Skill · <id>`、`已读取 Memory`、`已执行 Hook · <name>`；其他 MCP 工具展示 `已调用工具 · <server>/<name>`
    - 单项 `Compact`：`已压缩上下文`
    - 连续多项同类或混合过程项：自动聚合为自然摘要（如 `已读取文件并执行了命令（3 步）`、`已调用 4 次工具`、`已修改 2 个文件 (+14 -4)`），展开后以极简左竖线缩进列出每一步（不套多层卡片框），底部附 `在轨迹中查看 →` 跳转链接。
  - **进行中实时节拍**：当 `Turn.Status = InProgress` 且最后一个节拍包含运行中项时，在流尾展示一行冷静蓝微脉冲行（如 `▸ 正在执行命令，已耗时 12 秒…`）。
- **计划卡片（`PlanView`）**：保留干净的圆角列表与进度条，去冗余外框色，仅用 `SurfaceRaised` + `BorderHairline`。
- **Turn 尾部操作条**：
  - 取代常驻文字按钮：改为仅在悬停（或当前最后一条已完成 Turn 的低透明态）显示的极轻图标条：`复制`、`Fork`、`重试`，附 `ToolTip` 与 `AutomationProperties.Name`。
- **待决审批卡片（Pending Approval）**：
  - 依然作为视觉优先级最高的交互表面，锚定于输入框正上方（`max-height: 220px`，`ApprovalBg` + 1.5px `ApprovalBorder`，`RadiusLg`）。
  - 按钮区：`允许一次`（`btn-primary`）、`本轮允许同类操作`、`本对话允许同类操作，含后续轮次`（`btn-subtle`）、`拒绝`（`btn-danger`）。标明「仅本次」的操作只提供单次允许和拒绝。支持键盘焦点后 `Enter` 接受 / `Esc` 拒绝。
- **空状态（Empty State）**：
  - 无任何 `Session` 时：居中简洁标题 + 工作区选择 + 模式选择 + `新建对话`。
  - 已选空 `Session` 时：居中简洁问候 + 3 张轻量横向建议卡（`SurfaceRaised` + `BorderHairline`，悬停微亮）。

#### B. 轨迹视图（`Views/TraceView.fs`）

`ModelAttempt` 的分层统计由 `TurnActivity` 投影，接收字节、解析帧、SDK 更新和正文不是同一状态；等待时间只在客户端递增。`janus.checks/Evidence` 的首行用于对话摘要，完整证据仍在轨迹和可复制回复里。`Frame` 有合法留存引用时显示「查看验收原图」，由 `WorkbenchActions` 异步请求 Host，并在响应后复核选中的对话及原 Turn。只在查看窗口存活期间持有位图，不扫描路径、不持久化第二份图片或消息。

取代旧版底部只读控制台，成为同一 `Session` 的**全量过程可观测视图**：
- 顶部轻量筛选胶囊：`全部`、`推理`、`命令`、`文件变更`、`工具 / MCP`、`审批`、`Customizations`。
- 按 `Turn` → 原始 `Item` 顺序展示结构化时间轴，完整呈现命令原文、JSON 工具参数、截断输出、内联 `DiffView`、审批决策与来源（`AutoApproved` / `AssistApproved` / `Accepted` / `AcceptedForTurn` / `AcceptedForSession` / `TurnGrant` / `ThreadGrant` / `ModeGrant` / `FullAccess` / `Declined`）、Hook/Skill/Memory 操作记录与一键复制按钮。
- 严格只读投影自 AHP `Session.Turns`，零额外持久化。
- 对话和轨迹在选中后按需挂载。轨迹保留全部条目引用，虚拟列表只为可见区域生成控件。筛选保留原顺序及各轮标题。逐条复制读取当前 Item 的完整内容。
- 窗口按 Session 和视图记录条目标识、相对位置、滚动偏移与底部跟随状态。每种筛选独立恢复。切换 Session 释放旧视图，回滚移除了锚点时按可用范围恢复偏移。回到底部使用独立布局行。
- 执行终态、最近任务快照、当前局部计划和原目标核验分别显示。中断卡提供中文摘要与可复制的脱敏详情。继续和重试均携带当前 Turn 标识，详见[恢复与工作区审阅](recovery-and-review.md)。

`TurnActivity.fs` 从同一组 `Turn.Items` 投影当前活动、计划更新时间和模型尝试。审批等待优先。命令运行、后台服务、请求、接收输出和退避分别显示。无新活动时显示「执行中」。计划项勾选只影响计划进度。计划时间取最后一条有效更新，过期提醒保留原更新时间。

模型等待与接收状态显示步骤编号。收到数据后会显示请求耗时和已报告的输出 Token，尚未收到用量时显示更新次数。连续 5 秒没有新数据时，界面沿用现有活动时钟显示等待时间或距上次更新的秒数；时钟刷新不生成新的轨迹。轨迹保留逐次尝试的耗时、首个更新耗时和输出量，遥测详情标明最近请求与耗时最长的已记录请求。

对话和轨迹共用核验状态：明确失败的检查显示「失败」，跳过检查和证据不完整显示「未核实」。`ReviewNeeded` 和 `Evidence` 显示「核验汇总」，不重复计数。折叠标题统计整段所有阶段，展开后分阶段展示。折叠标题和任务板遥测详情使用 `Evidence` 首行；可复制回复保留具体范围、未解决行为与交付正文。计划完成、Turn 结束和检查通过独立展示。继续入口与 Host 共用 `JanusHost.CanContinue`。当旧失败已有充分复测依据时，在最新回复下方和遥测详情展示 `JanusHost.VerificationReconciliation` 提供的历史复核说明，保留当时的回复和轨迹，界面不读盘或执行命令。

新调用使用 `op:<32 位 GUID>` 关联工具、命令、检查等 Item；界面按操作统计，有明确失败时同次未核实项不再加总。进度更新沿用相同 Item，独立重试使用新标识。主动停止与拒绝单列状态，模型尝试有独立计数。没有关联的历史命令与工具按 Item 逐条统计并提示旧口径。轨迹反映每次尝试，当前仍待解决的检查以回复中的验证记录为准。

遥测摘要支持折行，展开后详情限高滚动。摘要中的「本轮」只计当前代理的当前轮次。详情另列主代理累计、关联子代理累计和对话累计。缓存命中率用累计命中输入除以累计输入，显示一位小数。命中已包含在输入中。确认未命中显示 0.0%，缺失用量标明部分或未知。

分页时，Gateway 随子对话目录行发送用量汇总，随所选对话的历史页发送更早轮次的汇总及仍关联的子对话标识。翻页时替换页外汇总，避免重复计数。该投影不带消息正文、工具参数或提供商凭据，也不改变文件归属。回滚移除的委派和无关工作区不计入累计。

轨迹和最近请求详情同时展示提供商报告的缓存命中量，以及与前一次尝试共享的消息前缀长度、首次变化位置和类型。位置按 Runtime 发给 SDK 的消息从 1 开始计数。指令和工具定义的变化单独标记。该诊断只记录计数和类别，无法推算服务端命中量。旧记录缺少前缀信息时只显示已有数据。

轨迹轮次标题下和遥测详情使用同一份 `TurnUsage.Metrics.Timing` 快照。审批等待只计实际请求人工决策的时间；模型等待计主模型各次请求与流式接收，不含重试退避；工具执行按批次经过时间计，并行不累加，扣除审批等待。总耗时还含整理上下文、退避、复核和收尾钩子等开销。即使最后一次模型请求在报告用量前失败或取消，也会更新耗时，保留此前已报告的用量。旧记录缺字段或时长不合理时不显示分项，不根据消息时间戳猜测。

#### C. 验收、等待与变更

`GoalProgress.deliveryStatus` 与任务板分开展示计划完成、运行中、已中断、待核对、此前通过、未声明和已声明检查通过。结论来自相同目标的 `janus.checks/Evidence` 和原继续规则。`TurnActivity` 读取同一尝试的分层时间，区分正文缓冲、回复发布和未知的客户端显示时间。`Inspector.finalReview` 按 Session 和末次 Turn 的 Item ID 读取 Host 收尾摘要。「变更」优先显示当前版本的手动核对结果。界面不重新执行工具或根据完成勾选推断验收。

### 4.4 输入区、变更浮标与微型遥测栏（`Views/ComposerView.fs`）

中央底部的视觉层级自上而下依次为：

1. **待决审批卡片**（仅存在未决审批时出现，见 4.3）。
2. **轻量变更条（Changeset Summary Strip，借鉴 Devin Desktop）**：
   - 仅当当前 `Session` 存在 `Changeset` 文件且用户未手动折叠时，紧贴浮动输入框顶部（或以一体式顶帽衔接）显示一行 32px 紧凑条：
   - 显示历史涉及的去重路径数及逐轮已应用补丁合计。主对话包含仍关联的子代理变更时在摘要上标明，展开后列出变更来源和轮次。拒绝和提议只进入轨迹。
   - 右：`查看变更`（点击直接展开右侧工作台并切至 `变更` 页签）+ `×` 收起按钮。
3. **运行中 / 排队提示条**：
   - 仅在 `ActiveTurn.IsSome` 或 `QueuedText` 非空时显示于输入框内部顶端，柔和 `RunningSoft` / `WarningSoft` 单行条（含 `移除首条` / `清空`）。
4. **浮动输入框容器（`max-width: 760px`, `RadiusComposer = 18px`, `SurfaceRaised`, 1px `BorderSubtle`；`:focus-within` 切换为 `BorderFocus` + `FocusRing`）**：
   - 输入框上方共用一个补全列表。开头的 `/` 搜索内置命令，`$` 和 `/skill` 选择 Skill 并在首行写入 `/skill <id>`，保留已有草稿。搜索使用光标前的词片段，确认时替换完整词，保留后续正文。
   - `@` 列出工作区文件与其他未归档主对话，优先展示同工作区的对话。文件只插入相对路径，含空格时加双引号。对话引用将标题、ID 和最近已完成 Turn 的用户消息与回复摘录写入草稿，发送前可编辑。
   - 工作区文件由 Host 按目录限量枚举。达到扫描上限时显示提示，可输入 `@src/` 等相对目录重新搜索。关闭菜单或切换对话后，丢弃未完成请求的结果。
   - 补全列表打开时，`↑` / `↓` 选择候选，`Enter` / `Tab` 确认，`Esc` 关闭。加载中或无匹配时，单按 `Enter` / `Tab` 只关闭列表并保留草稿。
   - 多行透明 `TextBox`（`minHeight: 42px`, `maxHeight: 168px`），保留全部快捷键：`Shift+Tab` 切 `WorkMode`、`Enter` / `Ctrl+Enter` / `Ctrl+Shift+Enter` 按 `EnterToSend` 发送或排队、空输入按 `↑` 恢复上一条草稿。
   - **单一无框工具底栏**（全面取消边框胶囊墙，改用 `btn-ghost` 28px 高无框控件）：
     - **左侧**：
       - `+` 图标按钮（快捷触发 `/skill` 列表、查看可用能力或切换工作区）；
       - 空白主对话在输入框左上方并排显示工作区下拉与模式下拉（`Code` / `Ask` / `Plan` / `CoWork`，External 不显示）。工作区支持搜索、勾选当前目录、添加并选中。发送后模式下拉回到输入框底栏。前三项在 Coding 内切换 WorkMode。与 CoWork 互切时，空白主对话原地切换，已有消息、队列或分支关系时标注「新对话」并保留原记录。保留输入草稿，不修改新对话默认模式；
       - `ApprovalPolicy` 幽灵下拉（`🛡️ 默认审批 ▾` / `自动审批` / `辅助审批` / `完全访问`，仅 `完全访问` 使用克制 `Warning` 或 `Danger` 文字色提示，禁止红色框线）。策略旁显示有效额外授权数，下拉菜单列出类别、适用范围和人工批准来源，允许逐类撤销。
     - **右侧**：
       - **统一模型与能力选择器**（无框幽灵按钮，去除 `模型 · ` 前缀）：展示 `<DisplayName>` + 若支持思考级别则后缀 `· <Level>`（如 `DeepSeek V4.1 · High ▾`）；下拉菜单内聚合模型列表、思考级别子选单、上下文窗口切换（仅多档位时显示）、`Fast` 开关与底部 `管理提供商…` 入口。单档位固定上下文长度不再作为死框占用输入栏，而是移至下方微型遥测栏！
       - 条件按钮：`切到 Code 执行`（仅 `Plan` 模式已有已完成计划时出现）；`排队`（仅运行中且输入框非空时轻显示）。
       - **32×32 圆形主动作按钮（`btn-cta-circle`）**：
         - 空闲：`↑` 蓝底白箭头（发送，无文本时低透明禁用）；
         - 运行中且输入为空：`■` 停止图标（调用 `StopTurn` / 中断，次要 `⋯` 菜单保留精细的「停止当前轮次」与「强制中断」区分）；
         - 运行中且有输入：`↑` 蓝底白箭头（`Steer`「追加」，`ToolTip` 标明「追加到当前轮次 / Ctrl+Enter 排队」）。
       - 次要 `⋯` 溢出图标（仅在运行中或存在高级发送操作时显示：排队下一条、停止当前轮次、中断当前轮次）。
5. **微型遥测栏（Micro-Telemetry Footer，位于浮动输入框外部正下方，居中 11px `TextMuted`）**：
   - 总轮数、当轮模型迭代数、当轮 Token 和缓存命中率、当前上下文占比分开标记。缺少 Usage 时仅显示已知的轮数、轨迹项数和容量等信息。
6. 可用高度由底部终端、顶栏、输入区实际测量共同决定。小窗缩短草稿可见高度并允许滚动，优先保证正文、审批与发送可达。终端恢复到用户首选高度，任务板保留用户折叠状态。

### 4.5 底部 PTY 终端抽屉（`Ctrl+J` / ``Ctrl+` ``）

- 底部抽屉**唯一职责**是承载当前 `Session` 工作区的真实交互式 PTY 终端（`WorkspaceToolsPane.TerminalPane`）。
- 顶部 3px 可拖拽高度手柄（`splitter-h`）+ 32px 精简终端标题栏（Shell 名称 · 工作区路径、`重启终端` 图标、`收起` 图标）。
- 无有效本地工作区（如部分 `CoWork` 无目录或目录不存在）时，展示明确空态提示并提供「选择工作区文件夹」快捷入口。
- 严格按 `(SessionId, Workspace)` 复用已创建的 `TerminalPane`，折叠时不销毁进程。

### 4.6 右侧工作台面板（`Ctrl+Alt+B`）

- 聚焦「审阅产物与浏览工作区」，结构极简：
  - 顶部 40px 标题与分段标签栏（**变更** | **文件** | **计划** | **浏览器**）+ 右侧收起 `×` 按钮；**全部为图标+短文字标签**（不再用难以辨认的 6 个纯图标按钮）。
  - **废弃 `Home` 2×2 瓷砖中转页**：打开面板时直接落入上次使用页签；首次打开若当前 `Session` 有 `Changeset` 文件默认进 **变更**，否则进 **文件**。
  - **变更（Changes）**：历史记录按路径分组，展开后保留轮次、来源、状态和补丁。手动核对当前工作区时，使用 Host 返回的相对起点净差异，单列起点缺失、快照不可读或无效、首轮或工作区不匹配、后台命令占用、当前扫描未完成或超限、范围不完整和无法重建补丁的情况。若起点仅在内存中，提示恢复本地数据目录的可写性后重新核对。净差异不归因，不与历史行数相加。
  - **文件（Files）**：工作区目录浏览与 64 KiB 文本预览（升级为动态主题资源绑定）。
  - **计划（Plan）**：当前 `Session` 的结构化计划进度与步骤清单。
  - **浏览器（Browser）**：内置 `NativeWebView`（保持导航历史与 URL 白名单安全策略）。
  - **废弃旧版右侧 `Session` 表单墙**：不再在右侧工作台渲染手动 `MCP 服务名称 / 启动命令 / MCP args` 表单。历史 `ThreadMcpAttached` 待确认信任与持续授权管理收口至 `Customizations`，并在顶栏 `⋯` 菜单提供一键直达入口。

### 4.7 设置、Customizations 与统一反馈体系

- **设置页（`SettingsPage`）**：保持现有 6 分区（`常规`、`侧栏`、`模型`、`提供商`、`Customizations`、`快捷键`），视觉同步切入中性炭黑/纸白设计系统与新开关样式（修复 `keyedSwitch` 悬停着色缺陷）；侧栏快捷入口直接跳转至对应分区，左上角提供清晰 `← 返回对话`（`Esc` 或 `Ctrl+,` 关闭）。
- **统一反馈通道（`FeedbackState`）**：
  - 废弃三套割裂提示（底中 `statusToast`、顶中 `CopiedNotice`、设置页字符串前缀匹配）；
  - 改为唯一的结构化提示模型：
    ```fsharp
    type FeedbackTone = Info | Success | Warning | Error
    type FeedbackNotice =
        { Id: Guid
          Tone: FeedbackTone
          Message: string
          Persistent: bool }
    ```
  - 瞬态消息（如「已复制」「设置已应用」「对话已创建」）统一于画布顶部居中或底部轻浮现 `2.6s` 自动消失；`Error` 与保存失败 `Warning` 保持常驻直至用户点击关闭；`HostCommand` 所有面向用户状态经 `Copy/Strings.fs` 统一中文化。
- **完整快捷键表（并在 `设置 → 快捷键` 全量同步展示）**：
  - `Ctrl+K` / `Ctrl+Shift+P`：命令面板
  - `Ctrl+N`：新建对话
  - `Ctrl+Shift+F`：搜索对话
  - `Ctrl+B`：开关左侧栏
  - `Ctrl+Alt+B`：开关右侧工作台
  - `Ctrl+J` / ``Ctrl+` ``：开关底部 PTY 终端
  - `Ctrl+,`：打开/关闭设置
  - `Ctrl+Tab` / `Ctrl+Shift+Tab`：下一条 / 上一条对话
  - `Ctrl+1`–`Ctrl+9`：按序跳转可见对话（补齐旧版遗漏文档）
  - `Ctrl+Alt+P`：置顶/取消置顶当前对话（补齐旧版遗漏文档）
  - `Ctrl+Alt+R`：打开命令菜单并定位到「重命名对话」，按 Enter 确认
  - `Shift+Tab`（输入区聚焦）：循环切换 `Code` / `Plan` / `Ask`
  - `↑`（空输入区）：恢复上一条草稿
  - `Esc`：关闭浮层 / 取消重命名 / 退出设置

---

## 5. `Janus.App` F# 模块架构与工程约束

### 5.1 目标目录与模块拆分（终结 4,201 行 `Shell.fs`）

`src/Janus.App/` 按职责划分为 4 层（注意 F# 编译顺序在 `Janus.App.fsproj` 中自底向上严格无环）：

```text
src/Janus.App/
├── Design/
│   ├── Tokens.fs              # 唯一设计令牌源（Dark/Light 语义调色板、排版、间距、圆角、动态阴影）
│   ├── Icons.fs               # 唯一矢量图标表（合并原 Theme.fs 与 Icons.fs，支持前景继承）
│   ├── Styles.fs              # Avalonia 全局样式类与伪类规则（迁出 Program.fs）
│   └── Controls.fs            # 通用无状态 FuncUI 原语（幽灵按钮、圆形 CTA、徽标、下划线页签、Automation 辅助）
├── Copy/
│   └── Strings.fs             # 唯一中文 UI 外壳文案与 HostCommand 状态本地化映射
├── Domain/                    # 既有纯投影与本地状态模块（保留并精炼）
│   ├── Chrome.fs              # 窗口区域宽度、断点、页签与快捷键手势
│   ├── SessionRail.fs          # 侧栏查询、排序、筛选与工作区分组纯逻辑
│   ├── RailState.fs           # ui-rail.json 持久化
│   ├── UserPreferences.fs     # ui-settings.json 持久化
│   ├── Conversation.fs        # TurnSection 投影
│   ├── ConversationTimeline.fs# 【新增】按时间交错的 ActivityBeat 纯分段投影与语义摘要
│   ├── ComposerBar.fs         # 输入区发送/追加/排队、工作模式、审批策略、模型能力解析
│   ├── Inspector.fs           # Changeset / Plan / Trace 派生投影
│   └── CommandMenu.fs         # 命令目录、搜索与快捷键解析
├── State/
│   ├── ShellModel.fs          # 嵌套子状态 Model（Chrome / RailUi / Composer / Workbench / Overlay / Feedback / Catalog）
│   └── ShellUpdate.fs         # 按子域拆分的 Elmish update 与 Command 路由
├── Views/
│   ├── TitleBarView.fs        # 集成标题栏、对话标题编辑、对话/轨迹切换、右侧开关
│   ├── SidebarView.fs         # 统一单侧栏、快捷入口、单行工作区/对话树、筛选条、底栏
│   ├── ConversationView.fs    # 对话流、活动节拍、空状态、悬停操作条、待决审批锚定
│   ├── TraceView.fs           # 【新增】轨迹全量过程检查视图
│   ├── ComposerView.fs        # 变更摘要条、浮动输入框、幽灵选择器、圆形 CTA、微型遥测栏
│   ├── WorkbenchView.fs       # 右侧 4 页签工作台 + 底部 PTY 终端抽屉（复用 WorkspaceToolsPane/Files）
│   ├── FeedbackView.fs        # 统一提示 Toast/Banner 视图
│   └── (保留现有组件)         # MarkdownView.fs / DiffView.fs / ItemView.fs / CommandPalette.fs / SettingsPage.fs / Provider*.fs
├── Shell.fs                   # 薄组合根（仅装配 Model + Update + Root View + Subscriptions，≤ 250 行）
└── Program.fs                 # 启动入口、集成标题栏窗口配置、加载 Design.Styles
```

### 5.2 代码规模、状态分层与 FuncUI 工程纪律

1. **文件规模红线**：
   - 单个 `.fs` 视图或状态模块软上限 **500 行**，硬上限 **800 行**；超过时必须按子组件或子域继续拆分。
   - `Shell.fs` 重构完成后必须保持 **≤ 250 行**。
2. **嵌套子状态（禁止扁平 God-Model）**：
   - 将原 57 个扁平字段收敛为职责清晰的子记录：`Chrome`、`RailUi`、`Composer`、`Workbench`、`Overlay`、`Feedback`、`Catalog`。
   - 清理死状态字段（移除未被视图消费的 `HeaderMenuOpen` / `ComposerMenuOpen` 冗余开关，改由 Flyout 或明确状态治理）。
3. **渲染粒度与 FuncUI 闭包安全**：
   - 侧栏列表、对话流、输入区、工作台在可能情况下通过独立 `View.withKey` 与值稳定投影隔离差异，避免每次输入区敲击触发无关复杂列表的完整 diff。
   - 所有依赖循环变量或可变 `Model` 字段的 `onClick` / `onKeyDown` 回调，**必须**提供精确的 `SubPatchOptions.OnChangeOf (...)` 或父级 `View.withKey`，杜绝 FuncUI 闭包陈旧 Bug。
   - 消除 `hiddenHotkeys` 与 `DockPanel.onKeyDown` 的双份快捷键重复注册，统一在窗口级键盘路由处理并保持焦点优先规则（输入框与弹窗优先消费 `Esc`/`Enter`/`Up`）。
   - 禁止通过 `window.GetVisualDescendants()` 扫描类名来实现常规控件交互；必要焦点跳转统一封装至单一 `FocusTarget` 辅助接口。
4. **测试契约稳定性（`AutomationProperties.Name` 优先）**：
   - 所有可测试交互控件（侧栏行、新建按钮、对话操作、终端开关、工作台开关、页签、发送/停止、审批按钮、Customizations 控件）必须通过 `Design.Controls.automationName` 赋予稳定的语义 `AutomationProperties.Name`。
   - UI 测试优先断言纯投影模块（`ConversationTimeline`、`SessionRail`、`ComposerBar`、`Chrome`）与 `AutomationProperties.Name` 语义控件，避免脆弱的“索引第几个子控件 / 硬编码 `Content = ">_"`”耦合。

---

## 6. 强制审查清单（PR 与 Agent 自检门禁）

任何修改 `src/Janus.App/` 的变更在提交或验收前，必须逐项通过以下检查：

- [ ] **术语合规**：未出现「会话」「Delete thread」「Pin/Unpin」「Archive/Unarchive」「MCP args」「`● Janus`」「`模型 · `」或把 `Runtime` 称为 `Harness`。
- [ ] **视觉克制**：零硬编码十六进制色值出现在 `Views/` 中；无新增边框胶囊墙；未用内联 `Background` 覆盖带 `:pointerover`/`:pressed` 的样式类按钮。
- [ ] **深浅双主题完整**：新增或修改的声明式与命令式控件均绑定动态资源，Dark / Light 切换后文字对比度、阴影与图标前景色无错乱。
- [ ] **时间线真实性**：`Turn.Items` 渲染保持原始时间顺序，未将活动项重新分桶到所有正文之上。
- [ ] **架构边界不变**：UI 层零第二份 transcript、零 `RuntimeEvent` 订阅、零直接文件系统扫描/Hook 执行；折叠面板与切换设置页时 PTY 与 WebView 状态不丢失。
- [ ] **模块整洁**：未向 `Shell.fs` 追加业务逻辑或大段视图树；新增模块符合文件行数上限与 `SubPatchOptions.OnChangeOf` 闭包新鲜度规范。
- [ ] **测试验证**：CI 等价测试命令 `dotnet test Janus.slnx --nologo --filter "FullyQualifiedName!~MiniMax&FullyQualifiedName!~LmStudio"` 全绿。
