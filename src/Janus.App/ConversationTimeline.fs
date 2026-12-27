module Janus.App.ConversationTimeline

open System
open System.Text.Json
open Janus.Ahp

type ActivityBeat =
    { Id: string
      Blocks: ItemView.Block list
      Running: bool
      Summary: string
      FileStats: DiffView.DiffStats }

type Segment =
    | NarrativeAnchor of ItemView.Block
    | ActivityBeat of ActivityBeat

let isSilentRole (block: ItemView.Block) =
    if block.Pending then
        false
    else
        match block.Surface.Role with
        | Thought
        | CommandLine
        | FileEdit
        | ToolUse
        | Compact
        | ApprovalView -> true
        | UserText
        | AgentText
        | PlanView -> false

let isRunningBlock (block: ItemView.Block) =
    block.Surface.Status = "Running" || block.Surface.Status = "InProgress"

let private clipText (maxLen: int) (text: string) =
    let single =
        (if String.IsNullOrEmpty text then "" else text)
            .Replace("\r", "")
            .Split('\n')
        |> Array.tryHead
        |> Option.defaultValue ""
        |> fun s -> s.Trim()
    if single.Length <= maxLen then single
    else single.Substring(0, maxLen) + "…"

let private tryJsonStringProperty (json: string) (names: string list) : string option =
    if String.IsNullOrWhiteSpace json then
        None
    else
        try
            use doc = JsonDocument.Parse json
            if doc.RootElement.ValueKind <> JsonValueKind.Object then
                None
            else
                names
                |> List.tryPick (fun name ->
                    let mutable prop = Unchecked.defaultof<JsonElement>
                    if doc.RootElement.TryGetProperty(name, &prop) && prop.ValueKind = JsonValueKind.String then
                        match Option.ofObj (prop.GetString()) with
                        | Some v when not (String.IsNullOrWhiteSpace v) -> Some (v.Trim())
                        | _ -> None
                    else
                        None)
        with _ ->
            None

let private splitToolTitle (title: string) =
    let idx = title.IndexOf('/')
    if idx > 0 && idx < title.Length - 1 then
        title.Substring(0, idx).Trim(), title.Substring(idx + 1).Trim()
    else
        "", title.Trim()

let private describeToolBlock (surface: ItemSurface) (running: bool) =
    let server, name = splitToolTitle surface.Title
    let lowerName = name.ToLowerInvariant()
    if server = "janus.stream" || server = "janus.checks" then clipText 64 surface.Detail
    elif server = "janus.plan" then surface.Detail
    elif server = "janus.temp" then "本轮临时材料 · " + clipText 32 surface.Kind
    elif String.Equals(server, "customizations", StringComparison.OrdinalIgnoreCase) then
        if lowerName.Contains("skill") then
            let target = tryJsonStringProperty surface.Kind [ "id"; "skill"; "name" ]
            match running, target with
            | true, Some id -> "正在加载 Skill · " + clipText 32 id
            | true, None -> "正在加载 Skill…"
            | false, Some id -> "已加载 Skill · " + clipText 32 id
            | false, None -> "已加载 Skill"
        elif lowerName.Contains("memory") then
            if lowerName.Contains("write") || lowerName.Contains("save") || lowerName.Contains("update") then
                if running then "正在写入 Memory…" else "已写入 Memory"
            elif lowerName.Contains("search") || lowerName.Contains("query") then
                if running then "正在检索 Memory…" else "已检索 Memory"
            else
                if running then "正在读取 Memory…" else "已读取 Memory"
        elif lowerName.Contains("hook") then
            let target = tryJsonStringProperty surface.Kind [ "name"; "hook"; "id" ]
            match running, target with
            | true, Some h -> "正在执行 Hook · " + clipText 32 h
            | true, None -> "正在执行 Hook…"
            | false, Some h -> "已执行 Hook · " + clipText 32 h
            | false, None -> "已执行 Hook"
        elif lowerName.Contains("rule") then
            if running then "正在加载路径 Rules…" else "已加载路径 Rules"
        else
            let label = if String.IsNullOrWhiteSpace name then surface.Title else name
            if running then "正在调用 Customizations · " + clipText 32 label
            else "已调用 Customizations · " + clipText 32 label
    elif String.Equals(server, "subagent", StringComparison.OrdinalIgnoreCase)
         || lowerName.Contains("subagent")
         || lowerName.Contains("delegate") then
        if lowerName = "spawnsubagents" then
            if running then "正在并发派发子代理…" else "已并发派发子代理"
        elif lowerName = "waitsubagents" then
            if running then "正在等待子代理汇总…" else "已汇总子代理结果"
        elif lowerName = "listsubagents" then
            if running then "正在查看子代理状态…" else "已查看子代理状态"
        elif lowerName = "cancelsubagent" then
            if running then "正在停止子代理…" else "已停止子代理"
        else
            let role = tryJsonStringProperty surface.Kind [ "role"; "title"; "taskId" ]
            match running, role with
            | true, Some r -> "正在委派子任务 · " + clipText 32 r
            | true, None -> "正在执行子任务…"
            | false, Some r -> "已委派子任务 · " + clipText 32 r
            | false, None -> "已委派子任务"
    else
        let label = clipText 40 surface.Title
        if running then "正在调用工具 · " + label
        else "已调用工具 · " + label

let private combineFileStats workspace (blocks: ItemView.Block list) : DiffView.DiffStats =
    let latestByPath = System.Collections.Generic.Dictionary<string, ItemView.Block>(StringComparer.Ordinal)
    for block in blocks do
        if block.Surface.Role = FileEdit && block.Surface.Status = "Applied" then
            let key =
                if String.IsNullOrWhiteSpace block.Surface.Path then block.Surface.Id
                else WorkspaceFile.key workspace block.Surface.Path
            latestByPath[key] <- block
    latestByPath.Values
    |> Seq.fold
        (fun (acc: DiffView.DiffStats) block ->
            let s = DiffView.stats block.Surface.Detail
            { Added = acc.Added + s.Added
              Removed = acc.Removed + s.Removed
              Partial = acc.Partial || s.Partial })
        { Added = 0; Removed = 0; Partial = false }

let private summarize workspace (blocks: ItemView.Block list) : string =
    match blocks with
    | [] -> ""
    | [ single ] ->
        let s = single.Surface
        let running = isRunningBlock single
        match s.Role with
        | Thought ->
            if running then "正在思考…" else "已完成分析"
        | CommandLine ->
            let cmd = clipText 44 s.Title
            if running then
                if cmd = "" then "正在运行命令…" else "正在运行命令 · " + cmd
            else
                if cmd = "" then "已运行命令" else "运行了命令 · " + cmd
        | FileEdit ->
            let path =
                if String.IsNullOrWhiteSpace s.Path then clipText 44 s.Title
                else clipText 44 s.Path
            match s.Status with
            | "Applied" -> "修改了 " + path
            | "Declined" -> "已拒绝修改 " + path
            | "Proposed" -> "提议修改 " + path
            | _ -> "修改未应用 " + path
        | ToolUse ->
            describeToolBlock s running
        | Compact ->
            "已压缩上下文"
        | ApprovalView ->
            let statusLabel = ItemView.statusText s.Status
            let detail = clipText 40 s.Title
            if detail = "" then statusLabel else sprintf "%s · %s" statusLabel detail
        | _ ->
            clipText 44 s.Title
    | many ->
        let count = many.Length
        let runningBlock = many |> List.tryFindBack isRunningBlock
        match runningBlock with
        | Some active ->
            let verb =
                match active.Surface.Role with
                | CommandLine -> "正在运行命令"
                | FileEdit -> "正在修改文件"
                | ToolUse -> describeToolBlock active.Surface true
                | Thought -> "正在思考"
                | _ -> "正在执行"
            sprintf "%s（%d 项轨迹）" verb count
        | None ->
            let mutable thoughts = 0
            let mutable commands = 0
            let mutable files = 0
            let mutable unapplied = 0
            let mutable tools = 0
            let mutable compacts = 0
            let mutable approvals = 0
            let distinctFiles = System.Collections.Generic.List<string>()
            let seenFileKeys = System.Collections.Generic.HashSet<string>(StringComparer.Ordinal)
            for b in many do
                match b.Surface.Role with
                | Thought -> thoughts <- thoughts + 1
                | CommandLine -> commands <- commands + 1
                | FileEdit when b.Surface.Status <> "Applied" -> unapplied <- unapplied + 1
                | FileEdit ->
                    files <- files + 1
                    let rawPath =
                        if String.IsNullOrWhiteSpace b.Surface.Path then b.Surface.Title
                        else b.Surface.Path
                    let key = WorkspaceFile.key workspace rawPath
                    if seenFileKeys.Add key then
                        distinctFiles.Add (rawPath.Trim())
                | ToolUse -> tools <- tools + 1
                | Compact -> compacts <- compacts + 1
                | ApprovalView -> approvals <- approvals + 1
                | _ -> ()
            if unapplied = count then sprintf "%d 项文件修改未应用" count
            elif files = count then
                if distinctFiles.Count = 1 then
                    sprintf "修改了 %s（%d 次）" (clipText 44 distinctFiles[0]) count
                else
                    sprintf "已修改 %d 个文件" (max 1 distinctFiles.Count)
            elif commands = count then
                sprintf "已运行 %d 条命令" commands
            elif tools = count then
                sprintf "已调用 %d 次工具" tools
            elif thoughts = count then
                "已完成分析"
            elif compacts = count then
                "已压缩上下文"
            elif approvals = count then
                sprintf "已处理 %d 项审批" approvals
            else
                let parts =
                    [ if thoughts > 0 then yield "完成分析"
                      if tools > 0 then yield "调用工具"
                      if files > 0 then yield "修改文件"
                      if unapplied > 0 then yield sprintf "另有 %d 项未应用" unapplied
                      if commands > 0 then yield "运行命令"
                      if approvals > 0 then yield "处理审批"
                      if compacts > 0 then yield "压缩上下文" ]
                let joined =
                    match parts with
                    | [] -> "完成处理"
                    | [ a ] -> a
                    | [ a; b ] -> a + "并" + b
                    | list -> String.concat "、" list
                sprintf "已%s（%d 项轨迹）" joined count

let private withIssues label (failed,unverified,legacy) =
    [ yield label
      if failed > 0 then yield sprintf "%d 项失败" failed
      if unverified > 0 then yield sprintf "%d 项未核实" unverified
      if legacy then yield TurnActivity.countingNote ]
    |> String.concat " · "

let private countIssues (blocks: seq<ItemView.Block>) =
    blocks |> Seq.map _.Surface |> TurnActivity.countIssues

let beatHeadline (beat: ActivityBeat) =
    let summary = beat.Blocks |> Seq.map _.Surface |> TurnActivity.evidence |> Option.defaultValue beat.Summary
    withIssues summary (countIssues beat.Blocks)

type Phase =
    { Title: string
      Failed: int
      Unverified: int
      Legacy: bool
      Blocks: ItemView.Block list }
    member this.Label = withIssues this.Title (this.Failed,this.Unverified,this.Legacy)

let phaseHeadline (groups: Phase list) =
    let blocks = groups |> Seq.collect _.Blocks
    let summary = blocks |> Seq.map _.Surface |> TurnActivity.evidence |> Option.defaultValue (List.last groups).Title
    let label = withIssues summary (countIssues blocks)
    sprintf "%s · %d 个阶段 · %d 项轨迹" label groups.Length (groups |> List.sumBy _.Blocks.Length)

/// Split only on observable activity. Helper files remain in the phase where they were used.
let phases (blocks: ItemView.Block list) =
    let groups = ResizeArray<Phase>()
    let pending = ResizeArray<ItemView.Block>()
    let written = System.Collections.Generic.HashSet<string>()
    let mutable label = "分析与准备"
    let mutable writing = false
    let flush () =
        if pending.Count > 0 then
            let failed, unverified, legacy = countIssues pending
            let completed name =
                pending |> Seq.exists (fun b ->
                    b.Surface.Role = ToolUse && b.Surface.Title = "janus.tools/" + name && b.Surface.Status = "Completed")
            let summary =
                [ if label <> "写入后检查与操作" ||
                     not (completed "RenderSvg" || completed "ValidateSvg" || completed "BrowserScreenshot") then yield label
                  if completed "RenderSvg" then yield "渲染成功"
                  if completed "ValidateSvg" then yield "SVG 结构检查通过"
                  if completed "BrowserScreenshot" then yield "已截取页面" ]
                |> String.concat " · "
            groups.Add { Title = summary; Failed = failed; Unverified = unverified; Legacy = legacy; Blocks = List.ofSeq pending }
            pending.Clear()
    for block in blocks do
        let s = block.Surface
        if s.Role = FileEdit && s.Status = "Applied" && not (IO.Path.GetFileName(s.Path.Replace('\\','/')).StartsWith "." ) then
            flush ()
            label <- (if written.Add s.Path then "写入 " else "调整 ") + clipText 48 s.Path
            writing <- true
        elif writing && (s.Role = CommandLine || s.Role = ToolUse) then
            flush ()
            label <- "写入后检查与操作"
            writing <- false
        pending.Add block
    flush ()
    List.ofSeq groups

let liveBeatLabel (beat: ActivityBeat) (elapsedMs: int64 option) : string =
    let baseText =
        match beat.Blocks |> List.tryFindBack isRunningBlock with
        | Some b ->
            match b.Surface.Role with
            | CommandLine -> "正在执行命令"
            | FileEdit -> "正在修改文件"
            | ToolUse ->
                let server, _ = splitToolTitle b.Surface.Title
                if server = "janus.stream" then describeToolBlock b.Surface true
                elif String.Equals(server, "subagent", StringComparison.OrdinalIgnoreCase) then "正在运行子任务"
                else "正在调用工具"
            | Thought -> "正在思考"
            | _ -> "正在执行"
        | None -> "正在执行"
    match elapsedMs with
    | Some ms when ms >= 1000L ->
        let totalSeconds = max 0L (ms / 1000L)
        let dur =
            if totalSeconds < 60L then sprintf "%d 秒" totalSeconds
            else
                let m = totalSeconds / 60L
                let s = totalSeconds % 60L
                if s = 0L then sprintf "%d 分" m else sprintf "%d 分 %d 秒" m s
        sprintf "%s，已耗时 %s…" baseText dur
    | _ -> baseText + "…"

let beatSummary blocks = summarize "" blocks

let segmentIn workspace (turnId: string) (blocks: ItemView.Block list) : Segment list =
    let flush (beatIndex: int) (acc: ItemView.Block list) (segments: Segment list) =
        match acc with
        | [] -> beatIndex, segments
        | revBlocks ->
            let ordered : ItemView.Block list = List.rev revBlocks
            let firstId = ordered.Head.Surface.Id
            let beat =
                { Id = sprintf "%s:beat:%d:%s" turnId beatIndex firstId
                  Blocks = ordered
                  Running = ordered |> List.exists isRunningBlock
                  Summary = summarize workspace ordered
                  FileStats = combineFileStats workspace ordered }
            beatIndex + 1, (ActivityBeat beat) :: segments

    let rec loop beatIndex currentBeat accSegments (remaining: ItemView.Block list) =
        match remaining with
        | [] ->
            let _, finalSegments = flush beatIndex currentBeat accSegments
            List.rev finalSegments
        | block :: rest when block.Pending ->
            // Pending approvals are anchored above the composer, outside the chronological scroll flow.
            loop beatIndex currentBeat accSegments rest
        | block :: rest when isSilentRole block ->
            loop beatIndex (block :: currentBeat) accSegments rest
        | block :: rest ->
            let nextIndex, flushed = flush beatIndex currentBeat accSegments
            loop nextIndex [] ((NarrativeAnchor block) :: flushed) rest

    loop 0 [] [] blocks

let segment turnId blocks = segmentIn "" turnId blocks
