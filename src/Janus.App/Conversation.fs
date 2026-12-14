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

let private canRetry (thread: Thread) (turn: Turn) busy =
    not busy
    && (match List.tryLast thread.Turns with
        | Some last when last.Id = turn.Id -> true
        | _ -> false)
    && (turn.Status = Failed || turn.Status = Aborted || turn.Status = Completed)
    && (firstUserText turn).IsSome

let private isStepCompleted (s: PlanStep) =
    if s.Status = PlanStepStatus.Completed then
        true
    else
        let t = s.Label.TrimStart()
        t.StartsWith("- [x]", System.StringComparison.OrdinalIgnoreCase)
        || t.StartsWith("* [x]", System.StringComparison.OrdinalIgnoreCase)
        || t.StartsWith("[x]", System.StringComparison.OrdinalIgnoreCase)

let private hasUnfinishedPlan (thread: Thread) =
    thread.Turns
    |> List.collect (fun t -> t.Items)
    |> List.choose (function
        | Plan(_, _, steps) when not steps.IsEmpty -> Some steps
        | _ -> None)
    |> List.tryLast
    |> Option.map (List.exists (fun s -> not (isStepCompleted s)))
    |> Option.defaultValue false

let private canContinue (thread: Thread) (turn: Turn) busy =
    not busy
    && (match List.tryLast thread.Turns with
        | Some last when last.Id = turn.Id -> true
        | _ -> false)
    && (turn.Status = Failed
        || turn.Status = Aborted
        || (turn.Status = Completed && hasUnfinishedPlan thread))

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
    sections thread
    |> List.collect (fun section -> section.Blocks)
    |> List.filter (fun block -> block.Pending)
