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

let private canRetry (session: Session) (turn: Turn) busy =
    not busy && session.Parent.IsNone
    && (match List.tryLast session.Turns with
        | Some last when last.Id = turn.Id -> true
        | _ -> false)
    && (turn.Status = Failed || turn.Status = Aborted || turn.Status = Completed)
    && not (imageRequest turn)
    && (firstUserText turn).IsSome

let private canContinue (session: Session) (turn: Turn) busy =
    not busy && session.Parent.IsNone
    && (session.Turns |> List.tryLast |> Option.exists (fun t -> t.Id = turn.Id))
    && Janus.Host.JanusHost.CanContinue(session)

// Only collapse a byte-for-byte copy of the runtime's Evidence Item.
// Assistant headings alone cannot authorize hiding arbitrary Markdown.
let private displayBlock evidence review (block: ItemView.Block) =
    match evidence with
    | Some (state,(detail:string)) when block.Surface.Role = AgentText && detail.Length > 0 ->
        let text = block.Surface.Detail
        let marker = "**Janus 验证状态**\n\n"
        let offset = text.Length - detail.Length - marker.Length
        if offset < 0 || not (text.EndsWith(detail,System.StringComparison.Ordinal))
           || System.String.CompareOrdinal(text,offset,marker,0,marker.Length) <> 0 then block
        else
            let first = detail.Split('\n',2)[0]
            let limits =
                [ if state = "review" then defaultArg review "仍有检查或需求待核实。"
                  if detail.Contains("业务效果未核实") then "受控输入后的业务效果未核实。"
                  if detail.Contains("未找到对应断言") then "部分行为缺少对应断言。"
                  if detail.Contains("此前通过，未复测") then "另有历史检查未复测。"
                  if detail.Contains("未获授权") || detail.Contains("未获批准") then "部分操作未获授权。"
                  if detail.Contains("参数错误") then "有调用因参数错误未执行。"
                  if detail.Contains("测试修订已确认") then "测试修订已确认，不代表产品修复。"
                  if detail.Contains("已移除本轮新建目标") then "已移除的新建目标仅保留历史记录。" ]
            let summary = String.concat "\n\n" ([first] @ limits @ ["完整验证记录见轨迹。"])
            { block with Surface = { block.Surface with Detail = text.Substring(0,offset) + marker + summary } }
    | _ -> block

let section (session: Session) (turn: Turn) : TurnSection =
    let busy = session.ActiveTurn.IsSome
    let actionable =
        match session.ActiveTurn with
        | Some current when current.Id = turn.Id -> true
        | _ -> false
    let evidence = turn.Items |> List.tryPick (function
        | ToolCall(_, "janus.checks", "Evidence", state, CommandStatus.Completed, detail) -> Some (state,detail)
        | _ -> None)
    let review = GoalProgress.verificationReview turn |> Option.map snd
    { Turn = turn
      Headline = TurnRow.headline turn
      Blocks = turn.Items |> List.map (fun item -> ItemView.block item actionable |> displayBlock evidence review)
      CanFork = not busy && turn.Status = Completed
      CanRetry = canRetry session turn busy
      CanContinue = canContinue session turn busy }

let sections (session: Session) =
    session.Turns |> List.map (section session)

let pending (session: Session) =
    match session.ActiveTurn with
    | None -> []
    | Some turn ->
        turn.Items
        |> List.choose (function
            | Approval(_, id, _, _, ApprovalStatus.Pending) as item when not (System.String.IsNullOrWhiteSpace id) ->
                Some (ItemView.block item true)
            | _ -> None)
