# 通用任务交付回归

## M0

以 main 的 68f6d478654876608527f96fc909f800c387d196 为起点。Windows 10.0.26300 win-x64，SDK 11.0.100，Debug。git diff 和 git diff --cached 均空，已有三份未跟踪目标文档保留。复用 ReliabilityJourneyTests 的临时 Avalonia 应用、StreamRecoveryTests 和 ChatStreamIntegrityTests 的固定响应与虚拟时钟、TurnFileTests 的可取消子进程以及纯文档对照。新增隔离的清单、构建、生命周期与原生夹具。故障参数只进入测试工程。

| 编号 | 改前可观察边界 | 阶段 |
|---|---|---|
| R01 | CoverageStatus 只区别视觉与普通 PASS，未约束操作和业务效果 | M2 |
| R02 | 同指纹同范围只比较一个内容摘要，未分测试及实现 | M1 |
| R03 | After 和 During 已可检查逆序与暂停，无有界进展契约 | M2 |
| R04 | RunProcess 只有字面和逐行断言两种检查 | M3 |
| R05 | 没有绑定产物与窗口实例的原生检查 | M3 |
| R06 | 仅手动核对净差异，RecordedPath 未比较最后写入内容 | M4 |
| R07 | CaptureAvalonia 只有单一构造状态 | M4 |
| R08 | 清单无效时丢弃已观察到的正例 ID | M1 |
| R09 | 旧稿逐行补充会割裂结构 | M5 |
| R10 | ModelAttemptEvent 缺完整工具调用与发布时点 | M6 |
| R11 | 全量计划按位置分配编号 | M5 |
| R12 | 进度按全部编辑版本重置 | M5 |
| R13 | ProbeEnvironment 与构建之间缺动态反馈 | M6 |

## 联合验收的实际路径

按[逐项测试索引](reliability-validation.md)查看生产入口和前后信号。F# 新用例加在已有编译项中。运行使用固定 IChatClient、真实工具与本机临时工作区，跨层测试单独创建数据根。App 测试经 Host、AHP Codec 和桌面模块，未操作用户桌面。不是所有路径都需要启动图形应用或重启 Host。

| 路径 | 实际观察与验证范围 |
|---|---|
| A | `controlledDeliveryRequiresRealEventsSettledEffectsAndGeometry` 中内部调用通过，任务 1/1，断开事件失败、缺信号未核实、扩展后底部越界，共 3 项未解决。重启 Host 后修复，按同一身份复测 4 项通过，未把 Headless 当作原生或独立视觉。`failedInputKeepsVerificationOpenAndOriginalFrameSurvivesRepair` 另验反序回调、35 项修复、旧图像素、跨 Turn 访问和两次重启。原生实测独立执行，详见下表 |
| B | `measuredProjectSurvivesRevisionOrRepairAcrossHostRestart` 两个分支均构建和运行临时 .NET 程序。修订分支验证 3 行中 2 条合法、明确失败 old、已观察正例不采信、模型看到的 stderr 修正建议、缩小范围所缺的 input、脚本覆盖与漂移。继续后直接从模型收到的引用关联新 PASS。产品分支保持原测试，修改实现再构建得到 3 项通过。两个分支再次打开 Host 后未解决数都是 0。`templateAndScriptBuildOnlyVerifyTheRealDiskBytes` 独立比较脚本修复前后的真实构建、历史补丁与磁盘摘要 |
| C | `LongStreamReorderAndSteerDeliverOneVerifiedReply` 驱动真实 HTTP 解析路径。首个 SSE 间隔 98,960 ms，99,000 ms 调度。6 次模型请求、4 次明确审批，原 ID 反序且依赖与备注保留。第 1 步失败，第 5 步实测通过，只发布 1 条中间意图和 1 份终稿。`ChatStreamIntegrityTests` 另验不完整批次无写入、无授权及重试。`RecoveryAndSteerSurviveCompactionAndRetryWithoutDuplicatingLiveState` 检查压缩与恢复 |
| D | `DocumentsAndQuestionsDoNotDemandChecks`、`NoRunnableTargetDoesNotSuggestOrDispatchBuild`、`OverwriteHonorsWorkModeAndRestrictedPaths` 覆盖非 UI、无目标与受限模式。`ReviewRecoveryTests`、`HostRolloutTests`、`retryChecksDiskBeforeFirstModelCallAfterRestart`、`staleScriptEvidenceSurvivesRestartAndConvergesAfterRealRetest` 检查旧历史、重试前核对及另起目标。AHP 编解码、ACP 媒体同意与重放、桌面 MCP、凭据脱敏及缺字段降级依靠现有套件，不含旧版独立客户端二进制联调 |

保留的防回退入口还包括 `RetriesAreIdempotentAndUpdatesAreExplicitAndApproved`、`RevalidateAfterApprovalAndNeverAdoptAnExternalFile`、`PythonProbeCanReadUtf8SubprocessOutputWithTextMode`、`PipelineOnlyProvesOuterExitWhileDirectProcessPreservesFailure`、`StoppingShellAlsoTerminatesItsLiveChild`、`UnstableOrOverBudgetDependencyCannotPass`、`ReplacementKeepsUniqueFactsAndRestrictionsFromDraft`、`ArtifactTurnTests` 和 `FrameStoreTests`。

## 真机与适配器

`OwnedWindowsOnlyReceiveBoundedQueriesAndClose` 在交互式 Windows 上用真实 dotnet 构建一次，运行 6 个独立的 WinForms 实例。夹具不激活窗口，在屏幕外显示，每个实例都有自己的 PID，未按名称或标题操作。测试逐一确认进程已退出。日志来自 `joint-fixed`，包含实际执行记录。

| 模式 | 窗口 | 就绪和查询 | 关闭及退出 | 产品判定 |
|---|---|---|---|---|
| normal | 有 | 均成功 | 请求关闭，正常退出 | 通过 |
| delay | 延时出现 | 均成功 | 请求关闭，正常退出 | 通过 |
| early | 无 | 未执行 | 自行提前退出 | 失败 |
| absent | 无 | 未执行 | 超时强制清理，已退出 | 未通过 |
| refuse | 有 | 均成功 | 请求关闭被拒，强制清理，已退出 | 未通过 |
| hung | 有 | 就绪探测无响应 | 超时强制清理，已退出 | 未通过 |

适配器测试改变句柄归属，另测并发探测、取消和其他实例，确认不会继续查询或发关闭消息。审批测试使用真实构建与受控适配器，拒绝和审批期间替换 DLL 都不会启动目标。无桌面降级分支本机未触发。Headless 使用本机缓存的 Avalonia 12.1.6、Skia、Headless 与 Fluent。实际项目代码仍受其自身行为影响，运行需要信任和授权。窗口消息往返不能保证用户工作流或长期服务可用。图像路径仅测试本地像素和受控视觉客户端，没有向真实视觉服务发送内容。

## 等待与反馈对照

`m6b` 的同输入固定模型按实际工具结果决策。修复前两个分支均未获得目标建议，在第 2 次请求结束，执行 0 条命令。下表记录修复后的一次本机运行，时间相对 Turn 起点。步骤顺序与调用数是门槛，耗时会受机器与缓存影响。反馈逻辑本身未添加探测进程或模型请求。

| 样本 | 目标探测 | 首次有效诊断 | 首次成功构建 | 首次运行验证 | 收尾 | 模型请求 / 进程 |
|---|---|---|---|---|---|---|
| 正常 | #1 +37 ms | 未发生，无错误 | #2 +1,414 ms | #3 +1,515 ms | #4 +1,540 ms | 4 / 2 |
| 编译错误 | #1 +7 ms | #2 +1,872 ms | #4 +3,141 ms | #5 +3,228 ms | #6 +3,247 ms | 6 / 3 |

错误项目第 3 步修正代码，首次失败早于独立模块的后续写入。另用 `FreshSecondModuleGetsItsOwnCheckWithoutRebuildingTheFirst` 确认两个构建目标均按需执行一次。CLI 输入修复样本第 1 步诊断、第 3 步复测，没有构建步骤。独立虚拟时钟对照记录 98,551 ms 首次发布和 14,060 ms 正文后静默。保活、暂存、授权与工具用时按各自来源解释，不承诺外部模型提速。

## 分阶段命令与结果

从根目录运行，Debug，下面的表用参数简写。`all` 对应 `Janus.slnx`，其他值对应 `tests/Janus.<项目>.Tests`。将每行筛选片段作为单引号字符串传给下列 PowerShell 函数。带星号的行追加详细控制台记录。只列实际命中的项目。每一项为发现数和失败数，跳过均为 0。新增测试会让今天复跑相同筛选时的发现数上升。不同轮次不可相加。

```powershell
function Invoke-JanusReliabilityCheck([string]$Project,[string]$Names,[switch]$Detailed) {
    $target = if ($Project -eq 'all') { 'Janus.slnx' } else { "tests/Janus.$Project.Tests" }
    $filter = (($Names -split ',') | ForEach-Object { "FullyQualifiedName~$_" }) -join '|'
    $options = if ($Detailed) { @('--logger','console;verbosity=detailed') } else { @() }
    dotnet test $target --no-restore --nologo --filter $filter @options
    if ($LASTEXITCODE -ne 0) { throw "dotnet test exited $LASTEXITCODE" }
}
Invoke-JanusReliabilityCheck Runtime 'NativeStartupTests' -Detailed
```

| 记录 | 项目 | 筛选片段 | 发现 / 失败 | 退出码 |
|---|---|---|---|---|
| `m1-red` | Runtime | `EvidenceChainTests` | Runtime 1/1 | 1 |
| `m1a` | Runtime | `EvidenceChainTests,VerificationRetestTests,SummaryAndOffByOne` | Runtime 63/0 | 0 |
| `m1b-red` | Runtime | `DroppedDependency` | Runtime 1/1 | 1 |
| `m1` | all | `EvidenceChainTests,VerificationRetestTests,ReliabilityTests,RecoveryTests` | Host 28/0，Protocols.Acp 13/0，Runtime 158/1 | 1 |
| `m1-retry` | Runtime | `AllExecutionToolsKeepIndependentFailures,EvidenceChainTests` | Runtime 9/1 | 1 |
| `m1-diag` | Runtime | `AllExecutionToolsKeepIndependentFailures` | Runtime 4/1 | 1 |
| `m1-fixed` | Runtime | `EvidenceChainTests,VerificationRetestTests,ReliabilityTests,RecoveryTests` | Runtime 158/0 | 0 |
| `m2-red` | Runtime | `PrintedTagsCannot` | Runtime 1/1 | 1 |
| `m2a` | Runtime | `RealActionsRequire,PrintedTagsCannot,DeclareBehavior,OneBehaviorRequires` | Runtime 7/0 | 0 |
| `m2` | all | `ControlledDesktopTests,BoundedQueue,PrintedTags,ReliabilityJourneyTests,OneBehaviorRequires,DeclareBehavior` | Runtime 17/0，App 14/0 | 0 |
| `m3-red` | Runtime | `DirectBuildRegisters` | Runtime 1/1 | 1 |
| `m3a` | Runtime | `DirectBuildRegisters,BuildReuseRequires,BoundedQueue` | Runtime 11/0 | 0 |
| `m3b*` | Runtime | `NativeStartupTests,BuildReuseRequires,DirectBuildRegisters` | Runtime 3/1 | 1 |
| `m3c*` | Runtime | `NativeStartupTests` | Runtime 2/0 | 0 |
| `m3*` | Runtime | `NativeStartupTests,BuildReuseRequires,DirectBuildRegisters,ApprovalGateTests,TurnFileTests,WorkspaceToolsTests` | Runtime 47/0 | 0 |
| `m4-red` | App | `staleScript` | App 1/1 | 1 |
| `m4a` | all | `WorkspaceReviewTests,ChangeReviewTests,staleScript` | Host 5/0，App 5/0 | 0 |
| `m4b` | all | `CaptureSeparates,ArtifactTurnTests,FrameStoreTests,fixedRenderer,staleScript` | Host 3/0，App 3/0，Runtime 52/0 | 0 |
| `m5-red` | Runtime | `ReorderKeepsTask` | Runtime 1/1 | 1 |
| `m5a` | all | `ReorderKeepsTask,Slice4ParallelOrchestrationTests,PelicanTests,TaskBoard,PlanStep,RecoveryTests` | Ahp 1/0，Host 30/0，Protocols.Acp 13/0，Runtime 45/2，App 7/0 | 1 |
| `m5a2` | Runtime | `LocalPlanCompletion,InLoopHandoffSummarization,ReorderKeepsTask` | Runtime 3/0 | 0 |
| `m5-red2` | Runtime | `UnrelatedEditKeepsIntent,HandoffMergesChildren` | Runtime 2/2 | 1 |
| `m5b` | all | `EvidenceChainTests,ReliabilityTests,VerificationRetestTests,PelicanTests,TaskBoard,GoalProgressTests,Slice4ParallelOrchestrationTests,InLoopHandoff` | App 20/0，Runtime 217/0 | 0 |
| `m6-red` | Runtime | `TransportClockSeparates` | Runtime 1/1 | 1 |
| `m6a` | all | `TransportClockSeparates,TurnTimingSeparates,StreamingAttemptsReport,ActionMapperTests,GoalProgressTests` | Host 6/0，Runtime 3/0，App 13/0 | 0 |
| `m6-red2` | Runtime | `EarliestBuildDepends,CompleteArgumentsAreEarlier` | Runtime 3/3 | 1 |
| `m6b*` | Runtime | `EarliestBuild,ChatStreamIntegrityTests,StreamingAttemptsReport` | Runtime 116/0 | 0 |
| `m6c` | all | `ReliabilityTests,EvidenceChainTests,StreamRecoveryTests,ActionMapperTests,TurnActivity,GoalProgressTests` | Host 11/0，App 13/0，Runtime 119/1 | 1 |
| `m6d` | all | `ReliabilityTests,EvidenceChainTests,StreamRecoveryTests,ActionMapperTests,TurnActivity,GoalProgressTests` | App 13/0，Host 11/0，Runtime 119/0 | 0 |
| `joint-b` | App | `measuredProjectSurvives` | App 2/1 | 1 |
| `joint-b2` | App | `measuredProjectSurvives` | App 2/0 | 0 |
| `joint-c` | Runtime | `LongStreamReorder` | Runtime 1/0 | 0 |
| `joint-d-red` | Runtime | `FSharpBuildAndChangedOutputs` | 编译失败，未发现 | 1 |
| `joint-d-red2` | Runtime | `FSharpBuildAndChangedOutputs` | Runtime 1/1 | 1 |
| `joint-a` | all | `controlledDeliveryRequires,ProductionModelClientSendsOrderedInlineData` | Protocols.Acp 4/0，App 1/0 | 0 |
| `hook-red` | Host | `BlockedManifestExplains` | Host 1/1 | 1 |
| `reused-red` | Runtime | `ReplayingANewName` | Runtime 1/1 | 1 |
| `joint-guard` | all | `BlockedManifestExplains,HookTurnTests,EvidenceChainTests,measuredProjectSurvives,LongStreamReorder` | Host 18/0，Runtime 23/0，App 2/0 | 0 |
| `steer-red` | Runtime | `OnlyConsumedSteer` | Runtime 2/1 | 1 |
| `joint-more` | Runtime | `NestedLaunch,OnlyConsumedSteer,ConcurrentAdapters,ConcurrentBoardWriters` | Runtime 5/1 | 1 |
| `joint-fixed*` | Runtime | `NestedLaunch,Handoff,OnlyConsumedSteer,ConcurrentAdapters,ConcurrentBoardWriters,ApprovalGateTests,NativeStartupTests,ControlledDesktopTests,BoundedQueue,FSharpBuildAndChangedOutputs` | Runtime 36/0 | 0 |
| `joint-disk` | all | `templateAndScript,ScrollAndCollapsed,MissingOrAmbiguous,CloseAndPump` | App 1/0，Runtime 3/0 | 0 |
| `modules-red` | Runtime | `FreshSecondModule` | Runtime 1/1 | 1 |
| `modules` | all | `FreshSecondModule,DeclinesAndOutput,EarliestBuildDepends,OnlyConsumedSteer,TransportClockSeparates,LongStreamReorder,CompleteArgumentsAreEarlier,HookTurnTests,BlockedManifestExplains` | Host 18/0，Runtime 9/0 | 0 |
| `m7-mcp` | all | `ScopedMcpStdioTests,McpCredentialStdioTests,WorkspaceReviewTests,DesktopMcp,AcpEditorMcpTests,templateAndScript` | Protocols.Acp 7/0，Host 10/0，App 5/0 | 0 |
| `direct-red` | Runtime | `InterruptedDirectBuild,MissingBuildTargetPreserves` | Runtime 3/1 | 1 |
| `direct-fixed` | Runtime | `InterruptedDirectBuild,MissingBuildTargetPreserves,DirectBuildRegisters,BuildReuseRequires,EarliestBuildDepends` | Runtime 7/1 | 1 |
| `direct-verified` | Runtime | `InterruptedDirectBuild,MissingBuildTargetPreserves,DirectBuildRegisters,BuildReuseRequires,EarliestBuildDepends` | Runtime 7/0 | 0 |

### 首轮失败及复查

- `m1-red` 观察到的用例被说成缺失，`m1b-red` 只剩 2 个未解决项。`m1`、`m1-retry`、`m1-diag` 中未声明命令附加的不必要空字段使报告跨过重复输出阈值。保留原有命令信封，仅对有检查的报告追加字段，`m1-fixed` 全过。
- `m2-red` 旧脚本未说明效果缺口。`m3-red` 直接构建没有登记。`m3b` 的测试直接查找 JSON 转义前的文本，改为解码 verification 后核对各阶段，并让无响应夹具在响应探测时确定挂起。`m4-red` 缺收尾差异。后续曾失败的预期均保留。
- `m5-red` 暴露位置编号，`m5-red2` 暴露层级丢失与重复说明。`m5a` 另发现按原名恢复原任务被拦截、极小上下文的工具说明过长。允许精确还原已知的旧任务。工具定义占用过高时仅缩短说明，保留调用和校验。`m6-red` 缺发布时点，`m6-red2` 缺候选反馈且同刻快照过多。`m6c` 的 CLI 夹具最初把两次退出 0 都期望成成功，改为严格断言命令状态依次为失败、成功。
- `joint-b` 的缺依赖中文诊断需从 JSON 字段解码。`joint-d-red` 是新测试的命名参数编译错误。修正后 `joint-d-red2` 暴露产物替换误撤回共用源码的独立检查，现按构建引用隔离。`joint-a` 运行时 Debug 产物曾被前一轮 testhost 占用，MSBuild 自动重试成功，没有停止进程。`hook-red`、`reused-red` 分别暴露预执行拦截的映射误报和复用改名结果。`steer-red`、`joint-more`、`modules-red` 分别补齐用户变更范围、嵌套新命令替代和独立模块的验证提示。
- 第一次整套复查 `m7first` 发现 1,658 项，1,655 通过、3 失败，退出 1。ACP 图片隔离测试在新增工具说明中碰到与临时文本相同的英语单词。换用准确的采样顺序说明，未改隔离断言，相关 4 项通过。
- 第二次整套复查 `m7` 发现 1,671 项，1,658 通过、13 失败，退出 1。纯 MCP 读调用多出空白的磁盘结果，影响 ACP 3、App 4、Host 5 项。保留有预算的核对，未发现工作区变化时避免发布多余的工具结果。Host 的 `NetReviewComparesActualFilesAcrossTurnsAndMarksUnattributedChanges` 另有 1 次重启后起点未知，当轮日志只保留布尔断言。`m7-mcp` 命中 22 项，全部通过。随后 `dotnet test tests/Janus.Host.Tests --no-build --nologo --filter "FullyQualifiedName~NetReviewComparesActualFilesAcrossTurnsAndMarksUnattributedChanges"` 独立连续运行 5 次，均 1/1，均退出 0。这 5 次通过仅为当时的复跑记录。见下文[重启后工作区起点专项排查](#重启后工作区起点专项排查)。
- `m7repeat` 完整复跑 1,671/1,671，退出 0。补充 3 个直接构建故障对照后，`direct-red` 发现缺少项目文件也被称为编译失败。改为通用的构建失败，保留实际错误码。`direct-fixed` 中同一命令的两次 Running 快照被测试当成两次启动。现在同时核对唯一 Item ID 和实际 Process.Start 次数，证明 384 B 预算下能读出 MSB1009、分页找回文件名，读回过程无重跑，错误配置不启动进程。超时、取消都不采信旧 DLL，自有进程已退出。

## 重启后工作区起点专项排查

### 证据与因果对照

`m7` 旧日志停在 `NetReviewComparesActualFilesAcrossTurnsAndMarksUnattributedChanges` 的 `Assert.True(recovered.BaselineKnown)`。当时远程核对已成功，重启后的断言得到 false。旧日志没有保存失败阶段、快照状态、系统错误码或当前扫描时间，测试结束后隔离目录已清理。无法追溯那一次具体由哪种系统事件触发。后面的受控注入验证了两条独立的产品缺陷。

1. **首轮快照的发布失败被吞掉。** 原 `Start` 写入内存后，`Persist` 完成临时文件写入并关闭句柄，随后单次 `File.Move`。文件系统异常没有传回保存状态，正式路径没有新快照，重启只读正式路径。即使存储很快恢复，原快照仍随内存淘汰或 Host 退出丢失。
2. **扫描失败和缺失起点共用一个结果。** 旧 `Review` 对快照读失败、身份不匹配和当前磁盘采样失败统一返回相同的结果，丢掉了已恢复起点的事实。旧桌面统一显示缺少起点。将工作区暂时移走就能确定性复现，快照文件本身完好。

最小复现只需要一个真实 Host、一个 Coding Thread、一个 Turn、一个文本文件和新的 Host。固定首轮输入为两行，随后改写。下表来自修复前的独立诊断夹具，使用隔离目录，先在发布期间阻挡目标，随后立即解除。检查重放的首个 Turn ID 一致及在线核对成功。诊断对照只改变是否把同一份已写完的临时文件手动放回正式位置，未重建起点，未改变工作区、首轮、时钟或断言。临时探针已从工程移除。

| 条件 | Windows 实际错误 | 重启后的观察 |
|---|---|---|
| 无阻挡 | 无 | 正常恢复，识别修改 |
| 目标文件不允许共享删除 | `IOException 0x80070020` | 只余 `.tmp`，起点未知 |
| 同一共享冲突，手动发布原文件 | 同上 | 恢复成功，识别修改 |
| 目标路径被目录占用 | `UnauthorizedAccessException 0x80070005` | 只余 `.tmp`，起点未知 |
| 同一占用，手动发布原文件 | 同上 | 恢复成功，识别修改 |

### 修复与永久回归

`WorkspaceReview.cs` 保持写句柄完成刷盘及原子发布，普通读取允许替换。目标冲突时将同一文件发布到固定备用位置，按首个 Turn 和目录身份校验。只清理本次新建的临时文件，忽略遗留的任意临时文件。没有可写位置时保留待保存的原始快照，核对、淘汰或 `JanusHost.DisposeAsync` 正常关闭时补写。缓存装入、发布和失效在同一把锁内串行化。没有延长 350 ms 预算，没有为复现添加实际等待。持久化边界见[恢复与审阅](recovery-and-review.md)。

| 永久用例 | 验收判据 |
|---|---|
| `BlockedSnapshotPublicationPreservesTheOriginalBaselineAcrossRestart` | 将正式目标固定为目录，直到重启后仍保持阻挡。新 Host 读回正确首轮，修改显示为 modified、无伪造补丁，还原后净差异归零 |
| `TemporarySnapshotStoreFailureNeverRebasesOntoEditedFiles` | 阻挡整个目录后修改文件，分别在手动核对、第五个起点触发淘汰、正常关闭时恢复可写。3 条路径都必须保留编辑前的起点 |
| `LockedPreviousGenerationCannotDisplaceTheNewFirstTurn` | 保持旧快照句柄打开，Windows 真实拒绝替换。拒绝错轮恢复，只采信新首轮。检查摘要中无原文或私密名称，失效时清理快照 |
| `UnfinishedOrForgottenWritesCannotResurrectABaseline` | 忽略内容有效的遗留临时文件。两个发布位置都不可用时清理自己的临时文件。失效后关闭补写不能恢复已作废起点 |
| `FailedCurrentScanDoesNotMeanThePersistedBaselineIsMissing` | 移走目录、在原位新建不同身份的目录、恢复原目录，分别得到扫描中断、根不匹配及正确修改。无虚假删除 |
| `ScanBudgetAtRestartDoesNotEraseTheRecoveredBaselineOrInventDeletes` | 可控时钟在第一个目录条目处前进 351 ms，返回已恢复但无法比较。回到预算内仍能核对真实修改 |
| `ExclusiveReaderAtRestartCannotMakeAnUnreadableSnapshotPermanentlyMissing` | 独占打开快照时提示不可读，释放后按原始摘要恢复。同一 Host 不会把暂时不可读缓存为永久缺失 |
| `incompleteScanAndMissingStartHaveDifferentRecoveryAdvice` | 桌面区分预算、扫描中断、起点缺失与旧版缺字段。原始跨 Turn 测试继续验证真实 AHP 的扫描中断信息、净变化及 Host 重启 |

运行以下命令复核，使用仓库根目录、Debug、实际文件系统和临时数据根。

```powershell
dotnet test tests/Janus.Host.Tests --no-restore --nologo --filter "FullyQualifiedName~WorkspaceReviewTests"
dotnet test Janus.slnx --no-restore --nologo --filter "FullyQualifiedName~WorkspaceReviewTests|FullyQualifiedName~ChangeReviewTests|FullyQualifiedName~ReviewRecoveryTests|FullyQualifiedName~HostRolloutTests|FullyQualifiedName~templateAndScript|FullyQualifiedName~staleScriptEvidence|FullyQualifiedName~measuredProjectSurvives"
```

- 原版运行第一条命令时将筛选片段换为 `BlockedSnapshotPublication`，发现 1 项，重启后起点未知，退出 1。完成备用发布后工作区组 6/6，退出 0。
- 加入 `TemporarySnapshotStoreFailure` 后、补写实现前，单独筛选 3 项均失败，退出 1。补写实现后工作区组 9/9，退出 0。
- 目录移走后丢失 `SnapshotRecovered`，工作区组 12 项中 1 项失败，退出 1。分离扫描状态并加入时钟对照后 13/13，退出 0。
- 桌面新增投影测试首次编译缺少 `workspaceReviewIssue`，App 未执行。实现后第二条命令通过 Host 24/24、App 9/9，退出 0。随后加入独占读反例，第一条命令 14/14，退出 0。以上通过的专项轮次均无跳过。

### 专项改动后的整套验证

首次全量 `host-restart-final` 发现 1,684 项，1,683 通过，1 失败，0 跳过，退出 1。Host 全部 386 项通过。Release 构建退出 0，0 警告、0 错误。唯一失败为 Runtime `DirectoryDependenciesAreComparedByContent` 的 `background` 分支，固定模型在 5 秒内没有观察到后台改写。

在临时目录固定读句柄，运行与测试相同的 `cmd.exe /d /c echo bad>src\item`。只共享读时退出 1，内容仍为 `data`。允许共享写时退出 0，内容为 `bad`。原先轮询 `File.ReadAllText` 会在写入目标上持有只共享读的句柄，启动批次的输入核对也可能与写入竞争。失败日志没有记录当时是哪一个读者持有句柄。上一轮测试夹具曾先确认原内容，待启动批次结束后才发出放行信号，后台写入成功后创建独立完成标记。轮询只观察标记，随后核对文件内容、验收过期、待复测及无专用编辑事件。该轮未放宽 5 秒上限，也未解决生产端读写冲突。下文记录本轮移除放行信号和修复产品采样的证据。`dotnet test tests/Janus.Runtime.Tests --no-restore --nologo --filter "FullyQualifiedName~DirectoryDependenciesAreComparedByContent"` 通过 8/8，退出 0。

## 后台命令与输入核对的并发验收

### 在真实句柄上复现

`StartBackgroundCommandAsync` 启动后台进程后，若已有检查，工具批次结束时就可能进入 `WorkspaceTools.RecheckAsync`。此时子进程仍可能在写文件。原先 `VerificationInputs` 和 `WorkspaceReviews.Capture` 都使用 `FileShare.Read` 读取工作区文件，Windows 会拒绝并发写入。原输入采样还在遍历期间保持不共享删除的目录句柄。上一轮历史日志没有保存当时的持有者，以下测试独立证明两处生产代码都能触发冲突。

本节记录共享模式修复时的版本，后续 Windows 调度和测试分工见[独占写入与覆盖式移动](#windows-独占写入与覆盖式移动)。使用 Windows 真实临时目录、实际 Janus 工具和独立子进程。两个采样观察点只用于固定交错位置，不替换文件、摘要、判定或进程。用例不靠延时和随机重跑触发。`RecheckCannotBlockBackgroundRedirectionOrCertifyTheOldBytes` 先取得一项有效通过，随后在同一核对的实际读取句柄仍打开时启动后台重定向并确认进程退出。`ReviewNeverBlocksAWritingProcessOrPublishesAChangedFile` 在 Host 实际读取句柄上启动独立 shell。没有测试线程轮询读写目标。

| 对照 | 实际观察 |
|---|---|
| 原共享模式，Runtime | `sampling-red`，后台命令退出 1，1 项失败，测试命令退出 1 |
| 仅共享写，Runtime | `sampling-share-write-only`，写入成功、文件从 old 变成 new，长度不变。旧证据仍显示 1 项通过，应为 0，测试命令退出 1 |
| 仅共享读写和删除，Runtime | `sampling-share-only`，9 项中 7 项失败，退出 1。内容改写、改名及目录新增仍能留下不可靠摘要。保持目标打开时经典覆盖式移动也失败 |
| 原共享模式，Host | `host-sampling-red`，正常对照通过，写入进程退出 1，2 项中 1 项失败，测试命令退出 1 |
| 修复后补充反例 | `sampling-late-red`，12 项中 1 项失败，暴露起初不存在的声明输入在后续读取期间出现。`sampling-shared-red`，16 项中 1 项失败，后台删除成功且旧摘要已拒绝，但删除中的句柄被错误归为 Unsafe。两次退出均为 1，现分别核对缺失路径并将删除中的版本归为 Changed |

### 生产改动与永久用例

`WorkspaceFileIdentity` 为被动采样提供共享读写和删除的短期句柄。Runtime 按最多 64 KiB 的块读取，每块完成后释放数据句柄再计算摘要，重开前确认仍是同一对象。Host 读取文本后释放句柄再解码。两处都核对打开句柄的版本，并在整组结果发布前按路径再次核对文件与目录。版本包括文件身份、链接数、大小、修改与变更标记。时间标记只用于采样过程中的稳定性检查，未写入内容摘要。去掉被动遍历的目录固定，保留受审批编辑、受控临时文件和写入提交的保护。该阶段未更改后台作业调度、核对时点、采样大小或时间预算。

| 永久回归 | 实际判据 |
|---|---|
| `ConcurrentSamplingTests.RecheckCannotBlockBackgroundRedirectionOrCertifyTheOldBytes` | 核对句柄打开时执行同长度覆盖，后台退出 0，内容正确，旧通过 1 → 0，产生一条 Changed 类型的 InputDrift，要求复测 |
| `OpenSamplerAllowsSharedBackgroundEditsAndRejectsDetachedFiles` | 实际句柄未关闭时，追加、删除、改名后复制同内容均成功，拒绝采信原对象。写无关文件的对照仍有有效摘要 |
| `BackgroundChangesDuringDirectorySampleDoNotPublishATornInput` | 当前块已读完，整组采样未结束。覆盖式移动、删除、文件改名、目录改名及新增均不返回摘要或分项摘要，稳定后再采样得到正确变化。无关路径保持原摘要 |
| `SameSizeOverwriteCannotReuseAReadPrefix` | 跨越 64 KiB 的样本，首块散列后覆盖首字节。分别保留写句柄、关闭写句柄和还原原时间戳，均拒绝混合版本 |
| `ExistingWriterCanChangeAnAlreadyReadFileWhileTheNextFileIsOpen`、`EarlierMissingInputCannotAppearInAnOtherwiseSuccessfulSample` | 首个文件已被写方打开，采样第二个文件时写入首个文件，或创建先前缺失的文件。两种情况均撤销整组摘要 |
| Host `ReviewNeverBlocksAWritingProcessOrPublishesAChangedFile` | 正常对照保留已知起点。并发写入进程退出 0，本次扫描未完成且不虚构净变化，后续稳定核对显示真实修改 |
| 已有 `DirectoryDependenciesAreComparedByContent` | 移除 `release` 等待与启动批次后的放行步骤。后台命令启动后直接覆盖，完成标记只用于确认写完。保留写前、写后及待复测断言与 5 秒上限 |

专项命令如下，使用 Debug，测试类位于 `tests/Janus.Runtime.Tests/ConcurrentSamplingTests.cs` 和 `tests/Janus.Host.Tests/WorkspaceReviewTests.cs`。

```powershell
dotnet test tests/Janus.Runtime.Tests --no-restore --nologo --filter "FullyQualifiedName~ConcurrentSamplingTests"
dotnet test tests/Janus.Host.Tests --no-restore --nologo --filter "FullyQualifiedName~WorkspaceReviewTests"
dotnet test Janus.slnx --no-restore --nologo --filter "FullyQualifiedName~ConcurrentSamplingTests|FullyQualifiedName~WorkspaceReviewTests|FullyQualifiedName~DirectoryDependenciesAreComparedByContent|FullyQualifiedName~UnstableOrOverBudgetDependency|FullyQualifiedName~VerificationNeverFollowsLinks|FullyQualifiedName~VerificationRetestTests|FullyQualifiedName~TurnFileTests|FullyQualifiedName~templateAndScript|FullyQualifiedName~staleScriptEvidence|FullyQualifiedName~measuredProjectSurvives"
```

`sampling-combined` 实际执行上方最后一条命令，Runtime 104、Host 16、App 4，共 124 项通过，0 失败，0 跳过，退出 0。随后补充跨块重开前路径核对和 Unix 释放失败时的句柄清理，完整门禁见下表。

**边界**　在本机 Windows 上，独立 `File.Move(source, target, true)` 对照显示，目标未打开时成功，持有允许共享读写和删除的读取句柄时仍可返回 `0x80070005`。关闭每块数据句柄可以避免散列期间继续占用。真实打开期间，要求独占或拒绝现有读取者的外部程序、传统覆盖式移动仍受系统规则约束。不能将共享删除等同于所有重命名都被允许。核对依赖文件系统提供的变更标记，无法保证跨文件事务一致性，亦无法发现采样结束后的变化或不留下可观测标记的改写。Unix 代码未在本次 Windows 环境实机执行。

## Windows 独占写入与覆盖式移动

### 复现和机制

在同一临时目录分别试验有、无一个 `FileAccess.Read`、`FileShare.ReadWrite | FileShare.Delete` 的句柄。每次都重建源与目标。打开句柄时，`File.Open(target, Open, Write, None)` 返回 `0x80070020`，`File.Move(source, target, true)` 返回 `0x80070005`。去掉读句柄，两项均成功。前者要求其他已打开句柄的访问权限与新的共享请求兼容，后者涉及已打开目标的替换规则。允许共享删除不能保证这两种操作成功。参见 Microsoft 的 [CreateFileW 共享规则](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-createfilew)和 [FILE_RENAME_INFORMATION 重命名规则](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/content/ntifs/ns-ntifs-_file_rename_information)。

`exclusive-red` 在旧产品代码上运行 `WriterArrivingDuringRecheckCannotCollideOrLeaveOldPass`，3 项失败，退出 1。利用现有 `StartProcess` 接口在冲突发生时等真实子进程返回，保持实际读句柄打开。独占打开和覆盖移动均退出 1，前者报告被其他进程使用，后者报告拒绝访问。重定向退出 0，但启动时仍有读句柄。`exclusive-green` 首次接入协调后 3/3。最终测试还在回调中用独立的独占打开验证真实句柄仍在，要求错误码为 `0x80070020`。

### 生产约束

1. 同一进程的 Runtime 和 Host 在 Windows 上共同使用 `WorkspaceSampling`。登记规范化根目录，按不区分大小写的目录边界判断相同或父子路径。`WorkspaceTools.Background` 完成审批后先登记作业，拒绝新采样并通知既有采样放弃结果。所有重叠采样释放数据、元数据句柄和枚举器后，才调用 `StartProcess`。登记、决定采信或放弃在同一把锁内完成，磁盘操作、等待与启动在锁外。没有延时放行、写入重试或后台命令文本识别。
2. 启动抛错、返回空、等待取消、等待期间工具被释放均不会遗留占用。启动成功后按每个作业的实际进程退出解除占用，支持无人读取的自然退出。发出终止请求或等待超时不会提前解除。没有改变读写授权、核对预算、专用编辑的锁或 Unix 共享策略。
3. `VerificationInputs` 在缓存查询前判定占用。关联缓存以弱引用登记，命令使重叠工作区的采样缓存失效。保留文件身份、哈希、分项、缺失路径和整组版本复查。阻塞或中断的采样没有可用摘要。新检查缺少稳定的前后快照时不计通过。Host 报告 `BackgroundCommand` 和不完整状态，不给出可信净差异，桌面提示命令结束后重新核对。
4. 本 Turn 的后台作业在交付前有收尾核对。等待期间，`VerificationLedger` 从当前通过计数中暂时移除已有证据。作业结束后必须重新取样，包括已声明的构建产物。稳定且与原证据一致才保留原结论。无法核对或实质变化时记录 `InputDrift`，保留失败和待复测项。其他 Turn 的作业可能比本轮更长，无法取得可靠快照时保守失效。专用编辑、文档变化与失败修正沿用各自规则。

### 固定交错与正常对照

`tests/Janus.Runtime.Tests/BackgroundSamplingTests.cs` 使用真实 Janus 后台命令，独占写入和 `File.Move` 由 PowerShell 7 子进程调用 .NET。命名事件使作业保持运行，超时只用于防止测试卡死。`ConcurrentSamplingTests` 中原来在读回调内等待子进程退出的共享写入对照改用直接启动的独立 shell，使其仍在真实句柄持有期间执行。保留原来的内容、摘要、漂移和进程退出断言。受协调的作业由新用例覆盖，不能在同一读取回调内同步等待该作业退出。

| 回归 | 判据 |
|---|---|
| `WriterArrivingDuringRecheckCannotCollideOrLeaveOldPass`、`AllOverlappingReadersMustDrainBeforeTheLaunch` | 一名或两名读者在场时申请启动，全部退出后才创建子进程。独占写、覆盖移动、重定向均退出 0，文件内容和源文件消失状态符合预期。被打断的核对不能留下旧通过或分项摘要 |
| `ActiveJobsBlockCachedAndNewMeasurementsUntilTheLastExit`、`CompletedCommandCannotLeaveCachedContentInTheSamePass` | 两个作业、父子工作区与大小写变化。运行中不读目标、不命中旧摘要、不新增通过。最后一个作业退出后才允许新采样。两次调用之间完整执行的命令也能使缓存失效 |
| `UnrelatedCommandDoesNotConsumeThePassBudgetAgain` | 兄弟目录名称前缀相同。原型的全局版本号导致读取 2 次，`exclusive-cache-red` 退出 1，改成仅重叠工作区失效后读取 1 次 |
| `CancelledWaitDoesNotStartAProcessOrStrandTheWorkspace`、`DisposingWhileWaitingCannotLaunchAnOrphan`、`FailedLaunchReleasesReservation`、`ExplicitStopReleasesReservation`、`UnpolledNaturalExitUnblocksNewScans` | 等待取消与释放无进程启动，启动抛错或空结果之后可采样。主动停止和无人读取的自然退出均解除占用 |
| `OwnJobSuspendsEvidenceUntilARealPostExitMeasurement` | 作业运行中和退出后尚未重新读取时均为 0 项通过。未改变的输入重读后恢复为 1，独占改写和仍无法打开的目标各保持 0，分别记录输入变化和无法核对 |
| Host `BackgroundLaunchDrainsHostScanAndPreservesRecoveredBaseline`、App `incompleteScanAndMissingStartHaveDifferentRecoveryAdvice` | 从磁盘恢复首轮起点，扫描中启动作业。中断和后台运行期间均不发布差异，起点仍在，桌面提示稍后重查。实际覆盖成功，重开后按原起点识别修改 |
| Host `PelicanJourneyTests.LongTurnAcrossClientsRestartAndRecovery`、Runtime `DirectoryDependenciesAreComparedByContent` | 后台进程未改工作区时不产生虚假漂移，真实改写时旧通过失效。原有断言未改，覆盖跨客户端、重启和继续 |

### 专项执行记录

- `exclusive-runtime` 首次编译发现新增断言引用了不存在的 `ToolCallEvent.Result`，改为实际的 `Output` 后 `exclusive-runtime2` 通过 25/25。`exclusive-cache-green` 通过 28/28。`exclusive-focused` 通过 Runtime 117、Host 17、App 9，共 143 项。
- 第一次全量 `exclusive-final` 发现 1,716 项，1,715 通过、1 失败，0 跳过，退出 1。Host `LongTurnAcrossClientsRestartAndRecovery(isolated: true)` 中，等待命令没有更改输入，最初的实现却把运行期间的占用永久记成了一条漂移。该轮 `exclusive-release` 构建退出 0，0 警告、0 错误。
- `pending-red` 在修复前将该原因固定为未变化、改写、退出后不可读三个分支，均因过早产生漂移而失败，退出 1。增加本 Turn 的暂时等待状态后，`pending-focus` 通过 Runtime 120、Host 19、App 9，共 148 项，0 失败、0 跳过，退出 0。复跑使用下列命令。

```powershell
dotnet test Janus.slnx --no-restore --nologo --filter "FullyQualifiedName~BackgroundSamplingTests|FullyQualifiedName~PelicanJourneyTests|FullyQualifiedName~ChangeReviewTests|FullyQualifiedName~ConcurrentSamplingTests|FullyQualifiedName~WorkspaceReviewTests|FullyQualifiedName~DirectoryDependenciesAreComparedByContent|FullyQualifiedName~UnstableOrOverBudgetDependency|FullyQualifiedName~VerificationNeverFollowsLinks|FullyQualifiedName~VerificationRetestTests|FullyQualifiedName~TurnFileTests|FullyQualifiedName~templateAndScript|FullyQualifiedName~staleScriptEvidence|FullyQualifiedName~measuredProjectSurvives"
```

**边界**　该协调覆盖同一进程内的 `StartBackgroundCommand` 与两处被动采样。无法约束独立编辑器、另一 Janus 进程、越出登记工作区的命令、经未识别的路径别名访问的文件或外壳退出后继续运行的脱离子进程。长时间运行和只读的后台命令也会让核对暂时不可用。首轮起点采样若受另一个 Turn 阻挡，后续不能以新磁盘状态补造。外部独占写入和传统覆盖移动仍可能与已打开的句柄冲突。这里没有承诺跨进程互斥或文件系统事务快照。

## 全量命令

```powershell
dotnet test Janus.slnx --nologo --filter "FullyQualifiedName!~MiniMaxLiveTests&FullyQualifiedName!~LmStudioLiveTests"
dotnet build Janus.slnx -c Release --nologo
git diff --check
git diff --cached --check
git status --short --branch
```

`m0`、`m7final`、重启专项 `restart-complete`、后台读写专项 `sampling-final` 和 Windows 作业协调专项 `windows-complete` 均使用默认 Debug 全量筛选，加载各测试项目 `bin/Debug/net11.0` 下的程序集。仅排除两个本地实时模型套件。表中五轮命令均退出 0。重启专项新增 9 个 Host 和 1 个 App 用例，后台读写专项新增 16 个 Runtime 和 2 个 Host 用例。Windows 作业协调专项再新增 16 个 Runtime 和 1 个 Host 用例，另扩展已有桌面断言。

| 测试项目 | M0 通过 | M7 通过 | 重启专项通过 | 共享读写专项通过 | 最终发现 | 最终通过 | 失败 | 跳过 |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Janus.Ahp | 87 | 87 | 87 | 87 | 87 | 87 | 0 | 0 |
| Janus.App | 252 | 257 | 258 | 258 | 258 | 258 | 0 | 0 |
| Janus.Host | 375 | 377 | 386 | 388 | 389 | 389 | 0 | 0 |
| Janus.Protocols.Acp | 129 | 129 | 129 | 129 | 129 | 129 | 0 | 0 |
| Janus.Runtime | 773 | 824 | 824 | 840 | 856 | 856 | 0 | 0 |
| 合计 | 1,616 | 1,674 | 1,684 | 1,702 | 1,719 | 1,719 | 0 | 0 |

重启专项 `restart-release`、共享读写专项 `sampling-release` 和最终 Release 构建 `windows-release` 均退出 0，0 警告、0 错误。`git diff --check` 和 `git diff --cached --check` 均为 0。分支 `main` 仍领先本地记录的 `origin/main` 一个提交，HEAD 未变。暂存区空，未提交或推送。保留原有三份 Goal 文件。未跟踪的新生产模块、测试和本页单独核查。

## 适用范围与复核方式

- [流式与产物](streaming-and-artifacts.md) 说明运行参数、输入摘要、严格输出、时间字段、原生入口和图像授权。[恢复与审阅](recovery-and-review.md) 说明复测引用、过期、磁盘变化和如何查看历史。[桌面投影](ui-architecture.md) 和 [本地测试](testing-local.md) 说明客户端与运行条件。
- 检查仅针对声明的输入。未声明的依赖、测试的语义等价、标量业务含义、模型对自然语言的理解和人工判断无法由摘要或消息往返推导。独立示例证明受控条件下的故障辨识，未穷举配置、缩放、多窗口和第三方构建器。对外部进程及项目代码仍需审阅后授权。
- 进度和交付整理依据明确的结构与常见表述，遇到不确定的差异保留信息。计时不能确认用户实际看到的时刻。未做真实模型、真实视觉线路、其他系统原生桌面或人工 GUI 走查。未改变真实用户数据、授权配置或远程仓库。

## 本次变更清单

含重启、后台共享读写与 Windows 作业协调改进在内共 63 个文件，含 15 个新增文件。原有三份未跟踪的 `docs/goals/` 文档未计入。

| 目录 | 文件数 | 文件 |
|---|---:|---|
| `docs/` | 6 | `recovery-and-review.md`、`reliability-acceptance.md`（新增）、`reliability-validation.md`、`streaming-and-artifacts.md`、`testing-local.md`、`ui-architecture.md` |
| `src/Janus.Ahp/` | 1 | `GoalProgress.fs` |
| `src/Janus.App/` | 3 | `Inspector.fs`、`TaskBoard.fs`、`TurnActivity.fs` |
| `src/Janus.App/Views/` | 2 | `ChangeReviewView.fs`、`TaskBoardCard.fs` |
| `src/Janus.Host/` | 5 | `ActionMapper.cs`、`JanusHost.cs`、`TurnDirector.cs`、`TurnRecovery.cs`、`WorkspaceReview.cs` |
| `src/Janus.Runtime/` | 34 | `Acceptance.cs`、`BuildVerification.cs`（新增）、`CheckRevision.cs`（新增）、`CodingLiteTurnEngine.cs`、`ControlledActions.cs`（新增）、`EarlyFeedback.cs`（新增）、`ITurnEngine.cs`、`Janus.Runtime.csproj`、`LiveTurnState.cs`、`LoopGuards.cs`、`ModelAttempt.cs`、`NativeStartup.cs`（新增）、`OpenAIStreamingClient.cs`、`PlanIdentity.cs`（新增）、`ProgressContract.cs`（新增）、`ProgressMessages.cs`、`ToolResultBudget.cs`、`TurnInstructions.cs`、`TurnTimer.cs`、`Verification.cs`、`VerificationInputs.cs`、`VerificationReply.cs`、`VerificationRetest.cs`、`WorkspaceAudit.cs`（新增）、`WorkspaceFileIdentity.cs`、`WorkspaceFileVersion.cs`、`WorkspaceSampling.cs`（新增）、`WorkspaceTools.Avalonia.cs`、`WorkspaceTools.Background.cs`、`WorkspaceTools.Explore.cs`、`WorkspaceTools.Frames.cs`、`WorkspaceTools.Hooks.cs`、`WorkspaceTools.Tasks.cs`、`WorkspaceTools.cs` |
| `tests/Janus.App.Tests/` | 3 | `ChangeReviewTests.fs`、`GoalProgressTests.fs`、`ReliabilityJourneyTests.fs` |
| `tests/Janus.Host.Tests/` | 2 | `HookTurnTests.cs`、`WorkspaceReviewTests.cs` |
| `tests/Janus.Runtime.Tests/` | 7 | `BackgroundSamplingTests.cs`（新增）、`ChatStreamIntegrityTests.cs`、`ConcurrentSamplingTests.cs`（新增）、`ControlledDesktopTests.cs`（新增）、`EvidenceChainTests.cs`（新增）、`NativeStartupTests.cs`（新增）、`ReliabilityTests.cs` |
