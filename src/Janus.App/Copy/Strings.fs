module Janus.App.Strings

open System

let placeholderSessionTitle = "Thread"
let defaultSessionTitle = "新对话"

let displaySessionTitle (title: string) =
    if String.IsNullOrWhiteSpace title || title.Trim() = placeholderSessionTitle then defaultSessionTitle else title

let sessionCreated = "对话已创建"
let sessionDeleted = "对话已删除"
let titleUpdated = "对话标题已更新"
let turnStarted = "已开始新一轮"
let steered = "已追加到当前轮次"
let queuedNextTurn = "已加入下一轮队列"
let turnStopped = "已停止当前轮次"
let turnInterrupted = "已中断当前轮次"
let forked = "已创建 Fork"
let copied = "已复制"
let settingsApplied = "设置已应用"
let settingsSaveFailed = "设置已应用，但保存失败；重新启动后可能还原。"
let selectSessionFirst = "请先选择一个对话。"
let writePromptFirst = "请先输入提示词。"
let createSessionFirst = "请先创建对话。"

let menuRenameSession = "重命名对话"
let menuCopy = "复制"
let copyLink = "复制深度链接"
let copyWorkspace = "复制工作目录"
let copySessionId = "复制对话 ID"
let copyTitle = "复制对话标题"
let menuExport = "导出"
let exportCustom = "自定义导出…"
let exportTitle = "导出对话"
let exportFormat = "文件格式"
let exportScope = "导出范围"
let exportScopes = [| "精简对话"; "完整对话"; "完整轨迹" |]
let exportContent = "包含内容"
let exportInfo = "对话信息和深度链接"
let exportPlan = "任务计划"
let exportSummary = "执行摘要"
let exportVerification = "验收状态"
let exportUsage = "调用统计、Token 和耗时"
let exportReasoning = "推理过程"
let exportTools = "工具参数和完整输出"
let exportPatches = "完整文件变更"
let exportTelemetry = "模型调用详情"
let exportShare = "适合分享"
let exportPrivacy = "隐藏本地信息、链接和原始轨迹，尝试遮盖常见凭据。请在分享前检查对话正文和代码。"
let exportNotice = "文件可能包含本机路径、源代码和工具输出。分享前请检查敏感信息。"
let exportCancel = "取消"
let exportAs format = "导出为 " + format + "…"
let exportDone = "对话已导出"
let exportFailed error = "导出失败 · " + error
let saveUnavailable = "无法打开保存对话框。"
let openWorkspace = "在文件资源管理器中打开"
let workspaceUnavailable = "无法打开工作目录，请确认目录存在且可访问。"
let sessionUnavailable = "未找到对话，可能已被删除。"
let linkCopiedFallback = "已复制链接。可粘贴到侧栏搜索框，按 Enter 打开。"
let menuDeleteSession = "删除对话"
let menuDelete = "删除"
let menuPinSession pinned = if pinned then "取消置顶" else "置顶"
let menuArchiveSession archived = if archived then "取消归档" else "归档"
let menuArchivedView showArchived = if showArchived then "默认" else "已归档"
let menuForkLastTurn = "从最近完成的轮次 Fork"
let menuRollbackOne = "回退最近一轮"
let menuRollbackTwo = "回退最近两轮"
let menuCompact = "压缩上下文"
let menuMcpCommand = "MCP 命令"
let menuMcpArguments = "MCP 参数"
let menuRevokeGrant = "撤销授权"
let menuPickWorkspace = "选择工作区文件夹…"
let menuPinWorkspace pinned = if pinned then "取消置顶工作区" else "置顶工作区"
let menuNewSessionInWorkspace = "在此新建对话"
let menuMoveWorkspaceUp = "上移工作区"
let menuMoveWorkspaceDown = "下移工作区"
let menuArchiveWorkspaceAll showingArchived = if showingArchived then "取消归档全部对话" else "归档全部对话"
let menuRemoveWorkspace = "从侧栏移除"
let reviewMcpLaunchFirst = "请先查看 MCP 启动命令。"
let reviewCurrentMcpDefinition = "请先查看当前 MCP 启动定义。"
let reviewCurrentHookDefinition = "请先查看当前 Hook 定义。"
let pluginFolderClosed = "对话已关闭，请重新选择 Plugin 文件夹。"
let pluginFolderContextChanged = "对话或工作区已更改，请重新选择 Plugin 文件夹。"
let skillUnavailableReload = "此 Skill 已不可用，请重载配置。"
let openCustomizationsFailed = "设置失败：无法打开配置目录。"
let noForkContent = "没有可 Fork 的内容。"
let copyFailed error = "复制失败 · " + error
let pluginInstalled = "Plugin 已安装。启用后将在下一轮加载。"
let pluginInstallFailed error = "安装 Plugin 失败。" + error
let settingsAppliedPrefix = "设置已应用："
let settingsFailedPrefix = "设置失败："
let customizationsReloaded = "已重载 Customizations。"
let pluginFolderPickerTitle = "选择包含 plugin.json 的文件夹"
let pluginWillEnable = "Plugin 将在下一轮启用。"
let pluginWillDisable = "Plugin 将在下一轮停用。"
let mcpDefinitionTrusted = "MCP 定义已信任。"
let mcpDefinitionTrustRevoked = "MCP 信任已撤销，新调用已阻止。"
let mcpEnabledNextTurn = "MCP 启用状态将在下一轮生效。"
let mcpOverrideNextTurn = "当前对话的 MCP 覆盖将在下一轮生效。"
let hookDefinitionTrusted = "Hook 定义已信任。"
let hookDefinitionTrustRevoked = "Hook 信任已撤销，新调用已阻止。"
let hookOverrideNextTurn = "当前对话的 Hook 覆盖将在下一轮生效。"
let mcpCredentialRemoved = "本机 MCP 凭据已移除，下一轮生效。"
let readModelCatalogFailed error = "读取模型目录失败。" + error
let readKnowledgeFailed error = "读取本地 Customizations 失败。" + error
let readPluginsFailed error = "读取 Plugins 失败。" + error
let readCustomizationsFailed error = "读取 Customizations 失败。" + error
let clipboardUnavailable = "剪贴板不可用"
let workspaceFolderPickerTitle = "选择工作区文件夹"
let modelSettingsSaveFailed error = "模型设置保存失败。" + error
let detachMcp name = "断开 MCP：" + name


let hostStatus (status: string) =
    match status with
    | "Thread created." -> sessionCreated
    | "Title updated." -> titleUpdated
    | "Thread pinned." -> "对话已置顶"
    | "Thread unpinned." -> "对话已取消置顶"
    | "Thread archived." -> "对话已归档"
    | "Thread unarchived." -> "对话已取消归档"
    | "Thread deleted." -> sessionDeleted
    | "Compact started." -> "已开始压缩上下文"
    | "Workspace added." -> "已添加工作区"
    | "Workspace removed from sidebar." -> "已从侧栏移除工作区"
    | "Workspace updated." -> "工作区已更新"
    | "Next Turn model updated." -> "下一轮模型已更新"
    | "Model options updated." -> "模型选项已更新"
    | "Unsupported mode transition." -> "当前对话模式已变更，请重新选择。"
    | "Work mode updated." -> "工作模式已更新"
    | "Approval policy updated." -> "审批策略已更新"
    | "Rolled back." -> "已回退最近一轮"
    | "Rolled back two turns." -> "已回退最近两轮"
    | "Turn started." -> turnStarted
    | "Turn interrupted." -> turnInterrupted
    | "Turn stopped." -> turnStopped
    | "Steered." -> steered
    | "Queued next turn." -> queuedNextTurn
    | "Thread forked." -> forked
    | "Approval sent." -> "审批已提交"
    | "MCP registered; trust confirmation required." -> "MCP 已登记，等待信任确认"
    | "MCP trusted and started." -> "MCP 已信任并启动"
    | "MCP cleared." -> "MCP 已清空"
    | "MCP detached." -> "MCP 已断开"
    | "Queue cleared." -> "队列已清空"
    | "Queue dropped." -> "队列已丢弃"
    | "Grant forgotten." -> "已清除授权"
    | "Create a thread first." -> createSessionFirst
    | "Write a prompt first." -> writePromptFirst
    | "Nothing to fork." -> "没有可 Fork 的已完成轮次。"
    | "Nothing to retry." -> "没有可重试的轮次。"
    | "Review the MCP launch command first." -> reviewMcpLaunchFirst
    | "Thread not found." -> "未找到对话。"
    | "Thread missing." -> "对话不存在。"
    | "Turn not found." -> "未找到轮次。"
    | "A turn is already in progress." -> "当前已有正在进行的轮次。"
    | "No active turn." -> "当前没有正在进行的轮次。"
    | "Cannot rollback past the start of the thread." -> "不能回退到对话开始之前。"
    | "Title must not be blank." -> "对话标题不能为空。"
    | "Choose an existing workspace folder first." -> "请先选择现有的工作区文件夹。"
    | "Host disposed." -> "Host 已关闭。"
    | "Nothing to compact." -> "没有可压缩的内容。"
    | "Nothing to forget." -> "没有可清除的授权。"
    | "MCP name and command are required." -> "必须填写 MCP 名称和命令。"
    | "Invalid MCP declarations." -> "MCP 声明无效。"
    | "MCP definition is missing; register it again." -> "MCP 定义缺失，请重新登记。"
    | "MCP definition does not match the current binding." -> "MCP 定义与当前绑定不一致。"
    | "External Threads manage model options in the external agent." -> "External 对话的模型选项由外部 Agent 管理。"
    | "External Threads use the model selected by the external agent." -> "External 对话使用外部 Agent 选择的模型。"
    | "Work mode is only supported for coding Threads." -> "仅 Coding 对话支持工作模式。"
    | "Approval policy is managed by the external agent." -> "审批策略由外部 Agent 管理。"
    | "Context window tokens must be positive." -> "上下文窗口必须为正数。"
    | "Customizations directory is inaccessible or outside its scope." -> "Customizations 目录不可访问或超出范围。"
    | "Could not set title." -> "无法更新对话标题。"
    | "Could not set model." -> "无法设置模型。"
    | "Could not update model options." -> "无法更新模型选项。"
    | "Could not set work mode." -> "无法设置工作模式。"
    | "Could not set approval policy." -> "无法设置审批策略。"
    | "Could not update pin." -> "无法更新置顶状态。"
    | "Could not update archive." -> "无法更新归档状态。"
    | "Could not set workspace." -> "无法设置工作区。"
    | "Could not delete thread." -> "无法删除对话。"
    | "Could not compact." -> "无法压缩上下文。"
    | "Could not rollback." -> "无法回退。"
    | "Could not start turn." -> "无法开始轮次。"
    | "Could not start MCP." -> "无法启动 MCP。"
    | "Could not review MCP." -> "无法查看 MCP 启动定义。"
    | "Could not register MCP." -> "无法登记 MCP。"
    | "Could not clear MCP." -> "无法清空 MCP。"
    | "Could not detach MCP." -> "无法断开 MCP。"
    | "Could not clear queue." -> "无法清空队列。"
    | "Could not drop queue." -> "无法丢弃队列。"
    | "Could not stop turn." -> "无法停止轮次。"
    | "Could not forget grant." -> "无法清除授权。"
    | "Could not steer." -> "无法追加到当前轮次。"
    | "Could not queue." -> "无法加入队列。"
    | "Could not interrupt." -> "无法中断轮次。"
    | "Could not fork." -> "无法创建 Fork。"
    | "MCP trust revoked." -> "MCP 信任已撤销。"
    | "Could not change MCP trust." -> "无法更改 MCP 信任状态。"
    | text when text.StartsWith("discard approval ", StringComparison.Ordinal) ->
        "已丢弃过期审批 " + text.Substring("discard approval ".Length) + "。"
    | text when text.StartsWith("Model '", StringComparison.Ordinal) && text.EndsWith("' is unavailable in the Host catalog.", StringComparison.Ordinal) ->
        let id = text.Substring(7, text.Length - 7 - "' is unavailable in the Host catalog.".Length)
        "模型“" + id + "”不在 Host 目录中。"
    | text when text.StartsWith("Unsupported thinking level '", StringComparison.Ordinal) ->
        text.Replace("Unsupported thinking level", "不支持的思考等级")
    | text when text.StartsWith("Unsupported coding work mode '", StringComparison.Ordinal) ->
        text.Replace("Unsupported coding work mode", "不支持的 Coding 工作模式")
    | text when text.StartsWith("Unsupported approval policy '", StringComparison.Ordinal) ->
        text.Replace("Unsupported approval policy", "不支持的审批策略")
    | text -> text

let archiveSummary archived changed skipped =
    let verb = if archived then "已归档" else "已取消归档"
    if skipped > 0 then sprintf "%s %d 条对话；跳过 %d 条正在运行的对话。" verb changed skipped
    elif changed > 0 then sprintf "%s %d 条对话。" verb changed
    else "没有需要更新的对话。"
