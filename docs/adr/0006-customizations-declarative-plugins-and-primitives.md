# 引入 Customizations：五类本地优先原语与声明式 Plugin

**Status**：Accepted · 延续 [ADR-0001](0001-ahp-host-acp-adapters.md)、[ADR-0002](0002-thread-turn-item.md)、[ADR-0003](0003-one-runtime-two-modes.md) 与 [ADR-0005](0005-meai-turn-loop-not-maf.md) 的边界。

## Context

完成 [ADR-0005](0005-meai-turn-loop-not-maf.md) 迁出 MAF、收敛至 MEAI 显式 Turn 循环后，Janus 已拥有完全可见可控的 `CodingLiteTurnEngine`、`TurnInstructions`、`WorkspaceTools`、`ApprovalGate`/`ApprovalRules`、`ModelContext`/`LoopCompaction` 以及 `McpStdioClient`/`ThreadMcp`。但在实际使用中，扩展能力仍存在结构性缺口：

1. **指令与规范无法外置**：`TurnInstructions.Build` 仅拼接固定前缀、`IMode.Instructions` 与 `WorkModeDescriptor.Instructions`，尚未读取工作区 `AGENTS.md` 或用户自定义规则文件。
2. **MCP 作用域、信任与参数受限**：现有 `ThreadMcpBinding` 仅支持按单条 `Thread` 绑定 `stdio` 进程，`AttachThreadMcp` 与 `ThreadMcp.Rehydrate` 会在单次工具审批前直接 `Process.Start`；`IMcpClient.CallAsync(string name, string text, ...)` 只接受单字符串参数并丢弃 `tools/list` 的 `inputSchema`；缺少全局/工作区级声明式注册、连接池复用与 `SettingsPage` 统一视图。
3. **缺少按需披露与跨 Thread 记忆**：所有背景知识只能塞进单次 Turn 提示词，无按需加载的流程包（Skills）；`rollout.jsonl` 与 `ModelContext` 仅覆盖单条 `Thread`，跨 `Thread` 无法复用用户偏好或项目经验（`Pin` 按 `CONTEXT.md` 不增加 context）。
4. **缺少确定性拦截点**：软性的提示词规则无法保证“写文件后自动格式化”等确定性动作，而硬编码在 `ApprovalRules.cs` 中的规则主要服务于自动/辅助审批，缺乏用户可定制的生命周期扩展点。
5. **扩展难以组合分发**：若分别配置 Rules、Skills、MCPs 与 Hooks，面向特定语言栈或工作流的复用成本过高。

为此，Janus 计划引入统一的 **Customizations** 集合，覆盖 **Plugins、Skills、MCPs、Hooks、Rules、Memory** 六项能力。

## Considered Options

* **将六项做成平级模块，并为 Plugins 引入 .NET 动态程序集（`AssemblyLoadContext`）**：扩展自由度高，但在 `.NET 11` 跨平台、ABI 演进、进程隔离与安全审计上成本极高，且违背本地优先、轻量可控的架构基调。
* **把全部 Customizations 内容直接写进 AHP `Session` 状态与 `rollout.jsonl`**：多 Client 同步最简单，但会把大段规则、记忆与敏感凭据混入事件日志，破坏 `rollout.jsonl` 的精简性，并违反不落盘明文密钥的约束。
* **声明式 Plugins 容器 + 五类文件驱动原语，Host 持有配置、信任与进程，Runtime 消费每 Turn 解析快照，AHP 仅持轻量覆盖与可观测投影（采纳）**：兼顾多 Client 一致性、本地透明可编辑、零重型依赖与清晰的安全边界。

## Decision

### 1. 分层模型：1 个分发容器 + 5 个能力原语

Customizations 不把 6 项做成平级执行机制，而是分为三层：

| 层次 | 能力 | 定位与职责 | 核心接入点 |
| :--- | :--- | :--- | :--- |
| **分发容器** | **Plugins** | 声明式组合包（`plugin.json`），将 Rules、Skills、MCPs、Hooks 打包成可安装、可开关、可共享的单元；**不加载外部 .NET DLL** | `Janus.Host` 清单解析与启停管理、`SettingsPage` |
| **上下文注入层** | **Rules** | 声明式软约束（行为规范、领域术语、编码风格），Phase 1 支持全局、工作区根 `AGENTS.md` 与 `.janus/rules/*.md` 静态注入；按路径动态规则留待 Phase 2 | `TurnInstructions.Build` |
| **上下文注入层** | **Skills** | 按需加载的流程/领域能力包（`SKILL.md` + 可选 `scripts/`、`references/`），采用渐进式披露：Turn 启动仅注入 `name + description` 索引，由模型调用只读工具或 `ComposerBar` `/skill` 加载正文 | `TurnInstructions.Build`、`WorkspaceTools`、`ComposerBar` |
| **上下文注入层** | **Memory** | 跨 `Thread` 长期记忆，采用本地透明 Markdown 文件 + 轻量索引（不引入向量库依赖），分为用户全局层与工作区层，提供受控读写/检索工具 | `TurnInstructions.Build`、`WorkspaceTools`、`ModelContext`/`LoopCompaction` |
| **执行与拦截层** | **MCPs** | 外部工具协议扩展，在现有 `McpStdioClient`/`McpCatalog` 基础上升级为全局/工作区/Thread 三级注册、完整 JSON Schema 参数与 Host 级连接池复用；远程传输（Streamable HTTP/SSE）单列后续阶段 | `Mcp.cs`、`McpCatalog.cs`、`JanusHost`、`TurnDirector`、`WorkspaceTools` |
| **执行与拦截层** | **Hooks** | 确定性生命周期拦截器，在 `BeforeTurnStart`、`PreToolUse`、`PostToolUse`、`BeforeCompact`、`AfterTurnComplete` 挂载外部命令/脚本，带超时与输出上限（复用 `WorkspaceToolLimits`） | `CodingLiteTurnEngine`、`WorkspaceTools`、`RuntimeEvent` |

### 2. 配置归属、凭据隔离与旧绑定迁移

严格遵循 [ADR-0001](0001-ahp-host-acp-adapters.md)、[ADR-0002](0002-thread-turn-item.md) 与 [ADR-0004](0004-maf-fsharp-not-fork-codex.md) 的职责切分：

* **本地配置与解析归 Host**：全局定义存放在 `%AppData%\Janus\customizations\`（与 `providers.json` 同级），工作区定义存放在 `<workspace>\.janus\`（及根目录 `AGENTS.md`）。由 `Janus.Host` 统一扫描、校验、解析，并在 `TurnDirector` 启动 Turn 时把不可变的解析快照传递给 Runtime。
* **凭据独立存储与日志脱敏**：现有 `ProviderCredentialStore` 将密钥熵绑定至模型端点 `baseUrl`，不直接复用；改为复用底层 `PilotKeyStore.TrySaveProtected`（Windows DPAPI）建立独立的 MCP/Hook 凭据存储与熵绑定，非 Windows 平台回退环境变量引用。参数、工具结果与错误信息进入 AHP 状态或 `rollout.jsonl` 前必须经过脱敏过滤，绝不落盘明文密钥。
* **AHP 仅持轻量覆盖与历史绑定迁移**：
  * 新写入的 AHP 状态与 `rollout.jsonl` 只保存**定义 ID、三态覆盖状态与脱敏摘要**，不再写入完整命令或敏感参数。
  * 保留对历史 `ThreadMcpAttached`（含明文 `command`/`args`）的只读解析兼容；在 Host 恢复、`Fork` 或 ACP `load` 遇到历史内联绑定时，统一采用**待确认信任策略**——不自动静默 `Process.Start`，而是标记为待用户确认后再启动；若引用定义已缺失，则在 UI 中明确提示缺失状态而不阻断打开 `Thread`。
  * Hook 拦截、Skill 加载、Memory 写入等运行时动作经 `RuntimeEvent` 由 Host reduce 为 AHP `Item`，确保多窗口与 `janus acp` 视图一致。`Janus.Ahp` 纯 Reducer 与 `Janus.App` UI 层严禁执行任何 Hook 或文件系统扫描。

### 3. 信任闸门、覆盖优先级、热重载与审批边界

* **三道安全闸门分离**：工作区声明的能力默认仅被**发现**，必须依次通过三道闸门才可执行：
  1. **工作区定义信任**：用户显式批准具体工作区定义后，才允许连接、启动进程或执行工具发现；当命令、参数或凭据引用哈希变更时须重新确认；显式撤销信任须立即阻止新调用并断开对应连接。历史 Thread 级 MCP 绑定不自动继承为永久工作区信任。
  2. **启用状态与模式过滤**：服务器或扩展本身处于启用状态，且满足当前 `Mode` 与 `WorkMode`（`Ask`/`Plan` 仍通过工具目录排除写文件、命令执行与 MCP 工具）。
  3. **单次工具调用审批**：运行时调用仍须经过 `ApprovalGate`（受 `ApprovalPolicyKind` 治理）。
* **审批规则现状边界**：提示词 **Rules** 与 `ApprovalRules.cs` 严格解耦。`ApprovalRules.IsCatastrophic` 当前服务于 `Auto`/`Assist` 策略（将高风险动作降级为 `Ask`），在 `Bypass` 或已有 `AcceptForSession` 授权下不额外拦截；本 ADR **保持现有审批语义不变**，同时规定任何 Rule、Skill 或 Plugin 均不得放宽 `ApprovalRules` 判定或突破 `WorkMode` 只读约束。
* **优先级与三态覆盖**：
  * 优先级顺序为：`Built-in (Mode / WorkMode)` ＜ `Global (%AppData%\Janus)` ＜ `Workspace (.janus & AGENTS.md)` ＜ `ENV (JANUS_MCP_*)` ＜ `Thread Override`。
  * Rules、Skills、Memory 默认按优先级叠加合并（受字符/Token 预算限制）；同名 MCP Server 与同名 Hook 按高优先级覆盖低优先级。
  * Thread 级覆盖显式区分三态：**继承（`Inherit`）**、**禁用继承项（`Disable`）**、**启用/附加（`Enable`）**；移除覆盖后恢复上级继承。
* **连接池与热重载语义**：Host 按 `(DefinitionId, ConfigHash, Workspace, CredentialRef)` 隔离并复用 MCP 连接。普通配置变更或热重载**从下一次 Turn 启动时生效**，正在运行中的 Turn 继续持有原快照与连接，旧连接采用延迟释放（等待在途调用结束后再 `DisposeAsync`，避免现行 `AttachReplacing` 立即释放导致在途 Turn 断连）。单个服务器发现失败或配置解析失败应产出可观测诊断，不得拖垮 Host 或其他可用工具。

### 4. Rules 发现契约与 MCP Schema 端到端契约（Phase 1 核心）

* **Phase 1 Rules 静态注入契约**：
  * **发现顺序**：全局 `%AppData%\Janus\customizations\rules\*.md` → 工作区根 `AGENTS.md` → 工作区 `.janus/rules/*.md`；同层按文件名 ASCII 字典序稳定排序。
  * **安全与预算**：工作区规则仅在有效根目录边界内解析（`Coding` 为工作区目录，`CoWork` 为其个人工作区），拒绝越界符号链接；设置独立的 Rules 字符预算上限，超限按低优先级（全局 → 工作区根 → `.janus/rules`）从早到晚截断并记录截断提示。
  * **动态规则延后**：由于 Turn 启动时尚无具体访问文件路径，按路径 glob 动态加载的规则延后至 **Phase 2** 与 Skills 按需加载一并设计。
* **MCP JSON Schema 端到端契约**：
  * `McpStdioClient` 在 `tools/list` 阶段保留完整的 `inputSchema`，`McpCatalog` 与 `CodingLiteTurnEngine` 直接将其映射为 MEAI `AIFunction` 参数定义，支持嵌套对象、数组与无参工具，同时兼容旧的单参数 `text` / `echo` 工具。
  * 参数由模型按 Schema 生成、协议与服务端校验；单工具调用失败返回结构化错误文本给模型，不中断 MCP 连接或当前 Turn。
  * 工具名冲突不再因下划线拼接重名而在构建工具字典时抛出异常拖垮整个 Turn，采用确定性消歧后缀（或命名空间）并记录诊断警告。

### 5. 与 Coding / CoWork / External 三种 Mode 的边界及 Settings 定位

延续 [ADR-0003](0003-one-runtime-two-modes.md)：

* **`coding` 与 `cowork` 共用同一套 Customizations 解析与执行器**：所有原语通过元数据声明适用 Mode（默认通用，或限定 `coding` / `cowork`），不按 Mode 分叉两套实现。
* **`external`（`ExternalAcpTurnEngine`）的能力边界**。外部 Agent 持有 Turn 循环。Phase 1 的出站 `mcpServers` 为空，编辑器入站 `mcpServers` 继续转换为 Thread 绑定。Phase 3 通过每个 Turn 独有的回环 MCP 端点转发 Host 快照中的工具。ACP `initialize` 确认 Agent 支持 HTTP 或 SSE 后，`session/new` 提供端点和临时凭据。Host 持有实际连接和上游凭据，并执行逐次工具审批与撤销信任。Rules、Hooks、Skills 和 Memory 仍由内置 MEAI Runtime 消费。
* **`SettingsPage` 作为 Host 权威视图与轻量管理面**：遵循 [ADR-0001](0001-ahp-host-acp-adapters.md)，Customizations 设置页通过 Host AHP 方法读取生效状态与诊断信息（来源、作用域、启用/覆盖原因、连接与信任状态），并仅通过 Host 执行信任确认/撤销与启停切换，保证多窗口视图一致；复杂定义仍由本地配置文件维护，UI 提供打开目录与重载入口。

### 6. 分阶段演进顺序

按依赖拓扑分 4 个阶段落地，锁定 Phase 1 边界以降低耦合风险：

1. **Phase 1（Rules 静态注入 + MCPs 升级 + Settings 入口）**：
   * 范围锁定：**仅 `stdio` 传输、仅内置 MEAI Runtime、保留现有编辑器入站 ACP 绑定**（Streamable HTTP/SSE 与 External ACP 出站转发单列后续阶段）。
   * 落地静态 Rules 发现与预算注入、工作区信任闸门、独立 MCP 凭据存储、延迟释放连接池、完整 JSON Schema 工具映射、历史 `ThreadMcpAttached` 待确认兼容，以及 `SettingsPage` 的 Customizations 状态/启停面板。
   * **MCP 信任验收条件**：
     1. 打开带历史 `ThreadMcpAttached` 绑定的 `Thread`（包括 Host 恢复、`Fork` 和 ACP `load`）时，绑定显示为待确认；用户确认前，Host 不得启动对应的 MCP 进程。
     2. 在 `Turn` 已取得快照后撤销某项 MCP 定义的信任，再从该 `Turn` 调用其工具：Host 必须拒绝新调用，MCP Server 不得收到该请求。撤销不等到下一次 `Turn` 才生效。
2. **Phase 2（Skills + Memory + 路径动态 Rules）**：建立渐进式索引注入与 Token 预算机制；落地 `SKILL.md` 按需读取工具、按路径动态 Rules 加载机制与两层 Markdown Memory 读写工具。
3. **Phase 3（Hooks + 远程 MCP / External 出站）**。`CodingLiteTurnEngine` 与 `WorkspaceTools` 接入生命周期拦截、超时、AHP 事件投影以及 `BeforeCompact` Memory 提取。全局和工作区 MCP 定义支持 Streamable HTTP 与旧式 SSE，并复用 stdio 的信任、连接池和每 Turn 快照。External ACP 复用 Host 的 MCP 工具审批和 AHP 投影。配置与出站行为见 [Customizations](../customizations.md#external-acp-mcp-forwarding)。
4. **Phase 4（Plugins）**：待前五项目录结构与 Schema 稳定后，引入 `plugin.json` 声明式清单实现统一打包、安装、启停与冲突检测。

## Consequences

* **`Janus.Runtime`**：`TurnRequest` 扩展不可变的 Customizations 解析快照（规则片段、可用 Skill 索引、Memory 摘要、Hook 管线、合并后的 MCP 绑定）；`IMcpClient.CallAsync` 从 `string text` 演进为结构化 `JsonNode`/`JsonElement` 参数；`McpTool` 保留完整 `inputSchema`；保持 `JANUS_FAKE=1`（`ScriptedTurnEngine`）路径可测。
* **`Janus.Host`**：新增 Customizations 扫描器、工作区信任存储、独立 MCP 凭据存取、连接池（支持延迟释放）与诊断聚合；通过 AHP 方法向客户端暴露状态查询、信任操作与启停控制。
* **`Janus.Ahp` 与 `Janus.App`**：保持 F# 纯状态约束不变，扩展轻量 `Thread` 覆盖三态与缺失/待确认信任状态；`SettingsPage.fs` 新增 Customizations 分区，并在 `ComposerBar` 预留 `/skill` 等触发扩展点。
* **术语**：Customization、Plugin、Rule、Skill、MCP Server、Hook 与 Memory 的定义见根目录 [CONTEXT.md](../../CONTEXT.md)。
