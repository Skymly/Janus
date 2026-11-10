# Codex 桌面 app 对话视图如何渲染 assistant 文本

Date: 2026-11-11

一手来源只用官方文档站 `learn.chatgpt.com`（含整站导出 `llms-full.txt`、单页 `.md`）和第一方 changelog（`learn.chatgpt.com/docs/changelog` 及其 RSS `.../changelog/rss.xml`）。`developers.openai.com/codex/*` 一律 308 到 `learn.chatgpt.com/docs/*`，声明以落地页为准。桌面壳闭源，docs 不给渲染规格；本篇只记录官方写了什么、没写什么。Codex CLI 的 TUI 是另一个表面，仅用于对照排除。

术语：官方文档把这条对话叫 **"chat"**（glossary："A saved space for exchanging messages with ChatGPT or Codex"），"conversation" 是 chat 里的消息交换；Janus 语境叫 **Thread**。下文保留官方用词。

## Answer

官方文档**没有**给 Codex 对话视图一份渲染规格。能确定的只有：

- **Markdown 确实存在并被渲染**：changelog 修过 "markdown wrapping"（2026-03-25 app），文件侧栏有 Markdown 预览，app 内有 Markdown editor。但没有任何页面为对话视图点名 markdown 方言或列出支持的构造（表格、删除线、任务列表、脚注等均无声明）。
- **代码块 / code font**：Appearance 设置有独立的 "code fonts"（settings 页 + 2026-03-12 changelog），IDE 扩展侧对应设置叫 "code-rendered content … including code snippets and diffs"。桌面 app 文档从未说 transcript 里代码块做 syntax highlight；whats-new 里 "Improved code blocks and attachments" 说的是 **web** 对话，不是 Codex 桌面。
- **Mermaid**：changelog 明确桌面 app 渲染 Mermaid 图（2026-02-26 "Mermaid diagram error handling"、2026-04-16 "Improved thread and tool rendering"、2026-07-09 "expanded Mermaid diagram labels"）。
- **流式**：changelog 证明对话视图随 response 流式更新（2026-02-28 "conversation and task views could stop updating while Codex was streaming a response"；2026-08-31 "response streaming stalls in hidden app windows"；2026-09-29 自动滚动与"earlier answers visible"）。app-server 协议层给出投递模型：`item/agentMessage/delta` 追加流式文本，`agentMessage.phase` 有 `commentary` / `partial_answer` / `final_answer`，`item/completed` 才是权威态——但这是**线上协议**，不是渲染声明。
- **LaTeX**：只在 iOS changelog 出现（2026-06-15 "LaTeX rendering in Codex messages and plans"）；桌面 app 无声明。

## 1. 对话视图的存在与词汇

glossary 定义：

- **Chat** — "A saved space for exchanging messages with ChatGPT or Codex, including shared context, results, and actions."（适用面含 Desktop app）
- **Conversation** — "The ongoing exchange of messages and shared context between a person and ChatGPT or Codex within a chat."
- **Turn** — "One exchange in a chat, usually a user prompt plus the agent's response and actions."
- **Thread** — 仅标注 "App-server, SDK" 面："A technical object in Codex app-server APIs that contains turns and stored conversation history."
- **Review pane** — "Desktop app view for inspecting diffs, comments, and Git changes."

即：用户可见的对话文档叫 chat / conversation；thread 是协议词；turn 是一次问答加动作。

Sources: <https://learn.chatgpt.com/docs/glossary.md>

## 2. Markdown 与代码内容：文档级声明

桌面 app 的文档页**没有**一条说 "chat 里的 assistant 文本按 markdown 渲染"。散落的证据：

- Appearance 设置："choosing a base theme, adjusting accent, background, and foreground colors, and changing the **UI and code fonts**." —— 说明 app 区分 UI 字体和 code 字体，但没说 code font 用在哪、是否配语法高亮。
- artifacts-viewer（"Work with files"）：生成的文档/表格/PDF 在 chat 旁预览；HTML 可在 "rendered preview and source view" 间切换；注释工作流 "available for **code, Markdown files**, and websites"。说的是**文件预览**，不是对话消息。
- 共享 thread 快照可含 "user-visible messages, reasoning summaries, image attachments, … and file changes, including paths and diffs"——说明 chat 视图本身由消息、reasoning 摘要、图片、文件变更组成；不含 tool call / shell 明细（那些不进快照）。

Sources: <https://learn.chatgpt.com/docs/reference/settings.md>, <https://learn.chatgpt.com/docs/artifacts-viewer.md>, <https://learn.chatgpt.com/docs/use-chatgpt.md>

## 3. Changelog：桌面 app 实际渲染行为

`learn.chatgpt.com/docs/changelog`（即 `developers.openai.com/codex/changelog` 308 落地页）与 RSS feed 中的 "Codex app" 条目，是判断对话视图渲染最直接的一手材料：

- **2026-02-26 `#codex-2026-02-26-app`** — "Improved rendering of **MCP tool calls** and **Mermaid diagram** error handling."
- **2026-02-28 `#codex-2026-02-28-app`** — "Fixed a regression where **conversation and task views could stop updating while Codex was streaming a response**."（流式更新实锤）
- **2026-03-12 `#codex-2026-03-12-app`** — Themes：可选 base theme、accent/background/foreground 颜色、**UI and code fonts**。
- **2026-03-25 `#codex-2026-03-25-app`** — "Fixed archive freezes, **markdown wrapping**, hotkey-window regressions…"（app 内 markdown 排版存在；条目没说是哪个视图）
- **2026-04-12 `#codex-2026-04-12-app`** — "rich previews in the sidebar file viewer for images, PDFs, and **Markdown**"（文件预览，非消息）
- **2026-04-16 `#codex-2026-04-16-app`** — "The task sidebar makes plans, sources, generated artifacts, and summaries easier to follow **while Codex works**"；"Other features … **Improved thread and tool rendering**."
- **2026-07-09 `#codex-2026-07-09-app`**（Codex joins the ChatGPT desktop app）— "Edit **Markdown and code** directly in the app, use inline annotations"；"Made task and subagent activity easier to follow **while Codex works**"；修复含 "expanded **Mermaid** diagram labels"。
- **2026-08-13 `#codex-2026-08-13-app`** — "Preserved undo and redo history in the **Markdown editor** when switching chats."（app 有 Markdown 编辑器）
- **2026-08-31 `#codex-2026-08-31-app`** — "Fixed **response streaming** stalls in hidden app windows."
- **2026-09-29 `#codex-2026-09-29-app`** — "Kept **earlier answers visible** when you send new instructions during a task. Fixed **automatic scrolling** and prevented keyboard navigation through messages from jumping back to the latest response."（流式期间的滚动与可见性语义）
- **2026-09-16 `#codex-2026-09-16-app`** — "Improved focus and alignment in **answer fields** for questions from Codex."（Codex 提问以 answer fields 呈现）

Sources: <https://learn.chatgpt.com/docs/changelog>, <https://learn.chatgpt.com/docs/changelog/rss.xml>（item 链接落在 `developers.openai.com/codex/changelog/#…`，实测 308 到 learn.chatgpt.com 对应锚点）

## 4. 流式/未完成消息：协议层证据（app-server，非渲染）

app-server 文档描述的是投递给 client 的事件，不是桌面 app 的画面。它说明一个进行中的 assistant 消息在线上长什么样：

- `turn/started` 带 `status: "inProgress"`；`turn/completed` 为 `completed | interrupted | failed`。
- `agentMessage` item：`{id, text, phase?}` "containing the **accumulated** agent reply"；`phase` 用 Responses API 值 `commentary` / `partial_answer` / `final_answer`；"A `partial_answer` is stable answer text that may be followed by more output or tools."
- `item/agentMessage/delta` — "appends **streamed text** for the agent message."
- `item/started` 发完整 item、`item/completed` 发终态并注明 "treat this as the authoritative state"。
- 旁路 delta：`item/plan/delta`（"final plan item may not exactly equal the concatenated deltas"）、`item/reasoning/summaryTextDelta`、`item/reasoning/textDelta`、`item/commandExecution/outputDelta`。
- `turn/plan/updated` 的 plan 条目带 `pending | inProgress | completed`。
- 文档定位："the interface Codex uses to power rich clients (for example, the Codex VS Code extension)"；桌面 app 与 app-server 的关系 docs 没有明说（2026-05-05 app changelog 提到 "app-server failures" 的重启分类，暗示桌面 app 走它，但属于 changelog 措辞而非规格）。

Source: <https://learn.chatgpt.com/docs/app-server.md>

## 5. 进行中的辅助 UI（文档有写，但不是文本渲染）

- `/goal` Goal mode：进度行出现在 **composer 上方**，可 pause/resume/edit/clear。
- Follow-up 行为：Steer 进当前 run / Queue 留到下一 run；queued messages 出现在 composer 上方，可编辑、排序、发送、删除。
- Scheduled 视图有 unread indicator 标记需要注意的 run。
- Composer predictions：Codex 回完后在 message box 里给下一条消息的自动补全建议，Tab 接受（2026-10-09 changelog + features 页）。

Sources: <https://learn.chatgpt.com/docs/long-running-work.md>, <https://learn.chatgpt.com/docs/prompting.md>, <https://learn.chatgpt.com/docs/features/composer-predictions.md>, <https://learn.chatgpt.com/docs/changelog>

## 6. 相邻表面（仅作旁证，不能回推桌面 app）

- **iOS（ChatGPT for iOS changelog）**："Added **LaTeX** rendering in Codex messages and plans"（2026-06-15）；"rendering **Mermaid** diagrams inline in task transcripts"（2026-07-20）；"**Markdown now renders in sent prompts**, with questions quoted above your replies" 与 "Markdown files open in rendered view by default"（2026-10-13）；"Faster **streaming** in long threads"（2026-10-07）、"Long responses now stream with fewer visual interruptions"（2026-09-02）、"Page previews now appear inline in responses"（2026-10-07）。同一 changelog 体系、不同表面。
- **IDE 扩展**：`chat.editor.fontSize` — "Control **code-rendered content** in Codex chats, including **code snippets and diffs**"；`chat.fontSize` 管 chat 文本与 composer。（`developer-settings.md?surface=ide`）
- **Codex CLI TUI（按 ticket 要求排除）**：明确 "syntax-highlights fenced Markdown code blocks and file diffs"（cli-customization）；CLI changelog 有 "incremental Markdown rendering"、"Render streamed Markdown incrementally"、"Avoid rerendering streamed code fences"、"Mermaid flowcharts … unsupported diagrams explain why they fall back to source"、"/copy 可选 response / code block / quote"、"/export 导出整段对话为 Markdown"——这些都是 TUI 行为，不能搬到桌面 app。

Sources: <https://learn.chatgpt.com/docs/changelog>, <https://learn.chatgpt.com/docs/changelog/rss.xml>, <https://learn.chatgpt.com/docs/developer-settings.md?surface=ide>, <https://learn.chatgpt.com/docs/cli-customization.md>

## What the docs do not specify

- **Markdown 方言**：没有页面为对话视图命名 CommonMark/GFM 或列出启用扩展（表格、删除线、任务列表、脚注、autolink、HTML 内嵌等一律无声明）。"markdown wrapping" 只是 bugfix 措辞。
- **代码块呈现**：桌面 app 文档从未写 "code block" 这个词来形容对话视图；没有声明语法高亮、语言 tag、复制按钮、行号或 wrapping 行为。"code font" 设置只暗示等宽样式。"Improved code blocks" 那条是 **web** 对话（dots 周报），不是 Codex 桌面。
- **流式中的中间态**：没有页面说 streaming delta 到达时是按 markdown 增量重排还是先纯文本、完成后才排版；未闭合构造（开着的 fence、半截链接）在桌面 app 如何处理无声明（TUI 有相关 changelog，但那是另一表面）。
- **进行中消息的外观**：无 cursor / typing indicator / shimmer 的描述（"branded loading shimmer" 是 app 启动画面）。`commentary` vs `partial_answer` vs `final_answer` 在 UI 上如何区分展示，docs 未说。
- **LaTeX / 表格 / 引用块 / 标题层级 / 列表 / 图片内联**：桌面 app 一律无声明；Mermaid 有 changelog 证据，LaTeX 只有 iOS 证据。
- **用户消息是否渲染 markdown**：桌面 app 无声明（iOS 2026-10-13 才有 "Markdown now renders in sent prompts"）。
- **assistant 文本的选择/复制/导出**：桌面 app 无 `/export`、无"复制 code block"级文档；"Copy conversation path" 只是 deep link 路径。共享快照是链接形态，不是本地导出。
- **tool call / reasoning / plan 在对话流中的折叠样式**：changelog 提到 "tool rendering"、"subagent activity easier to follow"、"answer fields"，但折叠默认态、顺序、分组规则均无规格。
