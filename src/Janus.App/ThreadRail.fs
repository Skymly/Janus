module Janus.App.ThreadRail

open System
open System.IO
open Janus.Ahp

type Row =
    { Id: string
      Title: string
      Mode: string
      Label: string
      Workspace: string
      WorkspaceName: string
      TurnCount: int
      HasPendingApproval: bool
      IsFork: bool
      Running: bool
      Queued: bool
      Pinned: bool
      Archived: bool
      Selected: bool }

type ModeChoice =
    { Id: string
      Label: string }

type WorkspaceGroup =
    { Key: string
      Name: string
      FullPath: string
      Rows: Row list }

let modes =
    [ { Id = "coding"; Label = "Coding" }
      { Id = "cowork"; Label = "CoWork" }
      { Id = "external"; Label = "External" } ]

let modeIds = modes |> List.map (fun mode -> mode.Id)

let modeLabel mode =
    match modes |> List.tryFind (fun item -> item.Id = mode) with
    | Some item -> item.Label
    | None -> mode

let pinLabel pinned = if pinned then "Unpin" else "Pin"

let archiveLabel archived = if archived then "Unarchive" else "Archive"

let archivedViewLabel showArchived =
    if showArchived then "Default" else "Archived"

let markText (row: Row) =
    if row.Pinned then "pinned" else ""

let workspaceName (workspace: string) (mode: string) =
    let trimmed = (if String.IsNullOrEmpty workspace then "" else workspace).Trim().TrimEnd('\\', '/')
    if trimmed = "" then
        if String.Equals(mode, "cowork", StringComparison.OrdinalIgnoreCase) then "CoWork"
        else "Default"
    else
        let leaf = Path.GetFileName trimmed
        if String.IsNullOrWhiteSpace leaf then trimmed else leaf

let private hasPendingApproval (thread: Thread) =
    match thread.ActiveTurn with
    | None -> false
    | Some turn ->
        turn.Items
        |> List.exists (function
            | Approval(_, _, _, _, ApprovalStatus.Pending) -> true
            | _ -> false)

let row (session: Session) selectedId (thread: Thread) : Row =
    { Id = thread.Id
      Title = thread.Title
      Mode = thread.Mode
      Label = ThreadLabel.threadLabel session thread
      Workspace = thread.Workspace
      WorkspaceName = workspaceName thread.Workspace thread.Mode
      TurnCount = thread.Turns.Length
      HasPendingApproval = hasPendingApproval thread
      IsFork = thread.ForkedFrom.IsSome
      Running = thread.ActiveTurn.IsSome
      Queued = not thread.QueuedText.IsEmpty
      Pinned = thread.Pinned
      Archived = thread.Archived
      Selected = selectedId = Some thread.Id }

let matches (filter: string) (thread: Thread) =
    let needle = filter.Trim()
    needle = ""
    || thread.Title.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0

let rows (session: Session) selectedId filter showArchived =
    session.Threads
    |> List.filter (fun thread -> thread.Archived = showArchived && matches filter thread)
    |> List.sortBy (fun thread -> if thread.Pinned then 0 else 1)
    |> List.map (row session selectedId)

let filterByMode (modeFilter: string option) (items: Row list) =
    match modeFilter with
    | None -> items
    | Some mode when String.IsNullOrWhiteSpace mode -> items
    | Some mode ->
        items
        |> List.filter (fun item -> String.Equals(item.Mode, mode, StringComparison.OrdinalIgnoreCase))

let groupByWorkspace (items: Row list) : Row list * WorkspaceGroup list =
    let pinned = items |> List.filter (fun item -> item.Pinned)
    let unpinned = items |> List.filter (fun item -> not item.Pinned)
    let groups =
        unpinned
        |> List.groupBy (fun item ->
            let norm = (if String.IsNullOrEmpty item.Workspace then "" else item.Workspace).Trim().TrimEnd('\\', '/')
            if norm = "" then
                "mode:" + item.Mode.ToLowerInvariant()
            else
                norm.ToLowerInvariant())
        |> List.map (fun (key, groupRows) ->
            let first = groupRows.Head
            { Key = key
              Name = first.WorkspaceName
              FullPath = first.Workspace
              Rows = groupRows })
        |> List.sortBy (fun g -> g.Name.ToLowerInvariant(), g.Key)
    pinned, groups

let badge (row: Row) =
    if row.HasPendingApproval then "approval"
    elif row.Running then "running"
    elif row.Queued then "queued"
    else ""

let canDelete (row: Row) = not row.Running

let neighbor (rows: Row list) selectedId direction =
    match rows with
    | [] -> None
    | _ ->
        let current =
            selectedId
            |> Option.bind (fun id -> rows |> List.tryFindIndex (fun row -> row.Id = id))
        let index =
            match current, direction with
            | None, n when n < 0 -> rows.Length - 1
            | None, _ -> 0
            | Some i, n when n < 0 -> (i - 1 + rows.Length) % rows.Length
            | Some i, _ -> (i + 1) % rows.Length
        Some rows[index].Id
