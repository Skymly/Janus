# Codex review pane：替换 Changes 之前要决定的行为

日期：2026-11-02。只读官方文档，不改产品代码。

问题：当前 Codex review pane 显示什么、让用户做什么（视图、hunk、comment、打开文件），是 Janus 用 Git Review 替换 Changes 时必须决定的。本文分开「文档写了」和「文档没写」。不锁 [689](https://github.com/Skymly/Janus/issues/689) 的契约。

## 来源

只用 `learn.chatgpt.com`，以及会重定向到它的 `developers.openai.com`。抓取日期 2026-11-02。

- `https://developers.openai.com/codex/app/review.md` 返回 308，落到 `https://learn.chatgpt.com/docs/code-review.md?surface=app`。
- `https://developers.openai.com/codex/app/review` 同样 308 到 `https://learn.chatgpt.com/docs/code-review?surface=app`。
- App 行为以 `?surface=app` 的渲染为准。不带 surface 的 [code review](https://learn.chatgpt.com/docs/code-review.md) 把 app、CLI、IDE、web 放在不同开关里，不能整页当成 pane 契约。
- 搜索索引里还能看到旧说法：默认看 uncommitted changes，范围是 All branch changes / Last turn changes，本地再切换 Unstaged / Staged。那不是当前重定向目标上的正文。当前页的视图名是下面第 2 节。

不用 `docs/research/2026-09-02-codex-ui-layout.md`。不用博客。不用本地 Codex 源码。不知道就写不知道。不发明 Git 协议。

Codex 文档把一条对话叫 chat。引文保留这个词。Janus 里对应的一条对话是 Thread，不是 Session。Steer 不是 Interrupt；本文不把 follow-up 叫成其中任何一个。

## 结论

当前文档里的 review pane 是桌面 app 上看 **Git 仓库状态** 的 diff 面，不是「只看 Codex 刚改的文件」。默认 **Unstaged**。另外有 **Staged**（Git index）、**Commit**（选中的一个 commit）、**Branch**（相对 base branch 的 diff）、**Last turn**（最近一个 assistant turn）。多文件夹、多仓库时，header 里有 repository selector，并显示增加或删除的行数。只有 **Last turn** 被写成跨已附加仓库，selector 显示 **All repos**。**Unstaged**、**Staged**、**Branch** 作用于选中的那个仓库。**Commit** 没有被写进这句。

用户能做的、文档写明的：

- 按整份 diff、单个文件、单个 hunk 做 stage、unstage、revert。Header 点名的例子只有 **Stage all** 和 **Revert all**。
- 在某一行悬停，按 **+**，写下 feedback 并提交。这是 review guidance。它不自动开始下一 Turn。用户还要再发一条 follow-up。
- `/review` 的发现也作为 inline comment 出现在 pane 里。App composer 上写明的选择只有 **Review against a base branch** 和 **Review uncommitted changes**。发现有优先级，且不改 working tree。
- 点文件名通常用选定的 editor 打开。点文件名背景展开或折叠 diff。按住 Command 点一行，用选定 editor 打开那一行。文档写的是 Command，没有写 Ctrl。
- 打开这个面的快捷键在命令表里叫 **Open review tab**：macOS Control+Shift+G，Windows 和 Linux Ctrl+Shift+G。命令表没有说这个 tab 就是 review pane。

文档把 commit、push 写成用户要做的决定，但没有写 pane 里的控件。Local environments 说不离开 app 就能 commit、push、创建 pull request，也没有说这些控件在 pane 里。

Janus 的 Changeset 是 Session 上按 Thread+Turn 从 FileChange Item 派生的文件改动。Codex pane 展示的是 Git 状态，包括用户自己的改动和其他未提交改动。这两件事不是同一个事实。689 要决定 Git Review 显示哪一个，以及 App 不能自己发明的那条 Host 事实是什么。本文不替它决定。

## 1. 它是哪一个面

Glossary 定义 **Review pane**：桌面 app 里检查 diff、comment 和 Git 改动的视图。适用于 Desktop app。来源：[glossary](https://learn.chatgpt.com/docs/glossary.md)。

[Code review，app 面](https://learn.chatgpt.com/docs/code-review?surface=app) 把它叫 review pane。用途是看清改了什么、给某几行反馈，并决定 stage、revert、commit 还是 push。

同一件事，当前文档还有另外三个叫法：

- [Troubleshooting](https://learn.chatgpt.com/docs/reference/troubleshooting.md) 在同一条 FAQ 里用 review panel、review pane、diff pane，并链回上面的 review pane 页。
- [Local environments](https://learn.chatgpt.com/docs/environments/local-environment.md) 用 diff pane，并写了 inline comment、stage、revert。
- [Commands](https://learn.chatgpt.com/docs/reference/commands.md) 用 **Open review tab**。这张表没有链到 review pane 页，所以「review tab 就是 review pane」是文档没写的。

前提：项目在一个 Git 仓库里。还不是 Git 仓库时，app 会提示创建。来源：同一 app 面。

Troubleshooting 补充：项目在 Git 仓库里时，review panel 按项目的 Git 状态自动显示改动，包括不是 Codex 做的改动。

## 2. 视图

App 面原文：

> By default, the review pane shows **Unstaged** changes. Use **Staged** for the Git index, **Commit** for a selected commit, **Branch** for the diff against your base branch, or **Last turn** for the most recent assistant turn.

它显示的是 Git 仓库状态，不只是 Codex 改的：

- Codex 做的改动
- 用户自己做的改动
- 仓库里其他未提交改动

Troubleshooting 的说法更窄：可以在 staged 和尚未 staged 之间切换，并和 **main** 比较。要只看上一个 Codex turn，把 diff pane 切到 **Last turn**。Review 页写的是 base branch，不是 main。两页都没有定义 base branch 怎么选，也没有说 main 是不是固定名字。

**Last turn** 的三个说法：

- review 页：most recent assistant turn
- 多仓库小节：the assistant's latest changes
- troubleshooting：the changes of your last Codex turn

都是最近一个 assistant / Codex turn，不是全部未提交改动。用户在这个 turn 期间自己改的内容算不算进去，文档没写。

同一个文件可以同时出现在 Staged 和 Unstaged。文档说这是正常 Git 行为。它没有定义 hunk 边界算法。

## 3. 多仓库

[Projects，app 面](https://learn.chatgpt.com/docs/projects.md) 写：一个本地项目可以附加多个文件夹。新 chat 从 primary folder 开始。Codex 把这个文件夹当作 Git 操作，以及自动发现 `AGENTS.md`、skills、`config.toml` 的默认位置。次级文件夹仍可搜索、读取、编辑，但不从那里自动发现这些项目文件。Review pane 可以显示同一项目里多个仓库的改动。Pull request 和 worktree 动作针对 primary repository。在 worktree 里开始一条 chat 时，其他文件夹仍然附加着。

Review 页把 pane 里的切换写得更具体：

- Header 的 repository selector 用来看另一个仓库，并看到增加或删除的行数，不必离开当前 pane。
- **Last turn** 看 assistant 在已附加仓库上的最新改动。这个视图的 selector 显示 **All repos**。
- 其他范围，例如 **Unstaged**、**Staged**、**Branch**，作用于选中的仓库。

「例如」不是穷尽列表。**Commit** 没有出现在这句里。Last turn 上能不能 stage / revert，文档没写。Projects 页说 primary folder 是 Git 操作的默认位置，没有说 pane 的 stage / revert 永远打在 primary 上。两页合在一起，只能确定：有 selector 时，被点名的那三个范围看的是选中仓库；PR 和 worktree 动作看 primary。

## 4. 打开文件

Review 页：

- 点文件名，通常用选定 editor 打开。
- 点文件名背景，展开或折叠 diff。
- 按住 Command 点一行，用选定 editor 打开那一行。
- 满意的改动可以 stage；不想要的可以 revert。

「通常」是文档自己的保留。Editor 在 [developer settings，app 面](https://learn.chatgpt.com/docs/developer-settings?surface=app) 里选。那一节只写 “Choose where files open”，没有列出 editor。当前可选 editor 名单，文档没写。

Command 是 macOS 键名。Windows 或 Linux 上打开某一行的等价操作，文档没写。

## 5. Comment

Glossary 定义 **Inline comment**：附在 diff 上的、针对某一行的反馈。适用于 Desktop app。

Review 页的操作：

1. 打开 review pane。
2. 悬停在要评论的那一行。
3. 选择出现的 **+**。
4. 写下反馈并提交。
5. 写完后，向 chat 再发一条消息。

原文把 comment 定为 review guidance。提交 comment 之后，还要发一条把意图说清楚的 follow-up，例子是 “Address the inline comments and keep the scope minimal.” 文档没有说点 **+** 或提交 comment 会自己开始下一 Turn。

`/review` 的发现也作为 inline comment 出现在 pane 里。默认跑在当前 chat。要另开一条 review chat，review 页写的是 **Settings > General > Code review**，选 **Detached**。

[Developer settings，app 面](https://learn.chatgpt.com/docs/developer-settings?surface=app) 写的是另一条路径： **Settings > Git** 的 **Review delivery**。**Inline** 表示尽可能在当前 chat 跑 `/review`。**Detached** 表示另开一条 review chat。

这是两页当前文档的冲突，不是版本差。本文不选一边。

让 Codex 应用它找到的修复时，用平时的 sandbox 和 approval 设置。这句说的是「让 Codex 去改」，不是 pane 自己的 stage / revert 按钮。那些按钮过不过 sandbox，文档没写。

[Slash commands](https://learn.chatgpt.com/docs/reference/slash-commands.md) 的 `/review` 行：开始 code review mode，审查未提交改动，或和 base branch 比较。这页的命令表包含 `/pet`、`/goal` 这类 app composer 命令。它和 review 页一样，只写了两个范围。CLI 的 slash 命令是另一页，见第 8 节。

[Best practices](https://learn.chatgpt.com/guides/best-practices) 的 `.md` 在 2026-11-02 返回 404。HTML 页存在。`https://developers.openai.com/codex/learn/best-practices` 308 到这个 HTML 页。它不是按 surface 切开的。其中一句明确说的是桌面 app：打开 diff panel 在本地看改动；点某一行，把反馈送进下一个 Codex turn 的上下文。它没有说这个点击会开始一个 turn，也没有提到 **+**。后面列出的四个 `/review` 范围包括 commit 和 custom instructions，和 CLI 开关一致，和 app composer 的两个选择不一致。那四个范围不能算进 app pane 契约。「点一行」和「悬停后按 +」是不是同一个控件，文档没写。

## 6. Hunk、stage、revert

Glossary 定义 **Hunk**：diff 里可以单独 stage、unstage 或 revert 的连续一段。适用于 Desktop app、Git、Review，并指向 review 页的 staging 节。

Review 页写，pane 里的 Git 动作用来在 commit 之前整理 diff。三个层次：

- **Entire diff**：header 里的动作按钮，例子是 **Stage all**、**Revert all**。
- **Per file**：对一个文件 stage、unstage 或 revert。
- **Per hunk**：对一个 hunk stage、unstage 或 revert。

Stage 用来接受一部分工作。Revert 用来丢掉它。文档没有把 unstage 的 header 按钮点名为 **Unstage all**。例子不是完整按钮表。

[Local environments](https://learn.chatgpt.com/docs/environments/local-environment.md) 用的词是 chunks，不是 hunks：可以 stage 或 revert 单个 chunk，也可以 stage 或 revert 整个文件，并且不离开 app 就能 commit、push、创建 pull request。它没有定义 chunk，也没有说 chunk 就是 glossary 里的 hunk。它没有写 unstage，也没有写 entire diff。同一段说 Git 控件在每个本地项目和 worktree 旁边，没有说 commit、push、创建 pull request 的控件在 diff pane 里面。没暴露出来的 Git 操作走 integrated terminal。哪些操作没暴露，除了已经点名的那些，文档没写。

文档把 Staged 视图定义为 Git index。它没有写出 `git add`、`git restore`、`git apply`，也没有写 patch 格式、index lock，或 revert 会不会删未跟踪文件。这些都保持未知。不要从「discard」发明一条 Git 协议。

Header 动作是只作用于当前视图，还是总是打在整个 working tree 上，文档没写。Commit、Branch、Last turn 上有没有 stage / revert，也没写。Staging 节的语境是 commit 之前，但不能据此把其他视图判成只读。

## 7. 怎么打开，以及字体

[Commands](https://learn.chatgpt.com/docs/reference/commands.md)：

- 有些快捷键只在对应功能或视图可用时出现。
- macOS：**Open review tab**（仅 Codex）是 Control+Shift+G（表里写作 ⌃+⇧+G）。
- Windows 和 Linux：同一命令是 Ctrl+Shift+G。
- 在 **Settings > Keyboard Shortcuts** 里查找、改绑、或重置。

[Settings](https://learn.chatgpt.com/docs/reference/settings.md) 的 Appearance 可以改 code font。Troubleshooting 说 review pane、integrated terminal，以及 app 里其他代码，用同一套字体，设置项叫 **Code font**。这不是 diff 行为。

Commands 里的 “Go to line” 取决于当前聚焦的视图，也可以聚焦浏览器地址栏。文档没有把它绑到 review pane。

## 8. 不要抄进 Git Review 的相邻面

这些是官方文档里的别的面。689 如果把它们收进替换 Changes 的 pane，就是抄错对象。

### Code Review plugin

同一篇 [code review，app 面](https://learn.chatgpt.com/docs/code-review?surface=app) 把两边切开：内置 `/review` 审查 Git checkout 里的改动；Code Review plugin 处理 pull request。

Plugin 有自己的表面：从侧栏打开 **Code Review**；**Summary** 看描述、活动、comment、checks；**Changes** 在 diff 旁边看改过的文件和 comment；**Mark as viewed**；**Stack**；**Review with Codex** 在一条新 chat 里开始审查；**Settings > Code Review** 里的 review instructions；**Submit review** 可以选 Comment、Approve、Request changes，并发到 GitHub 或 GitLab。在 Summary 或 Changes 里发帖会立刻送到 source provider，不等 Submit review。这里的 **Changes** 是 pull request 插件的标签，不是 Janus 的 Changes tab。

Plugin 里可选的 Comic book、Visualization、PDF，是给 pull request 审查说明加的建议格式。它不是第 9 节里 2026-02-04 的 “PDF preview in the review panel”。

### 浏览器 comment

[Browser](https://learn.chatgpt.com/docs/browser.md) 的 comment 打在渲染出来的页面上：Annotate、点元素或拖一块区域、可调样式，然后在 chat 里请它处理。仓库改动另走 review pane。这不是 Git Review。

### CLI

同一篇 code review 的 CLI 开关有四个 `/review` 范围：

- **Review against a base branch**：找 merge base，审查分支 diff。
- **Review uncommitted changes**：包括 staged、unstaged 和 untracked files。
- **Review a commit**：审查选中 commit 的那一组改动。
- **Custom review instructions**。

CLI `/diff` 会显示已 staged、未 staged，以及 Git 还没跟踪的文件。`codex review` 的互斥目标包括 `--uncommitted`、`--base`、`--commit` 和自定义 prompt。来源：[code review](https://learn.chatgpt.com/docs/code-review.md) 的 CLI 开关，以及 [CLI commands](https://learn.chatgpt.com/docs/developer-commands.md?surface=cli)。这些都不是 app pane。App 页没有写 untracked files。

### IDE

Code review 的 IDE 开关也是两个范围：相对所选分支，或 working tree 里的未提交改动。默认在当前 chat。`chatgpt.reviewDelivery = detached` 时另开一条 review chat。这是 IDE 扩展，不是桌面 review pane。

### App-server

[App server](https://learn.chatgpt.com/docs/app-server.md) 的 `review/start` 目标是 `uncommittedChanges`、`baseBranch`、`commit`、`custom`。`delivery` 省略或 `"inline"` 时跑在给出的 thread 上。要分开跑，先 `thread/fork` 或 `thread/start`，再对新 thread id 调用 `review/start`。它定义的是审查请求，不是 pane 的视图、hunk 或按钮。

`thread/revert` 从一条持久 thread 的历史里删掉指定 turn 及其后的 turn。原文：它不 revert 本地文件。Pane 上的 revert 是丢掉改动。这两个 revert 不是同一个操作。不要从这里发明 pane 的 Git 协议。

### 别的 “review”

**Approve for me**、`approvals_reviewer`、auto-review，是 sandbox 边界上的审批审查，不是 diff pane。来源：[troubleshooting](https://learn.chatgpt.com/docs/reference/troubleshooting.md)。

2026-07-06 的 iOS changelog 有 staged、unstaged、branch、last-turn 过滤器。那是移动端，不是这个桌面 pane。本文不把它当成桌面契约。

## 9. 版本记录，不是当前契约

下面这些出现在 [changelog](https://learn.chatgpt.com/docs/changelog) 里。除了多仓库审查已经被当前 review 页重写过，其余没有出现在当前 review 页上。不能把它们当成现在的控件表。

- 2026-02-04，`#codex-2026-02-04-app`：增加 Zed 和 Textmate 作为打开文件和文件夹的选项；review panel 增加 PDF preview。当前 developer settings 没有重列 editor。当前 review 页没有写 PDF preview。
- 2026-02-06，`#codex-2026-02-06-app`：去掉 review pane 的整体 diff-size cap。当前 review 页没有写大小限制，也没有写「没有限制」。现在有没有别的上限，未知。
- 2026-02-26，`#codex-2026-02-26-app`：inline review comment 支持 `@mentions` 和 skill mentions。当前 review 页没写。
- 2026-03-11，`#codex-2026-03-11-app`：恢复 diff gutter 里添加 inline comment 的按钮。当前页写的是悬停后出现 **+**。恢复记录只说明这个按钮曾经丢过，不增加新控件。
- 2026-03-25，`#codex-2026-03-25`：提到 review file tree open menu；修复 revert、unstage、stage-all；修复 diff hunk expansion 等。当前页只写了点文件名背景来展开或折叠 diff，没有写 hunk 自己的展开控件，也没有写 file tree open menu。
- 2026-04-09，`#codex-2026-04-09-app`：可折叠的 inline review comment，以及 inline 或 detached review mode。当前页写了 inline comment，也写了 Detached 设置，但没写 comment 可折叠。
- 2026-04-10，`#codex-2026-04-10-app`：push modal 里的 push choices，以及 PR 页 comment。这是 pull request 流程，不是本地 pane 的控件说明。
- 2026-07-30，`#codex-2026-07-30-app`：多仓库审查出货。当时的句子是选 Review，跨仓库看 diff，不必在多个 review 视图之间切换。当前 review 页更窄：只有 **Last turn** 跨仓库，其他被点名的范围看选中仓库。以当前页为准。

## 10. 文档没写，689 必须自己决定

下面每一条都是当前 review、troubleshooting、projects、local environments、glossary、developer settings 没有写明的。不要用第 8 节的相邻面补上，也不要用第 9 节的旧 changelog 补上。

视图和内容：

- Hunk 或 chunk 的切分算法。Glossary 只定义 hunk 是可以独立 stage、unstage、revert 的连续一段。
- 并排 diff、unified diff，还是只按行。有没有行号。
- 未跟踪文件出不出现。CLI 写了包含；app pane 没写。
- 二进制、重命名、删除、submodule 怎么显示。
- Base branch 怎么选。**main** 是不是固定，还是只是 troubleshooting 的例子。
- **Commit** 视图怎么选中一个 commit。
- **Commit** 在多仓库时是按选中仓库，还是别的范围。
- **Last turn** 包不包括用户在该 turn 期间的手工编辑。
- 各视图显示的是文件列表加 diff，还是还有别的栏。Selector 上的增删行数是不是每个文件也有。
- 刷新时机，以及有没有大小上限。2026-02-06 去掉的是当时的整体 cap，不是现在的保证。

动作：

- Header 动作是否只作用于当前视图。
- Staged 视图的 header 按钮会不会变成 **Unstage all**。
- Commit、Branch、Last turn，以及 **All repos**，有没有 stage、unstage、revert。
- Revert 的确认，以及它会不会删除未跟踪文件。
- 这些按钮背后的 Git 命令、patch 格式、是否走 sandbox。文档只把 Staged 定义为 Git index，把 revert 定义为 discard。
- Commit、push、创建 pull request 的控件在不在 pane 里。Local environments 只说不离开 app。
- Force push、分支命名、commit message 和 pull request 描述 prompt 在 Git settings 里。它们不是 pane 按钮。

Comment 和打开文件：

- Windows 和 Linux 上有没有 Command-click 的等价操作。
- 当前可选 editor 名单。App 自己算不算那个 editor。点文件名会不会打开 app 内文件 tab。
- Comment 能不能改、删、resolve。会不会在切换视图后还在。会不会自动进入下一条消息，还是必须用户再发 follow-up。Review 页要求 follow-up。Best practices 说点击把反馈送进下一 turn 的上下文。两句没有对上控件。
- Comment 是不是 Host 事实，还是只活在这个客户端。
- Follow-up 是新 Turn，还是进入一条正在跑的 Turn。文档只说再发一条消息。

入口和权威：

- **Open review tab** 是不是 review pane。
- Pane 的 Git 状态从哪来。Codex 文档没有把它写成 Host 协议，也没有写成客户端本地 `git status`。
- `review/start` 和 `thread/revert` 都不是这条协议。前者启动审查。后者只改 thread 历史，不改本地文件。

对 689 的投影，不是决定：

- Git Review 替换 Changes，且没有第四列。Codex pane 是 Git 状态；Janus Changeset 是 Thread+Turn 的 FileChange 派生。如果 App 不能把客户端本地 git status 当权威，文档没有给出一条现成的 Host 事实可以照抄。最小的新事实要由 689 定，不能由本文发明。
- 可以收进规格的，是第 2 到第 7 节里写明的视图、hunk 动作、行 comment，以及「comment 不自动开始下一 Turn」。
- 必须拒绝当成 pane 契约的，是第 8 节。Plugin 的 Summary / Changes / Submit review、浏览器 comment、CLI 的四个范围和 untracked、IDE 的无导航 pane、app-server 的 review 目标，都不是这个面。
- 两页设置路径的冲突要原样留下，不能在规格里假装只有一条。