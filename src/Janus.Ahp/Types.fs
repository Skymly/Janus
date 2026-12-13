namespace Janus.Ahp

type ApprovalDecision =
    | Accept
    | Decline
    | AcceptForSession

type ApprovalStatus =
    | Pending
    | Accepted
    | Declined
    | AcceptedForSession
    | AutoApproved
    | AssistApproved

type CommandStatus =
    | Running
    | Completed
    | Failed
    | Declined

type FileChangeStatus =
    | Proposed
    | Applied
    | Declined

type PlanStepStatus =
    | Pending
    | InProgress
    | Completed
    | Blocked
    | Failed

type PlanStep =
    { Id: string
      Label: string
      Status: PlanStepStatus
      BlockedBy: string list
      Owner: string option
      Note: string option }

    member this.OwnerOrNull = Option.toObj this.Owner

    member this.NoteOrNull = Option.toObj this.Note

module PlanStep =
    let create id label status =
        { Id = id
          Label = label
          Status = status
          BlockedBy = []
          Owner = None
          Note = None }

type Item =
    | UserMessage of id: string * text: string
    | AgentMessage of id: string * text: string
    | Reasoning of id: string * text: string
    | CommandExecution of id: string * command: string * status: CommandStatus * output: string
    | FileChange of id: string * path: string * patch: string * status: FileChangeStatus
    | Approval of id: string * approvalId: string * kind: string * summary: string * status: ApprovalStatus
    | Plan of id: string * title: string * steps: PlanStep list
    | ToolCall of id: string * server: string * name: string * arguments: string * status: CommandStatus * output: string
    | Compaction of id: string * summary: string * compactedThroughTurnId: string

type ItemRole =
    | UserText
    | AgentText
    | Thought
    | CommandLine
    | FileEdit
    | ToolUse
    | PlanView
    | Compact
    | ApprovalView

type ItemSurface =
    { Id: string
      Role: ItemRole
      Title: string
      Detail: string
      Status: string
      Kind: string
      Path: string
      ApprovalId: string }

module Item =
    let id item =
        match item with
        | UserMessage(id, _)
        | AgentMessage(id, _)
        | Reasoning(id, _)
        | CommandExecution(id, _, _, _)
        | FileChange(id, _, _, _)
        | Approval(id, _, _, _, _)
        | Plan(id, _, _)
        | ToolCall(id, _, _, _, _, _)
        | Compaction(id, _, _) -> id

    let upsert items item =
        let itemId = id item

        let rec loop acc found rest =
            match rest with
            | [] -> if found then List.rev acc else List.rev (item :: acc)
            | head :: tail when id head = itemId -> loop (item :: acc) true tail
            | head :: tail -> loop (head :: acc) found tail

        loop [] false items

    let surface item : ItemSurface =
        match item with
        | UserMessage(id, text) ->
            { Id = id; Role = UserText; Title = "User"; Detail = text; Status = ""; Kind = ""; Path = ""; ApprovalId = "" }
        | AgentMessage(id, text) ->
            { Id = id; Role = AgentText; Title = "Agent"; Detail = text; Status = ""; Kind = ""; Path = ""; ApprovalId = "" }
        | Reasoning(id, text) ->
            { Id = id; Role = Thought; Title = "Reasoning"; Detail = text; Status = ""; Kind = ""; Path = ""; ApprovalId = "" }
        | CommandExecution(id, command, status, output) ->
            { Id = id; Role = CommandLine; Title = command; Detail = output; Status = string status; Kind = ""; Path = ""; ApprovalId = "" }
        | FileChange(id, path, patch, status) ->
            { Id = id; Role = FileEdit; Title = path; Detail = patch; Status = string status; Kind = ""; Path = path; ApprovalId = "" }
        | Approval(id, approvalId, kind, summary, status) ->
            { Id = id; Role = ApprovalView; Title = summary; Detail = summary; Status = string status; Kind = kind; Path = ""; ApprovalId = approvalId }
        | Plan(id, title, steps) ->
            let rendered =
                steps
                |> List.map (fun step -> sprintf "[%A] %s" step.Status step.Label)
                |> String.concat "; "
            let status =
                if List.isEmpty steps then "Pending"
                elif List.forall (fun (planStep: PlanStep) -> planStep.Status = PlanStepStatus.Completed) steps then "Completed"
                elif List.exists (fun (planStep: PlanStep) -> planStep.Status = PlanStepStatus.InProgress) steps then "InProgress"
                elif List.exists (fun (planStep: PlanStep) -> planStep.Status = PlanStepStatus.Failed) steps then "Failed"
                elif List.exists (fun (planStep: PlanStep) -> planStep.Status = PlanStepStatus.Blocked) steps then "Blocked"
                else "Pending"
            { Id = id; Role = PlanView; Title = title; Detail = rendered; Status = status; Kind = ""; Path = ""; ApprovalId = "" }
        | ToolCall(id, server, name, arguments, status, output) ->
            { Id = id; Role = ToolUse; Title = server + "/" + name; Detail = output; Status = string status; Kind = arguments; Path = ""; ApprovalId = "" }
        | Compaction(id, summary, compactedThroughTurnId) ->
            { Id = id; Role = Compact; Title = "Compaction"; Detail = summary; Status = "Completed"; Kind = compactedThroughTurnId; Path = ""; ApprovalId = "" }

    let text item =
        let s = surface item
        match s.Role with
        | UserText | AgentText | Thought -> s.Title + ": " + s.Detail
        | CommandLine -> sprintf "Command [%s]: %s%s%s" s.Status s.Title System.Environment.NewLine s.Detail
        | FileEdit -> sprintf "File [%s]: %s%s%s" s.Status s.Title System.Environment.NewLine s.Detail
        | ApprovalView -> sprintf "Approval [%s] %s: %s" s.Status s.Kind s.Detail
        | ToolUse -> sprintf "Tool [%s] %s %s%s%s" s.Status s.Title s.Kind System.Environment.NewLine s.Detail
        | PlanView -> sprintf "Plan: %s — %s" s.Title s.Detail
        | Compact -> sprintf "Compaction through %s: %s" s.Kind s.Detail

type TurnStatus =
    | InProgress
    | Completed
    | Failed
    | Aborted

type TurnUsage =
    { InputTokens: int64
      OutputTokens: int64
      CachedInputTokens: int64
      ContextTokens: int64
      ElapsedMs: int64
      Iterations: int }

type Turn =
    { Id: string
      Status: TurnStatus
      Items: Item list
      Error: string option
      Usage: TurnUsage option }

    member this.ErrorOrNull =
        this.Error |> Option.toObj

    member this.UsageOrNull =
        this.Usage |> Option.toObj

[<RequireQualifiedAccess>]
type McpTrust = Pending | Trusted | Missing

type ThreadMcpBinding =
    { Name: string
      DefinitionId: string
      Trust: McpTrust }

type SubagentRef =
    { ParentThreadId: string
      ParentTurnId: string
      TaskId: string option
      Role: string }

    member this.TaskIdOrNull = Option.toObj this.TaskId

type Thread =
    { Id: string
      Title: string
      Workspace: string
      Mode: string
      WorkMode: string option
      ApprovalPolicy: string option
      Model: string option
      ThinkingLevel: string option
      ContextWindowTokens: int option
      FastMode: bool option
      Pinned: bool
      Archived: bool
      ForkedFrom: string option
      Parent: SubagentRef option
      CreatedAtUtc: int64 option
      UpdatedAtUtc: int64 option
      Turns: Turn list
      QueuedText: string list
      McpBindings: ThreadMcpBinding list
      ForgottenKinds: string list }

    member this.ForkedFromOrNull =
        this.ForkedFrom |> Option.toObj

    member this.ParentOrNull =
        this.Parent |> Option.toObj

    member this.CreatedAtUtcOrNull = Option.toNullable this.CreatedAtUtc

    member this.UpdatedAtUtcOrNull = Option.toNullable this.UpdatedAtUtc

    member this.QueuedTextOrNull = ThreadQueue.head this.QueuedText

    member this.WorkModeOrNull = Option.toObj this.WorkMode

    member this.ApprovalPolicyOrNull = Option.toObj this.ApprovalPolicy

    member this.ModelOrNull = Option.toObj this.Model

    member this.ThinkingLevelOrNull = Option.toObj this.ThinkingLevel

    member this.ContextWindowTokensOrNull = Option.toNullable this.ContextWindowTokens

    member this.FastModeOrNull = Option.toNullable this.FastMode

    member this.ActiveTurn =
        this.Turns |> List.tryFind (fun turn -> turn.Status = InProgress)

    member this.ActiveTurnOrNull =
        this.ActiveTurn |> Option.toObj

type ChangesetFile =
    { Path: string
      Patch: string
      Status: FileChangeStatus }

type Changeset =
    { Id: string
      ThreadId: string
      TurnId: string
      Files: ChangesetFile list }

type Terminal =
    { Id: string }

type Session =
    { Id: string
      Threads: Thread list
      Changesets: Changeset list
      Terminals: Terminal list
      FocusedThreadId: string option }

    member this.TryThread threadId =
        this.Threads |> List.tryFind (fun thread -> thread.Id = threadId)

    member this.TryThreadOrNull threadId =
        this.TryThread threadId |> Option.toObj

    member this.ChangesetsFor threadId =
        this.Changesets |> List.filter (fun changeset -> changeset.ThreadId = threadId)

    member this.SubagentsFor parentThreadId =
        this.Threads
        |> List.filter (fun thread ->
            match thread.Parent with
            | Some parent -> parent.ParentThreadId = parentThreadId
            | None -> false)

module Session =
    let empty =
        { Id = "default"
          Threads = []
          Changesets = []
          Terminals = []
          FocusedThreadId = None }

type Action =
    | ThreadCreated of threadId: string * title: string * workspace: string * mode: string
    | SubagentThreadCreated of threadId: string * title: string * workspace: string * mode: string * parent: SubagentRef
    | TurnStarted of threadId: string * turnId: string * userText: string
    | ItemUpserted of threadId: string * turnId: string * item: Item
    | ApprovalResolved of threadId: string * turnId: string * approvalId: string * decision: ApprovalDecision
    | ApprovalDiscarded of threadId: string * turnId: string * approvalId: string
    | TurnCompleted of threadId: string * turnId: string
    | TurnFailed of threadId: string * turnId: string * error: string
    | TurnAborted of threadId: string * turnId: string * error: string
    | TurnUsageUpdated of threadId: string * turnId: string * usage: TurnUsage
    | ThreadForked of threadId: string * sourceThreadId: string * sourceTurnId: string
    | ThreadRolledBack of threadId: string * count: int
    | ThreadPromptQueued of threadId: string * text: string
    | ThreadPromptCleared of threadId: string
    | ThreadPromptConsumed of threadId: string
    | ThreadTitleSet of threadId: string * title: string
    | ThreadWorkModeSet of threadId: string * workMode: string option
    | ThreadApprovalPolicySet of threadId: string * approvalPolicy: string option
    | ThreadModelSet of threadId: string * modelId: string option
    | ThreadModelOptionsSet of threadId: string * thinkingLevel: string option * contextWindowTokens: int option * fastMode: bool option
    | ThreadPinnedSet of threadId: string * pinned: bool
    | ThreadArchivedSet of threadId: string * archived: bool
    | ThreadWorkspaceSet of threadId: string * workspace: string
    | ThreadDeleted of threadId: string
    | ThreadMcpAttached of threadId: string * name: string * command: string * arguments: string
    | ThreadMcpRegistered of threadId: string * name: string * definitionId: string
    | ThreadMcpTrustChanged of threadId: string * name: string * definitionId: string * trust: McpTrust
    | ThreadMcpCleared of threadId: string
    | ThreadMcpDetached of threadId: string * name: string
    | CustomizationsChanged
    | ThreadGrantRevoked of threadId: string * kind: string

type ReduceError =
    | ThreadNotFound of threadId: string
    | TurnNotFound of threadId: string * turnId: string
    | TurnAlreadyActive of threadId: string
    | TurnNotActive of threadId: string * turnId: string
    | ApprovalNotPending of approvalId: string
    | CannotRollbackPastStart of threadId: string
    | EmptyTitle of threadId: string
