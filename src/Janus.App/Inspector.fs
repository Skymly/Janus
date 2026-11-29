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

let lastCompleted (thread: Thread) =
    thread.Turns |> List.tryFindBack (fun turn -> turn.Status = Completed)

let private displayArgs (args: string) =
    if System.String.IsNullOrEmpty args || not (args.StartsWith "[") then args
    else
        try
            match System.Text.Json.JsonSerializer.Deserialize<string array>(args) with
            | null -> args
            | values ->
                values
                |> Array.map (fun value -> if value.Contains " " then "\"" + value + "\"" else value)
                |> String.concat " "
        with _ -> args

let mcpSummary (thread: Thread) =
    thread.McpBindings
    |> List.map (fun binding ->
        let args = displayArgs binding.Args
        if args = "" then binding.Name + " · " + binding.Command
        else binding.Name + " · " + binding.Command + " " + args)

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

type ConsoleEntry =
    { Id: string
      Kind: string
      Title: string
      Arguments: string
      Status: string
      Output: string }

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
