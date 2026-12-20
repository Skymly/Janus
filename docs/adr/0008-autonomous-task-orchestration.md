# 自主任务编排架构：活任务板、长程执行与受控 Subagent

**Status**：Accepted · 延续 [ADR-0001](0001-ahp-host-acp-adapters.md)、[ADR-0002](0002-thread-turn-item.md)、[ADR-0003](0003-one-runtime-two-modes.md)、[ADR-0005](0005-meai-turn-loop-not-maf.md)、[ADR-0006](0006-customizations-declarative-plugins-and-primitives.md) 与 [ADR-0007](0007-ui-ux-architecture-and-design-system.md) 的架构边界。

## Context

完成 [ADR-0005](0005-meai-turn-loop-not-maf.md)（MEAI 显式 Turn 循环）与 [ADR-0006](0006-customizations-declarative-plugins-and-primitives.md)（Customizations 全四期）后，Janus 已具备透明可控的执行底座，但在面对 5–30 分钟级别的复杂工程或研究型大任务时，对比 DeepSeek Harness 与 Devin 的自主任务编排体验，仍存在五类结构性缺口：

1. **计划是“死文本”而非“活任务板”**：`UpdatePlanAsync` 仅接受纯字符串并整块覆盖 `Item.Plan`，不支持依赖关系、阻塞/失败态、归属者或产出摘要，且不会作为常驻锚点注入每轮模型上下文，循环内裁剪后模型易丢失进度。
2. **原生工作区工具过于原始**：仅 `ReadFile`（无行号与范围）、`WriteFile`（全文件覆写、无真实 Unified Diff）、`RunCommand`（无流式输出与后台进程），缺少 `EditFile`、`ListDir`、`Glob`、`Grep`；在 `Ask`/`Plan` 只读工作模式下模型甚至无法列目录或搜索代码；单轮多工具调用全部串行。
3. **长程执行易撞墙与失忆**：默认 `MaxIterations = 40`，`LoopCompaction` 仅硬删旧消息而无循环内接力摘要；缺少停滞/死循环检测与未完成任务收口提醒。
4. **缺少隔离上下文的子 Agent 委派**：探索与批量生成全挤在主 `Thread` 上下文内，大型代码库任务易撑爆主上下文且无法对独立子任务并行扇出。
5. **进度可观测不够聚焦**：缺少锚定在流尾/输入区上方的活任务板卡片与实时耗时脉冲。

## Considered Options

* **引入 Microsoft Agent Framework（MAF `Workflows` / `HarnessAgent`）或静态 DAG 编排框架**：面向开发者预先画死节点与边的静态流水线，与 DeepSeek Harness / Devin 的「模型自主动态拆解与编排」定位不符，且重新引入 [ADR-0005](0005-meai-turn-loop-not-maf.md) 已解决的控制权冲突与双轨状态机。
* **在既有 MEAI 显式循环与 AHP + Host 状态机上原生演进自主任务编排（采纳）**：保持单一权威真相、零 MAF 依赖、完全可控的消息/工具/压缩/权限边界，按三个可独立验证的垂直切片推进。

## Decision

### 1. 分阶段垂直切片

1. **Slice 1（编排地基 · 优先落地）**：
   * **结构化活任务板**：向后兼容演进 `Janus.Ahp.PlanStep`（新增 `Blocked`/`Failed` 状态及 `BlockedBy`/`Owner`/`Note` 字段，通过可选 `StepsJson` 序列化并保留旧 TSV `Steps` 兼容）；Runtime 新增增量工具 `TaskCreate` / `TaskUpdate` / `TaskList`（兼容保留 `UpdatePlan`）。每次请求在压缩后投影当前任务板，见下方决策更新。
   * **现代工作区工具链**：增强 `ReadFile`（可选 `startLine`/`endLine` 与行号输出）；新增全模式可用的只读工具 `ListDir`、`Glob`、`Grep`（严格走 `WorkspacePath.Resolve`）；新增 `EditFile`（精确上下文替换 `oldText` → `newText`，内部自动生成标准 Unified Diff 写入 `FileChangeEvent.Patch` 并在审批摘要呈现；`WriteFile` 同步生成真实 Unified Diff）。
   * **只读工具并发调度**：`CodingLiteTurnEngine` 对单轮连续只读无副作用工具并发执行（受信号量限流，存在对应 Hook 时降级串行），有副作用工具严格按序执行并保序回填 `ChatRole.Tool`。
   * **锚定任务板卡与实时耗时脉冲**：在 `Janus.App` 新增独立 `Views/TaskBoardCard.fs`（不增长 `Shell.fs`），按 [ADR-0007](0007-ui-ux-architecture-and-design-system.md) 中性炭黑/纸白令牌呈现「实时耗时脉冲 + 锚定任务板卡」。
2. **Slice 2（长程自主执行与防退化闭环）**：
   * 采集 `ChatResponse.Usage`（输入/输出/缓存 Token）并投影只读 `TurnUsage`（衔接 ADR-0007 Phase 5 遥测）；
   * 循环内接力摘要压缩（优先调用 `ModelRoutes.Compaction`，失败优雅降级到 `LoopCompaction.PlanTrim`，活任务板与已加载知识免裁剪）；
   * 分层迭代预算、停滞/死循环检测（`StallDetector`）、未完成任务收口提醒门（Completion Gate）；
   * `RunCommand` 启动即发 `Running` 并节流推送流式输出，支持受控后台命令（`Start/Read/StopBackgroundCommand`）。
3. **Slice 3（多 Agent 编排：Coordinator + Worker Subagents）**：
   * 在 `Janus.Host` 将 Subagent 建模为挂在父 `Turn` 下的受控子 `Thread`（`Thread.Parent: SubagentRef option`，默认隐藏于主侧栏，支持从任务卡/`轨迹` 下钻查看），延续「单 `Thread` 最多一个前台 `Turn`」不变量并支持并发扇出；
   * 通过 `ISubagentOrchestrator` 向主模型暴露 `SpawnSubagent` / `WaitSubagents` / `MessageSubagent` / `CancelSubagent`（内置 `explorer`/`worker`/`verifier` 角色）；
   * 权限严格单调递减（永不提权）、审批统一透传至父 `Thread`、默认递归深度 1、父 Turn 取消时级联取消子 Turn 与进程树；第一版可写 Worker 采用「共享工作区 + 进程内按规范路径加锁」，后续按需扩展 Git Worktree 隔离。

### 2. 硬性边界与兼容性约束

* **零 `rollout.jsonl` 破坏**：`StepsJson`、`Usage`、`Parent` 等新字段均采用可选序列化，旧日志无损回放。
* **术语与安全不变**：遵守 [CONTEXT.md](../../CONTEXT.md)（禁止称 `Thread` 为 `Session`/「会话」，禁止称 `Runtime` 为 `Harness`）；任何工具与 Subagent 均不得绕过 `WorkspacePath.Resolve`、`WorkMode` 只读约束或 `ApprovalGate`。
* **`JANUS_FAKE=1` 与 ACP v1 兼容**：脚本化夹具引擎与既有 ACP 合同保持全绿。

## Consequences

* **`Janus.Ahp`**：`PlanStepStatus` 增加 `Blocked` / `Failed`，`PlanStep` 增加 `BlockedBy` / `Owner` / `Note`，`Codec.fs` 支持 `StepsJson` 与旧 TSV 双向兼容。
* **`Janus.Runtime`**：`WorkspaceTools` 按职责拆分为分部文件（`WorkspaceTools.Explore.cs`、`WorkspaceTools.Edit.cs`、`WorkspaceTools.Tasks.cs` 等），`CodingLiteTurnEngine` 支持只读并发调度与活任务板上下文注入。
* **`Janus.Host`**：`ActionMapper`、`TurnDirector` 与 `ThreadHistory` 同步承载结构化 `PlanStep` 与跨 Turn 活任务板继承，并为 Slice 2/3 预留清晰扩展点。
* **`Janus.App`**：新增模块化 `Views/TaskBoardCard.fs`，在输入框上方呈现锚定任务卡与运行中实时耗时脉冲，保持 `Shell.fs` 精简。

## 决策更新：单次请求中的动态状态

原方案将任务板、检查摘要放在 `TurnInstructions.Build`，每次更新都会改变长请求的前部。循环内压缩还会累积过期状态。现由 `LiveTurnState` 在完成历史压缩后生成有界快照，静态指令只说明如何使用这些不可信数据。规则、路由、实际加载的知识发生变化时仍更新指令。

- 在请求副本中扩展最近一批受支持的 Janus 工具结果，例如给命令 JSON 增加 `janusState`。保留原调用标识、助手消息身份和工具配对。文件正文、MCP 数据等保持原样。没有合适结果、空间不足或恢复时，追加一次本地只读的 `TaskList` 调用与结果对。这是协议层表示，不执行工具、不增加模型调用次数，也不写入 `Turn.Items`。
- 重试复用同一投影；下个步骤从活任务板和验证账本重建。压缩请求、历史和 Steer 不追加这份快照。任务标签、历史范围、备注与验收声明没有授权效力。原有 `Plan`、旧 TSV、AHP 与 ACP 的消息类型不变。
- 代价是部分请求会多一对消息，极大任务板只提供摘要。启用 DeepSeek 思考回传时，本地调用使用空的 `reasoning_content`，真实助手消息继续按原身份回传。[离线测试](../reliability-validation.md)检查 HTTP 序列化顺序、重复份数和字节前缀；供应商对思考字段、工具历史和缓存的具体处理仍需单独验证。
