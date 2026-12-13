module Janus.App.Inspector

open Janus.Ahp

type FileRow =
    { TurnId: string
      Path: string
      Status: string
      Patch: string }

let files (session: Session) threadId =
    session.ChangesetsFor threadId
    |> List.collect (fun changeset ->
        changeset.Files
        |> List.map (fun file ->
            { TurnId = changeset.TurnId
              Path = file.Path
              Status = string file.Status
              Patch = file.Patch }))

let diffTotals (fileRows: FileRow list) : DiffView.DiffStats =
    fileRows
    |> List.fold
        (fun (acc: DiffView.DiffStats) file ->
            let s = DiffView.stats file.Patch
            { Added = acc.Added + s.Added
              Removed = acc.Removed + s.Removed })
        { Added = 0; Removed = 0 }

type ChangesetStrip =
    { FileCount: int
      Stats: DiffView.DiffStats
      Fingerprint: string }

let changesetStrip (fileRows: FileRow list) (dismissedFingerprint: string option) : ChangesetStrip option =
    if fileRows.IsEmpty then
        None
    else
        let totals = diffTotals fileRows
        let distinctPaths =
            fileRows
            |> List.map (fun f -> f.Path)
            |> List.distinct
        let keys =
            fileRows
            |> List.map (fun f -> f.TurnId + ":" + f.Path + ":" + f.Status + ":" + string f.Patch.Length)
            |> String.concat "|"
        let fingerprint = sprintf "%d:%d:%d:%s" distinctPaths.Length totals.Added totals.Removed keys
        match dismissedFingerprint with
        | Some dismissed when dismissed = fingerprint -> None
        | _ ->
            Some
                { FileCount = distinctPaths.Length
                  Stats = totals
                  Fingerprint = fingerprint }

let lastCompleted (thread: Thread) =
    thread.Turns |> List.tryFindBack (fun turn -> turn.Status = Completed)

let mcpSummary (thread: Thread) =
    thread.McpBindings
    |> List.map (fun binding ->
        binding.Name + " · " +
            match binding.Trust with
            | McpTrust.Trusted -> "已信任"
            | McpTrust.Missing -> "定义缺失"
            | McpTrust.Pending -> "待确认")

let fileKey (file: FileRow) = file.TurnId + ":" + file.Path

type PlanRow =
    { Title: string
      Steps: string list }

type PlanDetail =
    { Title: string
      Steps: PlanStep list
      CompletedCount: int
      TotalCount: int }

let plans (thread: Thread) =
    thread.Turns
    |> List.collect (fun turn -> turn.Items)
    |> List.choose (function
        | Plan(_, title, steps) ->
            Some
                { Title = title
                  Steps =
                    steps
                    |> List.map (fun step -> step.Label + " · " + string step.Status) }
        | _ -> None)

let planDetails (thread: Thread) : PlanDetail list =
    thread.Turns
    |> List.collect (fun turn -> turn.Items)
    |> List.choose (function
        | Plan(_, title, steps) ->
            let completed =
                steps
                |> List.filter (fun s -> s.Status = PlanStepStatus.Completed)
                |> List.length
            Some
                { Title = title
                  Steps = steps
                  CompletedCount = completed
                  TotalCount = steps.Length }
        | _ -> None)

let latestPlan (thread: Thread) : PlanDetail option =
    planDetails thread
    |> List.filter (fun plan -> not plan.Steps.IsEmpty)
    |> List.tryLast

type SubagentRow =
    { Id: string
      Title: string
      Role: string
      TaskId: string option
      Status: string
      Iterations: int }

let subagents (session: Session) (parentThreadId: string) : SubagentRow list =
    session.SubagentsFor parentThreadId
    |> List.map (fun child ->
        let role, taskId =
            match child.Parent with
            | Some p -> p.Role, p.TaskId
            | None -> "worker", None
        let latest = child.Turns |> List.tryLast
        let status =
            match latest with
            | None -> "Pending"
            | Some t ->
                match t.Status with
                | InProgress -> "Running"
                | Completed -> "Completed"
                | Failed -> "Failed"
                | Aborted -> "Aborted"
        let iterations =
            latest
            |> Option.bind (fun t -> t.Usage)
            |> Option.map (fun u -> u.Iterations)
            |> Option.defaultValue 0
        { Id = child.Id
          Title = child.Title
          Role = role
          TaskId = taskId
          Status = status
          Iterations = iterations })

type ConsoleEntry =
    { Id: string
      Kind: string
      Title: string
      Arguments: string
      Status: string
      Output: string }

let traceCount (thread: Thread) : int =
    thread.Turns
    |> List.sumBy (fun turn ->
        turn.Items
        |> List.filter (function
            | Reasoning _
            | CommandExecution _
            | FileChange _
            | ToolCall _
            | Compaction _
            | Approval _ -> true
            | UserMessage _
            | AgentMessage _
            | Plan _ -> false)
        |> List.length)

let consoleEntries (thread: Thread) : ConsoleEntry list =
    thread.Turns
    |> List.collect (fun turn -> turn.Items)
    |> List.choose (function
        | CommandExecution(id, command, status, output) ->
            Some
                { Id = id
                  Kind = "Command"
                  Title = command
                  Arguments = ""
                  Status = string status
                  Output = output }
        | ToolCall(id, server, name, arguments, status, output) ->
            Some
                { Id = id
                  Kind = "Tool"
                  Title = server + "/" + name
                  Arguments = arguments
                  Status = string status
                  Output = output }
        | _ -> None)
