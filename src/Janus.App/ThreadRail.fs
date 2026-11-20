module Janus.App.ThreadRail

open System
open Janus.Ahp

type Row =
    { Id: string
      Title: string
      Mode: string
      Label: string
      Running: bool
      Queued: bool
      Selected: bool }

type ModeChoice =
    { Id: string
      Label: string }

type Marks =
    { Pinned: Set<string>
      Archived: Set<string>
      ShowArchived: bool }

let modes =
    [ { Id = "coding"; Label = "Coding" }
      { Id = "cowork"; Label = "CoWork" }
      { Id = "external"; Label = "External" } ]

let modeIds = modes |> List.map (fun mode -> mode.Id)

let modeLabel mode =
    match modes |> List.tryFind (fun item -> item.Id = mode) with
    | Some item -> item.Label
    | None -> mode

let emptyMarks =
    { Pinned = Set.empty
      Archived = Set.empty
      ShowArchived = false }

let isPinned (marks: Marks) id = Set.contains id marks.Pinned

let isArchived (marks: Marks) id = Set.contains id marks.Archived

let togglePin id (marks: Marks) =
    if isPinned marks id then { marks with Pinned = Set.remove id marks.Pinned }
    else { marks with Pinned = Set.add id marks.Pinned }

let toggleArchive id (marks: Marks) =
    if isArchived marks id then { marks with Archived = Set.remove id marks.Archived }
    else { marks with Archived = Set.add id marks.Archived }

let forget id (marks: Marks) =
    { marks with
        Pinned = Set.remove id marks.Pinned
        Archived = Set.remove id marks.Archived }

let pinLabel pinned = if pinned then "Unpin" else "Pin"

let archiveLabel archived = if archived then "Unarchive" else "Archive"

let archivedViewLabel showArchived =
    if showArchived then "Default" else "Archived"

let markText (marks: Marks) id =
    if isPinned marks id then "pinned" else ""

let row (session: Session) selectedId (thread: Thread) : Row =
    { Id = thread.Id
      Title = thread.Title
      Mode = thread.Mode
      Label = ThreadLabel.threadLabel session thread
      Running = thread.ActiveTurn.IsSome
      Queued = not thread.QueuedText.IsEmpty
      Selected = selectedId = Some thread.Id }

let matches (filter: string) (thread: Thread) =
    let needle = filter.Trim()
    needle = ""
    || thread.Title.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0

let private visible (marks: Marks) (thread: Thread) =
    Set.contains thread.Id marks.Archived = marks.ShowArchived

let private pinRank (marks: Marks) (thread: Thread) =
    if isPinned marks thread.Id then 0 else 1

let rows (session: Session) selectedId filter (marks: Marks) =
    session.Threads
    |> List.filter (fun thread -> visible marks thread && matches filter thread)
    |> List.sortBy (pinRank marks)
    |> List.map (row session selectedId)

let badge (row: Row) =
    if row.Running then "running"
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
