module Janus.App.Conversation

open Janus.Ahp

type TurnSection =
    { Turn: Turn
      Headline: string
      Blocks: ItemView.Block list
      CanFork: bool
      CanRetry: bool
      CanContinue: bool }

let firstUserText (turn: Turn) =
    turn.Items
    |> List.tryPick (function
        | UserMessage(_, text) -> Some text
        | _ -> None)

let lastAgentText (turn: Turn) =
    turn.Items
    |> List.tryPick (function
        | AgentMessage(_, text) -> Some text
        | _ -> None)
    |> function
        | Some _ ->
            turn.Items
            |> List.choose (function
                | AgentMessage(_, text) -> Some text
                | _ -> None)
            |> List.tryLast
        | None -> None

let isActivityRole (role: ItemRole) =
    match role with
    | Thought | CommandLine | FileEdit | ToolUse | Compact -> true
    | _ -> false

let activitySummary (blocks: ItemView.Block list) =
    let activity = blocks |> List.filter (fun b -> not b.Pending && isActivityRole b.Surface.Role)
    let running = activity |> List.exists (fun b -> b.Surface.Status = "Running" || b.Surface.Status = "InProgress")
    activity.Length, running

let imageRequest (turn: Turn) = GoalProgress.intent turn = Janus.Runtime.ImagePrompt.Intent

let private canRetry (thread: Thread) (turn: Turn) busy =
    not busy && thread.Parent.IsNone
    && (match List.tryLast thread.Turns with
        | Some last when last.Id = turn.Id -> true
        | _ -> false)
    && (turn.Status = Failed || turn.Status = Aborted || turn.Status = Completed)
    && not (imageRequest turn)
    && (firstUserText turn).IsSome

let private canContinue (thread: Thread) (turn: Turn) busy =
    not busy && thread.Parent.IsNone
    && (thread.Turns |> List.tryLast |> Option.exists (fun t -> t.Id = turn.Id))
    && Janus.Host.JanusHost.CanContinue(thread)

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
      CanRetry = canRetry thread turn busy
      CanContinue = canContinue thread turn busy }

let sections (thread: Thread) =
    thread.Turns |> List.map (section thread)

let pending (thread: Thread) =
    match thread.ActiveTurn with
    | None -> []
    | Some turn ->
        turn.Items
        |> List.choose (function
            | Approval(_, id, _, _, ApprovalStatus.Pending) as item when not (System.String.IsNullOrWhiteSpace id) ->
                Some (ItemView.block item true)
            | _ -> None)
