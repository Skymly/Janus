module Janus.App.ExportProjection

open System
open Janus.Ahp
open Janus.App.ExportOptions

type Export =
    { Options: Options
      Session: Session
      Now: DateTimeOffset
      Clean: string -> string
      Title: string }

let create options now (session: Session) =
    let options = effective options
    let clean = clean options session
    { Options = options; Now = now; Session = session; Clean = clean
      Title = Strings.displaySessionTitle session.Title |> clean }

let timestamp ms = DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime()
let version = Janus.Host.JanusBuildInfo.Current.Version

let status = function
    | "Completed" -> "已完成" | "InProgress" | "Running" -> "进行中"
    | "Aborted" -> "已停止" | "Failed" -> "失败" | "Blocked" -> "阻塞"
    | "Pending" -> "待处理" | "Declined" -> "已拒绝" | "Proposed" -> "待应用"
    | "Applied" -> "已应用" | "FullAccess" -> "完全访问" | "Accepted" -> "已批准"
    | "AutoApproved" -> "自动批准" | "AcceptedForTurn" -> "本轮已批准"
    | "AcceptedForSession" -> "本对话已批准" | "Unknown" -> "未知"
    | value -> value

let execution (turn: Turn) =
    if turn.Status = TurnStatus.Completed then "已结束" else status (string turn.Status)

let planProgress (turn: Turn) =
    turn.Items |> List.rev |> List.tryPick (function
        | Plan(_,_,steps) when not steps.IsEmpty ->
            let doneCount = steps |> List.filter (fun step -> step.Status = PlanStepStatus.Completed) |> List.length
            Some (doneCount,steps.Length)
        | _ -> None)

let verification (turn: Turn) =
    let verdict =
        turn.Items |> List.tryPick (function
            | ToolCall(id,"janus.checks","Evidence",state,CommandStatus.Completed,_) when id = turn.Id + ":evidence" -> Some state
            | _ -> None)
    match GoalProgress.verificationReview turn, verdict with
    | Some (review,_), _ -> Some ("待复核 · " + review)
    | _, Some "review" -> Some "待复核"
    | _, Some "verified" -> Some "已声明检查通过"
    | _, Some "previous" -> Some "当前未复测"
    | _, Some "undeclared" -> Some "未声明检查"
    | _ -> None

let turnSummary options turn =
    [ "执行 " + execution turn
      if options.Plan then
          match planProgress turn with
          | Some (doneCount,total) -> $"计划 {doneCount}/{total}"
          | _ -> ()
      if options.Verification then
          match verification turn with
          | Some label -> "验收 " + label
          | None -> () ]
    |> String.concat "  ·  "

let statistics (session: Session) =
    let items = session.Turns |> List.collect _.Items
    let count test = items |> List.sumBy (fun i -> if test i then 1 else 0)
    let paths =
        items |> List.choose (function
            | FileChange(_,path,_,FileChangeStatus.Applied) -> Some (WorkspaceFile.key session.Workspace path)
            | _ -> None)
    {| turnCount = session.Turns.Length
       userMessageCount = count (function UserMessage _ -> true | _ -> false)
       agentMessageCount = count (function AgentMessage _ -> true | _ -> false)
       modelAttemptCount = count (function ModelAttempt _ -> true | _ -> false)
       toolCallCount = count (function ToolCall _ -> true | _ -> false)
       fileChangeCount = paths.Length
       distinctFileCount = (Set.ofList paths).Count
       commandCount = count (function CommandExecution _ -> true | _ -> false)
       failedCommandCount = count (function CommandExecution(_,_,CommandStatus.Failed,_) -> true | _ -> false) |}

let models (session: Session) =
    session.Turns |> List.choose (fun turn -> turn.Usage |> Option.bind _.Metrics)
    |> List.map (fun m -> String.concat " / " ([m.Provider; m.Model] |> List.filter (String.IsNullOrWhiteSpace >> not)))
    |> List.filter ((<>) "") |> List.distinct

let metadata (d: Export) =
    let s, o = d.Session, d.Options
    let fmt (time: DateTimeOffset) = time.ToString("yyyy-MM-dd HH:mm:ss zzz")
    [ if o.Information then
          if not o.Share then
              "对话 ID", s.Id
              if not (String.IsNullOrWhiteSpace s.Workspace) then "工作目录", s.Workspace
              match s.ForkedFrom with Some source -> "Fork 来源", source | _ -> ()
              match models s with [] -> () | values -> "实际模型", String.concat "、" values
          "模式", SessionRail.modeLabel s.Mode + (s.WorkMode |> Option.map (fun m -> " / " + m) |> Option.defaultValue "")
          match s.CreatedAtUtc with Some t -> "创建", fmt (timestamp t) | _ -> ()
          match s.UpdatedAtUtc with Some t -> "更新", fmt (timestamp t) | _ -> ()
          "导出", fmt d.Now + " · Janus " + version
      if o.Usage then
          let st = statistics s
          "执行统计", $"{st.modelAttemptCount} 次模型调用 · {st.toolCallCount} 次工具及检查 · {st.distinctFileCount} 个文件 / {st.fileChangeCount} 次编辑 · {st.commandCount} 条命令 / {st.failedCommandCount} 条失败"
          let u = TurnDiagnostics.sumUsage s.Turns
          if u.Reported then
              let partial = if u.Complete && u.CacheComplete then "" else "（部分统计）"
              "Token", $"输入 {u.Input} · 输出 {u.Output} · 缓存 {u.Cached}{partial}"
              let times = s.Turns |> List.choose _.Usage
              let elapsed = times |> List.sumBy _.ElapsedMs
              let duration = sprintf "%.1f 秒" (float elapsed / 1000.)
              "执行耗时", duration + (if times.Length = s.Turns.Length then "" else "（部分统计）") ]

let isVerification = function
    | ToolCall(_,"janus.checks",("Evidence" | "Verification" | "ReviewNeeded"),_,_,_) -> true
    | _ -> false

let includeItem o item =
    match item with
    | UserMessage _ | AgentMessage _ -> true
    | Plan _ -> o.Plan
    | Reasoning _ -> o.Reasoning
    | ModelAttempt _ -> o.Telemetry
    | FileChange _ -> o.Summary || o.Patches
    | _ when isVerification item -> o.Verification
    | _ -> o.Summary || o.Tools

let private brief (s: string) =
    let line = s.ReplaceLineEndings(" ").Trim()
    if line.Length <= 88 then line else line[..86] + "…"

let fileLabel (d: Export) path =
    if d.Options.Share then "文件" else path

let summary (d: Export) item =
    let label =
        match item with
        | FileChange(_,path,patch,state) ->
            let diff = DiffView.formatStats (DiffView.stats patch)
            let op = if state = FileChangeStatus.Applied then "已编辑" else status (string state)
            let stats = if diff = "" then "" else " · 累计 " + diff
            op + " " + fileLabel d path + stats
        | CommandExecution(_,cmd,state,_) ->
            let command =
                if cmd.StartsWith("RunScript [") && cmd.Contains(']') then cmd[..cmd.IndexOf(']')]
                else brief cmd
            "命令" + status (string state) + (if d.Options.Share then "" else " · " + command)
        | Approval(_,_,kind,_,state) ->
            let action =
                match kind with
                | "WriteFile" -> "写入文件"
                | "RunCommand" -> "执行命令"
                | _ -> if d.Options.Share then "操作" else kind
            $"审批 · {action} · {status (string state)}"
        | ModelAttempt(_,_,_,state,detail) -> "模型调用 · " + status (string state) + " · " + brief detail
        | ToolCall(_,"janus.checks","Verification",_,CommandStatus.Completed,detail) when not d.Options.Share ->
            "验证 · " + brief detail
        | ToolCall(_,server,name,_,state,_) ->
            let action =
                match server, name with
                | "janus.tools","ListDir" -> "读取目录"
                | "janus.tools","TaskCreate" -> "创建任务"
                | "janus.tools","TaskUpdate" -> "更新任务"
                | "janus.tools","WriteFile" -> "写入文件"
                | "janus.tools","MultiEditFile" -> "编辑文件"
                | "janus.tools","ProbeEnvironment" -> "检查环境"
                | "janus.tools","DeclareBehavior" -> "声明验收范围"
                | "janus.tools","RunScript" -> "运行脚本"
                | "janus.tools","StartBackgroundCommand" -> "启动后台命令"
                | "janus.tools","ReadBackgroundCommand" -> "读取后台命令结果"
                | "janus.checks","Verification" -> "记录验证结果"
                | "janus.checks","ReviewNeeded" -> "记录待复核项"
                | "janus.checks","Evidence" -> "汇总验证证据"
                | "janus.checks",_ -> "记录检查 · " + name
                | "janus.plan",_ -> "更新计划"
                | "janus.temp",_ -> "写入临时材料"
                | _ -> if d.Options.Share then "工具调用" else server + "/" + name
            action + " · " + status (string state)
        | Reasoning _ -> "推理"
        | Compaction _ -> "上下文压缩"
        | _ -> ""
    d.Clean label

let commandLanguage (command: string) =
    if command.Contains("[powershell]",StringComparison.OrdinalIgnoreCase) then "powershell"
    elif command.Contains("[python]",StringComparison.OrdinalIgnoreCase) then "python"
    elif command.Contains("[node]",StringComparison.OrdinalIgnoreCase) then "javascript"
    elif command.Contains("[bash]",StringComparison.OrdinalIgnoreCase) then "bash"
    else "text"

// A cumulative patch is relative to its Turn baseline. A rebase starts a new chain.
let appendix (d: Export) (turn: Turn) =
    if not d.Options.Patches || d.Options.Scope = Scope.Trace then []
    else
        let seen = Collections.Generic.HashSet<string>()
        turn.Items |> List.rev |> List.choose (function
            | FileChange(_,path,patch,FileChangeStatus.Applied) ->
                let key = WorkspaceFile.key d.Session.Workspace path
                let keep = seen.Add key
                if not (patch.StartsWith("--- ",StringComparison.Ordinal)) then seen.Remove key |> ignore
                if keep then Some(path,patch) else None
            | _ -> None) |> List.rev
