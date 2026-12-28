# Janus

通用桌面 Agent：同一套 Runtime，Coding 与 CoWork 两个 Mode；AHP 同步多客户端，ACP 对接编辑器和其他 agent。

## Language

**Gateway**：
在本机独立运行、独占一个数据目录的 Host。它维护 HostState，不属于任何窗口。
_Avoid_：Client；单个 Session；远程中继

**HostState**：
Host 上可被多个 client 同时订阅的权威资源，里面有 Session、终端、changeset。
_Avoid_：Session（对话）；Connection

**Worker**：
为一条 Session 执行 Turn 的受管执行者。替换 Worker 会改变执行代次，不改变对话身份或历史。
_Avoid_：Session；Client；Gateway

**Session**：
一条持久对话，包括受控子对话。不是连接或执行进程。对应 Codex Thread、AHP `ahp-chat:`、ACP 连接里的 session。界面中文外壳是「对话」。
_Avoid_：Chat；Conversation；HostState；会话

**Turn**：
用户一次发起、agent 做到停下来的循环。一个 Session 同时最多一个前台 Turn。
_Avoid_：Task；Run；Prompt（那只是 Turn 的入口）

**Item**：
Turn 里一条可渲染、可持久化的碎片：用户消息、推理、回复、命令、改文件、工具调用、plan、compaction。
_Avoid_：Message（太窄）；Event（那是 Runtime 推送）；ResponsePart（只在 AHP 线协议映射时使用）

**Changeset**：
HostState 上按 Session+Turn 聚合的文件改动，从 FileChange Item 派生。
_Avoid_：把它做成 Item；和 FileChange 各写一份；独立 ChangesetUpserted 动作

**Steer**：
向正在跑的 Turn 追加输入，不新开 Turn。界面中文外壳是「追加」。
_Avoid_：Interrupt（取消当前 Turn）；Queue（还没开始的下一条）；打断

**Fork**：
从一条 Session 的某个已完成 Turn 边界复制前缀，得到独立的新 Session。
_Avoid_：同一 Session 上的分支指针；改写 rollout

**Rollback**：
在同一条 Session 上截掉最近 N 个已完成 Turn。只追加补偿 action。
_Avoid_：改写或删除 jsonl；对进行中的 Turn rollback

**Mode**：
同一 Runtime 上的策略包，空白主对话可以切换，已有 Turn 或待发送队列时跨模式选择会新建 Session。Coding 和 CoWork 差的是 workspace 种类、工具目录、审批默认值和指令，不是两套循环。界面中文外壳是「模式」；Coding / CoWork 保持英文。
_Avoid_：Codex 的 Plan/Default；把 Mode 做成两个 Host；中途改一条 Session 的 Mode；把 Coding / CoWork 译成别的产品名

**Pin**：
Session 上的标记。只改变它在侧栏里的位置，不给这条 Session 增加 context。
_Avoid_：Project；把 Pin 当成另一条 Session

**Archive**：
Session 上的标记。让它离开默认侧栏。不是 Delete。
_Avoid_：Delete；改写或删除 rollout

**Client**：
订阅同一 HostState 的 AHP 端。一个 FuncUI 窗口和 `janus acp` 都是 Client。
_Avoid_：把 Client 叫 HostState 或 Session；把 ACP 的 session 叫 Client

**Host**：
权威状态的所有者。对外讲 AHP，对内收 Runtime 事件并 reduce。
_Avoid_：Server（太泛）；App（那是 AHP client）

**Runtime**：
跑 Turn 的执行器（MEAI `IChatClient` 显式 Turn 循环 + 工具 + 审批 await）。只发事件，不持有 UI 树。
_Avoid_：Agent（太泛）；Harness（历史 MAF 术语，不要再当领域词）

**Customization**：
用户为 Janus 定义的规则、流程知识、外部工具、生命周期动作或跨 Session 记忆的统称。Plugin 是这些能力的分发容器，不是第六种原语。
_Avoid_：把 Customization 等同于 Plugin；把它当成新的 Mode

**Plugin**：
可作为一个整体安装、启停和分享的声明式组合包，可包含 Rule、Skill、MCP Server 定义和 Hook。
_Avoid_：可执行插件；把用户的 Memory 当作分发内容

**Rule**：
提供给模型的行为约定，例如项目术语或编码风格。它是软约束，不授予工具权限。
_Avoid_：审批规则（`ApprovalRules`）；Hook（确定性动作）

**Skill**：
完成特定任务所需的流程或领域知识包。模型先看到名称和用途，需要时才读取正文。
_Avoid_：每个 Turn 都注入的 Rule；自动触发的 Hook

**MCP Server**：
通过 MCP 向 Janus 提供外部工具的程序或服务。发现其定义不表示已获准启动、连接或调用工具。
_Avoid_：单个 MCP 工具；Janus Host

**Hook**：
在指定生命周期事件发生时按约定触发的动作，不依赖模型是否采纳提示。
_Avoid_：Rule（给模型的约定）；Skill（按需读取的流程）

**Memory**：
供不同 Session 复用的用户偏好或项目经验，作用域为用户全局或单个工作区。
_Avoid_：单条 Session 的历史记录；Pin（只改变侧栏位置）
