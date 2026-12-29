module Janus.Ahp.Codec

open Janus.Ahp
open System
open System.Text.Json
open System.Text.Json.Serialization

[<CLIMutable>]
type PlanStepDto =
    { Id: string
      Label: string
      Status: string
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      BlockedBy: string array | null
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      Owner: string | null
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      Note: string | null }

[<CLIMutable>]
type TurnUsageDto =
    { InputTokens: int64
      OutputTokens: int64
      CachedInputTokens: int64
      ContextTokens: int64
      ElapsedMs: int64
      Iterations: int
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      Metrics: TurnMetrics | null }

[<CLIMutable>]
type SubagentRefDto =
    { ParentThreadId: string
      ParentTurnId: string
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      TaskId: string | null
      Role: string }

type ActionDto =
    { Type: string
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      Intent: string | null
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      JanusBuild: JanusBuild | null
      ThreadId: string
      Title: string
      Workspace: string
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      WorkMode: string | null
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      ApprovalPolicy: string | null
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      Model: string | null
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      ThinkingLevel: string | null
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      ContextWindowTokens: Nullable<int>
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      FastMode: Nullable<bool>
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      Pinned: Nullable<bool>
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      Archived: Nullable<bool>
      TurnId: string
      Text: string | null
      InputId: string
      InputKind: string
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      MediaId: string | null
      ApprovalId: string
      Accepted: bool
      Decision: string
      ItemKind: string
      ItemId: string
      ItemText: string
      Command: string
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      DefinitionId: string | null
      Status: string
      Output: string
      Path: string
      Patch: string
      Kind: string
      SourceThreadId: string
      Count: int
      Mode: string
      Steps: string
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      StepsJson: string | null
      CompactedThroughTurnId: string
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      Usage: TurnUsageDto | null
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      Parent: SubagentRefDto | null
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      TimestampUtc: Nullable<int64> }

let emptyDto : ActionDto =
    { Type = ""
      ThreadId = ""
      Title = ""
      Workspace = ""
      WorkMode = null
      ApprovalPolicy = null
      Model = null
      ThinkingLevel = null
      ContextWindowTokens = Nullable()
      FastMode = Nullable()
      Pinned = Nullable()
      Archived = Nullable()
      TurnId = ""
      Text = ""
      InputId = ""
      InputKind = ""
      MediaId = null
      ApprovalId = ""
      Accepted = false
      Decision = ""
      ItemKind = ""
      ItemId = ""
      ItemText = ""
      Command = ""
      DefinitionId = null
      Status = ""
      Output = ""
      Path = ""
      Patch = ""
      Kind = ""
      SourceThreadId = ""
      Count = 0
      Mode = ""
      Steps = ""
      StepsJson = null
      Intent = null
      JanusBuild = null
      CompactedThroughTurnId = ""
      Usage = null
      Parent = null
      TimestampUtc = Nullable() }


[<CLIMutable>]
type ItemDto =
    { Kind: string
      Id: string
      Text: string
      Command: string
      Status: string
      Output: string
      Path: string
      Patch: string
      ApprovalId: string
      ApprovalKind: string
      Server: string
      Steps: string
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      StepsJson: string | null
      CompactedThroughTurnId: string }

let emptyItemDto =
    { Kind = ""
      Id = ""
      Text = ""
      Command = ""
      Status = ""
      Output = ""
      Path = ""
      Patch = ""
      ApprovalId = ""
      ApprovalKind = ""
      Server = ""
      Steps = ""
      StepsJson = null
      CompactedThroughTurnId = "" }

let private stepJsonOptions =
    JsonSerializerOptions(PropertyNamingPolicy = JsonNamingPolicy.CamelCase)

let private encodeSteps (steps: PlanStep list) =
    steps
    |> List.map (fun step -> sprintf "%s\t%s\t%s" step.Id step.Label (string step.Status))
    |> String.concat "\n"

let private encodeStepsJson (steps: PlanStep list) : string | null =
    if steps.IsEmpty || not (List.exists PlanStep.hasMetadata steps) then
        null
    else
        let dtos =
            steps
            |> List.map PlanStep.normalize
            |> List.map (fun step ->
                { Id = step.Id
                  Label = step.Label
                  Status = string step.Status
                  BlockedBy = if step.BlockedBy.IsEmpty then null else List.toArray step.BlockedBy
                  Owner = Option.toObj step.Owner
                  Note = Option.toObj step.Note })
            |> List.toArray
        JsonSerializer.Serialize(dtos, stepJsonOptions)

let private parseStepStatus value =
    match value with
    | "InProgress" -> PlanStepStatus.InProgress
    | "Completed" -> PlanStepStatus.Completed
    | "Blocked" -> PlanStepStatus.Blocked
    | "Failed" -> PlanStepStatus.Failed
    | _ -> PlanStepStatus.Pending

let private decodeStepsLegacy text =
    if System.String.IsNullOrWhiteSpace text then
        []
    else
        text.Split([| '\n' |], System.StringSplitOptions.RemoveEmptyEntries)
        |> Array.choose (fun line ->
            let parts = line.Split('\t')
            if parts.Length < 2 then
                None
            else
                let status =
                    if parts.Length > 2 then parseStepStatus parts[2] else PlanStepStatus.Pending
                Some (PlanStep.create parts[0] parts[1] status))
        |> Array.toList

let private decodeSteps (stepsText: string) (stepsJson: string | null) =
    match stepsJson with
    | null -> decodeStepsLegacy stepsText
    | json when System.String.IsNullOrWhiteSpace json -> decodeStepsLegacy stepsText
    | json ->
        try
            match JsonSerializer.Deserialize<PlanStepDto array>(json, stepJsonOptions) with
            | null -> decodeStepsLegacy stepsText
            | dtos ->
                dtos
                |> Array.choose (fun dto ->
                    if isNull (box dto) || String.IsNullOrWhiteSpace dto.Id || String.IsNullOrWhiteSpace dto.Label then
                        None
                    else
                        let blockedBy =
                            match dto.BlockedBy with
                            | null -> []
                            | arr ->
                                arr
                                |> Array.filter (fun id -> not (String.IsNullOrWhiteSpace id))
                                |> Array.toList
                        let owner =
                            match dto.Owner with
                            | null -> None
                            | v when String.IsNullOrWhiteSpace v -> None
                            | v -> Some (v.Trim())
                        let note =
                            match dto.Note with
                            | null -> None
                            | v when String.IsNullOrWhiteSpace v -> None
                            | v -> Some (v.Trim())
                        let step: PlanStep =
                            { Id = dto.Id
                              Label = dto.Label
                              Status = parseStepStatus dto.Status
                              BlockedBy = blockedBy
                              Owner = owner
                              Note = note }
                        // Structured status wins, including an explicit Pending. Old TSV used
                        // Pending as the fallback for an unparsed Markdown checkbox.
                        Some (PlanStep.normalizeWithStatus (not (String.IsNullOrWhiteSpace dto.Status)) step))
                |> Array.toList
        with _ ->
            decodeStepsLegacy stepsText

let private itemToParts item =
    match item with
    | UserMessage(id, text) -> "UserMessage", id, text, "", "", "", "", "", ""
    | AgentMessage(id, text) -> "AgentMessage", id, text, "", "", "", "", "", ""
    | Reasoning(id, text) -> "Reasoning", id, text, "", "", "", "", "", ""
    | CommandExecution(id, command, status, output) ->
        "CommandExecution", id, "", command, string status, output, "", "", ""
    | FileChange(id, path, patch, status) -> "FileChange", id, "", "", string status, "", path, patch, ""
    | Approval(id, approvalId, kind, summary, status) ->
        "Approval", id, summary, "", ApprovalStatus.wireName status, "", "", "", approvalId + "|" + kind
    | ModelAttempt(id, phase, metadata, status, summary) ->
        "ToolCall", id, metadata, phase, string status, summary, "", "", "janus.stream"
    | ToolCall(id, server, name, arguments, status, output) ->
        "ToolCall", id, arguments, name, string status, output, "", "", server
    | Compaction(id, summary, compactedThroughTurnId) ->
        "Compaction", id, summary, "", "", "", "", "", compactedThroughTurnId
    | Plan(id, title, _) ->
        "Plan", id, title, "", "", "", "", "", ""

let private decisionParts decision =
    match decision with
    | Accept -> true, "Accept"
    | Decline -> false, "Decline"
    | AcceptForTurn -> true, "AcceptForTurn"
    | AcceptForSession -> true, "AcceptForSession"

let private parseDecision accepted decision =
    match decision with
    | "AcceptForTurn" -> AcceptForTurn
    | "AcceptForSession" -> AcceptForSession
    | "Decline" -> Decline
    | "Accept" -> Accept
    | _ -> if accepted then Accept else Decline


let itemToDto item =
    match item with
    | UserMessage(id, text) -> { emptyItemDto with Kind = "UserMessage"; Id = id; Text = text }
    | AgentMessage(id, text) -> { emptyItemDto with Kind = "AgentMessage"; Id = id; Text = text }
    | Reasoning(id, text) -> { emptyItemDto with Kind = "Reasoning"; Id = id; Text = text }
    | CommandExecution(id, command, status, output) ->
        { emptyItemDto with Kind = "CommandExecution"; Id = id; Command = command; Status = string status; Output = output }
    | FileChange(id, path, patch, status) ->
        { emptyItemDto with Kind = "FileChange"; Id = id; Path = path; Patch = patch; Status = string status }
    | Approval(id, approvalId, kind, summary, status) ->
        { emptyItemDto with
            Kind = "Approval"
            Id = id
            Text = summary
            Status = ApprovalStatus.wireName status
            ApprovalId = approvalId
            ApprovalKind = kind }
    | ModelAttempt(id, phase, metadata, status, summary) ->
        { emptyItemDto with Kind = "ToolCall"; Id = id; Command = phase; Text = metadata
                            Status = string status; Output = summary; Server = "janus.stream" }
    | ToolCall(id, server, name, arguments, status, output) ->
        { emptyItemDto with
            Kind = "ToolCall"
            Id = id
            Text = arguments
            Command = name
            Status = string status
            Output = output
            Server = server }
    | Compaction(id, summary, through) ->
        { emptyItemDto with Kind = "Compaction"; Id = id; Text = summary; CompactedThroughTurnId = through }
    | Plan(id, title, steps) ->
        { emptyItemDto with Kind = "Plan"; Id = id; Text = title; Steps = encodeSteps steps; StepsJson = encodeStepsJson steps }

let private parseCommandStatus value =
    match value with
    | "Completed" -> CommandStatus.Completed
    | "Failed" -> CommandStatus.Failed
    | "Declined" -> CommandStatus.Declined
    | "Aborted" -> CommandStatus.Aborted
    | "Running" -> CommandStatus.Running
    | _ -> CommandStatus.Unknown

let private parseFileStatus value =
    match value with
    | "Applied" -> FileChangeStatus.Applied
    | "Declined" -> FileChangeStatus.Declined
    | _ -> FileChangeStatus.Proposed

let private parseApprovalStatus value =
    match value with
    | "Accepted" -> ApprovalStatus.Accepted
    | "Declined" -> ApprovalStatus.Declined
    | "AcceptedForSession" -> ApprovalStatus.AcceptedForSession
    | "AutoApproved" -> ApprovalStatus.AutoApproved
    | "AcceptedForTurn" -> ApprovalStatus.AcceptedForTurn
    | "TurnGrant" -> ApprovalStatus.TurnGrant
    | "ThreadGrant" -> ApprovalStatus.SessionGrant
    | "ModeGrant" -> ApprovalStatus.ModeGrant
    | "FullAccess" -> ApprovalStatus.FullAccess
    | "AssistApproved" -> ApprovalStatus.AssistApproved
    | _ -> ApprovalStatus.Pending

let itemFromDto (dto: ItemDto) =
    let through =
        if not (System.String.IsNullOrWhiteSpace dto.CompactedThroughTurnId) then dto.CompactedThroughTurnId
        elif not (System.String.IsNullOrWhiteSpace dto.ApprovalKind) then dto.ApprovalKind
        else ""
    let server =
        if not (System.String.IsNullOrWhiteSpace dto.Server) then dto.Server
        elif not (System.String.IsNullOrWhiteSpace dto.ApprovalKind) then dto.ApprovalKind
        else ""
    match dto.Kind with
    | "UserMessage" -> UserMessage(dto.Id, dto.Text)
    | "AgentMessage" -> AgentMessage(dto.Id, dto.Text)
    | "Reasoning" -> Reasoning(dto.Id, dto.Text)
    | "CommandExecution" -> CommandExecution(dto.Id, dto.Command, parseCommandStatus dto.Status, dto.Output)
    | "FileChange" -> FileChange(dto.Id, dto.Path, dto.Patch, parseFileStatus dto.Status)
    | "Approval" ->
        let approvalId = if System.String.IsNullOrWhiteSpace dto.ApprovalId then dto.Id else dto.ApprovalId
        let kind = if System.String.IsNullOrWhiteSpace dto.ApprovalKind then "write" else dto.ApprovalKind
        Approval(dto.Id, approvalId, kind, dto.Text, parseApprovalStatus dto.Status)
    | "ToolCall" when server = "janus.stream" && dto.Id.Contains(":stream:") ->
        ModelAttempt(dto.Id, dto.Command, dto.Text, parseCommandStatus dto.Status, dto.Output)
    | "ToolCall" -> ToolCall(dto.Id, server, dto.Command, dto.Text, parseCommandStatus dto.Status, dto.Output)
    | "Compaction" -> Compaction(dto.Id, dto.Text, through)
    | "Plan" -> Plan(dto.Id, dto.Text, decodeSteps dto.Steps dto.StepsJson)
    | other -> failwithf "Unknown item kind %s" other

let actionDtoFromItem (dto: ActionDto) : ItemDto =
    let through =
        if not (System.String.IsNullOrWhiteSpace dto.CompactedThroughTurnId) then dto.CompactedThroughTurnId
        elif dto.ItemKind = "Compaction" then dto.Kind
        else ""
    let approvalId, approvalKind, server =
        match dto.ItemKind with
        | "Approval" ->
            let parts = dto.Kind.Split('|')
            let id = if parts.Length > 0 && parts[0] <> "" then parts[0] else dto.ItemId
            let kind = if parts.Length > 1 then parts[1] else "write"
            id, kind, ""
        | "ToolCall" -> "", "", dto.Kind
        | _ -> dto.ApprovalId, "", ""
    { emptyItemDto with
        Kind = dto.ItemKind
        Id = dto.ItemId
        Text = dto.ItemText
        Command = dto.Command
        Status = dto.Status
        Output = dto.Output
        Path = dto.Path
        Patch = dto.Patch
        ApprovalId = approvalId
        ApprovalKind = approvalKind
        Server = server
        Steps = dto.Steps
        StepsJson = dto.StepsJson
        CompactedThroughTurnId = through }

let toDto action =
    match action with
    | SessionCreated(sessionId, title, workspace, mode) ->
        { emptyDto with Type = "ThreadCreated"; ThreadId = sessionId; Title = title; Workspace = workspace; Mode = mode }
    | SubagentSessionCreated(sessionId, title, workspace, mode, parent) ->
        { emptyDto with
            Type = "SubagentThreadCreated"
            ThreadId = sessionId
            Title = title
            Workspace = workspace
            Mode = mode
            Parent =
                { ParentThreadId = parent.ParentSessionId
                  ParentTurnId = parent.ParentTurnId
                  TaskId = Option.toObj parent.TaskId
                  Role = parent.Role } }
    | TurnStartedFromInput(sessionId, turnId, userText, intent, build, inputId) ->
        { emptyDto with Type = "TurnStarted"; ThreadId = sessionId; TurnId = turnId; Text = userText
                        Intent = intent; JanusBuild = Option.toObj build; InputId = inputId }
    | TurnStartedWithIntent(sessionId, turnId, userText, intent, build) ->
        { emptyDto with Type = "TurnStarted"; ThreadId = sessionId; TurnId = turnId; Text = userText
                        Intent = intent; JanusBuild = Option.toObj build }
    | TurnStarted(sessionId, turnId, userText) ->
        { emptyDto with Type = "TurnStarted"; ThreadId = sessionId; TurnId = turnId; Text = userText }
    | ItemUpserted(sessionId, turnId, item) ->
        let itemDto = itemToDto item
        let extraKind =
            match item with
            | ModelAttempt _ -> "janus.stream"
            | ToolCall(_, server, _, _, _, _) -> server
            | Approval(_, approvalId, kind, _, _) -> approvalId + "|" + kind
            | _ -> ""
        { emptyDto with
            Type = "ItemUpserted"
            ThreadId = sessionId
            TurnId = turnId
            ItemKind = itemDto.Kind
            ItemId = itemDto.Id
            ItemText = itemDto.Text
            Command = itemDto.Command
            Status = itemDto.Status
            Output = itemDto.Output
            Path = itemDto.Path
            Patch = itemDto.Patch
            Kind = extraKind
            Steps = itemDto.Steps
            StepsJson = itemDto.StepsJson
            CompactedThroughTurnId = itemDto.CompactedThroughTurnId }
    | ApprovalResolved(sessionId, turnId, approvalId, decision) ->
        let accepted, name = decisionParts decision
        { emptyDto with
            Type = "ApprovalResolved"
            ThreadId = sessionId
            TurnId = turnId
            ApprovalId = approvalId
            Accepted = accepted
            Decision = name }
    | ApprovalDiscarded(sessionId, turnId, approvalId) ->
        { emptyDto with Type = "ApprovalDiscarded"; ThreadId = sessionId; TurnId = turnId; ApprovalId = approvalId }
    | TurnCompleted(sessionId, turnId) ->
        { emptyDto with Type = "TurnCompleted"; ThreadId = sessionId; TurnId = turnId }
    | TurnFailed(sessionId, turnId, error) ->
        { emptyDto with Type = "TurnFailed"; ThreadId = sessionId; TurnId = turnId; Text = error }
    | TurnAborted(sessionId, turnId, error) ->
        { emptyDto with Type = "TurnAborted"; ThreadId = sessionId; TurnId = turnId; Text = error }
    | TurnUsageUpdated(sessionId, turnId, usage) ->
        { emptyDto with
            Type = "TurnUsageUpdated"
            ThreadId = sessionId
            TurnId = turnId
            Usage =
                { InputTokens = usage.InputTokens
                  OutputTokens = usage.OutputTokens
                  CachedInputTokens = usage.CachedInputTokens
                  ContextTokens = usage.ContextTokens
                  ElapsedMs = usage.ElapsedMs
                  Iterations = usage.Iterations
                  Metrics = Option.toObj usage.Metrics } }
    | SessionForked(sessionId, sourceSessionId, sourceTurnId) ->
        { emptyDto with
            Type = "ThreadForked"
            ThreadId = sessionId
            SourceThreadId = sourceSessionId
            TurnId = sourceTurnId }
    | SessionRolledBack(sessionId, count) ->
        { emptyDto with Type = "ThreadRolledBack"; ThreadId = sessionId; Count = count }
    | SessionPromptQueued(sessionId, text) ->
        { emptyDto with Type = "ThreadPromptQueued"; ThreadId = sessionId; Text = text }
    | SessionPromptCleared(sessionId) ->
        { emptyDto with Type = "ThreadPromptCleared"; ThreadId = sessionId }
    | SessionPromptConsumed(sessionId) ->
        { emptyDto with Type = "ThreadPromptConsumed"; ThreadId = sessionId }
    | SessionInputSubmitted(sessionId, inputId, kind, text, mediaId) ->
        { emptyDto with
            Type = "ThreadInputSubmitted"
            ThreadId = sessionId
            InputId = inputId
            InputKind = string kind
            Text = text
            MediaId = Option.toObj mediaId }
    | SessionInputDelivered(sessionId, inputId) ->
        { emptyDto with Type = "ThreadInputDelivered"; ThreadId = sessionId; InputId = inputId }
    | SessionInputCancelled(sessionId, inputId) ->
        { emptyDto with Type = "ThreadInputCancelled"; ThreadId = sessionId; InputId = inputId }
    | SessionTitleSet(sessionId, title) ->
        { emptyDto with Type = "ThreadTitleSet"; ThreadId = sessionId; Title = title }
    | SessionModeSwitched(source, id, title, workspace, mode, workMode) ->
        { emptyDto with Type = "ThreadModeSwitched"; SourceThreadId = source; ThreadId = id
                        Title = title; Workspace = workspace; Mode = mode; WorkMode = Option.toObj workMode }
    | SessionWorkModeSet(sessionId, workMode) ->
        { emptyDto with Type = "ThreadWorkModeSet"; ThreadId = sessionId; WorkMode = Option.toObj workMode }
    | SessionApprovalPolicySet(sessionId, approvalPolicy) ->
        { emptyDto with Type = "ThreadApprovalPolicySet"; ThreadId = sessionId; ApprovalPolicy = Option.toObj approvalPolicy }
    | SessionModelSet(sessionId, modelId) ->
        { emptyDto with Type = "ThreadModelSet"; ThreadId = sessionId; Model = Option.toObj modelId }
    | SessionModelOptionsSet(sessionId, thinkingLevel, contextWindowTokens, fastMode) ->
        { emptyDto with
            Type = "ThreadModelOptionsSet"
            ThreadId = sessionId
            ThinkingLevel = Option.toObj thinkingLevel
            ContextWindowTokens = Option.toNullable contextWindowTokens
            FastMode = Option.toNullable fastMode }
    | SessionPinnedSet(sessionId, pinned) ->
        { emptyDto with Type = "ThreadPinnedSet"; ThreadId = sessionId; Pinned = Nullable pinned }
    | SessionArchivedSet(sessionId, archived) ->
        { emptyDto with Type = "ThreadArchivedSet"; ThreadId = sessionId; Archived = Nullable archived }
    | SessionWorkspaceSet(sessionId, workspace) ->
        { emptyDto with Type = "ThreadWorkspaceSet"; ThreadId = sessionId; Workspace = workspace }
    | SessionDeleted sessionId ->
        { emptyDto with Type = "ThreadDeleted"; ThreadId = sessionId }
    | SessionMcpAttached(sessionId, name, command, arguments) ->
        { emptyDto with
            Type = "ThreadMcpRegistered"
            ThreadId = sessionId
            Title = name
            DefinitionId = SessionMcp.definitionId name command arguments }
    | SessionMcpRegistered(sessionId, name, definitionId) ->
        { emptyDto with Type = "ThreadMcpRegistered"; ThreadId = sessionId; Title = name; DefinitionId = definitionId }
    | SessionMcpTrustChanged(sessionId, name, definitionId, trust) ->
        { emptyDto with
            Type = "ThreadMcpTrustChanged"
            ThreadId = sessionId
            Title = name
            DefinitionId = definitionId
            Status = match trust with McpTrust.Trusted -> "trusted" | McpTrust.Missing -> "missing" | _ -> "pending" }
    | CustomizationsChanged -> { emptyDto with Type = "CustomizationsChanged" }
    | SessionMcpCleared sessionId ->
        { emptyDto with Type = "ThreadMcpCleared"; ThreadId = sessionId }
    | SessionMcpDetached(sessionId, name) ->
        { emptyDto with Type = "ThreadMcpDetached"; ThreadId = sessionId; Title = name }
    | SessionGrantRevoked(sessionId, kind) ->
        { emptyDto with Type = "ThreadGrantRevoked"; ThreadId = sessionId; Kind = kind }

let toDtoAt (timestampUtc: Nullable<int64>) (action: Janus.Ahp.Action) : ActionDto =
    { toDto action with TimestampUtc = timestampUtc }

let private textOrEmpty (value: string | null) =
    match value with
    | null -> ""
    | text -> text

let ofDto dto =
    match dto.Type with
    | "ThreadCreated" ->
        let mode = if System.String.IsNullOrWhiteSpace dto.Mode then "coding" else dto.Mode
        SessionCreated(dto.ThreadId, dto.Title, dto.Workspace, mode)
    | "SubagentThreadCreated" ->
        let mode = if System.String.IsNullOrWhiteSpace dto.Mode then "coding" else dto.Mode
        let parent: SubagentRef =
            match dto.Parent with
            | null -> { ParentSessionId = ""; ParentTurnId = ""; TaskId = None; Role = "worker" }
            | p ->
                { ParentSessionId = textOrEmpty p.ParentThreadId
                  ParentTurnId = textOrEmpty p.ParentTurnId
                  TaskId = Option.ofObj p.TaskId
                  Role = if String.IsNullOrWhiteSpace p.Role then "worker" else p.Role }
        SubagentSessionCreated(dto.ThreadId, dto.Title, dto.Workspace, mode, parent)
    | "TurnStarted" when not (String.IsNullOrWhiteSpace dto.InputId) ->
        TurnStartedFromInput(dto.ThreadId, dto.TurnId, textOrEmpty dto.Text, textOrEmpty dto.Intent, Option.ofObj dto.JanusBuild, dto.InputId)
    | "TurnStarted" ->
        match dto.Intent, dto.JanusBuild with
        | (null | ""), null -> TurnStarted(dto.ThreadId, dto.TurnId, textOrEmpty dto.Text)
        | intent, build -> TurnStartedWithIntent(dto.ThreadId, dto.TurnId, textOrEmpty dto.Text, textOrEmpty intent, Option.ofObj build)
    | "ItemUpserted" -> ItemUpserted(dto.ThreadId, dto.TurnId, itemFromDto (actionDtoFromItem dto))
    | "ApprovalResolved" ->
        ApprovalResolved(dto.ThreadId, dto.TurnId, dto.ApprovalId, parseDecision dto.Accepted dto.Decision)
    | "ApprovalDiscarded" -> ApprovalDiscarded(dto.ThreadId, dto.TurnId, dto.ApprovalId)
    | "TurnCompleted" -> TurnCompleted(dto.ThreadId, dto.TurnId)
    | "TurnFailed" -> TurnFailed(dto.ThreadId, dto.TurnId, textOrEmpty dto.Text)
    | "TurnAborted" -> TurnAborted(dto.ThreadId, dto.TurnId, textOrEmpty dto.Text)
    | "TurnUsageUpdated" ->
        let usage: TurnUsage =
            match dto.Usage with
            | null ->
                { InputTokens = 0L
                  OutputTokens = 0L
                  CachedInputTokens = 0L
                  ContextTokens = 0L
                  ElapsedMs = 0L
                  Iterations = 0
                  Metrics = None }
            | u ->
                { InputTokens = u.InputTokens
                  OutputTokens = u.OutputTokens
                  CachedInputTokens = u.CachedInputTokens
                  ContextTokens = u.ContextTokens
                  ElapsedMs = u.ElapsedMs
                  Iterations = u.Iterations
                  Metrics = Option.ofObj u.Metrics }
        TurnUsageUpdated(dto.ThreadId, dto.TurnId, usage)
    | "ThreadForked" -> SessionForked(dto.ThreadId, dto.SourceThreadId, dto.TurnId)
    | "ThreadRolledBack" -> SessionRolledBack(dto.ThreadId, dto.Count)
    | "ThreadPromptQueued" -> SessionPromptQueued(dto.ThreadId, textOrEmpty dto.Text)
    | "ThreadPromptCleared" -> SessionPromptCleared(dto.ThreadId)
    | "ThreadPromptConsumed" -> SessionPromptConsumed(dto.ThreadId)
    | "ThreadInputSubmitted" ->
        let kind = if dto.InputKind = "Steer" then SessionInputKind.Steer else SessionInputKind.Queue
        SessionInputSubmitted(dto.ThreadId, textOrEmpty dto.InputId, kind, textOrEmpty dto.Text, Option.ofObj dto.MediaId)
    | "ThreadInputDelivered" -> SessionInputDelivered(dto.ThreadId, textOrEmpty dto.InputId)
    | "ThreadInputCancelled" -> SessionInputCancelled(dto.ThreadId, textOrEmpty dto.InputId)
    | "ThreadTitleSet" -> SessionTitleSet(dto.ThreadId, dto.Title)
    | "ThreadModeSwitched" ->
        SessionModeSwitched(dto.SourceThreadId, dto.ThreadId, dto.Title, dto.Workspace, dto.Mode, Option.ofObj dto.WorkMode)
    | "ThreadWorkModeSet" -> SessionWorkModeSet(dto.ThreadId, Option.ofObj dto.WorkMode)
    | "ThreadApprovalPolicySet" -> SessionApprovalPolicySet(dto.ThreadId, Option.ofObj dto.ApprovalPolicy)
    | "ThreadModelSet" -> SessionModelSet(dto.ThreadId, Option.ofObj dto.Model)
    | "ThreadModelOptionsSet" ->
        SessionModelOptionsSet(
            dto.ThreadId,
            Option.ofObj dto.ThinkingLevel,
            Option.ofNullable dto.ContextWindowTokens,
            Option.ofNullable dto.FastMode)
    | "ThreadPinnedSet" -> SessionPinnedSet(dto.ThreadId, dto.Pinned.Value)
    | "ThreadArchivedSet" -> SessionArchivedSet(dto.ThreadId, dto.Archived.Value)
    | "ThreadWorkspaceSet" -> SessionWorkspaceSet(dto.ThreadId, dto.Workspace)
    | "ThreadDeleted" -> SessionDeleted dto.ThreadId
    | "ThreadMcpAttached" -> SessionMcpAttached(dto.ThreadId, dto.Title, dto.Command, textOrEmpty dto.Text)
    | "ThreadMcpRegistered" -> SessionMcpRegistered(dto.ThreadId, dto.Title, textOrEmpty dto.DefinitionId)
    | "ThreadMcpTrustChanged" ->
        let trust = match dto.Status with "trusted" -> McpTrust.Trusted | "missing" -> McpTrust.Missing | _ -> McpTrust.Pending
        SessionMcpTrustChanged(dto.ThreadId, dto.Title, textOrEmpty dto.DefinitionId, trust)
    | "CustomizationsChanged" -> CustomizationsChanged
    | "ThreadMcpCleared" -> SessionMcpCleared dto.ThreadId
    | "ThreadMcpDetached" -> SessionMcpDetached(dto.ThreadId, dto.Title)
    | "ThreadGrantRevoked" -> SessionGrantRevoked(dto.ThreadId, dto.Kind)
    | other -> failwithf "Unknown action type %s" other

let tryApproval item =
    match item with
    | Approval(_, approvalId, kind, _, status) -> Some(struct (approvalId, kind, status))
    | _ -> None

[<CLIMutable>]
type TurnDto =
    { Id: string
      Status: string
      Error: string | null
      Items: ItemDto[]
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      Usage: TurnUsageDto | null
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      Intent: string | null
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      JanusBuild: JanusBuild | null
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      FirstPlan: ItemDto | null
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      PreviousWorkspace: string | null }

[<CLIMutable>]
type ThreadMcpBindingDto =
    { Name: string
      DefinitionId: string | null
      Trust: string | null
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      Command: string | null
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      Args: string | null }

[<CLIMutable>]
type ThreadInputDto =
    { Id: string
      Kind: string
      Text: string
      Status: string
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      MediaId: string | null }

[<CLIMutable>]
type ThreadDto =
    { Id: string
      Title: string
      Workspace: string
      Mode: string
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      WorkMode: string | null
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      ApprovalPolicy: string | null
      Model: string | null
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      ThinkingLevel: string | null
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      ContextWindowTokens: Nullable<int>
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      FastMode: Nullable<bool>
      Pinned: bool
      Archived: bool
      ForkedFrom: string | null
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      Parent: SubagentRefDto | null
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      CreatedAtUtc: Nullable<int64>
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      UpdatedAtUtc: Nullable<int64>
      QueuedText: string
      QueuedTexts: string[]
      McpName: string
      McpCommand: string
      McpArgs: string
      McpBindings: ThreadMcpBindingDto[]
      ForgottenKinds: string[]
      Inputs: ThreadInputDto[]
      [<JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)>]
      UsageOutsidePage: PagedUsage | null
      Turns: TurnDto[] }

[<CLIMutable>]
type ChangesetFileDto =
    { Path: string
      Patch: string
      Status: string }

[<CLIMutable>]
type ChangesetDto =
    { Id: string
      ThreadId: string
      TurnId: string
      Files: ChangesetFileDto[] }

[<CLIMutable>]
type SessionDto =
    { Id: string
      FocusedThreadId: string | null
      Threads: ThreadDto[]
      Changesets: ChangesetDto[] }

let emptySessionDto =
    { Id = "default"
      FocusedThreadId = ""
      Threads = [||]
      Changesets = [||] }

let private arr xs =
    if isNull (box xs) then [||] else xs

let private parseTurnStatus status =
    match status with
    | "Completed" -> TurnStatus.Completed
    | "Failed" -> TurnStatus.Failed
    | "Aborted" -> TurnStatus.Aborted
    | _ -> TurnStatus.InProgress

let private turnToDto (turn: Turn) : TurnDto =
    { Id = turn.Id
      Status = string turn.Status
      Error = Option.toObj turn.Error
      PreviousWorkspace = turn.PreviousWorkspaceOrNull
      Intent = turn.Origin |> Option.map _.Intent |> Option.toObj
      JanusBuild = Option.toObj turn.JanusBuild
      FirstPlan =
        match turn.Origin with
        | Some origin when not origin.FirstPlan.IsEmpty -> itemToDto (Plan("", "", origin.FirstPlan))
        | _ -> null
      Items = turn.Items |> List.map itemToDto |> List.toArray
      Usage =
        match turn.Usage with
        | None -> null
        | Some u ->
            { InputTokens = u.InputTokens
              OutputTokens = u.OutputTokens
              CachedInputTokens = u.CachedInputTokens
              ContextTokens = u.ContextTokens
              ElapsedMs = u.ElapsedMs
              Iterations = u.Iterations
              Metrics = Option.toObj u.Metrics } }

let private turnFromDto (dto: TurnDto) : Turn =
    { Id = dto.Id
      Status = parseTurnStatus dto.Status
      Origin =
        match dto.Intent, dto.FirstPlan, dto.PreviousWorkspace, dto.JanusBuild with
        | null, null, null, null -> None
        | intent, plan, workspace, build ->
            let steps = match plan with null -> [] | p -> decodeSteps p.Steps p.StepsJson
            Some { Intent = textOrEmpty intent; Build = Option.ofObj build
                   PreviousWorkspace = Option.ofObj workspace; FirstPlan = steps }
      Items = arr dto.Items |> Array.map itemFromDto |> Array.toList
      Error =
        match dto.Error with
        | null | "" -> None
        | error -> Some error
      Usage =
        match dto.Usage with
        | null -> None
        | u ->
            let parsed: TurnUsage =
                { InputTokens = u.InputTokens
                  OutputTokens = u.OutputTokens
                  CachedInputTokens = u.CachedInputTokens
                  ContextTokens = u.ContextTokens
                  ElapsedMs = u.ElapsedMs
                  Iterations = u.Iterations
                  Metrics = Option.ofObj u.Metrics }
            Some parsed }

let private sessionToDto (session: Session) : ThreadDto =
    { Id = session.Id
      Title = session.Title
      Workspace = session.Workspace
      Mode = session.Mode
      WorkMode = session.WorkModeOrNull
      ApprovalPolicy = session.ApprovalPolicyOrNull
      Model = session.ModelOrNull
      ThinkingLevel = session.ThinkingLevelOrNull
      ContextWindowTokens = session.ContextWindowTokensOrNull
      FastMode = session.FastModeOrNull
      Pinned = session.Pinned
      Archived = session.Archived
      ForkedFrom = Option.toObj session.ForkedFrom
      Parent =
        match session.Parent with
        | None -> null
        | Some parent ->
            { ParentThreadId = parent.ParentSessionId
              ParentTurnId = parent.ParentTurnId
              TaskId = Option.toObj parent.TaskId
              Role = parent.Role }
      CreatedAtUtc = session.CreatedAtUtcOrNull
      UpdatedAtUtc = session.UpdatedAtUtcOrNull
      QueuedText = match SessionQueue.head session.QueuedText with null -> "" | text -> text
      QueuedTexts = SessionQueue.encode session.QueuedText
      McpName = ""
      McpCommand = ""
      McpArgs = ""
      McpBindings =
        SessionMcp.encode session.McpBindings
        |> Array.map (fun binding ->
            { Name = binding.Name
              DefinitionId = binding.DefinitionId
              Trust = match binding.Trust with McpTrust.Trusted -> "trusted" | McpTrust.Missing -> "missing" | _ -> "pending"
              Command = null
              Args = null })
      ForgottenKinds = session.ForgottenKinds |> List.toArray
      UsageOutsidePage = null
      Inputs =
        session.Inputs
        |> List.map (fun input ->
            ({ Id = input.Id
               Kind = string input.Kind
               Text = input.Text
               Status = string input.Status
               MediaId = Option.toObj input.MediaId } : ThreadInputDto))
        |> List.toArray
      Turns = session.Turns |> List.map turnToDto |> List.toArray }

let private sessionFromDto (dto: ThreadDto) : Session =
    let legacyQueue = SessionQueue.decode (arr dto.QueuedTexts) dto.QueuedText
    let inputs : SessionInput array =
        // Older snapshots may omit Inputs or encode an empty array.
        match arr dto.Inputs with
        | [||] ->
            legacyQueue
            |> List.mapi (fun index text ->
                ({ Id = dto.Id + ":legacy-queue:" + string index
                   Kind = SessionInputKind.Queue
                   Text = text
                   Status = SessionInputStatus.Pending
                   MediaId = None } : SessionInput))
            |> List.toArray
        | rows ->
            rows
            |> Array.choose (fun row ->
                if isNull (box row) || String.IsNullOrWhiteSpace row.Id then
                    None
                else
                    let kind = if row.Kind = "Steer" then SessionInputKind.Steer else SessionInputKind.Queue
                    let status =
                        match row.Status with
                        | "Delivered" -> SessionInputStatus.Delivered
                        | "Cancelled" -> SessionInputStatus.Cancelled
                        | _ -> SessionInputStatus.Pending
                    Some
                        ({ Id = row.Id
                           Kind = kind
                           Text = textOrEmpty row.Text
                           Status = status
                           MediaId = Option.ofObj row.MediaId } : SessionInput))
            |> Array.ofSeq
    let queueProjection =
        inputs
        |> Array.filter (fun input ->
            input.Kind = SessionInputKind.Queue && input.Status = SessionInputStatus.Pending)
        |> Array.map _.Text
        |> Array.toList
    { Id = dto.Id
      Title = dto.Title
      Workspace = dto.Workspace
      Mode = if System.String.IsNullOrWhiteSpace dto.Mode then "coding" else dto.Mode
      WorkMode = Option.ofObj dto.WorkMode
      ApprovalPolicy = Option.ofObj dto.ApprovalPolicy
      Model = Option.ofObj dto.Model
      ThinkingLevel = Option.ofObj dto.ThinkingLevel
      ContextWindowTokens = Option.ofNullable dto.ContextWindowTokens
      FastMode = Option.ofNullable dto.FastMode
      Pinned = dto.Pinned
      Archived = dto.Archived
      ForkedFrom =
        match dto.ForkedFrom with
        | null | "" -> None
        | forkedFrom -> Some forkedFrom
      Parent =
        match dto.Parent with
        | null -> None
        | p when String.IsNullOrWhiteSpace p.ParentThreadId -> None
        | p ->
            let parentRef: SubagentRef =
                { ParentSessionId = p.ParentThreadId
                  ParentTurnId = textOrEmpty p.ParentTurnId
                  TaskId = Option.ofObj p.TaskId
                  Role = if String.IsNullOrWhiteSpace p.Role then "worker" else p.Role }
            Some parentRef
      CreatedAtUtc = Option.ofNullable dto.CreatedAtUtc
      UpdatedAtUtc = Option.ofNullable dto.UpdatedAtUtc
      Turns = arr dto.Turns |> Array.map turnFromDto |> Array.toList
      QueuedText = queueProjection
      Inputs = inputs |> Array.toList
      McpBindings =
        let rows =
            arr dto.McpBindings
            |> Array.map (fun row ->
                if System.String.IsNullOrWhiteSpace row.DefinitionId then
                    SessionMcp.binding row.Name (textOrEmpty row.Command) (textOrEmpty row.Args)
                else
                    { Name = textOrEmpty row.Name
                      DefinitionId = textOrEmpty row.DefinitionId
                      Trust = match row.Trust with "trusted" -> McpTrust.Trusted | "missing" -> McpTrust.Missing | _ -> McpTrust.Pending })
        SessionMcp.decode rows dto.McpName dto.McpCommand dto.McpArgs
      ForgottenKinds = arr dto.ForgottenKinds |> Array.toList }

let private changesetToDto (changeset: Changeset) : ChangesetDto =
    { Id = changeset.Id
      ThreadId = changeset.SessionId
      TurnId = changeset.TurnId
      Files =
        changeset.Files
        |> List.map (fun file ->
            { Path = file.Path
              Patch = file.Patch
              Status = string file.Status })
        |> List.toArray }

let private changesetFromDto (dto: ChangesetDto) : Changeset =
    { Id = dto.Id
      SessionId = dto.ThreadId
      TurnId = dto.TurnId
      Files =
        arr dto.Files
        |> Array.map (fun row ->
            { Path = row.Path
              Patch = row.Patch
              Status = parseFileStatus row.Status } : ChangesetFile)
        |> Array.toList }

let private withUsage (usage: Map<string,PagedUsage>) (row: ThreadDto) =
    { row with UsageOutsidePage = usage.TryFind row.Id |> Option.toObj }

let hostStateToDto (hostState: HostState) : SessionDto =
    { Id = hostState.Id
      FocusedThreadId = Option.toObj hostState.FocusedSessionId
      Threads = hostState.Sessions |> List.map (sessionToDto >> withUsage hostState.UsageOutsidePage) |> List.toArray
      Changesets = hostState.Changesets |> List.map changesetToDto |> List.toArray }

// Resolve delegation against retained turns on the Host, before paging removes
// the parent turn and its workspace. Never infer delegation from the rail alone.
let private pageUsage (state: HostState) (session: Session) directoryOnly (hidden: Turn list) =
    let children =
        state.SubagentsFor session.Id |> List.choose (fun child ->
            let parent = child.Parent.Value
            hidden |> List.tryFind (fun t -> t.Id = parent.ParentTurnId)
            |> Option.bind (fun t ->
                let workspace = t.Origin |> Option.bind _.PreviousWorkspace |> Option.defaultValue session.Workspace
                if child.Workspace = workspace then Some child.Id else None))
    { Totals = TurnDiagnostics.sumUsage hidden
      DirectoryOnly = directoryOnly
      ChildIds = List.toArray children }

// Keep the rail's last status and pending badge, never the prompt, queue
// contents, tool arguments, patches or a copy of the transcript.
let directoryRow (state: HostState) (session: Session) =
    let last =
        session.Turns |> List.tryLast |> Option.map (fun turn ->
            let badges =
                turn.Items |> List.choose (function
                    | Approval(id,key,kind,_,ApprovalStatus.Pending) when turn.Status = InProgress ->
                        Some (Approval(id,key,kind,"",ApprovalStatus.Pending))
                    | _ -> None)
            { turn with Items = badges; Error = None; Usage = None; Origin = None })
    sessionToDto
        { session with
            Turns = Option.toList last
            Inputs = []
            McpBindings = []
            ForgottenKinds = []
            QueuedText = if session.QueuedText.IsEmpty then [] else ["..."] }
    |> fun row ->
        if session.Parent.IsNone then row
        else { row with UsageOutsidePage = pageUsage state session true session.Turns }

let historyPage (state: HostState) id before =
    let session = state.Sessions |> List.find (fun s -> s.Id = id)
    let finish =
        if String.IsNullOrEmpty before then session.Turns.Length
        else session.Turns |> List.findIndex (fun t -> t.Id = before)
    let start = max 0 (finish - 20)
    let turns = session.Turns |> List.skip start |> List.take (finish - start)
    let keys = turns |> List.map _.Id |> Set.ofList
    let changes = state.Changesets |> List.filter (fun c -> c.SessionId = id && keys.Contains c.TurnId)
    let inputs = session.Inputs |> List.filter (fun i -> i.Status = SessionInputStatus.Pending)
    let usage =
        if start = 0 then Map.empty
        else Map.empty.Add(id,pageUsage state session false (List.take start session.Turns))
    hostStateToDto { state with Sessions = [{ session with Turns = turns; Inputs = inputs }]
                                Changesets = changes; UsageOutsidePage = usage }

let directorySnapshot (state: HostState) selected =
    let page =
        if state.Sessions |> List.exists (fun s -> s.Id = selected) then historyPage state selected ""
        else hostStateToDto { state with Sessions = []; Changesets = [] }
    { page with Threads = state.Sessions |> List.map (fun s ->
                    if s.Id = selected then page.Threads[0] else directoryRow state s) |> List.toArray }

let private replaceUsage (state:HostState) id usage =
    { state with UsageOutsidePage = state.UsageOutsidePage.Change(id,fun _ -> usage) }

let replaceDirectoryRow (state: HostState) (dto: ThreadDto) =
    let row = sessionFromDto dto
    let sessions =
        if state.Sessions |> List.exists (fun s -> s.Id = row.Id) then
            state.Sessions |> List.map (fun s -> if s.Id = row.Id then row else s)
        else state.Sessions @ [row]
    replaceUsage { state with Sessions = sessions } row.Id (Option.ofObj dto.UsageOutsidePage)

let prependPage (state: HostState) (page: HostState) before =
    let prior = page.Sessions.Head
    let sessions = state.Sessions |> List.map (fun s ->
        if s.Id <> prior.Id then s
        elif s.Turns.IsEmpty || s.Turns.Head.Id <> before then invalidOp "History cursor changed."
        else { s with Turns = prior.Turns @ s.Turns })
    replaceUsage { state with Sessions = sessions; Changesets = page.Changesets @ state.Changesets }
                 prior.Id (page.UsageOutsidePage.TryFind prior.Id)

// Older snapshots could replace an applied file with a later rejected attempt.
let private restoreChangeset (sessions: Session list) (changeset: Changeset) =
    let turn =
        sessions |> List.tryFind (fun session -> session.Id=changeset.SessionId)
        |> Option.bind (fun session -> session.Turns |> List.tryFind (fun t -> t.Id=changeset.TurnId)
                                      |> Option.map (fun turn -> (turn.Origin |> Option.bind _.PreviousWorkspace |> Option.defaultValue session.Workspace),turn))
    let files =
        changeset.Files |> List.choose (fun file ->
            match file.Status, turn with
            | FileChangeStatus.Applied, _ -> Some file
            | _, Some(root, turn) ->
                turn.Items |> List.rev |> List.tryPick (function
                    | FileChange(_,path,patch,FileChangeStatus.Applied) when WorkspaceFile.key root path = WorkspaceFile.key root file.Path ->
                        Some { Path=path; Patch=patch; Status=FileChangeStatus.Applied }
                    | _ -> None)
            | _ -> None)
    if files.IsEmpty then None else Some { changeset with Files=files }

let hostStateFromDto (dto: SessionDto) : HostState =
    if isNull (box dto) then
        HostState.empty
    else
        let sessions = arr dto.Threads |> Array.map sessionFromDto |> Array.toList
        { Id = if System.String.IsNullOrWhiteSpace dto.Id then "default" else dto.Id
          Sessions = sessions
          UsageOutsidePage =
            arr dto.Threads |> Array.choose (fun row ->
                Option.ofObj row.UsageOutsidePage |> Option.map (fun usage -> row.Id,usage)) |> Map.ofArray
          Changesets = arr dto.Changesets |> Array.map changesetFromDto |> Array.choose (restoreChangeset sessions) |> Array.toList
          Terminals = []
          FocusedSessionId =
            match dto.FocusedThreadId with
            | null | "" -> None
            | focused -> Some focused }
