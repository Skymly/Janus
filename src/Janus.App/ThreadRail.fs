module Janus.App.ThreadRail

open Janus.Ahp

type Row =
    { Id: string
      Title: string
      Mode: string
      Label: string
      Running: bool
      Queued: bool
      Selected: bool }

let row (session: Session) selectedId (thread: Thread) : Row =
    { Id = thread.Id
      Title = thread.Title
      Mode = thread.Mode
      Label = ThreadLabel.threadLabel session thread
      Running = thread.ActiveTurn.IsSome
      Queued = not thread.QueuedText.IsEmpty
      Selected = selectedId = Some thread.Id }

let rows (session: Session) selectedId =
    session.Threads |> List.map (row session selectedId)

let badge (row: Row) =
    if row.Running then "running"
    elif row.Queued then "queued"
    else ""
