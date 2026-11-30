# 用 MEAI 显式 Turn 循环替代 MAF，仍用 F# 持有纯状态，不 fork Codex

**Status**：Accepted · 部分取代 [ADR-0004](0004-maf-fsharp-not-fork-codex.md)（替换 MAF 执行面决策；保留「F# 持有纯状态」与「不 fork Codex」两项决策）。

## Context

实际接入并运行 `Microsoft.Agents.AI` 与 `Microsoft.Agents.AI.Harness`（1.28.0）后，全仓仅 `src/Janus.Runtime/CodingLiteTurnEngine.cs` 一处使用，且几乎禁用了 `HarnessAgent` 的全部内建特性（`DisableAgentModeProvider`、`DisableTodoProvider`、`DisableToolAutoApproval`、`DisableFileMemory`、`DisableWebSearch`、`DisableAgentSkillsProvider`、`DisableOpenTelemetry`、`FileAccessStore = null`、`ChatHistoryProvider = null`）。原因在于 Janus 已经自持 `WorkModes`、`ApprovalGate`/`ApprovalRules`/`ChatClientApprovalJudge`、`WorkspaceTools`、`ModelContext` 与 F# AHP + `rollout.jsonl`。

`HarnessAgent` 实际仅承担了三项职责，且均带来绕路复杂度与副作用：

1. 工具调用循环与最大轮次本质来自 MEAI `FunctionInvokingChatClient`，且因 `HarnessAgent` 吞掉超限原因，被迫额外维护 `ProbeChatClient` 猜测是否超限。
2. 中途 Steer 注入被迫依赖 `RequireInjector` 从内部管道抠出 `MessageInjectingChatClient`，并在 `WorkspaceTools` 各工具尾部挂接 `SteerFlush` 回调。
3. 循环内 Compaction 依赖实验性 `CompactionStrategy`（迫使抑制 `MAAI001`）并套一层 `NotifyingCompactionStrategy`，而跨 Turn 压缩仍由 `ModelContext` 独立维护。
4. `HarnessAgentOptions.HarnessInstructions` 默认为 `null` 时会静默拼接微软自带 `DefaultHarnessInstructions`，使模型每轮消费一份不受 Janus Mode 控制的黑盒系统提示词；两个 MAF 包还传递拉入 `Google.Protobuf`、`Microsoft.Extensions.AI.Evaluation`、`Microsoft.Extensions.Compliance.Abstractions`、`Microsoft.Extensions.VectorData.Abstractions`、`Microsoft.ML.Tokenizers` 等十余个无关依赖。

审视 `MicrosoftAgentFramework` 名下其余 NuGet 包（`Foundry`、`DurableTask`、`Hosting.AzureFunctions`、`Purview`、`Workflows*`、`Declarative*`、`GitHub.Copilot`、`OpenAI`、`Anthropic`）：云端托管与 DAG/YAML 编排不符合本地优先桌面 Host 定位；外部 coding agent 已有开放的 ACP（`ExternalAcpTurnEngine`）；Provider 封装则会屏蔽 Janus 在 `ChatClientFactory` 需要的底层 `IChatClient` 与 HTTP Pipeline 细粒度控制（如 `OpenCodeGoHeadersPolicy`、`ModelRequestOptionsPolicy`、DeepSeek 思考开关）。

## Decision

- Runtime 执行面直接使用 **`Microsoft.Extensions.AI`（`IChatClient`、`ChatMessage`、`ChatOptions`、`AIFunctionFactory`、`FunctionCallContent`、`TextReasoningContent`）+ Janus 自有的显式 Turn 循环**。
- 从项目移除 `Microsoft.Agents.AI` 与 `Microsoft.Agents.AI.Harness` 依赖，也不引入 `MicrosoftAgentFramework` 名下的其他包；`JANUS_FAKE=1` 仍走 `ScriptedTurnEngine`。
- 未来新增模型协议或厂商（如 OpenAI Responses、Anthropic Messages）统一面向 MEAI `IChatClient` 适配，不接入 MAF `AIAgent` 封装。
- 保持 ADR-0004 的其余边界不变：C# 负责 IO、进程、MEAI Runtime 与 ACP 线协议；F# 负责 AHP 类型、纯 reducer 与 FuncUI + Elmish；不 fork `openai/codex`。

## Consequences

- `ITurnEngine` 与 `RuntimeEvent` 契约不变，`Janus.Host` / `Janus.Ahp` / `Janus.App` / `Janus.Protocols.Acp` 零改动。
- Turn 循环、消息列表、Steer 注入落点、原子 tool-call/result compaction、系统提示词以及后续 `reasoning_content` 无损回放均由 Janus 100% 可见可控，不再与 MAF 的 `AgentSession` / `AIContextProvider` 生命周期冲突。
