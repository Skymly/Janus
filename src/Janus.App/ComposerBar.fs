module Janus.App.ComposerBar

open System
open Avalonia.Input
open Janus.Ahp
open Janus.Runtime

type Primary =
    | Send
    | Steer
    | Disabled

type WorkModeChoice =
    { Id: string
      Label: string
      Description: string }

let workModeChoices =
    [ { Id = "code"; Label = "Code"; Description = "读取、编辑文件并执行命令" }
      { Id = "plan"; Label = "Plan"; Description = "只读分析工作区并制定计划" }
      { Id = "ask"; Label = "Ask"; Description = "只读问答，不修改文件" } ]

let private defaultWorkMode = List.head workModeChoices

let skillQuery (text: string) =
    if text = "/skill" then Some ""
    elif text.StartsWith("/skill ", StringComparison.Ordinal) then
        let query = text[7..]
        if query |> Seq.exists Char.IsWhiteSpace then None else Some query
    else None

let skillSuggestions text (discovery: KnowledgeDiscovery option) =
    match skillQuery text, discovery with
    | Some query, Some catalog when catalog.RuntimeSupported ->
        catalog.Skills
        |> Seq.filter (fun skill ->
            skill.Applicable && (skill.Id.Contains(query, StringComparison.OrdinalIgnoreCase) || skill.Name.Contains(query, StringComparison.OrdinalIgnoreCase)))
        |> Seq.sortBy (fun skill -> skill.Name, skill.Id)
        |> Seq.truncate 8
        |> Seq.toList
    | _ -> []

let selectSkill id (text: string) =
    let prompt =
        if text = "/skill" then ""
        elif text.StartsWith("/skill ", StringComparison.Ordinal) then
            let rest = text[7..].TrimStart()
            let ending = rest.IndexOfAny [| ' '; '\t'; '\r'; '\n' |]
            if ending < 0 then "" else rest[(ending + 1)..].TrimStart('\r', '\n')
        else text
    "/skill " + id + "\n" + prompt

let effectiveWorkMode (session: Session) =
    match session.WorkMode with
    | None -> defaultWorkMode
    | Some id ->
        workModeChoices
        |> List.tryFind (fun choice -> String.Equals(choice.Id, id.Trim(), StringComparison.OrdinalIgnoreCase))
        |> Option.defaultValue defaultWorkMode

let private coworkChoice = { Id = "cowork"; Label = "CoWork"; Description = "处理通用任务、文档和资料" }

let composerModes = [ defaultWorkMode; workModeChoices[2]; workModeChoices[1]; coworkChoice ]

let currentComposerMode (session: Session) =
    match session.Mode.ToLowerInvariant() with
    | "coding" -> Some(effectiveWorkMode session)
    | "cowork" -> Some coworkChoice
    | _ -> None

let crossesMode current choice = (current = "cowork") <> (choice = "cowork")

let nextWorkMode (currentId: string) =
    match currentId.Trim().ToLowerInvariant() with
    | "code" -> workModeChoices[1]
    | "plan" -> workModeChoices[2]
    | "ask" -> workModeChoices[0]
    | _ -> workModeChoices[1]

type ApprovalPolicyChoice =
    { Id: string
      Label: string
      Description: string
      IsElevated: bool }

let approvalPolicyChoices =
    [ { Id = "default"; Label = "默认审批"; Description = "写文件、执行命令与调用 MCP 前逐次询问"; IsElevated = false }
      { Id = "auto"; Label = "自动审批"; Description = "纯规则自动放行安全写入与只读/构建命令，高危操作转人工"; IsElevated = false }
      { Id = "assist"; Label = "辅助审批"; Description = "由辅助模型评估工具风险，不确定或高危操作转人工"; IsElevated = false }
      { Id = "bypass"; Label = "完全访问"; Description = "工作区边界内自动放行所有写文件、命令与 MCP 调用"; IsElevated = true } ]

let private defaultApprovalPolicy = List.head approvalPolicyChoices

let effectiveApprovalPolicy (session: Session) =
    match session.ApprovalPolicy with
    | None -> defaultApprovalPolicy
    | Some id ->
        approvalPolicyChoices
        |> List.tryFind (fun choice -> String.Equals(choice.Id, id.Trim(), StringComparison.OrdinalIgnoreCase))
        |> Option.defaultValue defaultApprovalPolicy

let thinkingLevelLabel (level: string) =
    match level.Trim().ToLowerInvariant() with
    | "none" | "off" -> "Off"
    | "minimal" -> "Min"
    | "low" -> "Low"
    | "medium" -> "Med"
    | "high" -> "High"
    | "xhigh" -> "XHigh"
    | "max" -> "Max"
    | other -> other

type ModelControlState =
    { ThinkingLevels: string list
      EffectiveThinking: string option
      ContextOptions: ContextWindowOption list
      EffectiveContext: ContextWindowOption option
      FastSupported: bool
      EffectiveFast: bool
      FastHint: string option }

let emptyModelControlState =
    { ThinkingLevels = []
      EffectiveThinking = None
      ContextOptions = []
      EffectiveContext = None
      FastSupported = false
      EffectiveFast = false
      FastHint = None }

let modelControlState (session: Session) (descriptors: ModelDescriptor list) =
    let activeDescriptor =
        match session.Model with
        | Some id ->
            descriptors
            |> List.tryFind (fun d -> String.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase))
            |> Option.orElseWith (fun () ->
                Some (ModelDescriptor(id, id, "", ModelCapabilityRegistry.Resolve(null, id))))
        | None -> descriptors |> List.tryFind (fun descriptor -> descriptor.IsDefault)
    match activeDescriptor with
    | None -> emptyModelControlState
    | Some desc ->
        let caps = desc.Capabilities
        let requested =
            ModelOptions(
                Option.toObj session.ThinkingLevel,
                Option.toNullable session.ContextWindowTokens,
                Option.toNullable session.FastMode)
        let effective = ModelCapabilityRegistry.ResolveEffective(requested, caps)
        let contextOptions = Array.toList caps.ContextWindows
        let effectiveContext =
            contextOptions
            |> List.tryFind (fun o -> o.Tokens = effective.ContextWindowTokens)
            |> Option.orElse (List.tryHead contextOptions)
        { ThinkingLevels =
              if (caps.RequiresReasoningReplay && not caps.SupportsThinkingReplay) || caps.ThinkingWire = ThinkingWireKind.None then []
              else Array.toList caps.ThinkingLevels
          EffectiveThinking = Option.ofObj effective.ThinkingLevel
          ContextOptions = contextOptions
          EffectiveContext = effectiveContext
          FastSupported = caps.FastSupported
          EffectiveFast = effective.FastMode
          FastHint = Option.ofObj caps.FastHint }

type ModelChoice =
    { Id: string option
      Available: bool }

    override this.ToString() =
        match this.Id with
        | None -> "默认"
        | Some id when this.Available -> id
        | Some id -> id + "（不可用）"

let modelChoices current catalog =
    let defaultChoice = { Id = None; Available = true }
    let available = catalog |> List.map (fun id -> { Id = Some id; Available = true })
    match current with
    | None -> defaultChoice, defaultChoice :: available
    | Some id ->
        match available |> List.tryFind (fun choice -> choice.Id = current) with
        | Some choice -> choice, defaultChoice :: available
        | None ->
            let unavailable = { Id = Some id; Available = false }
            unavailable, defaultChoice :: unavailable :: available

let modelChoiceLabel (descriptors: ModelDescriptor list) (choice: ModelChoice) =
    match choice.Id, choice.Available with
    | Some id, true ->
        descriptors
        |> List.tryFind (fun descriptor -> descriptor.Id = id)
        |> Option.filter (fun descriptor -> not (String.IsNullOrWhiteSpace descriptor.DisplayName) && descriptor.DisplayName <> id)
        |> Option.map (fun descriptor -> descriptor.DisplayName + "  ·  " + descriptor.ProviderId)
        |> Option.defaultValue id
    | _ -> string choice

type PrimaryAction =
    | SendPrompt
    | SteerPrompt
    | StopActiveTurn
    | DisabledSend

let primaryAction (session: Session option) (composerText: string) : PrimaryAction =
    match session with
    | None -> DisabledSend
    | Some t when t.ActiveTurn.IsSome ->
        if String.IsNullOrWhiteSpace composerText then StopActiveTurn
        else SteerPrompt
    | Some _ ->
        if String.IsNullOrWhiteSpace composerText then DisabledSend
        else SendPrompt

let unifiedModelLabel (session: Session) (descriptors: ModelDescriptor list) (catalog: string list) : string * string =
    let current, _ = modelChoices session.Model catalog
    let defaultModel = descriptors |> List.tryFind (fun d -> d.IsDefault)
    let baseName, detail =
        match current.Id, defaultModel with
        | None, Some d ->
            let display = if String.IsNullOrWhiteSpace d.DisplayName then d.Id else d.DisplayName
            display, "默认 · " + d.Id
        | Some id, _ when current.Available ->
            let display =
                descriptors
                |> List.tryFind (fun d -> String.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase))
                |> Option.filter (fun d -> not (String.IsNullOrWhiteSpace d.DisplayName))
                |> Option.map (fun d -> d.DisplayName)
                |> Option.defaultValue id
            display, id
        | _ ->
            modelChoiceLabel descriptors current, defaultArg current.Id "默认"
    let controls = modelControlState session descriptors
    let parts =
        [ yield baseName
          match controls.ThinkingLevels, controls.EffectiveThinking with
          | _ :: _, Some level -> yield thinkingLevelLabel level
          | _ -> ()
          if controls.FastSupported && controls.EffectiveFast then
              yield "Fast" ]
    String.concat " · " parts, detail

let primary (session: Session option) =
    match session with
    | None -> Disabled
    | Some t when t.ActiveTurn.IsSome -> Steer
    | Some _ -> Send

let label primary =
    match primary with
    | Steer -> "追加"
    | _ -> "Send"

let sendEnabled primary =
    match primary with
    | Disabled -> false
    | _ -> true

let canQueue (session: Session option) composer =
    match session with
    | Some t -> t.ActiveTurn.IsSome && not (String.IsNullOrWhiteSpace composer)
    | None -> false

type ComposerKeyAction = Submit | QueueNext

let keyAction enterToSend canQueue (key: Key) (modifiers: KeyModifiers) =
    if key <> Key.Enter then None
    elif enterToSend then
        if modifiers = KeyModifiers.None then Some Submit
        elif modifiers = KeyModifiers.Control then
            if canQueue then Some QueueNext else Some Submit
        else None
    else
        if modifiers = KeyModifiers.Control then Some Submit
        elif modifiers = (KeyModifiers.Control ||| KeyModifiers.Shift) && canQueue then Some QueueNext
        else None

let canStop (session: Session option) =
    match session with
    | Some t -> t.ActiveTurn.IsSome
    | None -> false

let queued (session: Session option) =
    match session with
    | Some t -> t.QueuedText
    | None -> []

let remember (prompt: string) (history: string list) =
    let cleaned = prompt.Replace("\r", "").Trim()
    if cleaned = "" then history
    else cleaned :: List.truncate 9 history

let restore (composer: string) (history: string list) =
    if String.IsNullOrWhiteSpace composer then List.tryHead history
    else None

let placeholder (session: Session option) =
    if canStop session then
        "追加到当前轮次，或按 Ctrl+Enter 排队…"
    else
        match session with
        | Some t when String.Equals(t.Mode, "coding", StringComparison.OrdinalIgnoreCase) ->
            match (effectiveWorkMode t).Id with
            | "ask" -> "Ask a question about the workspace (read-only)…"
            | "plan" -> "Describe the task to inspect and plan before editing…"
            | _ -> "Ask Janus to edit, debug, or inspect the workspace…"
        | _ -> "Ask Janus to edit, debug, or inspect the workspace…"

let canImplementPlan (session: Session option) =
    match session with
    | Some t when String.Equals(t.Mode, "coding", StringComparison.OrdinalIgnoreCase) && t.ActiveTurn.IsNone ->
        if (effectiveWorkMode t).Id <> "plan" then
            false
        else
            t.Turns
            |> List.rev
            |> List.tryFind (fun turn -> turn.Status = Completed)
            |> Option.exists (fun turn ->
                turn.Items
                |> List.exists (function
                    | Plan _ -> true
                    | _ -> false))
    | _ -> false

let queueShortcut enterToSend = if enterToSend then "Ctrl+Enter" else "Ctrl+Shift+Enter"

let steerHint enterToSend = "追加到当前轮次 / " + queueShortcut enterToSend + " 排队"

let inputHint enterToSend (session: Session option) =
    let send = if enterToSend then "Enter 发送" else "Ctrl+Enter 发送"
    match session with
    | None -> "创建对话后即可输入任务"
    | Some t when t.ActiveTurn.IsSome ->
        "追加到当前轮次，" + queueShortcut enterToSend + " 排队下一条…"
    | Some t ->
        let prompt =
            match t.Mode, (effectiveWorkMode t).Id with
            | "coding", "plan" -> "描述需要制定计划的任务"
            | "coding", "ask" -> "询问有关工作区的问题"
            | "coding", _ -> "描述要实现、检查或修复的内容"
            | _ -> "描述你想完成的任务"
        prompt + " · / 命令 · @ 文件和对话 · $ Skill · " + send
