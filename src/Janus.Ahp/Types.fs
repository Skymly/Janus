namespace Janus.Ahp

type ApprovalDecision =
    | Accept
    | Decline
    | AcceptForSession
    | AcceptForTurn

type ApprovalStatus =
    | Pending
    | Accepted
    | Declined
    | AcceptedForSession
    | AutoApproved
    | AssistApproved
    | AcceptedForTurn
    | TurnGrant
    | SessionGrant
    | ModeGrant
    | FullAccess

module ApprovalStatus =
    let wireName = function
        | SessionGrant -> "ThreadGrant"
        | status -> string status

type CommandStatus =
    | Running
    | Completed
    | Failed
    | Declined
    | Aborted
    | Unknown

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

    let hasMetadata (step: PlanStep) =
        not step.BlockedBy.IsEmpty || step.Owner.IsSome || step.Note.IsSome
        || step.Status = PlanStepStatus.Blocked || step.Status = PlanStepStatus.Failed
        || step.Label.IndexOfAny([| '\t'; '\n'; '\r' |]) >= 0
        || step.Id.IndexOfAny([| '\t'; '\n'; '\r' |]) >= 0

    let normalizeWithStatus explicitStatus (step: PlanStep) : PlanStep =
        let raw = step.Label.Trim()
        let mutable s = raw
        if s.StartsWith("- ", System.StringComparison.Ordinal) || s.StartsWith("* ", System.StringComparison.Ordinal) || s.StartsWith("+ ", System.StringComparison.Ordinal) then
            s <- s.Substring(2).TrimStart()
        else
            let digits = s |> Seq.takeWhile System.Char.IsAsciiDigit |> Seq.length
            if digits > 0 && digits + 1 < s.Length && (s[digits]='.' || s[digits]=')') && s[digits+1]=' ' then
                s <- s.Substring(digits+2).TrimStart()
        if s.Length >= 3 && s[0] = '[' && s[2] = ']' then
            let parsed =
                match s[1] with
                | 'x' | 'X' | '✓' | '✔' -> Some PlanStepStatus.Completed
                | '~' | '>' | '/' | '-' -> Some PlanStepStatus.InProgress
                | '!' -> Some PlanStepStatus.Blocked
                | ' ' -> Some PlanStepStatus.Pending
                | _ -> None
            match parsed with
            | Some status ->
                let cleaned = s.Substring(3).Trim()
                let nextStatus = if explicitStatus then step.Status else status
                { step with
                    Label = if System.String.IsNullOrWhiteSpace cleaned then step.Label else cleaned
                    Status = nextStatus }
            | None -> step
        else
            step

    let normalize (step: PlanStep) =
        normalizeWithStatus (hasMetadata step || step.Status <> PlanStepStatus.Pending) step

/// A Janus build, independent of the Session's workspace revision.
type JanusBuild =
    { Version: string
      Configuration: string
      Commit: string
      Branch: string
      TargetFramework: string | null }

type TurnOrigin =
    { Intent: string
      Build: JanusBuild option
      PreviousWorkspace: string option
      FirstPlan: PlanStep list }

module TurnOrigin =
    let empty = { Intent = ""; Build = None; PreviousWorkspace = None; FirstPlan = [] }

type SessionInputKind =
    | Steer
    | Queue

type SessionInputStatus =
    | Pending
    | Delivered
    | Cancelled

type SessionInput =
    { Id: string
      Kind: SessionInputKind
      Text: string
      Status: SessionInputStatus
      MediaId: string option }

    member this.MediaIdOrNull = Option.toObj this.MediaId

type Item =
    | UserMessage of id: string * text: string
    | AgentMessage of id: string * text: string
    | Reasoning of id: string * text: string
    | CommandExecution of id: string * command: string * status: CommandStatus * output: string
    | FileChange of id: string * path: string * patch: string * status: FileChangeStatus
    | Approval of id: string * approvalId: string * kind: string * summary: string * status: ApprovalStatus
    | Plan of id: string * title: string * steps: PlanStep list
    | ModelAttempt of id: string * phase: string * metadata: string * status: CommandStatus * summary: string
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
        | ModelAttempt(id, _, _, _, _)
        | ToolCall(id, _, _, _, _, _)
        | Compaction(id, _, _) -> id

    let upsert items item =
        let itemId = id item

        let rec loop acc found rest =
            match rest with
            | [] -> if found then List.rev acc else List.rev (item :: acc)
            | head :: tail when id head = itemId -> loop (item :: acc) true tail
            | head :: tail -> loop (head :: acc) found tail

        match item with
        | AgentMessage(_, "") | Reasoning(_, "") -> items |> List.filter (fun prior -> id prior <> itemId)
        | _ -> loop [] false items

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
            { Id = id; Role = ApprovalView; Title = summary; Detail = summary; Status = ApprovalStatus.wireName status; Kind = kind; Path = ""; ApprovalId = approvalId }
        | Plan(id, title, steps) ->
            let steps = steps |> List.map PlanStep.normalize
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
        | ModelAttempt(id, phase, metadata, status, summary) ->
            { Id = id; Role = ToolUse; Title = "janus.stream/" + phase; Detail = summary; Status = string status; Kind = metadata; Path = ""; ApprovalId = "" }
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

[<CLIMutable>]
type TurnTiming =
    { ApprovalMs: int64
      ModelMs: int64
      ToolMs: int64 }

[<CLIMutable>]
type TurnMetrics =
    { Provider: string
      Model: string
      Thinking: string
      Window: int
      GrowthStep: int
      Growth: int64
      Timing: TurnTiming | null }

type TurnUsage =
    { InputTokens: int64
      OutputTokens: int64
      CachedInputTokens: int64
      ContextTokens: int64
      ElapsedMs: int64
      Iterations: int
      Metrics: TurnMetrics option }

type Turn =
    { Id: string
      Status: TurnStatus
      Items: Item list
      Error: string option
      Usage: TurnUsage option
      Origin: TurnOrigin option }

    member this.PreviousWorkspaceOrNull = this.Origin |> Option.bind _.PreviousWorkspace |> Option.toObj

    member this.JanusBuild = this.Origin |> Option.bind _.Build

    member this.ErrorOrNull =
        this.Error |> Option.toObj

    member this.UsageOrNull =
        this.Usage |> Option.toObj

[<RequireQualifiedAccess>]
type McpTrust = Pending | Trusted | Missing

type SessionMcpBinding =
    { Name: string
      DefinitionId: string
      Trust: McpTrust }

type SubagentRef =
    { ParentSessionId: string
      ParentTurnId: string
      TaskId: string option
      Role: string }

    member this.TaskIdOrNull = Option.toObj this.TaskId

type Session =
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
      Inputs: SessionInput list
      McpBindings: SessionMcpBinding list
      ForgottenKinds: string list }

    member this.ForkedFromOrNull =
        this.ForkedFrom |> Option.toObj

    member this.ParentOrNull =
        this.Parent |> Option.toObj

    member this.CreatedAtUtcOrNull = Option.toNullable this.CreatedAtUtc

    member this.UpdatedAtUtcOrNull = Option.toNullable this.UpdatedAtUtc

    member this.QueuedTextOrNull = SessionQueue.head this.QueuedText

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

/// Lexical identity for display and aggregation only. Never use it for file access.
module WorkspaceFile =
    let private windows (root: string) =
        if root.StartsWith("/", System.StringComparison.Ordinal) then false
        else root.StartsWith(@"\\") || (root.Length > 1 && root[1] = ':') || System.OperatingSystem.IsWindows()

    let display root (path: string) =
        let path = if windows root then path.Replace('\\','/') else path
        let pieces =
            path.Split('/',System.StringSplitOptions.RemoveEmptyEntries)
            |> Array.fold (fun acc part ->
                match part, acc with
                | ".", _ -> acc
                | "..", head::tail when head <> ".." -> tail
                | _ -> part::acc) []
            |> List.rev
        let prefix = if path.StartsWith("//") then "//" elif path.StartsWith("/") then "/" else ""
        prefix + String.concat "/" pieces

    let key root path =
        let value = display root path
        if windows root then value.ToUpperInvariant() else value

type ChangesetFile =
    { Path: string
      Patch: string
      Status: FileChangeStatus }

type Changeset =
    { Id: string
      SessionId: string
      TurnId: string
      Files: ChangesetFile list }

type Terminal =
    { Id: string }

/// Numeric projection for turns outside the client's history page. No transcript or route data.
[<CLIMutable>]
type UsageTotals =
    { Input: int64
      Output: int64
      Cached: int64
      Reported: bool
      Complete: bool
      CacheComplete: bool }

[<CLIMutable>]
type PagedUsage =
    { Totals: UsageTotals
      DirectoryOnly: bool
      ChildIds: string array }

type HostState =
    { Id: string
      Sessions: Session list
      Changesets: Changeset list
      Terminals: Terminal list
      UsageOutsidePage: Map<string, PagedUsage>
      FocusedSessionId: string option }

    member this.TrySession sessionId =
        this.Sessions |> List.tryFind (fun session -> session.Id = sessionId)

    member this.TrySessionOrNull sessionId =
        this.TrySession sessionId |> Option.toObj

    member this.ChangesetsFor sessionId =
        this.Changesets |> List.filter (fun changeset -> changeset.SessionId = sessionId)

    member this.SubagentsFor parentSessionId =
        this.Sessions
        |> List.filter (fun session ->
            match session.Parent with
            | Some parent -> parent.ParentSessionId = parentSessionId
            | None -> false)

    /// Only follow delegation from a retained Turn. Rollback can leave detached
    /// children in history; forks and unrelated workspace peers are separate.
    member private this.Contributors(sessionId, includeHidden) =
        match this.TrySession sessionId with
        | None -> []
        | Some root ->
            let children =
                this.Sessions
                |> List.choose (fun t -> t.Parent |> Option.map (fun p -> (p.ParentSessionId,p.ParentTurnId),t))
                |> List.groupBy fst |> Map.ofList
            let seen = System.Collections.Generic.HashSet<string>()
            let rec visit (session: Session) =
                [ if seen.Add session.Id then
                      yield session
                      let hidden = if includeHidden then this.UsageOutsidePage.TryFind session.Id else None
                      for turn in (if hidden |> Option.exists _.DirectoryOnly then [] else session.Turns) do
                          match children.TryFind (session.Id,turn.Id) with
                          | None -> ()
                          | Some rows ->
                              let workspace = turn.Origin |> Option.bind _.PreviousWorkspace |> Option.defaultValue session.Workspace
                              for _,child in rows do
                                  if child.Workspace = workspace then yield! visit child
                      match hidden with
                      | Some page ->
                          for id in page.ChildIds do
                              match this.TrySession id with
                              | Some child when child.Parent |> Option.exists (fun p -> p.ParentSessionId = session.Id) ->
                                  yield! visit child
                              | _ -> ()
                      | None -> () ]
            if children.IsEmpty then [root] else visit root

    member this.ContributorsFor sessionId = this.Contributors(sessionId,false)

    member this.UsageContributorsFor sessionId = this.Contributors(sessionId,true)

    member this.RecordedChangesFor sessionId =
        let roots =
            this.ContributorsFor sessionId
            |> List.collect (fun session -> session.Turns |> List.map (fun turn ->
                (session.Id,turn.Id), (turn.Origin |> Option.bind _.PreviousWorkspace |> Option.defaultValue session.Workspace)))
            |> Map.ofList
        this.Changesets |> List.choose (fun changes ->
            let workspace = roots.TryFind (changes.SessionId,changes.TurnId)
            // Older snapshots may retain a direct Changeset without the originating
            // Turn. Display its history, but do not use it for disk attribution.
            if changes.SessionId = sessionId || workspace.IsSome then Some(workspace, changes) else None)

module HostState =
    let empty =
        { Id = "default"
          Sessions = []
          Changesets = []
          Terminals = []
          UsageOutsidePage = Map.empty
          FocusedSessionId = None }

type Action =
    | SessionCreated of sessionId: string * title: string * workspace: string * mode: string
    | SubagentSessionCreated of sessionId: string * title: string * workspace: string * mode: string * parent: SubagentRef
    | TurnStartedWithIntent of sessionId: string * turnId: string * userText: string * intent: string * build: JanusBuild option
    | TurnStartedFromInput of sessionId: string * turnId: string * userText: string * intent: string * build: JanusBuild option * inputId: string
    | TurnStarted of sessionId: string * turnId: string * userText: string
    | ItemUpserted of sessionId: string * turnId: string * item: Item
    | ApprovalResolved of sessionId: string * turnId: string * approvalId: string * decision: ApprovalDecision
    | ApprovalDiscarded of sessionId: string * turnId: string * approvalId: string
    | TurnCompleted of sessionId: string * turnId: string
    | TurnFailed of sessionId: string * turnId: string * error: string
    | TurnAborted of sessionId: string * turnId: string * error: string
    | TurnUsageUpdated of sessionId: string * turnId: string * usage: TurnUsage
    | SessionForked of sessionId: string * sourceSessionId: string * sourceTurnId: string
    | SessionRolledBack of sessionId: string * count: int
    | SessionPromptQueued of sessionId: string * text: string
    | SessionPromptCleared of sessionId: string
    | SessionPromptConsumed of sessionId: string
    | SessionInputSubmitted of sessionId: string * inputId: string * kind: SessionInputKind * text: string * mediaId: string option
    | SessionInputDelivered of sessionId: string * inputId: string
    | SessionInputCancelled of sessionId: string * inputId: string
    | SessionTitleSet of sessionId: string * title: string
    | SessionModeSwitched of sourceSessionId: string * sessionId: string * title: string * workspace: string * mode: string * workMode: string option
    | SessionWorkModeSet of sessionId: string * workMode: string option
    | SessionApprovalPolicySet of sessionId: string * approvalPolicy: string option
    | SessionModelSet of sessionId: string * modelId: string option
    | SessionModelOptionsSet of sessionId: string * thinkingLevel: string option * contextWindowTokens: int option * fastMode: bool option
    | SessionPinnedSet of sessionId: string * pinned: bool
    | SessionArchivedSet of sessionId: string * archived: bool
    | SessionWorkspaceSet of sessionId: string * workspace: string
    | SessionDeleted of sessionId: string
    | SessionMcpAttached of sessionId: string * name: string * command: string * arguments: string
    | SessionMcpRegistered of sessionId: string * name: string * definitionId: string
    | SessionMcpTrustChanged of sessionId: string * name: string * definitionId: string * trust: McpTrust
    | SessionMcpCleared of sessionId: string
    | SessionMcpDetached of sessionId: string * name: string
    | CustomizationsChanged
    | SessionGrantRevoked of sessionId: string * kind: string

type ReduceError =
    | SessionNotFound of sessionId: string
    | TurnNotFound of sessionId: string * turnId: string
    | TurnAlreadyActive of sessionId: string
    | TurnNotActive of sessionId: string * turnId: string
    | ApprovalNotPending of approvalId: string
    | CannotRollbackPastStart of sessionId: string
    | EmptyTitle of sessionId: string
    | InputNotFound of sessionId: string * inputId: string
    | InputConflict of sessionId: string * inputId: string
