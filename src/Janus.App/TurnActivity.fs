module Janus.App.TurnActivity

open System
open System.Text.Json
open Janus.Ahp

let private metric property (json: string) =
    try
        use document = JsonDocument.Parse json
        let root = document.RootElement
        if root.ValueKind <> JsonValueKind.Object then None
        else
            match root.TryGetProperty(property: string) with
            | true, value when value.ValueKind = JsonValueKind.Number ->
                match value.TryGetInt64() with
                | true, n when n >= 0L -> Some n
                | _ -> None
            | _ -> None
    with :? JsonException -> None

let attempts (turn: Turn) =
    turn.Items |> List.choose (function
        | ModelAttempt(_, phase, data, _, _) -> Some (phase, data)
        | _ -> None)

let attemptDetail (turn: Turn) =
    let all = attempts turn
    let complete = all |> List.filter (fun (state,_) -> state = "Completed" || state = "Recovered")
    let http = all |> List.choose (snd >> metric "HttpAttempts")
    let known = complete |> List.filter (fun (_,json) -> (metric "Input" json).IsSome && (metric "Output" json).IsSome)
    let count = if all.IsEmpty || http.Length <> all.Length then "未知" else string (List.sum http)
    let activity =
        all |> List.tryLast |> Option.bind (snd >> metric "LastActivityUtcMs")
        |> Option.filter (fun n -> n <= 253402300799999L)
        |> Option.map (fun n -> " · 最近活动 " + DateTimeOffset.FromUnixTimeMilliseconds(n).ToLocalTime().ToString("HH:mm:ss"))
        |> Option.defaultValue ""
    if all.IsEmpty then "流式尝试、HTTP 次数与逐步用量未知"
    else sprintf "已完成 %d 步 · 流式尝试 %d 次 · HTTP 发送 %s · 有用量 %d 步%s" complete.Length all.Length count known.Length activity

let usageCoverage (turn: Turn) =
    let completed = attempts turn |> List.filter (fun (s,_) -> s = "Completed" || s = "Recovered")
    let reported name =
        (not completed.IsEmpty || (attempts turn).IsEmpty) &&
        (completed |> List.forall (snd >> metric name >> Option.isSome))
    reported "Input", reported "Output", reported "Cached"

let current (turn: Turn) =
    if turn.Status <> InProgress then
        match turn.Status with
        | Completed -> "已结束"
        | Failed -> "执行失败"
        | _ -> "已停止"
    elif turn.Items |> List.exists (function Approval(_,_,_,_,ApprovalStatus.Pending) -> true | _ -> false) then "等待审批"
    else
        turn.Items |> List.rev |> List.tryPick (function
            | CommandExecution(_,command,CommandStatus.Running,_) ->
                Some (if command.StartsWith("[后台] ",StringComparison.Ordinal) then "后台服务运行中" else "正在执行命令")
            | ModelAttempt(_,"Streaming",_,CommandStatus.Running,_) -> Some "正在接收模型输出"
            | ModelAttempt(_,"Retry",_,CommandStatus.Running,_) -> Some "等待重试"
            | ModelAttempt(_,_,_,CommandStatus.Running,_) -> Some "等待模型响应"
            | ToolCall(_,_,_,_,CommandStatus.Running,_) -> Some "正在调用工具"
            | _ -> None)
        |> Option.defaultValue "执行中"

let planClock (turn: Turn) =
    turn.Items |> List.tryPick (function
        | ToolCall(_, "janus.plan", phase, data, _, _) ->
            let label =
                match Int64.TryParse data with
                | true, n when n >= 0L && n <= 253402300799999L ->
                    "更新于 " + DateTimeOffset.FromUnixTimeMilliseconds(n).ToLocalTime().ToString("HH:mm:ss")
                | _ -> "更新时间未知"
            Some (if phase = "Stale" then label + " · 较久未更新" else label)
        | _ -> None)
    |> Option.defaultValue "更新时间未知"
