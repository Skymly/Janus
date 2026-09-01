module Janus.App.Conversation

open Janus.Ahp

type TurnSection =
    { Turn: Turn
      Headline: string
      Blocks: ItemView.Block list
      CanFork: bool
      CanRetry: bool }

let firstUserText (turn: Turn) =
    turn.Items
    |> List.tryPick (function
        | UserMessage(_, text) -> Some text
        | _ -> None)

let private canRetry (thread: Thread) (turn: Turn) busy =
    not busy
    && (match List.tryLast thread.Turns with
        | Some last when last.Id = turn.Id -> true
        | _ -> false)
    && (turn.Status = Failed || turn.Status = Aborted || turn.Status = Completed)
    && (firstUserText turn).IsSome

let section (thread: Thread) (turn: Turn) : TurnSection =
    let busy = thread.ActiveTurn.IsSome
    let actionable =
        match thread.ActiveTurn with
        | Some current when current.Id = turn.Id -> true
        | _ -> false
    { Turn = turn
      Headline = TurnRow.headline turn
      Blocks = turn.Items |> List.map (fun item -> ItemView.block item actionable)
      CanFork = not busy && turn.Status = Completed
      CanRetry = canRetry thread turn busy }

let sections (thread: Thread) =
    thread.Turns |> List.map (section thread)

let pending (thread: Thread) =
    sections thread
    |> List.collect (fun section -> section.Blocks)
    |> List.filter (fun block -> block.Pending)
