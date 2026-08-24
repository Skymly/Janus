# Codex core / app-server-protocol：对照 Janus 的 AHP/ACP 缝

对照仓库：`C:\Code\Skymly\ref\openai-codex`（fork of `openai/codex`）
对照提交：`e3609f2`（浅克隆当时的 `main`）
日期：2026-08-24

一手来源是本地源码，不是二手解读。官方产品文档只用来确认 app-server 的自我定位。

## 结论先说

Codex **不是** AHP，也 **不是** ACP。它是一套自有的「Thread / Turn / Item + JSON-RPC 事件流」。

Janus 不该把 `app-server-protocol` 当对外缝。该抄的是 **core 的会话物理** 和 **协议分层**，不该抄的是 **用事件流充当 UI 真相** 和 **把账号/配置/实时语音塞进同一条 host 协议**。

```
Codex 实际分层

  TUI / VS Code / Desktop / SDK
            │  app-server JSON-RPC（thread/turn/item）
            ▼
      ThreadManager + CodexThread
            │  内部 Op / EventMsg
            ▼
      Session + run_turn()          ← 真正的 harness
            │
      IChat-equivalent ModelClient + tools + sandbox + rollout
```

对 Janus 的正确投影：

| Codex | Janus 该落在哪 | 不要当成 |
|---|---|---|
| `codex-core::Session` + `run_turn` | `Janus.Runtime` | Host / UI |
| `Op` / `EventMsg` | Runtime ↔ Host 的内部事件 | 对外协议 |
| `app-server-protocol` | **参考面，不是采用面** | AHP 或 ACP |
| Thread | AHP **Chat**（一条对话） | AHP Session |
| Turn | AHP Turn | ACP session |
| Item | AHP ResponsePart / tool call | Elmish 自定义消息 |
| ThreadManager | AHP Session 目录 + 进程生命周期 | UI store |

## 0. Thread + Turn + Item：形状要抄透

**抄三元组，不抄 Codex 的线协议。**

对话本体就是这三层，AHP 和 Codex 在这件事上是同构的：

```
Session          多 client 订阅的权威资源（终端、changeset、多个 Thread）
  └── Thread     一条对话          = Codex Thread = AHP Chat
        └── Turn 一次做到停       = Codex Turn   = AHP Turn
              └── Item 可渲染碎片  = Codex Item   = AHP ResponsePart
```

该抄的：

- 不要用扁平 `Message[]` 当领域模型
- Item 是一等公民，命令/补丁/plan/compaction 都是 Item，不是旁路
- Turn 有明确开始和结束；Steer 进当前 Turn
- Thread 可 resume / fork / rollback，因为 Item 被持久化

不该抄的：

- 方法名 `thread/start`、`turn/start`、`item/started`
- 用 `item/started` + delta 当唯一真相（AHP 要 snapshot + action）
- 把 Thread 对外叫 Session（ACP/AHP 的 Session 不是一条对话）

对内团队语言固定为 Thread / Turn / Item。  
AHP 适配器再把 Thread→`ahp-chat:`、Item→ResponsePart。  
ACP 适配器再把 Thread→`session/*`、Item→`session/update`。

AHP Session 是「可被多个 client 订阅的权威资源」。Codex Thread 更接近「一条可 resume/fork 的对话」。ACP session 更接近「编辑器拉起的一次 agent 连接里的对话」。三套词不要混用。

## 1. Codex 自己怎么切

### 1.1 `codex-core` 是 harness，不是协议

`codex-rs/core/src/lib.rs` 把对外入口收成：

- `ThreadManager`：创建 / resume / fork / shutdown thread
- `CodexThread`：一条活着的对话句柄
- 内部 `Session`：真正跑 turn 的对象

`Session` 的注释写死了一条物理约束：

> A session has at most 1 running task at a time, and can be interrupted by user input.

来源：`codex-rs/core/src/session/session.rs`

这是 Janus.Runtime 必须抄的第一条不变量：**一个 Chat 同时最多一个前台 Turn**。Steer / queue / mailbox 都建立在这条上面。

`run_turn` 的循环同样直白（`codex-rs/core/src/session/turn.rs`）：

1. 采样模型
2. 模型要么要 function call，要么给 assistant message
3. 有 tool → 执行（可能卡住等审批）→ 把输出送回下一轮采样
4. 只有 assistant message → turn 结束

Turn 开始前会做 pre-sampling compaction。这是 harness 的事，不是 UI 的事。

### 1.2 内部协议是 `Op` → `EventMsg`，不是 reducer

`codex-rs/protocol/src/protocol.rs` 里，Host/UI 对 Runtime 下命令走 `Op`：

- `TurnInput` / `RecoverTurn` / `Interrupt`
- `ExecApproval` / `PatchApproval` / `ResolveElicitation` / `UserInputAnswer`
- `ThreadSettings` / `Compact` / `ThreadRollback` / `Review` / `Shutdown`

Runtime 对外只推 `EventMsg`：`TurnStarted` / `TurnComplete` / `AgentMessage` / `ExecApprovalRequest` / `ApplyPatchApprovalRequest` / `TurnDiff` / `PlanUpdate` / `TurnAborted` …

这是 **命令 + 事件流**，不是 AHP 的 `(state, action) → state`。

Client 要自己把事件拼回 UI。`app-server-protocol` 的 `event_mapping.rs` 也承认这一点：多数映射是「一个 core event → 一条 notification」，周边状态由调用方自己维护。

**对 Janus：Runtime 可以对内用这种事件流；Host 对外必须再 reduce 成 AHP action。** 不要让 FuncUI 直接订 `EventMsg`。

### 1.3 app-server 是第一方面向产品的 JSON-RPC

`codex-rs/app-server/README.md` 自己说：

- 用来驱动 VS Code 扩展等富界面
- 双向 JSON-RPC，但 **故意省略 `"jsonrpc":"2.0"`**
- 默认 stdio JSONL；WebSocket 标成 experimental / unsupported
- 三个原语：Thread / Turn / Item

`codex-rs/app-server-protocol/src/rpc.rs` 再次确认：他们不做真正的 JSON-RPC 2.0。

方法面（`protocol/common.rs`）已经是产品协议，不是 agent 互操作协议：

稳定面大概是：

- `initialize`
- `thread/start|resume|fork|archive|delete|list|read|rollback`
- `turn/start|steer|interrupt`
- `item/commandExecution/requestApproval`
- `item/fileChange/requestApproval`
- `item/tool/requestUserInput`
- `item/permissions/requestApproval`
- `item/tool/call`（dynamic tool，反向让 client 执行）

另外还有一大坨账号、配置、MCP reload、skills、realtime、queue、guardian。这些不该进 Janus 的 AHP/ACP 缝。

## 2. 状态机拆解

### 2.1 Thread

`ThreadStatus`（`app-server-protocol/.../v2/thread.rs`）：

- `NotLoaded`
- `Idle`
- `SystemError`
- `Active { flags }`，flags 只有 `WaitingOnApproval` / `WaitingOnUserInput`

没有 AHP 那种完整 `SessionState` 树，也没有 channel URI。  
`thread/resume` 可以从 `thread_id` / history / path 三条路回来；运行中的 thread 是 **rejoin**，不是再造一份。

Fork 有两种快照（`core/src/thread_manager.rs`）：

- `TruncateBeforeNthUserMessage(n)`
- `Interrupted`（若在 turn 中间，补一个 `<turn_aborted>` 标记）

这比 AHP 的 `createChat` / side-chat 更粗，但 **resume / fork / rollback 作为 Host 能力** 值得抄。

### 2.2 Turn

`TurnStatus`：`Completed | Interrupted | Failed | InProgress`

对外驱动：

- `turn/start`：开一个 turn
- `turn/steer`：往正在跑的 turn 塞输入（不另开 turn）
- `turn/interrupt`：取消

core 里对应 `input_queue.rs`：

- `TurnInput::UserInput` — 用户输入
- `TurnInput::ResponseItem` — 注入历史
- `TurnInput::InterAgentCommunication` — 子 agent mailbox

队列还区分 `Steer` 和 `Mailbox`。注释强调：一旦入队，丢掉 waiter **不会撤回**。

`turn/start` 还带 `TurnEnvironmentParams` 和 `AdditionalContextKind`（`Untrusted | Application`）。环境选择是 turn 级的，不是把 cwd 焊死在 thread 上。

### 2.3 Item

core `TurnItem` 和 app-server `ThreadItem` 几乎一一对应，是 **可持久化、可渲染的 turn 碎片**：

- `UserMessage` / `AgentMessage` / `Reasoning` / `Plan`
- `CommandExecution` / `FileChange` / `McpToolCall` / `DynamicToolCall`
- `CollabAgentToolCall` / `SubAgentActivity`
- `ContextCompaction` / `EnteredReviewMode` / `ExitedReviewMode`

生命周期通知是 `item/started` + deltas + `item/completed`，不是「改一棵不可变树」。

审批是 **server → client 的 request**，不是 action：

- 命令：`item/commandExecution/requestApproval`
- 改文件：`item/fileChange/requestApproval`
- 决策：`Accept | AcceptForSession | Decline | Cancel`（命令还可以带 execpolicy / network policy 修正）

core 里审批按 `call_id + approval_id` 对齐；pending 被清掉就当 abort，避免 turn 被打断后还吃到一记拒绝（`session/mod.rs` 注释）。

`AskForApproval`：`UnlessTrusted | OnRequest | Granular | Never`。这是 Mode/Policy 包该拥有的旋钮，不是协议类型。

### 2.4 Collaboration mode 比 Janus 的 Mode 窄得多

`ModeKind` 只有：

- `Plan`
- `Default`（serde 别名：`code` / `pair_programming` / `execute` / `custom`）

这只是「先规划 vs 直接干」，再叠加 model / reasoning_effort / developer_instructions。  
**不是** Coding vs CoWork。不要把 Janus Mode 建成 Codex 这个两值枚举。

## 3. 和 AHP / ACP 的真实关系

仓库里 **没有** ACP 或 AHP 实现。`codex-rs` 下没有 `acp` / `ahp` crate，源码也搜不到 `session/prompt`、`ahp-session:`。

| | Codex app-server | ACP | AHP |
|---|---|---|---|
| 目的 | 第一方 App 驱动本机 harness | 任意编辑器 ↔ 任意 coding agent | 多 client 同步权威 session 状态 |
| 传输 | JSONL stdio；WS 实验性 | JSON-RPC stdio / 远程 | 传输无关，常见 WS |
| 状态 | 事件流，client 自拼 | 事件流 + 少量 RPC | snapshot + 有序 action + 纯 reducer |
| 双向 | 审批 / elicitation / dynamic tool | `session/request_permission` 等 | command + 回放 action |
| 多 client | 弱（rejoin 同一 thread） | 一连接多 session，不是多 client 同步 | 一等公民 |
| 范围 | 账号、配置、插件、实时语音全混在一起 | 编辑器会话 | 显示态，agent-agnostic |

所以：

- Janus **对外 Coding** 走 ACP，才能进 Zed / JB / VS Code。
- Janus **对内 UI / 多窗口** 走 AHP，FuncUI 才不会变成第二份 transcript。
- Codex app-server 只证明一件事：产品要有一层「Thread/Turn/Item」投影。Janus 的投影应该是 AHP Chat/Turn/ResponsePart，而不是再发明第四套 RPC。

## 4. 该抄

按优先级：

1. **一个 Chat 一个前台 Turn。** Steer 进当前 turn，不要另开循环。
2. **`run_turn` 形状。** sample → tool 或最终消息；compaction 在采样前；取消用 cancellation token。
3. **审批是 turn 内 await。** 用稳定 `call_id` 对齐；打断后丢弃迟到的决策。
4. **AcceptForSession + execpolicy 修正。** 「这次允许」和「这个前缀以后都允许」必须分开。
5. **TurnDiff。** 整个 turn 聚合一份 unified diff，而不是每个 patch item 各说各话。AHP changeset channel 正好接这个。
6. **Rollout 追加日志。** resume / fork / rollback 从同一份 append-only 历史重建。不要只靠 SQLite 当前行。
7. **事件映射层。** `EventMsg` → 协议对象 单独放一个模块。Codex 的 `event_mapping.rs` 就是这条缝。Janus 对应 `RuntimeEvent → AHP Action` 和 `RuntimeEvent → ACP session/update`。
8. **core 不写 stdout。** `codex-core` 用 `deny(clippy::print_stdout)`。Runtime 只能发事件。
9. **Turn 级环境。** cwd / sandbox / 额外上下文可以每 turn 不同，thread 只保留 fallback。
10. **Fork 语义。** 至少支持「截到第 N 条用户消息之前」和「按现在打断来 fork」。
11. **Plan 是 Item，不是平行模式引擎。** Codex 把 plan 当 turn 里的一种 item，并单独流 delta。Janus 的 todos 也应进 AHP ChatState，而不是 Elmish 旁路。
12. **Dynamic tool / client-owned tools。** `item/tool/call` 让 client 执行工具再回来。ACP Client 面（Janus 宿主外部 agent）和 FuncUI 提供的本地工具都可以走这条，但对外名字要用 ACP/AHP，不要用 Codex 方法名。

## 5. 不该抄

1. **不要实现 Codex app-server 当 Janus 的 UI 协议。** 那会锁死在第一方事件流上，AHP 多 client 对不上，ACP 编辑器也对不上。
2. **不要省略 JSON-RPC 的 `"jsonrpc":"2.0"`。** ACP / AHP 都要真 JSON-RPC。
3. **不要让 UI 订 `EventMsg`。** 两个窗口会立刻分叉。Host 必须持有权威树。
4. **不要造 173KB 的 `Session` 上帝对象。** `session/mod.rs` 已经是反面教材。Runtime 内部也要按审批、MCP、compaction、环境切开。
5. **不要把 ChatGPT 登录、rate limit、workspace messages 放进 Host 协议。** 那是产品账号面。
6. **不要把 `ModeKind = Plan | Default` 当成 Janus Mode。** Coding / CoWork 差的是工具目录、workspace 种类、审批默认值。
7. **不要第一期上 Guardian / realtime audio / computer-use / background terminals。** 源码里大量标了 UNSTABLE / EXPERIMENTAL。
8. **不要把 Responses API 的 item id、hosted web-search、hosted image-gen 泄漏到 AHP 类型。** 那些是 `IChatClient` 适配器内部的事。
9. **不要 fork Codex 当 Janus 实现。** Apache-2.0 可以读、可以借鉴算法；Janus 的执行面是 MAF Harness + MEAI。把 Rust harness 搬进 C#/F# 会把协议缝和供应商缝焊死。
10. **不要在 Elmish 再建模一套 `ThreadItem`。** AHP 已经有 Turn / ResponsePart。Codex Item 只用来启发「要有哪些 part 种类」。

## 6. Janus 内部建议词汇

对外协议继续用 AHP / ACP 的词。对内可以这样对齐 Codex，避免开会时三套词打架：

**Chat**：
一条用户可见的对话。对应 Codex Thread，对应 AHP `ahp-chat:/…`。
_Avoid_：Thread（除非在谈 Codex 源码）、Conversation、Session（这个词留给 AHP Session）

**Turn**：
一次用户发起、agent 做到停的循环。对应 Codex Turn，对应 AHP Turn。
_Avoid_：Task（Codex v1 旧名）、Run

**Part**：
Turn 里一条可渲染、可持久化的碎片。对应 Codex Item / AHP ResponsePart。
_Avoid_：Message（太窄）、Event（那是 Runtime 推送）

**Session**：
AHP 权威资源，里面可以有多个 Chat、terminals、changeset。Codex 没有同级概念。
_Avoid_：把 Codex Thread 叫 Session

**Steer**：
向正在跑的 Turn 追加输入，不新开 Turn。
_Avoid_：Interrupt（那是取消）、Queue（那是还没开始的下一条）

## 7. 建议的下一刀

先写 Janus 自己的两份纯类型，而不是去包一层 Codex：

1. `Janus.Runtime` 内部：`Command`（子集：StartTurn / Steer / Interrupt / ResolveApproval）和 `RuntimeEvent`
2. `Janus.Ahp` reducer：把上述事件收成 ChatState / Turn / Part

对照测试用 Codex 的语义，不对照它的方法名：

- 一个 Chat 不能并行两个前台 Turn
- Interrupt 后迟到的 Approval 必须丢弃
- Steer 进入当前 Turn，不产生第二个 Turn id
- FileChange 聚合进一份 changeset
- Resume 从 rollout 重建出和上次相同的 ChatState

读 Codex 时优先这几个文件，其它先别陷进去：

1. `codex-rs/core/src/session/turn.rs` — harness 循环
2. `codex-rs/core/src/session/session.rs` — 单 turn 不变量
3. `codex-rs/core/src/session/input_queue.rs` — steer / mailbox
4. `codex-rs/protocol/src/protocol.rs` — `Op` / `EventMsg`
5. `codex-rs/protocol/src/items.rs` — Part 种类
6. `codex-rs/app-server-protocol/src/protocol/v2/{thread,turn,item}.rs` — 产品投影
7. `codex-rs/app-server-protocol/src/protocol/event_mapping.rs` — 事件→投影
8. `codex-rs/app-server/README.md` — 他们自己承认这是第一方 App 协议

刻意后读：`client.rs`（Responses API）、`guardian/`、`realtime_conversation.rs`、`collaboration-mode-templates`。

