module Janus.App.TaskBoard

open System
open System.Collections.Generic
open Janus.Ahp

type TaskReadiness =
    | Done
    | Active
    | Ready
    | WaitingOn of string list
    | DepBlocked of string list
    | Blocked
    | Failed

type Counts =
    { Completed: int
      InProgress: int
      Pending: int
      Ready: int
      Waiting: int
      Blocked: int
      Failed: int }

let evaluateStep (steps: PlanStep list) (step: PlanStep) : TaskReadiness =
    match step.Status with
    | PlanStepStatus.Completed -> Done
    | PlanStepStatus.InProgress -> Active
    | PlanStepStatus.Blocked -> Blocked
    | PlanStepStatus.Failed -> Failed
    | PlanStepStatus.Pending ->
        if step.BlockedBy.IsEmpty then
            Ready
        else
            let byId = Dictionary<string, PlanStep>(StringComparer.OrdinalIgnoreCase)
            for s in steps do
                byId[s.Id] <- s
            let unmet = ResizeArray<string>()
            let depBlocked = ResizeArray<string>()
            for dep in step.BlockedBy do
                let trimmed = dep.Trim()
                if String.Equals(trimmed, step.Id, StringComparison.OrdinalIgnoreCase) then
                    unmet.Add trimmed
                    depBlocked.Add trimmed
                else
                    match byId.TryGetValue trimmed with
                    | true, target ->
                        match target.Status with
                        | PlanStepStatus.Completed -> ()
                        | PlanStepStatus.Failed
                        | PlanStepStatus.Blocked ->
                            unmet.Add trimmed
                            depBlocked.Add trimmed
                        | _ ->
                            unmet.Add trimmed
                    | false, _ ->
                        unmet.Add trimmed
            if depBlocked.Count > 0 then DepBlocked (List.ofSeq depBlocked)
            elif unmet.Count > 0 then WaitingOn (List.ofSeq unmet)
            else Ready

let readySteps (steps: PlanStep list) : PlanStep list =
    steps
    |> List.filter (fun step -> evaluateStep steps step = Ready)

let counts (steps: PlanStep list) : Counts =
    steps
    |> List.fold
        (fun acc step ->
            match step.Status with
            | PlanStepStatus.Completed -> { acc with Completed = acc.Completed + 1 }
            | PlanStepStatus.InProgress -> { acc with InProgress = acc.InProgress + 1 }
            | PlanStepStatus.Blocked -> { acc with Blocked = acc.Blocked + 1 }
            | PlanStepStatus.Failed -> { acc with Failed = acc.Failed + 1 }
            | PlanStepStatus.Pending ->
                match evaluateStep steps step with
                | Ready -> { acc with Pending = acc.Pending + 1; Ready = acc.Ready + 1 }
                | WaitingOn _ | DepBlocked _ -> { acc with Pending = acc.Pending + 1; Waiting = acc.Waiting + 1 }
                | _ -> { acc with Pending = acc.Pending + 1 })
        { Completed = 0; InProgress = 0; Pending = 0; Ready = 0; Waiting = 0; Blocked = 0; Failed = 0 }

let summaryLine (steps: PlanStep list) : string =
    let c = counts steps
    let parts =
        [ if c.Completed > 0 || (c.InProgress = 0 && c.Pending = 0 && c.Blocked = 0 && c.Failed = 0) then
              yield sprintf "%d 已完成" c.Completed
          if c.InProgress > 0 then
              yield sprintf "%d 进行中" c.InProgress
          if c.Pending > 0 then
              yield sprintf "%d 待处理" c.Pending
          if c.Blocked > 0 then
              yield sprintf "%d 阻塞" c.Blocked
          if c.Failed > 0 then
              yield sprintf "%d 失败" c.Failed ]
    String.concat " · " parts

let hasDependencies (steps: PlanStep list) : bool =
    steps |> List.exists (fun s -> not s.BlockedBy.IsEmpty)

let readinessSummary (steps: PlanStep list) : string option =
    if not (hasDependencies steps) then
        None
    else
        let c = counts steps
        let parts =
            [ if c.Ready > 0 then yield sprintf "%d 可执行" c.Ready
              if c.Waiting > 0 then yield sprintf "%d 等待依赖" c.Waiting ]
        if parts.IsEmpty then None
        else Some (String.concat " · " parts)

let linkSubagents (step: PlanStep) (children: Inspector.SubagentRow list) : Inspector.SubagentRow list =
    children
    |> List.filter (fun sub ->
        let byTaskId =
            match sub.TaskId with
            | Some tid -> String.Equals(tid.Trim(), step.Id.Trim(), StringComparison.OrdinalIgnoreCase)
            | None -> false
        let byOwner =
            match step.Owner with
            | Some owner when not (String.IsNullOrWhiteSpace owner) ->
                String.Equals(owner.Trim(), sub.Id, StringComparison.OrdinalIgnoreCase)
                || owner.IndexOf(sub.Id, StringComparison.OrdinalIgnoreCase) >= 0
            | _ -> false
        byTaskId || byOwner)

let subagentSummaryLine (children: Inspector.SubagentRow list) : string =
    let total = children.Length
    let mutable completed = 0
    let mutable running = 0
    let mutable pending = 0
    let mutable failed = 0
    let mutable aborted = 0
    for sub in children do
        match sub.Status with
        | "Completed" -> completed <- completed + 1
        | "Running" -> running <- running + 1
        | "Failed" -> failed <- failed + 1
        | "Aborted" -> aborted <- aborted + 1
        | _ -> pending <- pending + 1
    let parts =
        [ yield sprintf "%d/%d 已完成" completed total
          if running > 0 then yield sprintf "%d 运行中" running
          if pending > 0 then yield sprintf "%d 排队中" pending
          if failed > 0 then yield sprintf "%d 失败" failed
          if aborted > 0 then yield sprintf "%d 已停止" aborted ]
    String.concat " · " parts

let subagentStatusText (status: string) : string =
    match status with
    | "Running" -> "运行中"
    | "Completed" -> "已完成"
    | "Failed" -> "失败"
    | "Aborted" -> "已停止"
    | _ -> "排队中"

let formatElapsed (elapsedMs: int64) : string =
    let totalSeconds = max 0L (elapsedMs / 1000L)
    if totalSeconds < 60L then
        sprintf "%d 秒" totalSeconds
    else
        let minutes = totalSeconds / 60L
        let seconds = totalSeconds % 60L
        if seconds = 0L then sprintf "%d 分" minutes
        else sprintf "%d 分 %d 秒" minutes seconds

let subagentMetricsText (sub: Inspector.SubagentRow) (elapsedMs: int64 option) : string =
    let parts =
        [ yield subagentStatusText sub.Status
          if sub.Iterations > 0 then yield sprintf "%d 步" sub.Iterations
          match elapsedMs with
          | Some ms when ms >= 1000L -> yield formatElapsed ms
          | _ -> () ]
    String.concat " · " parts

let subagentDetailLine (sub: Inspector.SubagentRow) : string option =
    match sub.Status with
    | "Running" ->
        match sub.OutputSummary with
        | Some summary when not (String.IsNullOrWhiteSpace summary) ->
            Some (sub.ProgressText + " · " + summary)
        | _ -> Some sub.ProgressText
    | "Completed" | "Failed" | "Aborted" ->
        sub.OutputSummary
        |> Option.orElse (if String.IsNullOrWhiteSpace sub.ProgressText then None else Some sub.ProgressText)
    | _ -> Some sub.ProgressText

let formatTokens (tokens: int64) : string =
    let value = max 0L tokens
    if value >= 1_000_000L then sprintf "%.1fM" (float value / 1_000_000.)
    elif value >= 1_000L then sprintf "%.1fK" (float value / 1_000.)
    else string value

let telemetrySummaryWithElapsed (thread: Thread) (contextWindowTokens: int option) (elapsedMs: int64 option) : string option =
    let latestTurn =
        thread.ActiveTurn
        |> Option.orElseWith (fun () -> thread.Turns |> List.tryLast)
    let elapsedPart =
        match thread.ActiveTurn, elapsedMs with
        | Some _, Some ms when ms >= 1000L -> Some ("耗时 " + formatElapsed ms)
        | _ -> None
    let contextLabel =
        contextWindowTokens
        |> Option.filter (fun ctx -> ctx > 0)
        |> Option.map (fun ctx -> formatTokens (int64 ctx) + " 上下文")
    match latestTurn with
    | None ->
        let parts =
            [ match contextLabel with Some c -> yield c | None -> ()
              if String.Equals(thread.Mode, "coding", StringComparison.OrdinalIgnoreCase) then
                  yield "Shift+Tab 切换工作模式" ]
        if parts.IsEmpty then None
        else Some (String.concat " · " parts)
    | Some turn ->
        let turnCount = thread.Turns.Length
        match turn.Usage with
        | None ->
            let stepCount = Inspector.traceCount thread
            let parts =
                [ yield (if stepCount > 0 then sprintf "共 %d 轮 · %d 项轨迹" turnCount stepCount else sprintf "共 %d 轮" turnCount)
                  match elapsedPart with Some e -> yield e | None -> ()
                  match contextLabel with Some c -> yield c | None -> () ]
            if parts.IsEmpty then None
            else Some (String.concat " · " parts)
        | Some usage ->
            let totalTok = usage.InputTokens + usage.OutputTokens
            let parts =
                [ yield sprintf "共 %d 轮" turnCount
                  if usage.Iterations > 0 then yield sprintf "本轮 %d 步" usage.Iterations
                  match elapsedPart with Some e -> yield e | None -> ()
                  if totalTok > 0L then
                      yield "本轮 " + formatTokens totalTok + " tok"
                  if usage.InputTokens > 0L && usage.CachedInputTokens > 0L then
                      let hitPct = min 100 (int (usage.CachedInputTokens * 100L / usage.InputTokens))
                      if hitPct > 0 then
                          yield sprintf "本轮缓存命中 %d%%" hitPct
                  match contextWindowTokens with
                  | Some ctx when ctx > 0 && usage.ContextTokens > 0L ->
                      let pct = min 100 (int (usage.ContextTokens * 100L / int64 ctx))
                      yield sprintf "当前上下文 %d%%" pct
                  | Some ctx when ctx > 0 ->
                      yield formatTokens (int64 ctx) + " 上下文"
                  | _ -> () ]
            if parts.IsEmpty then None
            else Some (String.concat " · " parts)

let telemetrySummary (thread: Thread) (contextWindowTokens: int option) : string option =
    telemetrySummaryWithElapsed thread contextWindowTokens None

let activeStepLabel (steps: PlanStep list) : string option =
    steps
    |> List.tryFind (fun step -> step.Status = PlanStepStatus.InProgress)
    |> Option.map (fun step -> step.Label)

let pulseText (activeSteps: PlanStep list) (elapsedMs: int64 option) : string =
    let prefix =
        match activeStepLabel activeSteps with
        | Some label ->
            let clipped = if label.Length > 36 then label.Substring(0, 36) + "…" else label
            "正在推进：" + clipped
        | None -> "深度执行中"
    match elapsedMs with
    | Some ms when ms >= 1000L -> sprintf "%s，用时 %s…" prefix (formatElapsed ms)
    | _ -> prefix + "…"
