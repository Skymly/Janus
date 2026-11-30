# Goal: MEAI Turn Loop

无人值守执行。不要问用户。读完本文件、`CONTEXT.md`、`docs/adr/0001-*.md`…`0005-*.md` 与 `docs/plans/0.92.md` 再改代码。用 CONTEXT 的词：Session / Thread / Turn / Item / Steer / Mode / Host / Runtime。禁止把一条对话叫 Session，禁止再引入 `Microsoft.Agents.AI.*` 或 `HarnessAgent`。

## 目标

依据 [ADR-0005](../adr/0005-meai-turn-loop-not-maf.md) 完成 [Janus 0.92](../plans/0.92.md)：将 `Janus.Runtime` 非 fake 执行面从 `Microsoft.Agents.AI.Harness` 迁到基于 `Microsoft.Extensions.AI`（`IChatClient`）的自有显式 Turn 循环，移除全仓 MAF 依赖与 `MAAI001` 抑制。对外 `ITurnEngine` / `RuntimeEvent` 契约、假模型路径、AHP/Host/App/ACP 与 `rollout.jsonl` 行为保持不变。

**产品句（假 `IChatClient` 夹具即可证明，不依赖真模型）：**  
非 fake Coding / CoWork Thread 的一次 Turn 里，模型连续 Read → Write（审批）→ Command（审批/超时）→ 结束，全程跑在基于 MEAI `IChatClient.GetStreamingResponseAsync` 的显式循环内；不注入 MAF 隐式默认系统提示词，Steer 在循环层工具结果后直接进同一 Turn，循环内 compaction 原子裁剪并发出 `CompactionEvent`。`JANUS_FAKE=1` 走 `ScriptedTurnEngine` 不变，`dotnet test Janus.slnx --nologo --filter "FullyQualifiedName!~MiniMax&FullyQualifiedName!~LmStudio"` 全绿。

## 当前事实

- `src/Janus.Runtime/Janus.Runtime.csproj` 引用了 `Microsoft.Agents.AI` 1.28.0 与 `Microsoft.Agents.AI.Harness` 1.28.0，并抑制 `MAAI001`。
- `src/Janus.Runtime/CodingLiteTurnEngine.cs` 是全仓唯一使用 MAF 的文件：每次 Turn 现造一次性 `HarnessAgent` 与 `AgentSession`，并禁用了 `AgentModeProvider`、`TodoProvider`、`ToolAutoApproval`、`FileMemory`、`WebSearch`、`AgentSkillsProvider`、`OpenTelemetry`；通过 `ProbeChatClient` 猜测超限、通过 `RequireInjector` + `WorkspaceTools` 里的 `SteerFlush` 回调绕行 Steer、通过 `NotifyingCompactionStrategy` 包装实验性 `ContextWindowCompactionStrategy`。
- `ChatClientFactory.CreateEngine(forceFake: true)` 返回 `ScriptedTurnEngine`；`CompositeTurnEngine` 的 External ACP 分支在 `Janus.Protocols.Acp`。

## 可验收条款

1. **零 MAF 依赖**：`src/Janus.Runtime/Janus.Runtime.csproj` 不再引用 `Microsoft.Agents.AI`、`Microsoft.Agents.AI.Harness` 或 `MAAI001`；全仓 `src/` 与 `tests/` 不存在 `Microsoft.Agents` 引用。
2. **显式 MEAI 循环**：`CodingLiteTurnEngine` 直接通过 `while (iteration < maxIterations)` 调用 `_client.GetStreamingResponseAsync(messages, chatOptions, cancellationToken)`：
   - 系统提示词只包含 `TurnInstructions.Build(...)`，不混入额外默认 harness 指令；
   - 流式输出 `TextReasoningContent` → `ReasoningEvent` 与文本增量 → `AgentMessageEvent`；
   - 收集并按序执行该轮 `FunctionCallContent`（保留 `WorkspaceTools` 的审批门、超时、输出截断、读文件上限与路径边界），将 `FunctionResultContent` 作为 `ChatRole.Tool` 消息追加进 `messages`；
   - 达到或超过 `JANUS_HARNESS_MAX_ITERATIONS`（默认 40）仍有工具调用需要继续采样时，直接发 `TurnFailedEvent` 并结束，删除 `ProbeChatClient`。
3. **循环层 Steer**：工具结果回填之后、下一次采样之前，直接在循环内 Drain `SteerMailbox` 并追加 `ChatRole.User` 消息；删除 `RequireInjector` 与 `WorkspaceTools` 中的 `beforeNextSample`/`SteerFlush` 回调。`ConsumesSteerBetweenModelSamples` 保持绿色。
4. **循环内原子 Compaction**：保留现有 `ModelContext` 与 `JANUS_COMPACT_CHARS` 跨 Turn 压缩。当配置了 `ContextWindowTokens` + `MaxOutputTokens`（环境变量或模型能力档位）时，循环内在采样前按 token 预算执行原子分组压缩（确保 assistant `FunctionCallContent` 与对应 `ChatRole.Tool` 结果成对保留或成对裁剪）并发出已有 `CompactionEvent`，删除 `NotifyingCompactionStrategy`。
5. **事件与取消契约不变**：`TurnStartedEvent` 在前，成功发 `TurnCompletedEvent`，取消发 `TurnAbortedEvent`（杀进程树、丢弃未决审批），异常发 `TurnFailedEvent`；Coding work modes（`Code`/`Plan`/`Ask`）、审批策略（`Default`/`Auto`/`Assist`/`Bypass`）与假模型 `JANUS_FAKE=1` 行为不变。
6. **测试全绿**：更新 `CodingLiteTurnEngineTests`（替换检查调用栈 `"HarnessAgent"` 的断言，补齐不注入额外系统提示词、原子 tool-call/result compaction 等单测），CI 等价测试命令全绿。

## 明确禁止

- 改 `ITurnEngine`、`RuntimeEvent`、`Janus.Host`、`Janus.Ahp`、`Janus.App`、`Janus.Protocols.Acp`、`Janus.Cli` 或 `rollout.jsonl` 格式
- 把 `ScriptedTurnEngine` 改走 MEAI 循环
- 本目标内顺手接入新协议（OpenAI Responses、Anthropic Messages）、改造 DeepSeek `reasoning_content` 回放、或实现子 agent / PTY / OS sandbox
- 引入其他 `MicrosoftAgentFramework`（`Microsoft.Agents.AI.*`）NuGet 包
- 跳过或弱化审批、超时、路径越界测试
- 执行 `git commit` 或 `git push`

## 架构竖切

```text
Janus.Runtime       ← 本 Goal 唯一代码热区：Janus.Runtime.csproj、CodingLiteTurnEngine.cs、WorkspaceTools.cs（及必要时的循环 compaction 辅助）
Janus.Runtime.Tests ← CodingLiteTurnEngineTests.cs
Janus.Host / Ahp / App / Protocols.Acp / Cli ← 不改
```

## 工作顺序（按序做，每步可测再下一步）

### S1 — 显式 MEAI 循环替换 `AsHarnessAgent`
用显式 `while` 循环与 `_client.GetStreamingResponseAsync` 替换 `AsHarnessAgent` / `HarnessAgentOptions`；保留 `TurnInstructions.Build(...)`、`ReasoningOptions`/`AdditionalProperties`、多轮工具执行、取消处理与事件通道；删掉 `ProbeChatClient` 并直接处理 `maxIterations` 超限。

### S2 — 循环层 Steer 清理
在循环内工具结果回填后 Drain `SteerMailbox` 并追加 `ChatRole.User` 消息；移除 `RequireInjector`、`SteerFlush` 与 `WorkspaceTools` 中的 `beforeNextSample` 回调。确认 `ConsumesSteerBetweenModelSamples` 通过。

### S3 — 循环内原子 Compaction
实现不依赖 `Microsoft.Agents.AI.Compaction` 的循环内原子压缩：保持 `ModelContext` 跨 Turn 压缩不变；在设置 `ContextWindowTokens` + `MaxOutputTokens` 且超过输入预算时，按 assistant 工具调用与 `Tool` 结果成对原子边界压缩旧消息并发送 `CompactionEvent`，移除 `NotifyingCompactionStrategy`。

### S4 — 清理 MAF 依赖与验收
从 `src/Janus.Runtime/Janus.Runtime.csproj` 删除 `Microsoft.Agents.AI`、`Microsoft.Agents.AI.Harness` 和 `<NoWarn>;MAAI001</NoWarn>`；更新与补全 `tests/Janus.Runtime.Tests/CodingLiteTurnEngineTests.cs`；确认 `src/` 与 `tests/` 零 `Microsoft.Agents` 引用；运行验收命令确认全绿。

## 验收命令

```powershell
dotnet test Janus.slnx --nologo --filter "FullyQualifiedName!~MiniMax&FullyQualifiedName!~LmStudio"
```

## 完成定义

Goal 完成当且仅当：S1–S4 全部完成；`Janus.Runtime` 不再引用任何 `Microsoft.Agents.AI.*` 包且无 `MAAI001` 抑制；`CodingLiteTurnEngine` 跑在显式 MEAI Turn 循环上；Steer、max iterations、命令超时/截断、循环内原子 compaction 与 `JANUS_FAKE=1` 均有测试证据且过滤后的测试全绿；未提交未推送。
