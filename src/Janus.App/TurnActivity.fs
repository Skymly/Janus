module Janus.App.TurnActivity

open System
open System.Text.Json
open Janus.Ahp

let private metadata (json:string) =
    try JsonElement.Parse json
    with :? JsonException -> JsonElement()

let private field (name:string) (root:JsonElement) =
    if root.ValueKind <> JsonValueKind.Object then JsonElement()
    else snd (root.TryGetProperty name)

let private metric property root =
    let value = field property root
    if value.ValueKind <> JsonValueKind.Number then None
    else
        match value.TryGetInt64() with
        | true, n when n >= 0L -> Some n
        | _ -> None

let attempts (turn: Turn) =
    turn.Items |> List.choose (function
        | ModelAttempt(_, phase, data, _, _) -> Some (phase, data)
        | _ -> None)

let cacheRate (input:int64) (cached:int64) =
    if input <= 0L || cached < 0L || cached > input then None
    else
        let percent = Math.Round(100M * decimal cached / decimal input, 1, MidpointRounding.AwayFromZero)
        Some (percent.ToString("F1", Globalization.CultureInfo.InvariantCulture) + "%")

let private cacheLines json =
    let number (n:int64) = n.ToString("N0", Globalization.CultureInfo.InvariantCulture)
    [ match metric "Input" json, metric "Cached" json with
      | Some input, Some cached ->
          match cacheRate input cached with
          | Some rate -> yield sprintf "请求缓存命中 %s / %s 输入 tok（%s）" (number cached) (number input) rate
          | None -> ()
      | _ -> ()
      let prefix = field "Prefix" json
      match metric "SharedMessages" prefix, metric "PreviousMessages" prefix with
      | Some shared, Some previous when shared <= previous ->
          let kind = field "Change" prefix
          let change =
              match (if kind.ValueKind = JsonValueKind.String then kind.GetString() else null) with
              | "append" -> "仅追加"
              | "same" -> "消息相同"
              | "shorter" -> "消息减少"
              | "tool_result" -> "工具结果变化"
              | "instructions" -> "指令变化"
              | "tools" -> "工具定义变化"
              | _ -> "消息变化"
          let position =
              match metric "FirstChangedMessage" prefix with
              | Some n when n > 0L && n <= previous -> sprintf " · 首次变化在第 %d 条" n
              | _ -> ""
          yield sprintf "与上次请求共享前缀 %d / %d 条消息 · %s%s" shared previous change position
      | _ -> () ]

let cacheDetail data = metadata data |> cacheLines |> String.concat Environment.NewLine

let private duration (ms: int64) =
    if ms < 1000L then sprintf "%d ms" ms else sprintf "%.1f s" (float ms / 1000.)

let private layer name root =
    let data = field name root
    metric "Count" data |> Option.map (fun n -> n,data)

let private layers json =
    [ for name,label in ["Body","响应体 B"; "Sse","SSE"; "Sdk","SDK"; "Consumed","Runtime"; "Text","正文更新"; "ArgumentDeltas","工具参数增量"] do
          match layer name json with
          | None -> yield label + " 未知"
          | Some (n,fields) ->
              let time key = metric key fields |> Option.map duration |> Option.defaultValue "—"
              yield sprintf "%s %d（首次 %s，最近 %s，最大间隔 %s）" label n (time "FirstMs") (time "LastMs") (time "MaxGapMs")
      for name,label in ["SentMs","发送";"ArgumentsMs","参数完整";"ExecutableMs","整批可执行";"DispatchMs","调度";
                         "ApprovalStartMs","首次审批";"ApprovalEndMs","末次审批结束";"ToolEndMs","工具结束";
                         "PublishedMs","回复已发布";"TextTailMs","正文后静默";"FinishMs","收尾"] do
          match metric name json with
          | Some n when n >= 0L -> yield label + " " + duration n
          | _ -> ()
      yield "客户端显示时间未知，静默原因未归因" ]
    |> String.concat Environment.NewLine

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

let private running now streaming data =
    let json = metadata data
    // The existing UI clock may advance during a silent connection. Do not
    // change the observed timestamp or record synthetic activity in the Turn.
    let elapsed =
        match metric "SnapshotUtcMs" json |> Option.orElseWith (fun () -> metric "LastActivityUtcMs" json) with
        | Some last when last > 0L && now > last -> now - last
        | _ -> 0L
    let total = (metric "ElapsedMs" json |> Option.defaultValue 0L) + elapsed
    let text = layer "Text" json
    let count key = layer key json |> Option.map fst
    let last key = layer key json |> Option.bind (snd >> metric "LastMs")
    let receivingArgs = (last "ArgumentDeltas").IsSome && last "ArgumentDeltas" >= last "Text"
    let detailed = (count "ArgumentDeltas").IsSome || (last "Sse").IsSome
    let quietMs =
        match text with
        | _ when receivingArgs -> total - (last "ArgumentDeltas" |> Option.defaultValue total)
        | Some (0L,_) -> total
        | Some (_,data) -> total - (metric "LastMs" data |> Option.defaultValue total)
        | None -> elapsed
    let label =
        match text with
        | _ when receivingArgs -> if quietMs < 5000L then "正在接收工具参数" else "等待模型继续生成工具参数"
        | Some (0L,_) when detailed ->
            match last "Body", count "Body", last "Sse" with
            | _, Some 0L, _ -> "等待模型响应"
            | Some at, _, _ when total - at >= 30000L -> "等待模型输出，暂未收到新数据"
            | Some at, _, Some frame when at > frame && total - frame >= 5000L -> "连接有数据，等待模型输出"
            | _ -> "等待模型输出"
        | Some (0L,_) ->
            match count "Body", count "Sse", count "Sdk" with
            | Some 0L, _, _ -> "尚未读到响应体"
            | Some n, Some 0L, _ -> sprintf "已读 %d B，等待完整数据帧" n
            | _, Some n, Some 0L -> sprintf "收到 %d 帧，等待 SDK 更新" n
            | _, _, Some 0L -> "等待模型响应"
            | _, _, None when count "Consumed" = Some 0L -> "等待模型响应"
            | _ -> "收到更新，等待正文"
        | _ when not streaming -> "等待模型响应"
        | _ when quietMs >= 5000L -> "等待模型继续输出"
        | Some _ when (field "TextBuffered" json).ValueKind = JsonValueKind.True -> "已收到正文，等待核验"
        | _ -> "正在接收模型输出"
    let quiet =
        if quietMs >= 5000L then
            let seconds = quietMs / 1000L
            match text with
            | _ when receivingArgs -> sprintf "距上次参数 %d 秒" seconds
            | Some (0L,_) when detailed -> sprintf "已等待 %d 秒" seconds
            | Some (0L,_) -> sprintf "等待正文 %d 秒" seconds
            | Some _ -> sprintf "距上次正文 %d 秒" seconds
            | None when streaming -> sprintf "距上次更新 %d 秒" seconds
            | None -> sprintf "已等待 %d 秒" seconds
        else ""
    [label;stepInfo elapsed json;quiet] |> List.filter (String.IsNullOrEmpty >> not) |> String.concat " · "

let attemptDetail (turn: Turn) =
    let all = attempts turn |> List.map (fun (state,data) -> state,metadata data)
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
        let outputs = complete |> List.choose (fun (_,json) -> metric "Output" json |> Option.map (fun n -> n,json))
        [ yield sprintf "已完成 %d 步 · 流式尝试 %d 次 · HTTP 发送 %s · 有用量 %d 步%s" complete.Length all.Length count known.Length activity
          if (metric "ElapsedMs" latest).IsSome then
              yield "最近请求：" + stepInfo 0L latest
              yield! cacheLines latest
              yield layers latest
          if times.Length > 1 then
              let _,slowest = List.maxBy fst times
              yield "耗时最长的已记录请求：" + stepInfo 0L slowest
          if outputs.Length > 1 then
              let _,largest = List.maxBy fst outputs
              yield "输出最多的已记录请求：" + stepInfo 0L largest ]
        |> String.concat Environment.NewLine

let usageCoverage = TurnDiagnostics.usageCoverage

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
    | ToolUse, _, "janus.checks/ReviewNeeded" -> "ReviewNeeded"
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
