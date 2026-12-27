# 验收、执行与请求开销的离线对照

## 通用执行与交付的离线对照（基线 `68f6d47`）

[复跑索引与验收记录](reliability-acceptance.md) 列出 M0–M7 命令、各次发现数、首轮失败、修正、A–D 和平台边界。下面的类和方法均在 `tests/Janus.*.Tests` 中。除已注明的 Host、App 外，测试属于 Runtime。Debug 离线基线 1,616/1,616，M7 首次收口 1,674/1,674，重启专项 1,684/1,684，共享读写专项 1,702/1,702，Windows 作业协调专项最终 1,719/1,719，失败和跳过均为 0。Release 构建 0 警告、0 错误。基线信号包括修复前执行的反例及原接口中可直接核对的缺失能力。不要用历史发现数推算当前筛选结果。

| 项 | 原先的信号 | 生产路径 | 永久回归及修复后观察 |
|---|---|---|---|
| R01 | 仅脚本 PASS 也能关联，无法说明控件效果 | `Acceptance`、`ControlledActions`、`WorkspaceTools.Avalonia` | `PrintedTagsCannotVerifyInputEffects`、`RealActionsRequireEffectAndCompletion`。断开、固定策略、无信号、正常分别采信 1、2、1、3 项。`OnlyConsumedSteerAllowsExplicitChangeOfEffectScope` 验证显式变更仅在用户追加后有效 |
| R02 | 减少依赖后 3 个失败只剩 2 个 | `VerificationInputs`、`VerificationRetest`、`CheckRevision`、Host `TurnRecovery` | `DroppedDependencyCannotEraseThreeFailures` 仍保留 3 个。`MeasuredChangesNeedOneFreshRevisionPerCase` 与 `ReplayingANewNameCannotResolveTwoDifferentFailures` 覆盖产品、测试、混改、重放、并发及重复改名 |
| R03 | 仅有瞬时断言、After 和 During，缺有界进展检查 | `ProgressContract`、`WorkspaceTools.Avalonia` | `BoundedQueueReportsFirstViolationOrUnknown` 覆盖 9 组终态、进展、停顿和心跳。`CloseAndPumpRevealsLateUpdates` 在关闭后抓到旧回调，停滞在第 7 步暴露。App `gatedCallbacksMustSettleBeforeAssertingAndRepeating` 验证逆序释放和再次操作 |
| R04 | 普通构建没有直接登记结果，显式样本为 0 项 | `BuildVerification`、`WorkspaceTools`、`Verification` | `DirectBuildRegistersARealTarget` 带警告 C# 项目得到 1 项。`BuildReuseRequiresUnchangedProjectOutputAndConfiguration` 验证重用、配置、语法错误、旧文件。`FSharpBuildAndChangedOutputsAreScopedToOneTarget` 替换产物后 2 项仅撤回 1 项。`InterruptedDirectBuildNeverClaimsAnArtifactOrLeavesItsProcess` 验证超时和取消清理。`MissingBuildTargetPreservesPagedDiagnosticWithoutInferringCompilerFailure` 验证缺目标时保留分页诊断并拒绝错误配置 |
| R05 | 进程和 Headless 无实例级原生窗口证据 | `NativeStartup`、`WorkspaceTools.ExecuteAsync` | `OwnedWindowsOnlyReceiveBoundedQueriesAndClose` 的 6 种真实子进程中 2 种正常结束。`OwnershipIsRecheckedBeforeEachMessage`、`ConcurrentAdaptersIgnoreOtherInstancesAndRespectCancellation`、`DeclinesAndOutputReplacementDuringApprovalCannotStartTheArtifact` 覆盖身份变化与审批 |
| R06 | 收尾中看不到脚本覆盖专用编辑 | `WorkspaceFileVersion`、`WorkspaceAudit`、`WorkspaceSampling`、`WorkspaceTools.Background`、Host `WorkspaceReview`、App `Inspector` | Host `LastWrittenBytesAreIndependentOfNetChangesAndTime`、App `templateAndScriptBuildOnlyVerifyTheRealDiskBytes`。保留构建失败的补丁，最后磁盘内容构建通过，独立核对 SHA-256、新增、删除、还原和同时间戳变化。重启专项补充 `BlockedSnapshotPublicationPreservesTheOriginalBaselineAcrossRestart`、`TemporarySnapshotStoreFailureNeverRebasesOntoEditedFiles` 及[其余锁冲突、失效、扫描和桌面回归](reliability-acceptance.md#重启后工作区起点专项排查)。[后台读写专项](reliability-acceptance.md#后台命令与输入核对的并发验收) 覆盖 `ConcurrentSamplingTests` 和 Host `ReviewNeverBlocksAWritingProcessOrPublishesAChangedFile`，核对打开句柄期间的覆盖由退出 1 修复为退出 0，旧通过由 1 项撤至 0 项。[Windows 独占写入与覆盖式移动](reliability-acceptance.md#windows-独占写入与覆盖式移动) 用 `BackgroundSamplingTests` 和 `BackgroundLaunchDrainsHostScanAndPreservesRecoveredBaseline` 验证两种启动顺序、缓存失效、最后一个作业退出、旧证据待复测及重启起点保护 |
| R07 | 单帧只说明构造状态 | `WorkspaceTools.Frames` | `CaptureSeparatesInitialGrowthAndMinimumFromIndependentVision` 检查三帧，初始符合、两次底部越界。`ScrollAndCollapsedDescendantsRequireReviewWithoutInventingClipping` 保留滚动和隐藏限制。无独立视觉结论 |
| R08 | 额外摘要导致已观察 ID 被报成缺失 | `Verification`、`Acceptance`、`ToolResultBudget`、`WorkspaceTools.Hooks` | `InvalidOutputKeepsObservedIdsAndPrioritizesExecution` 从 4 行识别 3 个 ID，采信 0 个 PASS，保留 1 个 FAIL。`SummaryAndOffByOneAreRepairableEvenWithClippedCommandResults` 与 Host `BlockedManifestExplainsWhyTheMappingWasNotEvaluated` 覆盖小预算与未执行 |
| R09 | 旧子列表游离于父项，新旧命令混杂 | `VerificationReply`、`CodingLiteTurnEngine` | `HandoffMergesChildrenUnderTheirParentAndKeepsLiteralQuotes`、`NestedLaunchIsSupersededWithoutDuplicatingTheParentOrItsOtherCommands`。保留新启动参数、唯一链接、导出围栏和限制。`SteerSupersedesADraftEvenWhenTheCheckRemainsOpen` 保留独立验证状态 |
| R10 | 缺少发布、参数到达与执行分段 | `ModelAttempt`、`OpenAIStreamingClient`、`TurnTimer`、Host `ActionMapper`、App `TurnActivity` | `TransportClockSeparatesKeepaliveSplitFramesAndSdkTextWithNoRealWait`、`CompleteArgumentsAreEarlierThanAuthorizedDispatch`、`TurnTimingSeparatesHumanWaitFromToolAndModelTime`。虚拟 70 ms 参数到齐，80,000 ms 才可调度。审批 228,788 ms 和工具 750 ms 分计 |
| R11 | 反序后的原 ID q、p 变成 s1、s2 | `PlanIdentity`、`WorkspaceTools.Tasks`、`TurnRecovery` | `ReorderKeepsTaskIdentityAndRemovedIdsStayRetired` 保留 q、p 与元数据，失效 ID 不误改新任务。`TitleOnlyAndStaleBoardUpdateAreAtomic`、`ConcurrentBoardWritersCannotBothConsumeOneRevision` 只让一份并发修改生效 |
| R12 | 无关编辑使同一意图重复，故障样本可见 3 条 | `ProgressMessages`、AHP `GoalProgress`、App `TaskBoardCard` | `UnrelatedEditKeepsIntentButNotFreshDiagnostic` 只留下首个意图及 E73 共 2 条。App `finishedDevelopmentDoesNotSettleReview` 验证开发完成后区分验收状态 |
| R13 | 固定决策模型得不到适用提示，正确和错误项目均执行 0 条命令 | `EarlyFeedback`、`LiveTurnState`、`CodingLiteTurnEngine` | `EarliestBuildDependsOnObservedProjectAndDiagnostic` 正常 2 条、故障 3 条命令。`FreshSecondModuleGetsItsOwnCheckWithoutRebuildingTheFirst` 两个项目各构建一次。`ChangedCliInputOffersOneTargetedRetestWithoutAutoExecution`、`NoRunnableTargetDoesNotSuggestOrDispatchBuild` 覆盖非编译检查和无目标对照 |

## JanusSpace8 可靠性回归（基线 `25b7bf9`）

使用临时项目和固定模型输入复现错误，不改写真实对话，也不把新测试结果归入历史账本。

| 范围 | 离线判别条件 |
| --- | --- |
| 清单 | `SummaryAndOffByOneAreRepairableEvenWithClippedCommandResults`：512 B 结果预算下，31 条加摘要、11 条声明 10 都能定位但不记通过；修正后共 42 项。`ManifestReportsActionableCountsWithoutAcceptingPartialEvidence` 另测重复、非法、缺行与恢复。 |
| 复测 | `AnExtraFailureSurvivesADeclarationMistakeAndNeedsARealRepair` 保留超出声明数量的失败；`ReusedVersionNeedsTheExactFailedProbeReferenceForAnotherCorrection` 拒绝已用基准、错误引用和不同输入范围。 |
| 行为 | `OneBehaviorRequiresEveryExactCaseAndSuggestsCorrectionInBand` 复核先登记、同 ID 纠错和历史回放。`MissingBehaviorLinkRemainsActionableWithoutTurningARealPassIntoFailure` 复核后登记和缺失关联。 |
| 桌面 | `measuredPointsAndKeyboardExerciseControlsAndPumpPendingChanges` 通过控件输入、两次回调和定时变更区分真实稳定与假暂停；负例必须检出。 |
| 回复 | `ReplacementHandoffDoesNotDuplicateCommandsOrLeaveOrphanedVerdicts` 检查重复运行命令、空标题、孤立断言、夸大的通过数和已说明的限制。 |
| 布局 | `FullBackgroundHidesClippingButTheActualInspectedTargetAndDigestAgree` 在 700 高窗口中放入起始高度 707 的控件、局部裁切和不可见控件。窗口边缘正常不能覆盖控件风险，局部检查不能混入目标外的兄弟节点。 |
| 耗时 | `TurnTimingSeparatesHumanWaitFromToolAndModelTime` 用受控时钟分离 228788 ms 审批、750 ms 工具和 2600 ms 模型耗时；AHP 和桌面测试覆盖新旧快照。 |
| 工具 | `PipelineOnlyProvesOuterExitWhileDirectProcessPreservesFailure` 比较两条退出 0 的管道与直启失败，检查管道提示和退出状态相互独立。 |

### 审查补充回归

| 边界 | 离线判别条件 |
| --- | --- |
| 基准复用 | `RepeatingAFailedCorrectionCannotResetItsBaseline` 在同一版本重复执行已失败的修正，省略或乱填引用都不能让旧基准重新生效。回放后仍须使用完整引用。 |
| 失败行截断 | `TruncatedManifestKeepsWholeFailuresOnlyAndConvergesOnRetest` 在 512 字符和默认上限处保留 `FAIL first`，丢弃残行 `FAIL sec`，复测和回放均无遗留失败。`CompleteStdoutWithoutNewlineStillIdentifiesFailure` 覆盖非零退出和仅 stderr 超限。 |
| 交付说明 | `FilteringVerdictsKeepsIndependentDeliveryFacts`、`ReplacementKeepsUniqueFactsAndRestrictionsFromDraft` 检查过滤结论后仍保留独立说明、粗体链接、限制和更新后的启动命令。 |
| 重启继续 | `ContinueAfterRestartCanCorrectMissingBehaviorByItsOriginalId` 在已有行为超出摘要预算时重启 Host，按原 ID 修正错误范围，复用已有断言，关闭继续入口。 |
| 轮次收尾 | `TurnTimingIncludesFailedOrCancelledAttemptsWithoutUsage`、`TurnTimingIncludesUnpromptedCompletionWorkWithoutDuplicatingUsage` 检查无用量的失败或取消、收尾钩子耗时以及已报告用量不重复累计。 |

## JanusSpace7 可靠性回归（基线 `3d5c933`）

Windows、.NET 11、隔离数据根和临时工程。以下是可重复的缺陷对照，不是两轮线上任务的性能比较。未启动原工程、截取用户屏幕或连接真实提供商。旧参数被脱敏，不能断言历史 `Invalid behavior` 究竟是哪一字段。

| 项 | 修复前信号 | 当前回归及判别条件 |
| --- | --- | --- |
| A | 只点中心时两种实现都选中 `5`。 | `pointerMatrixDetectsWrongTargetAndRecordsExactState`：错误实现左偏 1 px 实得 `4`，上偏也失败；正确实现 12 项通过，含边界、相邻、空白、移动 62 px、模式和难度。另测回调后再次点击。 |
| B | 整窗边带正常，但内部目标底部缺失；原工具没有固定的目标采集入口。 | `FullBackgroundHidesClippingButTheActualInspectedTargetAndDigestAgree`：1500×700 背景无警告，1300×400 原图提示底部裁切，白色边角和红色底行与受检 PNG 一致。缺目标不回退，纯色、透明与偏移只给诊断。 |
| C | 同一组受控输入原本只看到 4 帧、4 次更新，不能知道中间是否读到字节。 | `TransportClockSeparatesKeepaliveSplitFramesAndSdkTextWithNoRealWait`：模拟 910 ms 首帧、23 s 保活、50 s 半帧、98.551 s 首正文、112.611 s 末尾用量。有效帧最大间隔 97.641 s，读取最大间隔 48.551 s，正文 1 次，用量 7 输出 Token。`TextIsVisibleBeforeTheNextNetworkFrame` 扣住后续块，首段已被消费；不证明线上延迟来自哪一层。 |
| D | 重置、取消、换模式和逆序完成时，旧结果返回前的瞬时断言均通过。 | `gatedCallbacksMustSettleBeforeAssertingAndRepeating`：释放旧结果后四种错误都被检出，代际隔离对照 22 项通过。`missingSignalAndTimeoutNeverPassAnInstantaneouslyTrueState` 区分无信号、超时和错误状态。 |
| E | 命令清单 17 项全过，外观映射曾显示关联通过；更换命令并指定基准能掩盖独立失败。 | `SeventeenPassingAssertionsAndACompletedBoardCannotVerifyAppearance`、`CommandBaselineCannotClearIndependentFailureOrPromoteAnUnrelatedPass`：声明 17、未解决 0、目标外观未核实同时成立；换目标、问题、输入未变的 PASS 都不能清除原失败。`DriftDiscardsPositivePointerClaimsButKeepsTheCallbackFailureOnReplay` 验证混合清单漂移后正例撤销、反例可恢复。 |
| F | 工作区或临时文件删除后无法回看。 | `FrameStoreTests`：12 次并发同名采集最多留 8 张，验摘要、解码、配额、断写、目录链接、过期清理、认证 WebSocket、重启、Fork 和回退。`RetainingAFrameAndApprovingVisionAreIndependentEvenWithFullAccess` 分别拒绝留存或传图，核对同图独立 PASS，修改后不再在交付中重复旧 PASS。`PelicanIsolatedVisualConsent` 覆盖拒绝、超限、无路由、超时、不可用和明确判定。 |
| G | 重复意图夹在“构建成功”之后，后续再单独显示。 | `FragmentedPlansAcrossBatchesKeepNewFactsAndTheNextRevision`：四条计划只留首次和构建事实；保留失败、修复后的首个计划、复测结果以及两次不同备注。英文、路径、参数和数字另测。 |
| H | 无效字段可能直接中止 Turn；16 B 预算只剩 `Inval(truncated)`；非法 kind 同批写操作仍进入审批。 | `DeclareBehaviorWireSchemaAndRepairUseTheSameContract` 读取实际 HTTP 请求和纠错结果，`BehaviorFieldErrorsIdentifyTheFaultWithoutEchoOrRegistration` 覆盖 15 组错误、两种合法映射另有对照。第 33 个不同 ID 返回 `id: max 32`，已有 ID 仍能更新。错误批次不进入相邻写操作审批。 |

**同名视觉失败**：`SameCaseRetestResolvesOnlyTheInspectedImageEvenOnReplay` 给页眉和页脚两张同内容的 SVG 使用同一检查编号。修复前两次 FAIL 只记一条，单独修复页眉会误报全部解决。修复后按两种顺序分别修改并复测，未解决数均为 2 → 1 → 0。`ContinueAfterRestartKeepsTheOtherFailedVisualTarget` 用两个控件的结构化判定核对 Host 重启后交给继续轮次的剩余目标。

**联合路径**：`completedBoardCannotHideBadInputAndOriginalFrameSurvivesRepair` 由固定 `IChatClient` 驱动真实 `CodingLiteTurnEngine` 和工具，编译临时 Avalonia 工程、注入指针、采集 Skia 帧，经 Host、AHP 快照编解码、对话/轨迹投影和两次重启。即使尺寸 PASS、任务完成、模型自称通过，仍能看到错点、旧回调和未核实的外观。继续后修改源码，按原身份复测 35 项通过、未解决 0 项；新图另有 ID，原 Turn 的 PNG 逐字节不变。不等于已验收原生输入或实际显示器画面。

```powershell
dotnet test tests/Janus.App.Tests --nologo --filter "FullyQualifiedName~ReliabilityJourneyTests|FullyQualifiedName~GoalProgressTests"
dotnet test tests/Janus.Host.Tests --nologo --filter "FullyQualifiedName~FrameStoreTests|FullyQualifiedName~RecoveryTests|FullyQualifiedName~PelicanJourneyTests"
dotnet test tests/Janus.Runtime.Tests --nologo --filter "FullyQualifiedName~ChatStreamIntegrityTests|FullyQualifiedName~ArtifactTurnTests|FullyQualifiedName~VerificationRetestTests|FullyQualifiedName~ReliabilityTests|FullyQualifiedName~PelicanTests"
dotnet test Janus.slnx --nologo --filter "FullyQualifiedName!~MiniMax&FullyQualifiedName!~LmStudio"
```

下一轮保留任务规模、模型和权限作为对照条件。分别看各层的首次等待、最大间隔和尾部等待、超过 60 秒的尝试数、首次桌面检查耗时、真实输入/回调覆盖、目标图采集与独立判定数、未核实原因、复测收敛率、重复叙述及声明纠错次数。计划更新时间、进程退出、消息条数、帧数均不是需求通过率。

## 早期对照

环境：Windows、.NET 11、Debug。起点为 `f34779f` 加现场已有的未提交修复。以下对照使用独立工作区、固定 `IChatClient`、真实本机子进程，以及连接到内存 HTTP 处理器的 SDK。没有调用线上模型或原游戏。基线数字取自改动前的相同输入；再次运行下面的命令得到当前版本的结果。

## 验收清单

| 项目 | 改动前 | 改动后与回归入口 |
| --- | --- | --- |
| A 行为与证据 | 写文件、退出 0、打印 `PASS` 并勾完计划后，分片的“全部通过”直接进入回复。 | `FinishedPlanAndUndeclaredLogDoNotVerifyDelivery` 的 4 次请求保留交付链接和命令，明确功能未核实；`CountsComeOnlyFromCompleteManifests` 以 18 个真实条目计数，声明 17 个或不声明时没有通过项。弱检查记录 2 项通过，独立检查发现 30 次尝试只有 2 次变更、28 次空转，且回调后第二次输入被禁用。 |
| B 执行与计数 | 缺失项目的构建退出 1，24,576 B 时命令失败而工具成功，96 B 时两者失败。 | `ExitStatusIsIndependentOfPresentationBudget` 在 24,576 / 96 / 1 B 下均为 `Failed/Failed`，模型分别收到 269 / 89 / 0 B。`PipelineOnlyProvesOuterExitWhileDirectProcessPreservesFailure` 中两种 Windows 管道均保留 MSB1009，外层退出 0；`RunProcess` 直启退出 1。桌面集成测试的一次裁剪超时与一次短超时合计 2 次，重启前后相同。 |
| C 输入有效性 | 已声明读取 `good` 后，编辑工具能使通过过期；脚本、命令、等长且还原修改时间的外部替换仍显示通过。 | `CheckRealInputThenChangeIt` 四条路径均提示待复测。`DirectoryDependenciesAreComparedByContent` 另测后台写入、增删改名、锁定、相同内容和不相关路径。`staleScriptEvidenceSurvivesRestartAndConvergesAfterRealRetest` 对比历史 `+good` 和磁盘 `+bad`，经 AHP、重启、继续、修复及真实复测后恢复为 1 项通过，关闭继续入口。 |
| D 请求前缀 | 更新状态会改变前部指令，强制压缩后最后一条请求有 6 份任务板。 | `SerializedPrefixAcrossUpdates` 对照见下。另测恶意备注、文件内容、恢复、Steer、重试、极小预算及工具配对。`LocalProgressPairDoesNotBorrowThePreviousCallsReasoning` 区分启用和关闭思考回传的请求。 |
| E 输出与等待 | 同一诊断连续返回 3 次，每次 2,129 B，合计 6,387 B。 | `RepeatDiagnosticsKeepFirstErrorAndCostLess` 仍为 4 次请求、3 次真实执行，分别 2,169 / 480 / 480 B，合计 3,129 B。`RepeatedScansAndRetriesRequireProgressAndDoNotInventAnExecution` 中模型请求共 9 次（含收尾），提出 8 次工具调用；实际进行 2 次目录查询、3 次相同失败命令及 1 次变更后的命令，2 次明确未执行。另测变更诊断、分页、短超时、正常慢任务、取消、主动停止及子进程退出。 |

### 补充反例

- 只启动后台进程、拒绝执行或由 `PreToolUse` 拦截未声明检查的命令，均保留“功能未核实”，没有虚构失败检查。缺失的 `RunTurnFile` 若有声明，则保留未完成的检查。更新文档不会隐藏命令退出 7 的事实。收尾只重复一个链接时仍保留上次回复中的运行方法和限制。
- `RunsMultipleToolRoundsWithOnlyTurnInstructions` 和 `SuccessfulDocumentCommandKeepsTheTraceAndFiltersUnsupportedClaims` 覆盖文档编辑后执行成功命令：保留原回复和轨迹顺序；若改为分片声称“全部通过”，则在回复中说明功能未核实。
- 显式用 `RunProcess` 启动 `cmd.exe` 时，管道上游退出 7 而外层退出 0，输出标注仅外层。1 B 预算下命令输出无法传给模型，真实退出码仍可从命令轨迹和交付回复读取。原始输出字节数可能随 SDK 版本及界面语言变化。
- 未声明路径时，新增 `docs/guide/overview.md` 只提示此前通过，新增同目录的 `example.cs` 要求复测。`retryChecksDiskBeforeFirstModelCallAfterRestart` 在关闭 Host 后等长改写文件并还原时间戳，重启后第一次模型请求前记录 `InputDrift`，没有重放历史写入。
- `VisualEvidenceAlwaysTracksTheActualImageAlongsideDeclaredCode` 使用固定视觉客户端。即使只声明了源代码，修改受检图片仍会使结果失效。`UnsafeDependencyIsUnverifiedWithoutDisclosingItsNameInHistory` 检查含敏感目录名的依赖不可核实，事件中不保留其路径。
- `VisualDependencyLimitIncludesTheInspectedFileBeforeConsent` 覆盖默认范围、16 条路径中已包含图片目录、补入图片后超限。超限时没有申请传图或调用视觉客户端。`MetadataAndFailedPreviewsCannotConfirmAppearance` 复现并修复了无效截图地址曾被记作完成、图片缺失或仅获得元数据后仍可声称看过画面的问题。获准传送像素后再次查询同一图片的元数据，不会撤销已有传输记录。
- `MissingPathsAndFilesThatQuoteTheDiagnosticHaveDifferentOutcomes` 在同一并发批次中读取真实文件与缺失文件，二者返回相同文本。过去两次都标为完成，现仅实际读取成功；缺失路径上的 `ListDir`、`Glob` 和 `Grep` 也标明失败。
- `CommandOutputPagesRoundTripUnicodeAndExpireWithinTheTurn` 以 83 B 的单次预算逐页还原包含中文和补充平面字符的输出；跨 Turn 不可读，加入第 9 份不同的报告后淘汰最早的一份。

## 请求字节

固定 12,000 字符的用户输入。依次创建任务、列目录（状态不变）、只更新任务、只登记检查、同批更新任务和检查、结束。长度为请求体 UTF-8 字节数。共同前缀也就是相邻两次请求首个不同字节的零起始偏移；两者完全相同时记录全长。份数按消息中 `Current Task Board` 标记统计。

| 配置 | 六次请求长度 | 五组共同前缀 | 状态份数 |
| --- | --- | --- | --- |
| 普通，改动前 | 29897, 30602, 30783, 31127, 31741, 32633 | 972, 14587, 1200, 1239, 1226 | 0, 1, 1, 1, 1, 1 |
| 普通，改动后 | 32696, 33254, 33641, 33766, 34403, 35331 | 14751, 14995, 15356, 15562, 15977 | 0, 1, 1, 1, 1, 1 |
| 强制压缩，改动前 | 29897, 30478, 30736, 30890, 31220, 31491 | 972, 2444, 1200, 1239, 1226 | 0, 2, 3, 4, 5, 6 |
| 强制压缩，改动后 | 32696, 33078, 33078, 33026, 33089, 33090 | 14751, 33078, 15042, 15079, 15068 | 0, 1, 1, 1, 1, 1 |

新增工具、说明和元数据增加了请求长度。工具集合、路由和规则在每组的六次请求中保持固定；静态部分随版本和本机解释器不同。这里仅测字节布局、次数和可见内容。提供商的真实缓存命中、Token、费用与延迟，以及原生桌面交互仍需独立测量。

## 2026-12-20 离线门禁（前一轮）

起始工作树通过 1,272 项。修复后，`--list-tests` 与完整运行均返回 0，发现和通过各 1,371 项，失败 0、跳过 0。两次使用相同的离线筛选器。

| 测试项目 | 起始通过 | 最终发现 | 最终通过 |
| --- | ---: | ---: | ---: |
| Ahp | 85 | 86 | 86 |
| App | 218 | 224 | 224 |
| Host | 328 | 335 | 335 |
| Protocols.Acp | 113 | 113 | 113 |
| Runtime | 528 | 613 | 613 |

另用本地包缓存和独立输出目录分别构建 `f34779f` 归档和当前工作树。两次均为 0 个错误、15 条原有空值警告（`Codec.fs` 1 条 `FS3261`，`ProviderPilotTests.cs` 14 条 `CS8604`）。用新输出的程序集复跑 9 项运行时对照与 4 项端到端测试，13 项全部通过。

## 复现

`ReliabilityJourneyTests.fs` 已加入 `Janus.App.Tests.fsproj`。测试覆盖重启后重试、脚本破坏后的继续与复测、无声明交付、两次独立超时和临时桌面程序的交互。测试使用真实 `CodingLiteTurnEngine`、隔离的 Host、进程内 AHP 客户端、快照 DTO 往返、磁盘回放及桌面投影。可用 `--list-tests` 单独核对发现数。

### 超限、复测和交付回归

本轮完整离线回归按项目串行运行，5 个项目共通过 1,414 项（Ahp 86、App 229、Host 342、Protocols.Acp 113、Runtime 644），失败 0，跳过 0。使用已还原的独立构建目录，排除 `MiniMax` 和 `LmStudio` 实时模型套件。此前运行曾出现 Host 子进程等待超时、ACP 等待超时和连接关闭异常，定向复跑及本轮完整运行均通过。未调整超时或采样上限。

对触发这次修复的一轮历史记录做了只读对照：778 条事件经 `RolloutStore` 解码和 `Reducer` 回放，得到 350 个 Item。第 15 版检查引用了约 108 MiB 的构建目录，超过 32 MiB 上限。第 17、20 版的同一命令仍有其他失败，但留下了可比对的源码快照；相关源码修改后，第 21 版完整复测明确通过了原用例。旧逻辑在第 24 版仍显示通过 11 项、未解决 1 项。新逻辑复核为通过 12 项、未解决 0 项，Host 与桌面均关闭继续入口，任务板显示复核说明。这个结果只描述当时记录的证据，没有重新运行历史命令，也不能推断现有工作区状态。

| 对照 | 验收入口与预期 |
| --- | --- |
| 输出目录超过 32 MiB | `OversizedOutputFolderCanMigrateAfterARealSourceRepair` 生成 33 MiB 文件。第一次命令报告失败与超限原因，修复源码后沿用同一命令和用例复测，未解决项归零。`VerificationRetestTests` 覆盖换命令、换工作区、无关修改、拒绝审批、执行中断和输入回退。 |
| 旧日志缺失快照和错误类别 | `LegacyUnmeasuredFailureRequiresCorroboratedSourceRetestsAfterRestart` 用旧格式写入并重启 Host。稳定的中间失败快照可用于比对，只有后续相关修改和明确通过才能解除原失败。相同内容、仅改文档、工作区不同、缺少操作关联或换命令仍保留失败。 |
| 收尾提醒、正文和进度 | `ReminderAndHandoffSurviveAnUnrelatedSuccess` 从 5 次请求降至 4 次，保留成果、文件、启动方法和限制，过滤“全部通过”。`RepeatedVerificationProgressKeepsFindingsAndTheFinalReply` 的 4 条命令全部执行，中间说明从 3 条减到 2 条，保留新发现。 |
| 可执行的桌面交互 | `desktopCheckInjectsPointerEventsAndWaitsForCallbacksInASeparateProcess` 生成临时窗口，在异步事件中禁用并重新启用按钮。两次点击各增加一次计数，第三次点空白区，输出应为 `PASS first`、`PASS second`、`FAIL outside`。该反例必须出现在最终验证状态中，且没有视觉通过声明。 |
| 长时间流式响应 | `StreamingAttemptsReportRealActivityWithoutCountingFramesAsTokens` 在受控时钟上发出 4 个更新，末尾报告 12 个输出 Token。`streamingActivityAndSlowRequestsUseOneItemPerAttempt` 检查同一尝试只计一次、静默时长可见、旧记录仍能显示。 |

`recoveredEvidenceExplainsTheDecisionAndRetainsTheOriginalReply` 对照同一份 AHP 快照中的旧回复、继续入口和遥测。只有可追溯的复测证据足以解除原失败时，才显示历史复核结果。`AChangedVisionQuestionExplainsWhyTheOriginalFailureIsStillOpen` 使用固定的离线视觉客户端，确认改变检查目的得到的 PASS 仍提示原失败。

`SteerSupersedesADraftEvenWhenTheCheckRemainsOpen` 确保追加指令后不带出旧草稿里的命令和链接。`RepeatedRetestPlanKeepsTheNewActionInTheSameMessage` 核对连续两次宣布使用现有产物复测时，第二次保留新增加的核对动作。`EmptyLaunchHeadingCannotReplaceInstructionsAndFencedCommandsKeepTheirArguments` 核对空标题不会覆盖已有启动方法，命令行中的 `--mode pass` 参数也会保留。

另用本地 NuGet 缓存分别运行 C# 和 F# 的 `net8.0` 窗口，版本为 Avalonia.Skia `11.2.3` 和 Avalonia.Headless `11.2.1`。两者均得到相同的两次有效点击和空白区反例，应用目录下没有生成构建目录。仓库的桌面集成测试使用 `net11.0` 和 `12.1.6`。这些测试核对窗口逻辑和回调；原生窗口行为及渲染效果需要独立验收。

```powershell
dotnet test tests/Janus.Runtime.Tests --nologo --filter "FullyQualifiedName~ReliabilityTests" --logger "console;verbosity=detailed"
dotnet test Janus.slnx --nologo --filter "FullyQualifiedName~VerificationRetestTests|FullyQualifiedName~LegacyUnmeasured|FullyQualifiedName~desktopCheckInjects|FullyQualifiedName~streamingActivityAndSlow|FullyQualifiedName~recoveredEvidence|FullyQualifiedName~AChangedVisionQuestion"
dotnet test Janus.slnx --nologo --filter "FullyQualifiedName~ReliabilityJourneyTests|FullyQualifiedName~PelicanJourneyTests|FullyQualifiedName~WorkspaceReviewTests|FullyQualifiedName~PostHookGetsOutcome|FullyQualifiedName~LocalProgressPair|FullyQualifiedName~ExplicitHookBlock|FullyQualifiedName~ArtifactTurnTests|FullyQualifiedName~PelicanTests|FullyQualifiedName~RunsMultipleToolRoundsWithOnlyTurnInstructions"
dotnet test Janus.slnx --nologo -m:1 --filter "FullyQualifiedName!~MiniMax&FullyQualifiedName!~LmStudio"
dotnet test Janus.slnx --no-build --nologo --list-tests --filter "FullyQualifiedName!~MiniMax&FullyQualifiedName!~LmStudio"
git diff --check
git status --short
```

使用说明与限制见[执行和验证](streaming-and-artifacts.md)、[恢复与审阅](recovery-and-review.md)、[桌面投影](ui-architecture.md)和 [ADR-0008](adr/0008-autonomous-task-orchestration.md)。
