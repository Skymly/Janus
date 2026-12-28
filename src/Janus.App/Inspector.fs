module Janus.App.Inspector

open Janus.Ahp

type FileRow =
    { SessionId: string
      TurnId: string
      Path: string
      Status: string
      Patch: string }

let files (hostState: HostState) sessionId =
    let root = hostState.TrySession sessionId |> Option.map _.Workspace |> Option.defaultValue ""
    let names = System.Collections.Generic.Dictionary<string*string,string>()
    hostState.RecordedChangesFor sessionId
    |> List.collect (fun (origin,changeset) ->
        let workspace = origin |> Option.defaultValue root
        changeset.Files
        |> List.filter (fun file -> file.Status = FileChangeStatus.Applied)
        |> List.map (fun file ->
            let id = workspace, WorkspaceFile.key workspace file.Path
            let prefix = if workspace = root then "" else "[" + workspace + "] "
            names.TryAdd(id, prefix + WorkspaceFile.display workspace file.Path) |> ignore
            { SessionId = changeset.SessionId
              TurnId = changeset.TurnId
              Path = names[id]
              Status = string file.Status
              Patch = file.Patch })
        |> List.rev |> List.distinctBy _.Path |> List.rev)

let workspaceReviewIssue (issue: Janus.Host.WorkspaceReviewIssue) =
    match issue with
    | Janus.Host.WorkspaceReviewIssue.BackgroundCommand ->
        "后台命令正在启动或运行，无法确认净差异。请在命令结束后重新核对。"
    | Janus.Host.WorkspaceReviewIssue.CurrentScanLimit ->
        "当前工作区扫描超出预算，无法确认净差异。可在磁盘空闲时重新核对。"
    | Janus.Host.WorkspaceReviewIssue.CurrentScanIncomplete ->
        "当前工作区扫描未完成。请检查目录和文件是否可读，再重新核对。"
    | Janus.Host.WorkspaceReviewIssue.WorkspaceMismatch ->
        "工作区目录与首轮起点不匹配，无法确认净差异。"
    | Janus.Host.WorkspaceReviewIssue.FirstTurnMismatch ->
        "保存的起点属于其他轮次，无法确认净差异。"
    | Janus.Host.WorkspaceReviewIssue.SnapshotUnreadable ->
        "暂时无法读取起点快照。请检查访问权限或文件占用后重新核对。"
    | Janus.Host.WorkspaceReviewIssue.SnapshotInvalid ->
        "起点快照无效，无法确认净差异。"
    | Janus.Host.WorkspaceReviewIssue.SnapshotMissing ->
        "未找到首轮起点快照，无法确认净差异。"
    | _ -> "缺少可靠起点，无法确认当前净差异。"

let finalReview (session: Session) =
    session.Turns |> List.tryLast |> Option.bind (fun turn ->
        turn.Items |> List.tryPick (function
            | ToolCall(id,"janus.checks","Workspace",_,CommandStatus.Completed,summary)
                when id = turn.Id + ":workspace" -> Some summary
            | _ -> None))

let distinctFileCount (hostState: HostState) sessionId =
    files hostState sessionId |> List.distinctBy _.Path |> List.length

let diffTotals (fileRows: FileRow list) : DiffView.DiffStats =
    fileRows
    |> List.fold
        (fun (acc: DiffView.DiffStats) file ->
            let s = DiffView.stats file.Patch
            { Added = acc.Added + s.Added
              Removed = acc.Removed + s.Removed
              Partial = acc.Partial || s.Partial })
        { Added = 0; Removed = 0; Partial = false }

type ChangesetStrip =
    { FileCount: int
      Stats: DiffView.DiffStats
      Fingerprint: string }

let private patchHashes = System.Runtime.CompilerServices.ConditionalWeakTable<string,string>()
let private contentId patch =
    patchHashes.GetValue(patch, fun text ->
        System.Text.Encoding.UTF8.GetBytes text
        |> System.Security.Cryptography.SHA256.HashData
        |> System.Convert.ToHexString)

let changesetStrip (fileRows: FileRow list) (dismissedFingerprint: string option) : ChangesetStrip option =
    let fileRows = fileRows |> List.filter (fun f -> f.Status = "Applied")
    if fileRows.IsEmpty then
        None
    else
        let totals = diffTotals fileRows
        let distinctPaths =
            fileRows
            |> List.map (fun f -> f.Path)
            |> List.distinct
        let keys =
            fileRows
            |> List.map (fun f -> sprintf "%d:%s%d:%s%d:%s:%s:%s" f.SessionId.Length f.SessionId f.TurnId.Length f.TurnId f.Path.Length f.Path f.Status (contentId f.Patch))
            |> List.sort
            |> String.concat "|"
        let fingerprint = sprintf "%d:%d:%d:%s" distinctPaths.Length totals.Added totals.Removed keys
        match dismissedFingerprint with
        | Some dismissed when dismissed = fingerprint -> None
        | _ ->
            Some
                { FileCount = distinctPaths.Length
                  Stats = totals
                  Fingerprint = fingerprint }

let retainDismissals (snapshot: HostState) dismissed =
    dismissed |> Map.filter (fun id saved ->
        changesetStrip (files snapshot id) None
        |> Option.exists (fun current -> current.Fingerprint = saved))

let lastCompleted (session: Session) =
    session.Turns |> List.tryFindBack (fun turn -> turn.Status = Completed)

let mcpSummary (session: Session) =
    session.McpBindings
    |> List.map (fun binding ->
        binding.Name + " · " +
            match binding.Trust with
            | McpTrust.Trusted -> "已信任"
            | McpTrust.Missing -> "定义缺失"
            | McpTrust.Pending -> "待确认")

let fileKey (file: FileRow) = file.TurnId + ":" + file.Path

type PlanRow =
    { Title: string
      Steps: string list }

type PlanDetail =
    { TurnNumber: int
      PlanId: string
      Title: string
      Steps: PlanStep list
      CompletedCount: int
      TotalCount: int }

let plans (session: Session) =
    session.Turns
    |> List.collect (fun turn -> turn.Items)
    |> List.choose (function
        | Plan(_, title, steps) ->
            Some
                { Title = title
                  Steps =
                    steps
                    |> List.map PlanStep.normalize
                    |> List.map (fun step -> step.Label + " · " + string step.Status) }
        | _ -> None)

let normalizePlanStep = PlanStep.normalize

let private detail number id title rawSteps =
    let steps = List.map PlanStep.normalize rawSteps
    { PlanId = id
      TurnNumber = number
      Title = title
      Steps = steps
      CompletedCount = steps |> List.filter (fun s -> s.Status = PlanStepStatus.Completed) |> List.length
      TotalCount = steps.Length }

let planDetails (session: Session) =
    session.Turns
    |> List.mapi (fun i turn ->
        turn.Items |> List.choose (function
            | Plan(id, title, steps) -> Some (detail (i+1) id title steps)
            | _ -> None))
    |> List.concat

let latestPlan (session: Session) =
    let scope = GoalProgress.current session
    scope.Current |> Option.map (fun (id,title,steps) ->
        let number =
            session.Turns
            |> List.findIndexBack (fun turn -> turn.Items |> List.exists (fun item -> Item.id item = id))
        detail (number+1) id title steps)

let latestPlanId (session: Session) = latestPlan session |> Option.map _.PlanId

type SubagentRow =
    { Id: string
      Title: string
      Role: string
      TaskId: string option
      ParentTurnId: string
      Status: string
      Iterations: int
      ElapsedMs: int64 option
      ProgressText: string
      OutputSummary: string option
      ToolCallCount: int
      FileChangeCount: int }

let private clipSingleLine (maxLen: int) (text: string) =
    if System.String.IsNullOrWhiteSpace text then
        ""
    else
        let compact =
            text.Split([| '\r'; '\n' |], System.StringSplitOptions.RemoveEmptyEntries)
            |> Array.map (fun s -> s.Trim())
            |> Array.filter (fun s -> s.Length > 0)
            |> String.concat " "
        if compact.Length <= maxLen then compact
        else compact.Substring(0, maxLen) + "…"

let private latestOutputSummary (turn: Turn) : string option =
    let agentText =
        turn.Items
        |> List.rev
        |> List.tryPick (function
            | AgentMessage(_, text) when not (System.String.IsNullOrWhiteSpace text) ->
                Some (clipSingleLine 140 text)
            | _ -> None)
    match agentText with
    | Some _ -> agentText
    | None ->
        turn.Error
        |> Option.filter (fun e -> not (System.String.IsNullOrWhiteSpace e))
        |> Option.map (clipSingleLine 140)

let private liveProgressSummary (turn: Turn) (iterations: int) (toolCount: int) (fileCount: int) : string =
    match turn.Status with
    | InProgress ->
        let activeItem =
            turn.Items
            |> List.rev
            |> List.tryPick (function
                | Approval(_, _, _, summary, ApprovalStatus.Pending) ->
                    Some ("等待审批 · " + clipSingleLine 48 summary)
                | CommandExecution(_, cmd, CommandStatus.Running, _) ->
                    Some ("正在运行命令 · " + clipSingleLine 48 cmd)
                | CommandExecution(_, cmd, _, _) ->
                    Some ("已运行命令 · " + clipSingleLine 48 cmd)
                | FileChange(_, path, _, FileChangeStatus.Applied) ->
                    Some ("修改了 " + clipSingleLine 48 path)
                | ModelAttempt(_,_,_,CommandStatus.Running,text) -> Some text
                | ToolCall(_, _, name, _, CommandStatus.Running, _) ->
                    Some ("正在调用 " + clipSingleLine 36 name)
                | ToolCall(_, _, name, _, _, _) ->
                    Some ("已调用 " + clipSingleLine 36 name)
                | Reasoning(_, _) ->
                    Some "正在分析推理…"
                | AgentMessage(_, text) when not (System.String.IsNullOrWhiteSpace text) ->
                    Some ("正在输出 · " + clipSingleLine 56 text)
                | _ -> None)
        match activeItem with
        | Some text -> text
        | None -> if iterations > 0 then sprintf "执行中 · 第 %d 步" iterations else "执行中…"
    | Completed ->
        let parts =
            [ if iterations > 0 then yield sprintf "%d 步" iterations
              if fileCount > 0 then yield sprintf "改 %d 文件" fileCount
              if toolCount > 0 then yield sprintf "%d 工具" toolCount ]
        if parts.IsEmpty then "已完成" else String.concat " · " parts
    | Failed -> "执行失败"
    | Aborted -> "已停止"

let subagents (hostState: HostState) (parentSessionId: string) : SubagentRow list =
    hostState.SubagentsFor parentSessionId
    |> List.map (fun child ->
        let role, taskId, parentTurnId =
            match child.Parent with
            | Some p -> p.Role, p.TaskId, p.ParentTurnId
            | None -> "worker", None, ""
        let latest = child.Turns |> List.tryLast
        let status =
            match latest with
            | None -> "Pending"
            | Some t ->
                match t.Status with
                | InProgress -> "Running"
                | Completed -> "Completed"
                | Failed -> "Failed"
                | Aborted -> "Aborted"
        let iterations =
            latest
            |> Option.bind (fun t -> t.Usage)
            |> Option.map (fun u -> u.Iterations)
            |> Option.defaultValue 0
        let elapsedMs =
            latest
            |> Option.bind (fun t -> t.Usage)
            |> Option.map (fun u -> u.ElapsedMs)
            |> Option.filter (fun ms -> ms > 0L)
        let toolCount =
            match latest with
            | None -> 0
            | Some t ->
                t.Items
                |> List.filter (function ToolCall _ | CommandExecution _ -> true | _ -> false)
                |> List.length
        let fileCount =
            match latest with
            | None -> 0
            | Some t ->
                t.Items
                |> List.choose (function FileChange(_,path,_,FileChangeStatus.Applied) -> Some (WorkspaceFile.key child.Workspace path) | _ -> None)
                |> List.distinct
                |> List.length
        let progressText =
            match latest with
            | None -> "排队等待并发槽位"
            | Some t -> liveProgressSummary t iterations toolCount fileCount
        let outputSummary =
            latest |> Option.bind latestOutputSummary
        { Id = child.Id
          Title = child.Title
          Role = role
          TaskId = taskId
          ParentTurnId = parentTurnId
          Status = status
          Iterations = iterations
          ElapsedMs = elapsedMs
          ProgressText = progressText
          OutputSummary = outputSummary
          ToolCallCount = toolCount
          FileChangeCount = fileCount })

let subagentParentTaskLabel (hostState: HostState) (parentRef: SubagentRef) : string option =
    match parentRef.TaskId with
    | None -> None
    | Some taskId when System.String.IsNullOrWhiteSpace taskId -> None
    | Some taskId ->
        hostState.TrySession parentRef.ParentSessionId
        |> Option.bind (fun parent ->
            parent.Turns
            |> List.tryFindIndex (fun turn -> turn.Id = parentRef.ParentTurnId)
            |> Option.bind (fun index -> latestPlan { parent with Turns = List.take (index + 1) parent.Turns }))
        |> Option.bind (fun plan ->
            plan.Steps
            |> List.tryFind (fun step -> System.String.Equals(step.Id, taskId.Trim(), System.StringComparison.OrdinalIgnoreCase))
            |> Option.map (fun step -> step.Label))

type ConsoleEntry =
    { Id: string
      Kind: string
      Title: string
      Arguments: string
      Status: string
      Output: string }

let traceCount (session: Session) : int =
    session.Turns
    |> List.sumBy (fun turn ->
        turn.Items
        |> List.filter (function
            | Reasoning _
            | CommandExecution _
            | FileChange _
            | ToolCall _
            | ModelAttempt _
            | Compaction _
            | Approval _ -> true
            | UserMessage _
            | AgentMessage _
            | Plan _ -> false)
        |> List.length)

let consoleEntries (session: Session) : ConsoleEntry list =
    session.Turns
    |> List.collect (fun turn -> turn.Items)
    |> List.choose (function
        | CommandExecution(id, command, status, output) ->
            Some
                { Id = id
                  Kind = "Command"
                  Title = command
                  Arguments = ""
                  Status = string status
                  Output = output }
        | ToolCall(id, server, name, arguments, status, output) ->
            Some
                { Id = id
                  Kind = "Tool"
                  Title = server + "/" + name
                  Arguments = arguments
                  Status = string status
                  Output = output }
        | _ -> None)
