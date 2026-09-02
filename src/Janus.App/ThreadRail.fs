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

let modes =
    [ { Id = "coding"; Label = "Coding" }
      { Id = "cowork"; Label = "CoWork" }
      { Id = "external"; Label = "External" } ]

let modeIds = modes |> List.map (fun mode -> mode.Id)

let modeLabel mode =
    match modes |> List.tryFind (fun item -> item.Id = mode) with
    | Some item -> item.Label
    | None -> mode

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

let rows (session: Session) selectedId filter =
    session.Threads
    |> List.filter (matches filter)
    |> List.map (row session selectedId)

let badge (row: Row) =
    if row.Running then "running"
    elif row.Queued then "queued"
    else ""

let canDelete (row: Row) = not row.Running
