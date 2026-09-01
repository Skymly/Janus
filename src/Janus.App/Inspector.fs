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

let lastCompleted (thread: Thread) =
    thread.Turns |> List.tryFindBack (fun turn -> turn.Status = Completed)

let mcpSummary (thread: Thread) =
    thread.McpBindings
    |> List.map (fun binding ->
        if binding.Args = "" then binding.Name + " · " + binding.Command
        else binding.Name + " · " + binding.Command + " " + binding.Args)
