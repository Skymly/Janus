# 从 OpenCode v2.6.4 看 Janus 的改进机会

## 基准与方法

基准是 OpenCode v2.6.4（`a448ad5c1c124f63b3395a2099a9f19269282247`）与 Janus 当前 HEAD（`ca27119bee8eef2339955d72bb89f74d5f1118cc`）。OpenCode 部分沿源码和测试静态阅读；Janus 部分阅读实现、测试和文档，并使用临时工作区的受控 `IChatClient` 做了追加输入与压缩边界探针。未运行 OpenCode 程序，也没有修改 Janus 运行时代码。

## 先保留 Janus 已经做对的部分

1. **Host / Runtime / Client 分层值得保留。** `Janus.Host` 持有 AHP 权威状态，`Runtime` 只产出事件，ACP 作为适配器接入；这一分层适合多窗口和编辑器接入。[ADR-0001](../../docs/adr/0001-ahp-host-acp-adapters.md) 与 `JanusHost` 的 reduce/commit 路径已经明确了这个边界。[JanusHost.cs#L130-L163](../../src/Janus.Host/JanusHost.cs#L130-L163)
2. **显式 Turn 循环是正确的执行面。** `CodingLiteTurnEngine` 直接控制工具、审批、Steer、压缩和结束状态。[CodingLiteTurnEngine.cs#L316-L401](../../src/Janus.Runtime/CodingLiteTurnEngine.cs#L316-L401) OpenCode 也把一步执行拆成可结算的 runner/step，并把 provider 流、工具和终态分开。[step.ts#L81-L123](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/core/src/session/runner/step.ts#L81-L123)
3. **文件安全和媒体同意应继续作为 Janus 的差异化能力。** 写入前绑定文件版本并在提交时复核，已经覆盖正常编辑、原子替换、删除和创建竞争；审批、路径边界、ACP 图片同意也在同一 Host 权限面内。这里适合吸收 OpenCode 的实现细节，保持 Janus 自己的安全语义。
4. **AHP reducer、Thread/Turn/Item、Customizations、MCP trust 和测试矩阵是可复用地基。** 迁移存储或增加工具目录时，应通过现有 action/reducer 和 `TurnRequest` 扩展，避免在 UI 再造一份 transcript。

## P0：修复追加输入的生命周期

### 事实

Janus 在 [循环开始处 Drain SteerMailbox](../../src/Janus.Runtime/CodingLiteTurnEngine.cs#L316-L327)，收到没有工具调用的回复后直接完成 Turn。[完成分支](../../src/Janus.Runtime/CodingLiteTurnEngine.cs#L547-L592) 不再检查 mailbox。Host 却在 [Steer 方法](../../src/Janus.Host/TurnDirector.cs#L376-L400) 中先写入可见 User Item，再把文本放进进程内 mailbox。

临时探针的结果：

```text
有后续工具步骤：acceptedSteer=True，sawSteer=True
纯文本收尾：acceptedSteer=True，sawSteer=False
```

因此，模型正在输出最终文本时收到的追加可能已经显示在历史里，却没有进入本轮模型请求，也没有自动触发后续 Turn；它只能等待用户下一次输入时作为历史材料再次出现。这是一次真实的追加语义丢失。

OpenCode 把待处理输入持久化为 inbox 行，明确区分 `steer` 与 `queue`，并在 runner 的安全边界统一 promote；追加输入会优先于下一条排队输入。[inbox.ts#L162-L225](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/core/src/session/inbox.ts#L162-L225) [inbox.ts#L275-L305](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/core/src/session/inbox.ts#L275-L305) [runner/llm.ts#L109-L150](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/core/src/session/runner/llm.ts#L109-L150)

### 建议

把 Steer 从“可见 Item + 瞬时 mailbox”提升为 Host 管理的待处理输入：

1. 每条追加先写入带 ID 的持久记录，状态包含 `steer`、`queue`、`delivered`、`cancelled`。
2. Runtime 只在采样之间的安全边界消费；无工具的最终回复到达时，先检查待处理 Steer，再决定继续当前 Turn 或提交终态。
3. 已经提交终态后到达的 Steer 自动成为新 Turn，并保留明确的 intent。
4. 图片或其他媒体使用独立的受限 blob 存储，记录只保存引用；消费、取消、断连和重启都执行释放。
5. 以“写入 pending + promote/ack”作为原子状态转移，增加“最终文本同时到达 Steer”“重启后恢复文本”“取消后不再执行”的回归测试。

OpenCode 的 inbox 数据库投影和媒体引用可以借鉴；Janus 可以先在现有 AHP/JSONL action 上实现，再决定是否迁移底层存储。

## P1：让压缩保留目标和最近证据

### 事实

Janus 已经按完整工具批次裁剪，并可使用专用模型生成 handoff summary。[LoopCompaction.cs#L48-L139](../../src/Janus.Runtime/LoopCompaction.cs#L48-L139) [CodingLiteTurnEngine.cs#L347-L400](../../src/Janus.Runtime/CodingLiteTurnEngine.cs#L347-L400) 但确定性裁剪可以移除原始用户输入；临时探针在紧窗口下观察到：

```text
tight-context | compaction=Compacted 2 earlier messages...
next Turn | original=False
```

任务板虽然会固定注入，但用户目标没有单独的不可裁剪表示。压缩事件进入历史后，`ThreadHistory` 还会从该压缩点重新构造下一轮上下文。[ThreadHistory.cs#L13-L34](../../src/Janus.Host/ThreadHistory.cs#L13-L34)

OpenCode 的摘要规则要求保留尚未解决的用户请求、精确路径/符号/命令和工作状态。[compaction.ts#L238-L275](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/core/src/session/compaction.ts#L238-L275) 它还用 `keepID` 指向摘要旁边保留的最近原文。[history.ts#L295-L333](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/core/src/session/history.ts#L295-L333)，并在接近窗口上限时后台预计算摘要，避免把摘要请求放在执行关键路径上。[compaction.ts#L425-L455](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/core/src/session/compaction.ts#L425-L455)

### 建议

把上下文分成三层：

- **不可裁剪区**：首次用户目标、尚未解决的 Steer、当前工作模式和安全约束。
- **结构化状态区**：Task Board、检查结果、已应用路径、阻塞原因、当前模型路由。
- **可裁剪对话区**：旧文本、旧工具结果和重复探索。

每个压缩结果保存 `keepThroughItemId` 或等价引用，保留最近若干完整工具批次和当前用户输入。压缩摘要应使用结构化模板，明确携带未完成请求、未提交改动、验证状态和下一步。窗口接近阈值时可在 Turn 空闲阶段后台生成摘要，真正超限时只切换已经验证的摘要。OpenCode 的 measured prompt buckets 也适合用于 Janus 的 `TurnUsage`：分别统计 system、tools、files、shell、agents、media、chat，并保留总输入 token。[session-context-usage.ts#L11-L85](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/schema/src/session-context-usage.ts#L11-L85)

验收条件：压缩前后每个下一轮请求都包含原始目标或等价的精确结构化目标；最近工具批次的调用与结果保持成对；模型切换、重启和失败重试不会复用过期摘要。

## P1：持久化执行收口、工作区快照和重启审阅

### 工作区净变更

OpenCode 使用独立的工作区快照仓库，并以消息表里的开始/结束快照计算区间差异；区间中间的手工修改仍会进入净差异，结果只表达净变化，来源保持未归因。[snapshot.ts#L101-L116](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/core/src/snapshot.ts#L101-L116) [diff.ts#L98-L148](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/core/src/session/diff.ts#L98-L148) 它另有按路径还原磁盘的 `revert` 操作。[revert.ts#L35-L51](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/core/src/session/revert.ts#L35-L51)

Janus 在首个 Coding Turn 前建立基线，当前最多保留四份内存基线；Host 重启后只能统计历史路径现存数量，净差异在重启后不可恢复。[TurnDirector.cs#L255-L258](../../src/Janus.Host/TurnDirector.cs#L255-L258) [WorkspaceReview.cs#L14-L37](../../src/Janus.Host/WorkspaceReview.cs#L14-L37) `Rollback` 只截短 Thread 历史和 Changeset，不还原磁盘。[JanusHost.cs#L271-L286](../../src/Janus.Host/JanusHost.cs#L271-L286)

建议提供一个用户可开启的跨重启审阅选项：只持久化工作区、相对路径、内容摘要、采样范围和 `Partial` 信息，延续敏感路径过滤和扫描预算；它只报告可确认的路径级增删改，并始终标注来源未归因。另提供单独的“按路径还原”操作，必须经过版本核对和写入审批；Thread Rollback 与磁盘撤销保持独立。

### Turn 和工具收口

OpenCode 在重启时使用 durable execution claim 识别半途崩溃的 Turn，并对未结算的 assistant、tool call 执行收口。[store.ts#L95-L115](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/core/src/session/store.ts#L95-L115) [runner/llm.ts#L82-L107](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/core/src/session/runner/llm.ts#L82-L107) 发布器要求 check-and-mark 在一次不可让出的临界段内完成，避免取消留下“已检查但没有结算事件”的状态。[publish-stream-event.ts#L99-L109](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/core/src/session/runner/publish-stream-event.ts#L99-L109)

Janus 已有 rollout 重放和 `AbortLeftovers`，但 [HostResume](../../src/Janus.Host/HostResume.cs#L25-L44) 会清除排队文本并中止未完成 Turn，媒体队列也只在内存中存在。这是明确的恢复策略，长期任务仍会丢掉用户尚未消费的排队输入。建议增加 durable Turn claim、pending input 和 tool settlement 三类 action，至少先保证：

- 崩溃后能区分“工具尚未发出”和“工具可能已经执行但结果丢失”；
- 可能已经执行的外部工具不自动重放；
- 每个工具调用最终都有 `completed`、`failed`、`aborted` 或 `unknown`；
- 重启恢复不会重复审批或重复文件副作用。

## P1：给 AHP 通知加背压和失联策略

Janus 的 WebSocket Host 对每个 action 使用 fire-and-forget 的 `SendNoticeAsync`。[AhpWebSocketServer.cs#L46-L67](../../src/Janus.Host/AhpWebSocketServer.cs#L46-L67) 单连接发送虽然有 semaphore，但慢客户端仍会积累大量待运行发送任务，发送异常也被静默吞掉。已有 seq 和快照重订阅机制是好的基础，应继续保留。

OpenCode 的 EventFeed 为每个订阅者建立有容量的队列；溢出时明确注销订阅并返回 `SubscriberOverflow`，同时停止无限等待。[event-feed.ts#L8-L19](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/server/src/event-feed.ts#L8-L19) [event-feed.ts#L57-L70](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/server/src/event-feed.ts#L57-L70)

建议每个 AHP 连接拥有一个有界的 action 队列和单独发送循环。达到上限后记录 overflow、关闭连接或强制客户端用最新 snapshot 重订阅；发送任务只保留一个，避免每个 action 创建一个后台 Task。增加慢客户端、流式文本高频更新、断线重连和 seq gap 的压力测试。

## P1：减少每轮工具 schema 和 MCP 目录占用

Janus 每轮把内置工具和已发现的 MCP 工具全部放进 `ChatOptions.Tools`。[CodingLiteTurnEngine.cs#L142-L215](../../src/Janus.Runtime/CodingLiteTurnEngine.cs#L142-L215) MCP 目录在每次 Turn 启动时发现，名称冲突处理已经做得很稳健。[McpCatalog.cs#L28-L99](../../src/Janus.Runtime/McpCatalog.cs#L28-L99) 但工具数量增长会直接占用每次模型请求的上下文。

OpenCode 使用 Code Mode catalog：少量 pinned 工具带完整签名，其余工具只展示简短名称和用途，模型先通过 `search` 取得需要的签名。[catalog.ts#L7-L18](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/core/src/codemode/catalog.ts#L7-L18) [catalog.ts#L61-L79](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/core/src/codemode/catalog.ts#L61-L79) 其非 pinned 目录还有固定预算。[catalog.ts#L137-L160](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/core/src/codemode/catalog.ts#L137-L160)

Janus 可采用两级目录：

1. 始终提供少量核心工具，如 `ReadFile`、`Grep`、`EditFile`、`RunCommand`、`TaskList`。
2. 其他内置工具、Skill 工具和 MCP 工具只提供有预算的摘要；增加 `SearchTools`/`LoadToolSchema`，按需把完整 schema 加入下一次请求。

工具的审批、真实执行和历史投影仍由 Host/Runtime 控制。这个改动首先要做 token 对照测试，再决定是否把 MCP 工具从函数调用改成 Code Mode 执行。

## P1：保存被截断的完整工具输出

OpenCode 在工具结果超过模型预算时把完整输出写进带保留期的 `tool-output` 文件，模型收到头尾和文件路径，后台定期清理。[tool-output.ts#L14-L37](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/core/src/tool-output.ts#L14-L37) [tool-output.ts#L101-L147](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/core/src/tool-output.ts#L101-L147)

Janus 的 `ToolResultBudget` 只在内存中截断，并返回继续读取提示。[ToolResultBudget.cs#L22-L70](../../src/Janus.Runtime/ToolResultBudget.cs#L22-L70) `JANUS_TURN_TEMP` 更适合模型主动创建材料。长命令输出超过预算时，模型无法读取被丢弃的完整部分。

建议增加一个受工作区/Turn 限制的内部输出 artifact：写入完整 stdout/stderr，返回随机短 ID、字节数、截断摘要和 `ReadToolOutput`；设定 TTL、单 Turn 数量和总字节上限，rollout 继续只保存元数据。工具输出含凭据时沿用 MCP/命令脱敏逻辑。

## P1：把批准范围从“类别”细化到资源

Janus 的审批生命周期和高风险二次确认很清楚；[ApprovalGate](../../src/Janus.Runtime/ApprovalGate.cs#L11-L73) 的长期授权键却是 `(ThreadId, ApprovalKind)`，资源路径和 MCP tool 名称没有进入 grant key。`ApproveAsync` 对高风险动作会绕过已有 grant 再次询问，这是安全的，但普通 `WriteFile` 或 MCP 授权仍然偏粗。[WorkspaceTools.cs#L500-L586](../../src/Janus.Runtime/WorkspaceTools.cs#L500-L586)

OpenCode 的 permission policy 支持有序覆盖层、fallback 层、资源通配符和 `deny > ask > allow` 的合并规则。[policy.ts#L69-L147](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/core/src/permission/policy.ts#L69-L147)

建议保持 Janus 的人工审批 UI 和高风险规则，在授权记录中增加规范化 path、命令类别、MCP server/tool pattern 及作用域。匹配采用“更具体规则优先、显式拒绝优先、工作模式和 workspace 边界始终生效”。这样可以让用户批准某个目录或某个 MCP tool，同时拒绝同类的其他资源。

## P2：加强协议错误和可观察性

Janus 的 AHP WebSocket 读取循环在 JSON 解析失败、缺少 `method` 或缺少 `id` 时直接继续读取，调用方收不到对应错误响应。[AhpWebSocketServer.cs#L153-L191](../../src/Janus.Host/AhpWebSocketServer.cs#L153-L191) OpenCode 的 protocol 包为 `InvalidRequestError`、`RpcError`、`UnauthorizedError`、`ConflictError` 等情况定义了结构化错误类型。[errors.ts#L1-L56](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/protocol/src/errors.ts#L1-L56)

建议给每个可解析的请求返回带原始 `id` 的错误码和安全消息；无法读取 `id` 时记录限长诊断并关闭当前请求或连接。未知方法、版本不兼容、权限拒绝、冲突和过期 action 应分别投影，日志保留 correlation id、method、threadId 和结果类型，避免记录 prompt、参数正文及凭据。

## P2：吸收 OpenCode 的外围能力

### 工作区搜索与历史分页

Janus 侧栏过滤会遍历当前内存中所有 Thread、Turn 和 UserMessage。[ThreadRail.fs#L213-L229](../../src/Janus.App/ThreadRail.fs#L213-L229) OpenCode 用 SQLite FTS5 索引标题和用户/assistant 文本，并用 cursor 分页读取长历史。[search-index.ts#L11-L45](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/core/src/session/search-index.ts#L11-L45) [store.ts#L48-L63](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/core/src/session/store.ts#L48-L63)

当 Janus 的 rollout 规模继续增长时，建议增加 SQLite projection/FTS 索引，保留 JSONL 作为兼容导出或恢复来源。不要让 UI 直接拥有第二份权威状态。

### MCP 动态目录与连接状态

OpenCode 监听 MCP `listChanged` 能力并刷新工具、prompt、resource 目录。[client.ts#L1037-L1091](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/core/src/mcp/client.ts#L1037-L1091) Janus 当前 stdio client 初始化时不声明能力，读取循环也只处理带 id 的响应。[McpStdioClient.cs#L216-L249](../../src/Janus.Runtime/McpStdioClient.cs#L216-L249) [McpStdioClient.cs#L313-L400](../../src/Janus.Runtime/McpStdioClient.cs#L313-L400) 可以增加 `tools/list_changed` 的缓存失效和下一 Turn 刷新；调用丢失响应时应标为“可能已经执行”，继续保持不自动重试。

### Provider 重试策略

Janus 已经在完整响应未结束时丢弃工具批次，并固定重试两次。[CodingLiteTurnEngine.cs#L415-L525](../../src/Janus.Runtime/CodingLiteTurnEngine.cs#L415-L525) OpenCode 会根据错误类型、`retry-after`、不可达网络和超时次数分别设置策略，并对证书错误停止重试。[model-retry.ts#L11-L19](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/core/src/model-retry.ts#L11-L19) [model-retry.ts#L38-L97](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/core/src/model-retry.ts#L38-L97) Janus 可先增加 provider hint 和可配置退避，但只允许在工具尚未调度、请求可安全重放的边界使用。

### 写后格式化与诊断

OpenCode 的 formatter 默认关闭，启用后先写文件再格式化，并按最终磁盘内容生成 diff；LSP diagnostics 仍没有实现。[formatter.ts#L27-L41](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/core/src/config/plugin/formatter.ts#L27-L41) [file-write.ts#L82-L101](https://github.com/anomalyco/opencode/blob/a448ad5c1c124f63b3395a2099a9f19269282247/packages/core/src/file-write.ts#L82-L101)

Janus 现有验证和版本账本已经适合作为基础。下一步可先增加写后可选的只读 `RunProcess`/诊断检查，返回限长的文件、行号和错误摘要；超时标为未核实，写入成功记录继续保留。可写 formatter 应视为第二次写入，重新经过版本检查和审批。

## 推荐实施顺序

| 优先级 | 主题 | 验收重点 |
|---|---|---|
| P0 | Steer durable inbox | 最终文本收尾期间的追加不会丢失；重启、取消、图片排队均有明确结果 |
| P1 | 压缩目标锚点 | 原始目标、未完成任务和最近工具批次在压缩后可恢复 |
| P1 | Turn/tool settlement | 崩溃后不重复外部副作用，每个调用有终态或 `unknown` |
| P1 | AHP 背压 | 慢客户端不会无限创建发送任务，overflow 可恢复 |
| P1 | 工具目录与输出 artifact | 大 MCP 目录不拖垮上下文，截断输出可按权限读取完整副本 |
| P1 | 资源级授权 | 长期授权绑定 path/tool pattern，显式拒绝优先 |
| P2 | SQLite FTS、MCP listChanged、provider retry hint、写后诊断 | 长历史、动态 MCP 和异常 provider 的体验提升 |

## 最终判断

Janus 适合继续坚持“一个 Runtime、一个 Host 真相、显式审批和 reducer 投影”的路线。OpenCode 最值得借鉴的是执行生命周期的耐久性：输入 inbox、逐步结算、上下文 checkpoint、受控事件队列、工具输出 artifact 和可查询的存储投影。优先补齐 Steer 丢失与压缩目标丢失后，Janus 的文件安全、ACP/AHP 多客户端和 Customizations 设计可以形成清晰的产品边界。
