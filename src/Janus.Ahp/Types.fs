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

type PlanStep =
    { Id: string
      Label: string
      Status: PlanStepStatus }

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

type TurnStatus =
    | InProgress
    | Completed
    | Failed
    | Aborted

type Turn =
    { Id: string
      Status: TurnStatus
      Items: Item list
      Error: string option }

    member this.ErrorOrNull =
        this.Error |> Option.toObj

type Thread =
    { Id: string
      Title: string
      Workspace: string
      Mode: string
      ForkedFrom: string option
      Turns: Turn list
      QueuedText: string option }

    member this.ForkedFromOrNull =
        this.ForkedFrom |> Option.toObj

    member this.QueuedTextOrNull =
        this.QueuedText |> Option.toObj

    member this.ActiveTurn =
        this.Turns |> List.tryFind (fun turn -> turn.Status = InProgress)

    member this.ActiveTurnOrNull =
        this.ActiveTurn |> Option.toObj

    member this.GrantedKinds =
        this.Turns
        |> List.collect (fun turn -> turn.Items)
        |> List.choose (function
            | Approval(_, _, kind, _, ApprovalStatus.AcceptedForSession) -> Some kind
            | _ -> None)
        |> List.distinct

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

module Session =
    let empty =
        { Id = "default"
          Threads = []
          Changesets = []
          Terminals = []
          FocusedThreadId = None }

type Action =
    | ThreadCreated of threadId: string * title: string * workspace: string * mode: string
    | TurnStarted of threadId: string * turnId: string * userText: string
    | ItemUpserted of threadId: string * turnId: string * item: Item
    | ApprovalResolved of threadId: string * turnId: string * approvalId: string * decision: ApprovalDecision
    | ApprovalDiscarded of threadId: string * turnId: string * approvalId: string
    | TurnCompleted of threadId: string * turnId: string
    | TurnFailed of threadId: string * turnId: string * error: string
    | TurnAborted of threadId: string * turnId: string
    | ThreadForked of threadId: string * sourceThreadId: string * sourceTurnId: string
    | ThreadRolledBack of threadId: string * count: int
    | ThreadPromptQueued of threadId: string * text: string
    | ThreadPromptCleared of threadId: string

type ReduceError =
    | ThreadNotFound of threadId: string
    | TurnNotFound of threadId: string * turnId: string
    | TurnAlreadyActive of threadId: string
    | TurnNotActive of threadId: string * turnId: string
    | ApprovalNotPending of approvalId: string
    | CannotRollbackPastStart of threadId: string
    | QueueAlreadyPending of threadId: string
