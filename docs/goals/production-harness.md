# Goal: Production Harness

> **历史目标（已完成并被架构更新取代）**：本目标对应 0.82 接入 `HarnessAgent` 的阶段。执行面现已由 [ADR-0005](../adr/0005-meai-turn-loop-not-maf.md) 决定迁出 MAF，改用 MEAI 显式 Turn 循环；后续执行以 [0.92 计划](../plans/0.92.md) 与 [MEAI Turn Loop 目标](meai-turn-loop.md) 为准。

无人值守执行。不要问用户。读完本文件、`CONTEXT.md`、`docs/adr/0001-*.md`…`0004-*.md` 再改代码。用 CONTEXT 的词：Session / Thread / Turn / Item / Steer / Mode / Host / Runtime。禁止把一条对话叫 Session，禁止把 Harness 叫成 Host。

## 目标

把 Janus 的 **Runtime 执行面**从 coding-lite（`IChatClient` + `UseFunctionInvocation()`）做成 **生产级 harness**：同一 `ITurnEngine` 合同，真正跑 `Microsoft.Agents.AI.HarnessAgent`，工具有超时和输出上限，Steer 进活循环，Compaction 可在循环内发生。Coding 与 CoWork 仍是同一 Runtime 上的 Mode。假模型路径不变。关掉再开还能 resume。

**产品句（假模型 + 假 IChatClient 夹具即可证明，不依赖真模型）：**  
开一条 Coding Thread，Turn 里模型连续调 Read → Write（要批）→ Command（要批）→ 结束。全程是 `HarnessAgent` 在跑，不是手写的单次 `GetStreamingResponseAsync`。命令超时被杀掉并变成 Failed CommandExecution，不卡死 Turn。Steer 在两次工具调用之间进同一 Turn。`JANUS_FAKE=1` 的 Scripted 走通和 0.81 桌面行为不变。`dotnet test Janus.slnx --filter "FullyQualifiedName!~MiniMax"` 绿。

## 当前事实（不要假装不是）

- ADR-0004 写的是 `HarnessAgent` + `IChatClient`。`Janus.Runtime.csproj` 已引用 `Microsoft.Agents.AI` / `Microsoft.Agents.AI.Harness` **1.19.0**，源码 **零 using**。真循环在 `src/Janus.Runtime/CodingLiteTurnEngine.cs`：`SteerInjectingChatClient` + `UseFunctionInvocation()`。
- 工具在 `WorkspaceTools.cs`：ReadFile / WriteFileAsync / RunCommandAsync（`cmd.exe /c`）/ UpdatePlanAsync / MCP。沙箱只有路径前缀。命令无超时、读文件无大小上限、输出无截断。
- 假模型是 `ScriptedTurnEngine`。`ChatClientFactory.CreateEngine(fake: true)` 必须仍返回它。`CompositeTurnEngine` 的 External 分支不动。
- Host 只消费 `RuntimeEvent`。Elmish 不订 RuntimeEvent。不要为 harness 改 App 布局，除非现有 Item 种类缺事件（Reasoning / Plan / Compaction / ToolCall 已有）。
- 包文档：`IChatClient.AsHarnessAgent(HarnessAgentOptions)`。流水线含 FunctionInvokingChatClient、MessageInjectingChatClient（中途插入消息）、per-call history、可选 compaction、TodoProvider、AgentModeProvider。

## 生产级 = 这些可验收条款（全部要真）

1. **真 HarnessAgent。** 非 fake 的 `CodingLiteTurnEngine`（可改名内部，对外类型名可保留以免无谓改测试）通过 `AsHarnessAgent` 跑 Turn。测试里用假 `IChatClient` 断言：至少两轮工具调用发生在同一 Turn，且调用栈/选项证明走的是 HarnessAgent，不是引擎里手写的 `GetStreamingResponseAsync` 主循环。
2. **事件合同不变。** 仍只 yield 现有 `RuntimeEvent`。TurnStarted 在前，成功 TurnCompleted，取消 TurnAborted，异常 TurnFailed。写文件/命令/MCP 仍经 `ApprovalGate`，拒绝则 Declined 事件。Host / Ahp / ACP **零新方法**。
3. **Steer。** 用 Harness 的 MessageInjecting（或等价的官方中途插入），在两次模型采样/工具轮之间把 `SteerMailbox` 的文本变成当前 Turn 的 UserMessage 事件 + 模型可见输入。`ConsumesSteerBetweenModelSamples` 仍绿。禁止做成新 Turn，禁止当成 Interrupt。
4. **循环上限。** `HarnessAgentOptions` / FunctionInvoking 的 max iterations 有限（默认写进常量，可用环境变量覆盖，如 `JANUS_HARNESS_MAX_ITERATIONS`，默认 40）。超限 → TurnFailed，带明确错误，不空转。
5. **工具硬化。**  
   - `RunCommandAsync`：超时（默认 60s，`JANUS_COMMAND_TIMEOUT_MS`）到点杀进程树，CommandExecution Failed，Turn 能结束。  
   - 命令 stdout+stderr 截断（默认 32KiB，`JANUS_COMMAND_OUTPUT_CHARS`）。  
   - `ReadFile`：拒绝目录；超过默认 256KiB（`JANUS_READ_FILE_CHARS`）返回截断说明而不是把工作区读爆。  
   - 路径逃逸仍抛「Path escapes the workspace.」
6. **Compaction。** 不要删现有 `ModelContext` / `CompactSettings` 行为。若设置了 `JANUS_CONTEXT_WINDOW_TOKENS` 与 `JANUS_MAX_OUTPUT_TOKENS`，打开 Harness 循环内 compaction；否则 `DisableCompaction = true`，继续用现有 char 阈值。循环内若产生摘要，必须变成已有 `CompactionEvent` / Compaction Item，禁止另造一种 Item。
7. **Mode。** 必须 `DisableAgentModeProvider = true`（或等价关闭）。那是 Codex 的 plan/execute，**不是** Janus Mode。Janus Mode 仍只来自 `IMode`（指令、默认 workspace、默认授予）。禁止 `session/set_mode`，禁止中途改 Thread.Mode。TodoProvider **关掉**，计划继续走现有 `UpdatePlanAsync` → `PlanUpdatedEvent`，避免两套 todos。
8. **取消。** `TurnSession.Cancel` / Interrupt 仍取消 CTS，杀掉正在跑的命令，未决审批丢弃，TurnAborted。
9. **假模型与桌面。** `JANUS_FAKE=1` 仍是 Scripted：README + git diff + 审批。0.81 App walkthrough 不改语义。
10. **测试。** 新行为有 Runtime 单测（假 IChatClient，不打真实 API）。`dotnet test Janus.slnx --filter "FullyQualifiedName!~MiniMax"` 全绿。MiniMax live 测试不改契约的话保持 skip。

## 明确禁止（顶 ADR 或已停在「更后」）

- fork `openai/codex` 或把 `C:\Code\Skymly\ref\openai-codex` 拷进仓库
- 新建项目 / 第二套 ITurnEngine 给 Coding vs CoWork
- 两个 Host；Runtime 持有 UI 树或直接发 Ahp Item
- Queue 做成 Item；把 Ahp 与 Runtime 的 ApprovalDecision 焊成一个类型
- PTY / 终端、OS sandbox（seccomp/job object 大教堂）、MCP 市场、computer-use、子 agent、模型目录、ChatGPT 登录、Guardian、远程 Host、tokenizer 产品化
- 改 App 按钮墙/桌面布局；为 harness 加新产品按钮
- 升 ACP、改 jsonl 格式、改写或删除 rollout
- 空转重构：只把类改名而不接 HarnessAgent
- 为通过测试关掉审批或把 Scripted 接到 HarnessAgent（Scripted 是夹具，不是生产循环）

## 架构竖切

```
Janus.Runtime     ← 本 Goal 唯一热区：CodingLiteTurnEngine、WorkspaceTools、可小幅 ModelContext
Janus.Host        ← 只若 TurnRequest 需要把新的 harness 选项传下去；默认不要改
Janus.Ahp         ← 不改 Action / Item
Janus.App         ← 不改
Janus.Protocols.Acp ← 不改
Janus.Cli         ← 不改
```

不新建项目。目标框架 `net10.0`。包版本保持 1.19.0，除非不升级就无法编译——升级必须在测试说明里写原因。

## 工作顺序（按序做，每步可测再下一步）

### S1 — 接上 HarnessAgent
用 `chatClient.AsHarnessAgent(options)` 替换 `ProduceAsync` 里手写的 streaming 主循环。Tools 仍是 WorkspaceTools + MCP 绑定。Instructions 来自 `request.Mode`（不要用引擎字段里过期的 `_mode` 盖掉 TurnRequest.Mode）。保留事件通道。`CodingLiteTurnEngineTests` 现有事实仍绿。加一条测试：假客户端被调用超过一次（工具环），Turn 只有一个 id。

### S2 — Steer = 官方中途插入
删掉只在 `GetStreaming` 入口 Drain 的弱实现，接到 Harness 的 MessageInjecting（先读 1.19.0 XML：`Microsoft.Agents.AI.Harness.xml`）。Steer 仍 `ItemUpserted(UserMessage)` 由 Host 侧已有逻辑负责；Runtime 只要把文本喂进循环。`ConsumesSteerBetweenModelSamples` 必须绿。

### S3 — 上限与超时
Max iterations、命令超时杀进程树、输出截断、读文件上限。各写一条单测。超时测试用挂起命令（可复用 `tests/Shared/McpHangCommand` 思路，或 `ping`/`timeout`），Turn 在测试时限内 Failed/Completed，不要 5 分钟挂死。

### S4 — Compaction 对齐
无 token 环境变量：DisableCompaction，现有 `HistoryCompactionTests` / `JANUS_COMPACT_CHARS` 仍绿。有 token 环境变量：Harness 循环内 compaction 能发出 `CompactionEvent`。不要为 tokenizer 引入新依赖。

### S5 — 扫尾
`rg HarnessAgent` 在 Runtime 源码有真实引用。`rg UseFunctionInvocation` 不应再作为生产主循环（Harness 内部使用除外）。删除死代码。确认 `ChatClientFactory.CreateEngine` fake 仍 Scripted。更新 ADR-0004 一行：执行面 **已经是** HarnessAgent，不是「将要」。不要改 0001–0003。不要打 git tag、不要改 README 的 current target，除非本 Goal 的用户消息明确要求发版。

## 验收命令

```powershell
dotnet test Janus.slnx --filter "FullyQualifiedName!~MiniMax"
```

人工（有显示器才做；无人值守可跳过，用 Scripted + 假 IChatClient 单测代替）：

```powershell
$env:JANUS_FAKE = "1"
dotnet run --project src/Janus.App
```

假模型一轮写 README 仍要审批、仍能完成。

## 卡住时

- HarnessAgent API 与事件流对不上：包一层适配器，把 agent 流式更新映射到现有 RuntimeEvent。不要改 Ahp 类型。
- MessageInjecting 的公开 API 不明显：读 `Microsoft.Agents.AI.Harness.xml` 与相邻类型，不要抄 Codex Rust。
- AgentModeProvider / TodoProvider 干扰：关掉它们，不要把它们映射成 Janus Mode。
- 需要 Host 改动才能传 timeout：用环境变量 + Runtime 常量，不要加 Host 方法。
- 真模型才看得出的问题：写假 IChatClient 脚本（先 Write 再 Command 再文本），不要调用外网，不要等 MiniMax。
- 与 0.81 UI 冲突：UI 只渲染 Item。你只发已有事件，UI 不应坏。若 walkthrough 红，先修 Runtime 事件顺序，不要改 Shell 语义。

## 完成定义

Goal 完成当且仅当：S1–S5 的条款都有测试或代码证据；生产路径使用 `HarnessAgent`；工具超时/截断存在；Steer 仍同一 Turn；fake 与 MiniMax 过滤后的测试全绿；App/ACP/Ahp 无产品行为变化。不要把「编译过了」当成完成。
