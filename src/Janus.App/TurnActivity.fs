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

let private duration (ms: int64) =
    if ms < 1000L then sprintf "%d ms" ms else sprintf "%.1f s" (float ms / 1000.)

let private stepInfo sinceUpdate json =
    [ match metric "Step" json with Some step -> yield sprintf "第 %d 步" step | None -> ()
      match metric "ElapsedMs" json with
      | Some ms when ms > 0L -> yield duration (ms + sinceUpdate)
      | _ -> ()
      match metric "Output" json, metric "Frames" json, metric "Updates" json with
      | Some tokens, _, _ -> yield sprintf "输出 %d tok" tokens
      | _, Some n, _ when n > 0L -> yield sprintf "%d 帧" n
      | _, _, Some n when n > 0L -> yield sprintf "%d 次更新" n
      | _ -> () ]
    |> String.concat " · "

let private running now streaming json =
    // The existing UI clock may advance during a silent connection. Do not
    // change the observed timestamp or record synthetic activity in the Turn.
    let elapsed =
        match metric "LastActivityUtcMs" json with
        | Some last when last > 0L && now > last -> now - last
        | _ -> 0L
    let label =
        if not streaming then "等待模型响应"
        elif elapsed >= 5000L then "等待模型继续输出"
        else "正在接收模型输出"
    let quiet =
        if elapsed >= 5000L then
            let seconds = elapsed / 1000L
            if streaming then sprintf "距上次更新 %d 秒" seconds else sprintf "已等待 %d 秒" seconds
        else ""
    [label;stepInfo elapsed json;quiet] |> List.filter (String.IsNullOrEmpty >> not) |> String.concat " · "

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
    else
        let latest = all |> List.last |> snd
        let times = all |> List.choose (fun (_,json) -> metric "ElapsedMs" json |> Option.map (fun ms -> ms,json))
        [ yield sprintf "已完成 %d 步 · 流式尝试 %d 次 · HTTP 发送 %s · 有用量 %d 步%s" complete.Length all.Length count known.Length activity
          if (metric "ElapsedMs" latest).IsSome then
              yield "最近请求：" + stepInfo 0L latest
          if times.Length > 1 then
              let _,slowest = List.maxBy fst times
              yield "耗时最长的已记录请求：" + stepInfo 0L slowest ]
        |> String.concat Environment.NewLine

let usageCoverage (turn: Turn) =
    let completed = attempts turn |> List.filter (fun (s,_) -> s = "Completed" || s = "Recovered")
    let reported name =
        (not completed.IsEmpty || (attempts turn).IsEmpty) &&
        (completed |> List.forall (snd >> metric name >> Option.isSome))
    reported "Input", reported "Output", reported "Cached"

let currentAt now (turn: Turn) =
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
            | ModelAttempt(_,"Streaming",data,CommandStatus.Running,_) -> Some (running now true data)
            | ModelAttempt(_,"Retry",_,CommandStatus.Running,_) -> Some "等待重试"
            | ModelAttempt(_,_,data,CommandStatus.Running,_) -> Some (running now false data)
            | ToolCall(_,_,_,_,CommandStatus.Running,_) -> Some "正在调用工具"
            | _ -> None)
        |> Option.defaultValue "执行中"

let current turn = currentAt 0L turn

let planClock (turn: Turn) =
    // Older clients stored a separate clock under each tool invocation.
    turn.Items |> List.rev |> List.tryPick (function
        | ToolCall(_, "janus.plan", ("Updated" | "Stale" as phase), data, CommandStatus.Completed, _) ->
            match Int64.TryParse data with
            | true, n when n >= 0L && n <= 253402300799999L ->
                let label = "更新于 " + DateTimeOffset.FromUnixTimeMilliseconds(n).ToLocalTime().ToString("HH:mm:ss")
                Some (if phase = "Stale" then label + " · 较久未更新" else label)
            | _ -> None
        | _ -> None)
    |> Option.defaultValue "更新时间未知"

/// The tool status describes execution. Use the actual verdict for both UI projections.
let displayStatus (surface: ItemSurface) =
    match surface.Role, surface.Status, surface.Title with
    | ToolUse, "Unknown", name when name.StartsWith("janus.tools/", StringComparison.Ordinal) && surface.Id.StartsWith("op:",StringComparison.Ordinal) -> "Unverified"
    | ToolUse, _, "janus.checks/InspectionSkipped" -> "Unverified"
    | ToolUse, _, "janus.checks/Evidence" -> "ReviewNeeded"
    | ToolUse, "Failed", "janus.checks/ReviewNeeded" -> "ReviewNeeded"
    | ToolUse, "Failed", "janus.checks/Verification" ->
        try
            use document = JsonDocument.Parse surface.Kind
            let root = document.RootElement
            if root.ValueKind = JsonValueKind.Object then
                match root.TryGetProperty("Failed") with
                | true, cases when cases.ValueKind = JsonValueKind.Array && cases.GetArrayLength() > 0 -> "Failed"
                | _ -> "Unverified"
            else "Unverified"
        with :? JsonException -> "Unverified"
    | _ -> surface.Status

/// ReviewNeeded summarizes earlier checks; model attempts have their own counters.
let issues (surface: ItemSurface) =
    match surface.Role, displayStatus surface, surface.Title with
    | ToolUse, "Unverified", _ -> 0,1
    | ToolUse, "Failed", title when title.StartsWith("janus.stream/", StringComparison.Ordinal) -> 0,0
    | (CommandLine | ToolUse), "Failed", _ -> 1,0
    | _ -> 0,0

/// One operation may have a tool, a process and a verdict. Keep old, unlinked
/// Items independent even if their text and timestamps are identical.
let countIssues (surfaces: seq<ItemSurface>) =
    let counts = Collections.Generic.Dictionary<string,int*int>()
    let mutable legacy = false
    for surface in surfaces do
        let failed, unverified = issues surface
        if failed + unverified > 0 then
            let id = surface.Id
            let key =
                if id.Length > 36 && id.StartsWith("op:", StringComparison.Ordinal) && id[35] = ':'
                   && (Guid.TryParseExact(id.Substring(3,32),"N") |> fst)
                   && (match id.Substring(36) with "tool" | "cmd" | "check" | "inspection" | "conflict" -> true | _ -> false)
                then id.Substring(0,35)
                else
                    legacy <- true
                    id
            let f,u = counts.TryGetValue key |> function true,pair -> pair | _ -> 0,0
            counts[key] <- max f failed, max u unverified
    let failed = counts.Values |> Seq.sumBy fst
    let unknown = counts.Values |> Seq.sumBy (fun (f,u) -> if f > 0 then 0 else u)
    failed, unknown, legacy

let countingNote = "含旧记录：无法关联的命令与工具逐条计数"

let evidence (surfaces: seq<ItemSurface>) =
    surfaces |> Seq.tryPick (fun s ->
        if s.Role = ToolUse && s.Title = "janus.checks/Evidence"
           && s.Id.EndsWith(":evidence",StringComparison.Ordinal) && s.Status = "Completed" then
            s.Detail.Split('\n',2) |> Array.tryHead
        else None)
