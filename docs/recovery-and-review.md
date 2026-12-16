# 中断恢复、任务范围与文件审阅

流式记录格式、旧日志离线压缩、模型输入预算及静态预览见[长轮次、工具预算和产物预览](streaming-and-artifacts.md)。

## 继续、重试与新输入

AHP Host 通过同一个前台 Turn 互斥检查处理进程内与已认证的 WebSocket 请求。`turn/recover` 需要 `threadId`、`expectedTurnId` 与布尔值 `retry`。切换对话后 UI 拒绝旧操作。Host 在锁内校验最后一轮、活动状态和父子关系，拒绝过期点击。旧 Host 不认识此方法时显示失败，避免降级成一条无目标的普通输入。

- 继续沿当前目标查找首次输入、后续 Steer 修正、最近一次执行状态和有效计划。按最近 8 条不同修正、12 个已应用路径和 64 项任务等上限形成核对材料。保留依赖、Owner 和 Note。历史任务数据没有指令或授权效力。新一轮使用当下工作区及权限，需重新核实磁盘与阻塞原因。
- 重试重发当前目标的原始请求，不继承任务板和 Steer。普通输入或排队的新任务建立新范围。用户可以用独立输入明确取消或替换原目标。压缩本身保留目标关联。模型历史仍按成功 Turn 过滤，失败轮中的工具调用、审批和输出不会整体回填。
- JSONL 仍使用 `TurnStarted`，可选 `intent` 表达 `continue`、`retry`、`compact` 和消歧用的 `new`。旧记录只按既有桌面固定续写文本连接。新输入即使恰好相同也会显式标识。快照可选字段记录意图、首次计划范围和切换前工作区。ACP 仍投影为正常的用户消息。
- 按首次计划中的未完成标签保守检查遗漏，重排保留关联。模型复用步骤 ID 更换交付项，或用户对交付项改名，可能触发待核验。Runtime 在可写模式给出一次范围检查提醒。缺少计划或关联的历史不能从文件名推断实际交付。
- 旧 TSV 中的 Pending 可由复选框补全，显式非 Pending 状态优先。结构化 StepsJson 的显式状态优先于勾选前缀，包括 Pending。未知标记及普通列表保留文本。

## 检查和授权的恢复

继续与重试都会沿目标关联读取 `janus.checks/Verification` 及已应用的文件修改。每次检查按套件、范围、用例名匹配，修改前的结果保留版本。只让模型看到有限摘要。独立的新输入开启新的检查范围。即使计划全部勾选，只要末轮仍有 `ReviewNeeded`，仍可继续核实。旧 Turn 没有检查声明时，历史里的退出码只说明进程状态。

本轮授权只在活动 Turn 内有效。Host 启动新 Turn 时从当前模式和 Thread 仍有效的人工授权建立审批状态。`AcceptForSession` 是旧协议表示 Thread 范围的值，`AcceptForTurn` 只覆盖当前轮。撤销按类别生效，回滚移除授权来源时保守地要求重新确认，分支不自动获取源 Thread 的历史授权。高风险操作每次单独确认。显式完全访问保留现有执行权限，传图仍需单次确认。

## 文件审阅

历史按工作区、路径、Thread 和 Turn 分组，只合计 Applied。单轮同路径保留最近一次成功事件的补丁，旧版本可能只提供最后一步。独立的拒绝、提议和命令在轨迹中仍可查。摘要收起状态按 Thread、轮次、路径、状态和补丁内容标识失效。

`thread/workspace-review` 仅接受 `threadId`。Host 比较首个 Coding 前台 Turn 开始前的内存快照与点击核对时的工作区。新建后删除与还原会抵消，重命名按删除和新增呈现。用户原有内容参与基线，之后发生的变化不指认作者。未记录的命令效果只靠实际文件变化判定。核对结果对应点击时点，可再次刷新。

- 只保留最近建立的 4 个工作区起点，切换工作区、重启或淘汰后起点不可用。旧 Thread 可以核对历史路径中仍存在的个数。起点不可用时净变更未知。
- 每次采样限制 2,000 个条目、8 MiB 文件内容、单文件 128 KiB，遍历按 350 ms 预算检查。跳过符号链接、点号开头的名称、常见密钥和生成目录、二进制与非 UTF-8 内容。响应限制文件数和补丁长度。`Partial` 表示有省略。比较不要求 Git，也无法替代文件系统事务快照。外部并发写入和慢磁盘会影响覆盖。
- UI 独立展示历史补丁、历史路径现存数、净差异与缺失信息。返回时校验 Thread 和状态版本。变更页不解析命令文本或扫描工作区。

## 离线回归

在仓库根目录执行下列命令。默认套件使用合成数据，包含进程内、回环认证、旧计划、压缩、回滚、虚拟化、焦点操作和跨线程主题资源回归。调试图像可参照 [UI 架构](ui-architecture.md)。

```powershell
dotnet test Janus.slnx --nologo --filter "FullyQualifiedName!~MiniMax&FullyQualifiedName!~LmStudio"
dotnet test Janus.slnx -c Release --nologo --filter "FullyQualifiedName!~MiniMax&FullyQualifiedName!~LmStudio"
```

本机历史验证由仓库外的专用探针完成。将 `JANUS_REPLAY_DIR` 设为包含 `replay.ps1`、`verify.ps1` 与 `probe/Probe.fsproj` 的本机验收目录。脚本为每次运行新建目录，任何断言失败均返回非零。`verify.ps1` 按顺序执行全仓和并发对照。历史探针只读筛选指定 Thread，按事件边界核验哈希，然后在临时目录替换工作区并使用假引擎。不要在 CI 携带个人历史。

```powershell
& (Join-Path $env:JANUS_REPLAY_DIR 'verify.ps1')
& (Join-Path $env:JANUS_REPLAY_DIR 'replay.ps1')
```

回放先执行 3 个 Release 新进程，第三个进程额外做 10 轮预热切换，再独立运行 2 次完整历史验证。计时从标签点击到布局完成，另记投影、更新控件、布局与三次滚动。Headless 结果不能外推为 Windows 原生帧耗时。
