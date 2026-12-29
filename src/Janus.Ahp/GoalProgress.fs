module Janus.Ahp.GoalProgress

open Janus.Ahp

// Only this exact pre-intent desktop request links old Turns. Free text starts a new scope.
[<Literal>]
let LegacyContinue = "继续完成上一个未完成的任务：基于当前工作区已有文件与任务板进度继续推进，无需重做已完成部分，完成后进行验证并汇报结果。"

let private firstInput (turn: Turn) =
    turn.Items |> List.tryPick (function UserMessage(_, text) -> Some text | _ -> None)

let intent (turn: Turn) =
    match turn.Origin |> Option.map _.Intent with
    | Some value when value <> "" -> value
    | _ ->
        match firstInput turn with
        | Some LegacyContinue -> "continue"
        | Some "Compact" when turn.Items |> List.exists (function Compaction _ -> true | _ -> false) -> "compact"
        | _ -> "new"

// Read the completed Turn's own summary. Never reconstruct a past capability
// or a verdict from today's settings, assistant prose or plan labels.
let verificationReview (turn: Turn) =
    let label = function
        | "functional-failure" -> Some "功能检查失败"
        | "functional-pending" -> Some "功能待核实"
        | "layout" -> Some "布局待复核"
        | "visual-failure" -> Some "视觉检查失败"
        | "visual-pending" -> Some "视觉待验收"
        | "environment" -> Some "环境受限"
        | _ -> None
    turn.Items |> List.tryPick (function
        | ToolCall(id,"janus.checks","ReviewNeeded",codes,(CommandStatus.Completed | CommandStatus.Failed),detail)
            when id = turn.Id + ":review" && not (System.String.IsNullOrEmpty codes) ->
            let parts = codes.Split(',')
            let labels = parts |> Array.choose label
            if parts.Length = labels.Length then Some (String.concat " · " labels,detail)
            else None
        | _ -> None)

type Progress =
    { Goal: string
      Attempts: Turn list
      Requirements: PlanStep list
      Current: (string * string * PlanStep list) option
      NeedsReview: bool
      ReviewOnly: bool
      CanContinue: bool }

let private compute (session: Session) =
    let attempts =
        session.Turns
        |> List.fold (fun (acc: Turn list) turn ->
            match intent turn with
            | "compact" -> acc
            | "continue" when not acc.IsEmpty -> turn :: acc
            | _ -> [ turn ]) ([]: Turn list)
        |> List.rev
    let plans =
        attempts
        |> List.collect (fun turn ->
            turn.Items |> List.choose (function
                | Plan(id, title, steps) when not steps.IsEmpty -> Some(id, title, List.map PlanStep.normalize steps)
                | _ -> None))
    let requirements =
        attempts
        |> List.tryPick (fun turn ->
            match turn.Origin with
            | Some origin when not origin.FirstPlan.IsEmpty -> Some origin.FirstPlan
            | _ -> turn.Items |> List.tryPick (function
                    | Plan(_, _, steps) when not steps.IsEmpty -> Some (List.map PlanStep.normalize steps)
                    | _ -> None))
        |> Option.defaultValue []
    let active = List.tryLast plans
    let steps = active |> Option.map (fun (_, _, steps) -> steps) |> Option.defaultValue []
    let unfinished (step: PlanStep) = step.Status <> PlanStepStatus.Completed
    // An ID can be reused by UpdatePlan for a completely different deliverable.
    let missing =
        requirements |> List.exists (fun original ->
            unfinished original &&
            not (steps |> List.exists (fun step -> step.Label = original.Label)))
    let interrupted =
        attempts |> List.tryLast |> Option.exists (fun t -> t.Status = Failed || t.Status = Aborted)
    let unresolved =
        attempts |> List.tryLast |> Option.exists (fun t ->
            (verificationReview t).IsSome || (t.Items |> List.exists (function
                | ToolCall(id, "janus.checks", "ReviewNeeded", _, CommandStatus.Failed, _) -> id.EndsWith(":review")
                | _ -> false)))
    let goal = attempts |> List.tryHead |> Option.bind firstInput |> Option.defaultValue ""
    let remaining = interrupted || missing || List.exists unfinished steps
    { Goal = goal
      Attempts = attempts
      Requirements = requirements
      Current = active
      NeedsReview = missing
      ReviewOnly = unresolved && not remaining
      CanContinue =
        session.ActiveTurn.IsNone && not (System.String.IsNullOrWhiteSpace goal)
        && (remaining || unresolved) }

// Reuse projections for immutable snapshots on composer edits, ticks and per-Turn rendering.
let private cache = System.Runtime.CompilerServices.ConditionalWeakTable<Session,Progress>()

let current (session: Session) =
    cache.GetValue(session, fun snapshot -> compute snapshot)

// Plan completion does not give a verdict. Read the Runtime's optional state,
// leaving old summaries and interrupted attempts intact.
let deliveryStatus (session: Session) =
    let scope = current session
    match scope.Current, List.tryLast scope.Attempts with
    | Some (_,_,steps), Some turn ->
        let review = verificationReview turn |> Option.map fst
        let verdict =
            turn.Items |> List.tryPick (function
                | ToolCall(id,"janus.checks","Evidence",state,CommandStatus.Completed,_) when id = turn.Id + ":evidence" -> Some state
                | _ -> None)
        let doneCount = steps |> List.filter (fun s -> s.Status = PlanStepStatus.Completed) |> List.length
        if doneCount < steps.Length then
            if turn.Status <> Completed then None
            else
                let blocked = steps |> List.filter (fun s -> s.Status = PlanStepStatus.Blocked) |> List.length
                let progress = sprintf "计划 %d/%d" doneCount steps.Length
                let status = if blocked > 0 then sprintf " · %d 阻塞" blocked else " · 未完成"
                match verdict with
                | Some "review" -> Some (progress + status + " · " + defaultArg review "交付待复核")
                | Some "verified" -> Some (progress + status + " · 已声明检查通过")
                | Some "previous" -> Some (progress + status + " · 当前未复测")
                | Some "undeclared" -> Some (progress + status + " · 未声明检查")
                | _ -> None
        elif turn.Status = Failed || turn.Status = Aborted then Some "本轮已中断，验收未完成"
        elif scope.NeedsReview then Some "原目标待核验"
        elif session.ActiveTurn.IsSome then Some "开发已完成，本轮仍在执行或补验"
        elif review.IsSome then review
        elif scope.ReviewOnly || verdict = Some "review" then Some "本轮已结束，仍有待核对项"
        elif verdict = Some "verified" then Some "本轮已结束，已声明检查通过"
        elif verdict = Some "previous" then Some "此前通过，当前未复测"
        elif verdict = Some "undeclared" then Some "开发已完成，未声明检查"
        else None
    | _ -> None
