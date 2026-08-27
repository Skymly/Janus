module Janus.Ahp.Codec

open Janus.Ahp

type ActionDto =
    { Type: string
      ThreadId: string
      Title: string
      Workspace: string
      TurnId: string
      Text: string
      ApprovalId: string
      Accepted: bool
      Decision: string
      ItemKind: string
      ItemId: string
      ItemText: string
      Command: string
      Status: string
      Output: string
      Path: string
      Patch: string
      Kind: string
      SourceThreadId: string
      Count: int
      Mode: string
      Steps: string }

let emptyDto =
    { Type = ""
      ThreadId = ""
      Title = ""
      Workspace = ""
      TurnId = ""
      Text = ""
      ApprovalId = ""
      Accepted = false
      Decision = ""
      ItemKind = ""
      ItemId = ""
      ItemText = ""
      Command = ""
      Status = ""
      Output = ""
      Path = ""
      Patch = ""
      Kind = ""
      SourceThreadId = ""
      Count = 0
      Mode = ""
      Steps = "" }

let private encodeSteps (steps: PlanStep list) =
    steps
    |> List.map (fun step -> sprintf "%s\t%s\t%s" step.Id step.Label (string step.Status))
    |> String.concat "\n"

let private parseStepStatus value =
    match value with
    | "InProgress" -> PlanStepStatus.InProgress
    | "Completed" -> PlanStepStatus.Completed
    | _ -> PlanStepStatus.Pending

let private decodeSteps text =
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
                Some { Id = parts[0]; Label = parts[1]; Status = status })
        |> Array.toList

let private itemToParts item =
    match item with
    | UserMessage(id, text) -> "UserMessage", id, text, "", "", "", "", "", ""
    | AgentMessage(id, text) -> "AgentMessage", id, text, "", "", "", "", "", ""
    | Reasoning(id, text) -> "Reasoning", id, text, "", "", "", "", "", ""
    | CommandExecution(id, command, status, output) ->
        "CommandExecution", id, "", command, string status, output, "", "", ""
    | FileChange(id, path, patch, status) -> "FileChange", id, "", "", string status, "", path, patch, ""
    | Approval(id, approvalId, kind, summary, status) ->
        "Approval", id, summary, "", string status, "", "", "", approvalId + "|" + kind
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
    | AcceptForSession -> true, "AcceptForSession"

let private parseDecision accepted decision =
    match decision with
    | "AcceptForSession" -> AcceptForSession
    | "Decline" -> Decline
    | "Accept" -> Accept
    | _ -> if accepted then Accept else Decline

let toDto action =
    match action with
    | ThreadCreated(threadId, title, workspace, mode) ->
        { emptyDto with Type = "ThreadCreated"; ThreadId = threadId; Title = title; Workspace = workspace; Mode = mode }
    | TurnStarted(threadId, turnId, userText) ->
        { emptyDto with Type = "TurnStarted"; ThreadId = threadId; TurnId = turnId; Text = userText }
    | ItemUpserted(threadId, turnId, ToolCall(id, server, name, arguments, status, output)) ->
        { emptyDto with
            Type = "ItemUpserted"
            ThreadId = threadId
            TurnId = turnId
            ItemKind = "ToolCall"
            ItemId = id
            ItemText = arguments
            Command = name
            Status = string status
            Output = output
            Kind = server }
    | ItemUpserted(threadId, turnId, Plan(id, title, steps)) ->
        { emptyDto with
            Type = "ItemUpserted"
            ThreadId = threadId
            TurnId = turnId
            ItemKind = "Plan"
            ItemId = id
            ItemText = title
            Steps = encodeSteps steps }
    | ItemUpserted(threadId, turnId, item) ->
        let kind, id, text, command, status, output, path, patch, extra = itemToParts item
        { emptyDto with
            Type = "ItemUpserted"
            ThreadId = threadId
            TurnId = turnId
            ItemKind = kind
            ItemId = id
            ItemText = text
            Command = command
            Status = status
            Output = output
            Path = path
            Patch = patch
            Kind = extra }
    | ApprovalResolved(threadId, turnId, approvalId, decision) ->
        let accepted, name = decisionParts decision
        { emptyDto with
            Type = "ApprovalResolved"
            ThreadId = threadId
            TurnId = turnId
            ApprovalId = approvalId
            Accepted = accepted
            Decision = name }
    | ApprovalDiscarded(threadId, turnId, approvalId) ->
        { emptyDto with Type = "ApprovalDiscarded"; ThreadId = threadId; TurnId = turnId; ApprovalId = approvalId }
    | TurnCompleted(threadId, turnId) ->
        { emptyDto with Type = "TurnCompleted"; ThreadId = threadId; TurnId = turnId }
    | TurnFailed(threadId, turnId, error) ->
        { emptyDto with Type = "TurnFailed"; ThreadId = threadId; TurnId = turnId; Text = error }
    | TurnAborted(threadId, turnId) ->
        { emptyDto with Type = "TurnAborted"; ThreadId = threadId; TurnId = turnId }
    | ThreadForked(threadId, sourceThreadId, sourceTurnId) ->
        { emptyDto with
            Type = "ThreadForked"
            ThreadId = threadId
            SourceThreadId = sourceThreadId
            TurnId = sourceTurnId }
    | ThreadRolledBack(threadId, count) ->
        { emptyDto with Type = "ThreadRolledBack"; ThreadId = threadId; Count = count }
    | ThreadPromptQueued(threadId, text) ->
        { emptyDto with Type = "ThreadPromptQueued"; ThreadId = threadId; Text = text }
    | ThreadPromptCleared(threadId) ->
        { emptyDto with Type = "ThreadPromptCleared"; ThreadId = threadId }

let private parseCommandStatus value =
    match value with
    | "Completed" -> CommandStatus.Completed
    | "Failed" -> CommandStatus.Failed
    | "Declined" -> CommandStatus.Declined
    | _ -> CommandStatus.Running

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
    | _ -> ApprovalStatus.Pending

let private itemFromDto dto =
    match dto.ItemKind with
    | "UserMessage" -> UserMessage(dto.ItemId, dto.ItemText)
    | "AgentMessage" -> AgentMessage(dto.ItemId, dto.ItemText)
    | "Reasoning" -> Reasoning(dto.ItemId, dto.ItemText)
    | "CommandExecution" -> CommandExecution(dto.ItemId, dto.Command, parseCommandStatus dto.Status, dto.Output)
    | "FileChange" -> FileChange(dto.ItemId, dto.Path, dto.Patch, parseFileStatus dto.Status)
    | "Approval" ->
        let parts = dto.Kind.Split('|')
        let approvalId = if parts.Length > 0 && parts[0] <> "" then parts[0] else dto.ItemId
        let kind = if parts.Length > 1 then parts[1] else "write"
        Approval(dto.ItemId, approvalId, kind, dto.ItemText, parseApprovalStatus dto.Status)
    | "ToolCall" -> ToolCall(dto.ItemId, dto.Kind, dto.Command, dto.ItemText, parseCommandStatus dto.Status, dto.Output)
    | "Compaction" -> Compaction(dto.ItemId, dto.ItemText, dto.Kind)
    | "Plan" -> Plan(dto.ItemId, dto.ItemText, decodeSteps dto.Steps)
    | other -> failwithf "Unknown item kind %s" other

let ofDto dto =
    match dto.Type with
    | "ThreadCreated" ->
        let mode = if System.String.IsNullOrWhiteSpace dto.Mode then "coding" else dto.Mode
        ThreadCreated(dto.ThreadId, dto.Title, dto.Workspace, mode)
    | "TurnStarted" -> TurnStarted(dto.ThreadId, dto.TurnId, dto.Text)
    | "ItemUpserted" -> ItemUpserted(dto.ThreadId, dto.TurnId, itemFromDto dto)
    | "ApprovalResolved" ->
        ApprovalResolved(dto.ThreadId, dto.TurnId, dto.ApprovalId, parseDecision dto.Accepted dto.Decision)
    | "ApprovalDiscarded" -> ApprovalDiscarded(dto.ThreadId, dto.TurnId, dto.ApprovalId)
    | "TurnCompleted" -> TurnCompleted(dto.ThreadId, dto.TurnId)
    | "TurnFailed" -> TurnFailed(dto.ThreadId, dto.TurnId, dto.Text)
    | "TurnAborted" -> TurnAborted(dto.ThreadId, dto.TurnId)
    | "ThreadForked" -> ThreadForked(dto.ThreadId, dto.SourceThreadId, dto.TurnId)
    | "ThreadRolledBack" -> ThreadRolledBack(dto.ThreadId, dto.Count)
    | "ThreadPromptQueued" -> ThreadPromptQueued(dto.ThreadId, dto.Text)
    | "ThreadPromptCleared" -> ThreadPromptCleared(dto.ThreadId)
    | other -> failwithf "Unknown action type %s" other

let tryApproval item =
    match item with
    | Approval(_, approvalId, kind, _, status) -> Some(struct (approvalId, kind, status))
    | _ -> None


