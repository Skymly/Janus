# Codex 桌面 UI 布局与交互：对照 Janus

> **历史调研（部分假设已被取代）**：本文记录 0.83–0.86 阶段对照 Codex 桌面端布局的初期调研。桌面 UI/UX 架构、设计系统与面板职责分工现已由 [ADR-0007](../adr/0007-ui-ux-architecture-and-design-system.md) 与 [UI/UX 架构与设计系统规范](../ui-architecture.md) 正式约束。

日期：2026-09-02

一手来源是官方 OpenAI 文档（`learn.chatgpt.com` / `developers.openai.com`）和 Janus 本仓库源码。Codex 桌面客户端本身闭源；本地 `C:\Code\Skymly\ref\openai-codex` 是 CLI / app-server / TUI，不是桌面壳。官方产品文档不给像素稿，只给区域、面板和快捷键。

`developers.openai.com/codex/app` 现已落到 ChatGPT 桌面应用文档（`learn.chatgpt.com/docs/app`）：Codex 是同一窗口里的 coding 表面，不是另一套 App。

## 结论先说

Codex 桌面是 **chat-first 工作区**，不是 IDE-first：

```
左：去哪（项目 / Thread） → 中：干活和对话 → 右：看结果（Review / Files / Browser / Plan）
                              ↓
                         底：终端 / 底栏面板
```

工作流从左到右。对话永远是主表面；产物、diff、浏览器、终端是可开关的次表面。快捷键把每个次表面当成一等公民（侧栏、底栏、Review、文件树、浏览器、命令菜单）。

Janus 0.81 已经抄对了 **主表面**（对话分块 + Composer 主动词 + 审批卡片），但壳还是固定三栏按钮墙：rail 不能收、没有 Thread header、检查器永远摊开高级操作、没有底栏槽、没有面板快捷键。对齐 Codex 该抄 **区域和交互**，不该抄 Chat/Work 产品开关、Pets、插件市场、Git 工作台或 PTY。那些是能力，不是这一轮的布局。

## 1. Codex 区域清单

### 1.1 窗口角色

ChatGPT 桌面应用是「复杂工作的 command center」：并行项目、文件预览、浏览器/电脑、长任务。打开后先选在哪工作（chat / project / folder），再选 ChatGPT 或 Codex。Codex 侧从 New chat 开始；Quick chat 是普通 ChatGPT 对话，**不会出现在 Codex 侧栏**。

来源：<https://learn.chatgpt.com/docs/app>

### 1.2 左侧：项目与 Thread

Projects 视图同时放 ChatGPT project 和连着本地文件夹的 local project。组织手段：

- Pin project / pin chat：只改侧栏位置，不加 context
- Rename chat：短标题描述结果
- Search chats：按标题、内容、Git 分支找；默认没有快捷键，要在 Settings > Keyboard Shortcuts 里指定
- Archive chat；项目菜单可批量 Archive；恢复在 Settings 的 Archived chats
- 项目里有 Chats 和 Sources；项目指令跨 chat
- Local project 可挂多个文件夹；primary folder 才是 Git / AGENTS.md / skills 的默认根
- New chat 也可以不进项目

来源：<https://learn.chatgpt.com/docs/projects>

侧栏可 `Ctrl+B` / `⌘B` 开关。项目可从侧栏三点菜单 Remove，用 Add new project 或 `Ctrl+O` / `⌘O` 加回来。侧栏还能按项目状态过滤，所以「只看到一部分 Thread」是产品行为。

来源：<https://learn.chatgpt.com/docs/reference/commands>、<https://learn.chatgpt.com/docs/reference/troubleshooting>

### 1.3 中间：Thread + Composer

中栏是当前 Thread。Composer 是主动词：发 Turn、Steer、`/review` 等 slash command。空 Composer 按 ↑ 可恢复上一次 prompt（取消 worktree 时官方也让人用这个找回）。审批弹出时 Enter 接受、Esc 拒绝。

来源：<https://learn.chatgpt.com/docs/reference/commands>、<https://learn.chatgpt.com/docs/reference/troubleshooting>、<https://learn.chatgpt.com/docs/code-review>

顶栏（文档称 top bar）挂 local environment 的常用 Actions，在集成终端里跑。Git 控件也挂在项目/worktree 旁。文档没写死顶栏每一个像素，但交互上 header 是环境与动作，不是对话本身。

来源：<https://learn.chatgpt.com/docs/environments/local-environment>

### 1.4 右侧 / 任务侧栏：看结果

任务跑起来时，chat sidebar 会露出 agent 的 plan、sources、生成文件、chat summary，用来 steer、预览、再来一轮。

生成的文档 / 幻灯 / 表格 / PDF 在桌面应用里 **挨着对话预览**。自动预览打开时，任务结束后会打开生成文件。HTML 可在渲染和源码间切。注释（annotation）可指到预览的一块再要求改。

来源：<https://learn.chatgpt.com/docs/artifacts-viewer>

**Review pane**（词汇表：Desktop app view for inspecting diffs, comments, and Git changes）是独立表面，不是把 patch 文本塞进检查器：

- 反映 **整个 Git 工作区**，不限于 Codex 改过的文件
- 默认 Unstaged；还有 Staged / Commit / Branch / Last turn
- 多仓库项目可在 header 里切仓库；Last turn 可看 All repos
- 文件名点击：打开编辑器；点背景：展开/折叠 diff
- 行内评论：悬停 `+`，写完再回对话让 Codex 处理
- Stage / unstage / revert 到 diff、文件、hunk
- `/review` 走审查，不改工作区

来源：<https://learn.chatgpt.com/docs/code-review>、<https://learn.chatgpt.com/docs/glossary>、<https://learn.chatgpt.com/docs/reference/troubleshooting>

PR 场景下，侧栏还会放 PR context 和 reviewer 评论，Review pane 把评论和 diff 放一起。

### 1.5 底栏：终端

每个 Thread 有 scoped 到当前项目/worktree 的集成终端。Windows 文档写可选 PowerShell / Command Prompt / Git Bash / WSL。文档把「底栏面板」和「终端」分成两个快捷键：

| 动作 | Windows | macOS |
|---|---|---|
| Toggle bottom panel（仅 Codex） | Ctrl+J | ⌘J |
| Toggle terminal（仅 Codex） | Ctrl+` | Ctrl+` |
| Clear terminal | Ctrl+L 或 Ctrl+K | Ctrl+L 或 ⌘K |

卡死时：关掉终端面板，再用终端快捷键打开。Code font 同时作用于 Review pane、终端、应用内代码。

来源：<https://learn.chatgpt.com/docs/reference/commands>、<https://learn.chatgpt.com/docs/windows/windows-app>、<https://learn.chatgpt.com/docs/reference/troubleshooting>

较早的 `developers.openai.com/codex/app/features` 仍写 macOS 上 `Cmd+J` 切终端；当前 `learn.chatgpt.com` 命令表把 `⌘J` 标成 bottom panel、终端是 `` Ctrl+` ``。对齐时跟 **当前命令表**。

### 1.6 工作区面板快捷键（Codex）

Windows（Linux 同结构）：

| 动作 | 快捷键 |
|---|---|
| 命令菜单 | Ctrl+K 或 Ctrl+Shift+P |
| 设置 | Ctrl+, |
| 快捷键表 | Ctrl+/ |
| 打开文件夹 | Ctrl+O |
| 开关侧栏 | Ctrl+B |
| 开关底栏 | Ctrl+J |
| 开关终端 | Ctrl+` |
| 新 chat | Ctrl+N 或 Ctrl+Shift+O |
| 独立 chat | Ctrl+Alt+O |
| Pin / Unpin | Ctrl+Alt+P |
| Rename | Ctrl+Alt+R |
| 找当前 chat | Ctrl+F |
| 上/下一条 chat 或 tab | Ctrl+Tab / Ctrl+Shift+Tab |
| 文件搜索 | Ctrl+P |
| 文件树 | Ctrl+Shift+E |
| 打开 Review tab | Ctrl+Shift+G |
| 开关 Review 面板 | Ctrl+Alt+B |
| 浏览器 tab | Ctrl+T |
| 开关浏览器面板 | Ctrl+Shift+B |
| 模型选择 | Ctrl+Shift+M |

来源：<https://learn.chatgpt.com/docs/reference/commands>

这张表本身就是布局说明书：侧栏、底栏、Review、文件树、浏览器都是可开关面板；命令菜单是总入口。

### 1.7 文档明确没说的

- 各栏默认宽度、最小宽度、是否可拖
- 对话是否永远居中（GitHub 上有人要 artifact-first 布局，那是功能请求，不是现状承诺）
- 像素、间距、图标集
- 桌面壳源码（闭源）

不要把二手博客的「五区示意图」当成官方规格。

## 2. Janus 现在的壳

`Janus.App` 是 Avalonia FuncUI + Elmish。窗口 1280×800。`Shell.view` 一个 DockPanel：

| 区域 | 实现 | 尺寸 | 内容 |
|---|---|---|---|
| 左 rail | `Dock.Left` | 固定 260 | 标题、Coding/CoWork/External 三个按钮、New thread、扁平 Thread 列表 |
| 右 inspector | `Dock.Right` | 固定 280，无 Thread 时隐藏 | Set title/workspace/Delete、Changeset 原文、MCP 表单、Fork/Rollback/Compact/Forget grant |
| 底 composer | `Dock.Bottom` | 输入框 + Send/Steer + Queue + Stop Turn + Cancel | Enter 发送，Shift+Enter 换行 |
| 底 status | `Dock.Bottom` | 一行 | `Status` + queued + rev |
| 中 conversation | 填剩余 | 无 header | Turn 卡片；每张有 Fork/Retry；Pending 审批顶上 |

投影模块（0.81）是对的：`ItemView` / `Conversation` / `ComposerBar` / `ThreadRail` / `Inspector`。Elmish Model 仍是 AHP snapshot + 本窗口草稿（`Composer`、`SelectedThreadId`、`TitleDraft`、MCP 表单、`Status`、`Revision`）。**没有**面板开关、宽度、tab、header。

Stop Turn 走 `StopTurn`；Cancel 走 `Interrupt`。两个 Host 动词，UI 却并排两个按钮。

来源：`src/Janus.App/Shell.fs`、`Program.fs`、`docs/plans/0.81.md`

## 3. 缺口（只谈布局交互）

| Codex | Janus 0.81 | 对齐策略 |
|---|---|---|
| 可关侧栏 Ctrl+B | 固定 260 | 0.83 加 view 状态 |
| Thread header（标题 / 环境 / Actions） | 无；标题在检查器 | 0.83/0.85 把高级操作收进 header 菜单 |
| 右栏是 Review / Files / Browser / Plan **tab** | 单一按钮墙 | 0.86 先做 Changes / Plan / Thread 三个 tab；Git/Browser 留雾 |
| Review pane 看 Git 状态 | Changeset patch 原文 | 先做文件列表；真 Git 工作台留后 |
| 底栏 / 终端可关 | 无槽 | 0.83 留 collapsed 底栏；PTY 不进 |
| 命令菜单 Ctrl+K | 无 | 0.87 |
| 项目分组、Pin、Archive、搜索 | 扁平列表 | 0.84 先客户端过滤 + 行菜单；项目模型要 Host，留后 |
| New chat vs Quick chat | 只有 New thread + Mode 三键 | Mode 是 Janus 领域词，不要抄 Chat/Work/Codex 开关 |
| 面板可拖 | 无 GridSplitter | 0.83 |
| Composer 主按钮一个，其余次要 | Send/Queue/Stop/Cancel 并排 | 0.85 |

不该对齐：

- ChatGPT Chat / Work 产品开关（CONTEXT：Mode 不是 Codex 的 Plan/Default）
- Pets、语音、插件市场、Automations chrome
- 真 PTY、真 Git stage/hunk、真文件树、真内置浏览器（0.81/0.82 明确留给更后；要 Host/Runtime）
- fork `openai/codex` 桌面壳（ADR-0004，而且闭源）

## 4. 对 Janus 的布局含义

抄区域，不抄协议，不抄账号。Elmish 只加 **本窗口 view 状态**：

```
RailOpen, WorkspaceOpen, BottomOpen,
RailWidth, WorkspaceWidth,
WorkspaceTab, HeaderMenuOpen, CommandMenuOpen
```

仍然禁止第二份 transcript，禁止 UI 订 `RuntimeEvent`。Host / Runtime / ACP 这一轮零新方法。

建议切片（GitHub wayfinder 任务与此对应）：

1. **0.83 Shell chrome** — 区域、可关、可拖、空 header、空底栏槽。检查器内容可先原样搬进右栏。
2. **0.84 Thread rail** — New 在顶、标题过滤、行状态、行菜单（rename/delete）。不做项目树。
3. **0.85 Header + Composer** — 标题/workspace 在 header；高级操作进 ⋯；Composer 只留主按钮。
4. **0.86 Workspace tabs** — Changes（文件列表+展开 patch）/ Plan / Thread（MCP 与 grant）。
5. **0.87 命令菜单 + 快捷键补齐** — Ctrl+K、Ctrl+N、Ctrl+Tab、Ctrl+1–9。

雾：终端 PTY、Git Review pane、文件树、浏览器、Pin/Archive 持久化、worktree、多项目。

