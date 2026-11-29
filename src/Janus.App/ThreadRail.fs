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
      Pinned: bool
      Archived: bool
      Selected: bool }

type ModeChoice =
    { Id: string
      Label: string }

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

let row (session: Session) selectedId (thread: Thread) : Row =
    { Id = thread.Id
      Title = thread.Title
      Mode = thread.Mode
      Label = ThreadLabel.threadLabel session thread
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
