module Janus.Ahp.Reducer

open Janus.Ahp

let private replaceThread (session: Session) (thread: Thread) =
    { session with
        Threads =
            session.Threads
            |> List.map (fun existing -> if existing.Id = thread.Id then thread else existing) }

let private replaceTurn (thread: Thread) (turn: Turn) =
    { thread with
        Turns =
            thread.Turns
            |> List.map (fun existing -> if existing.Id = turn.Id then turn else existing) }

let private requireThread (session: Session) threadId =
    match session.TryThread threadId with
    | Some thread -> Ok thread
    | None -> Error(ThreadNotFound threadId)

let private requireTurn (thread: Thread) turnId =
    match thread.Turns |> List.tryFind (fun turn -> turn.Id = turnId) with
    | Some turn -> Ok turn
    | None -> Error(TurnNotFound(thread.Id, turnId))

let private applyApproval (turn: Turn) approvalId (status: ApprovalStatus) : Result<Turn, ReduceError> =
    let mutable foundPending = false

    let items =
        turn.Items
        |> List.map (fun item ->
            match item with
            | Approval(id, currentId, kind, summary, ApprovalStatus.Pending) when currentId = approvalId ->
                foundPending <- true
                Approval(id, currentId, kind, summary, status)
            | other -> other)

    if foundPending then Ok { turn with Items = items } else Error(ApprovalNotPending approvalId)

let reduce (session: Session) (action: Action) : Result<Session, ReduceError> =
    match action with
    | ThreadCreated(threadId, title, workspace) ->
        match session.TryThread threadId with
        | Some _ -> Ok session
        | None ->
            let thread = { Id = threadId; Title = title; Workspace = workspace; Turns = [] }
            Ok { session with Threads = session.Threads @ [ thread ] }

    | TurnStarted(threadId, turnId, userText) ->
        requireThread session threadId
        |> Result.bind (fun (thread: Thread) ->
            match thread.ActiveTurn with
            | Some active when active.Id <> turnId -> Error(TurnAlreadyActive threadId)
            | Some _ -> Ok session
            | None ->
                let turn =
                    { Id = turnId
                      Status = TurnStatus.InProgress
                      Items = [ UserMessage(turnId + ":user", userText) ] }
                Ok(replaceThread session { thread with Turns = thread.Turns @ [ turn ] }))

    | ItemUpserted(threadId, turnId, item) ->
        requireThread session threadId
        |> Result.bind (fun thread -> requireTurn thread turnId |> Result.map (fun turn -> thread, turn))
        |> Result.bind (fun (thread, turn) ->
            if turn.Status <> TurnStatus.InProgress then
                Error(TurnNotActive(threadId, turnId))
            else
                Ok(replaceThread session (replaceTurn thread { turn with Items = Item.upsert turn.Items item })))

    | ApprovalResolved(threadId, turnId, approvalId, decision) ->
        requireThread session threadId
        |> Result.bind (fun thread -> requireTurn thread turnId |> Result.map (fun turn -> thread, turn))
        |> Result.bind (fun (thread, turn) ->
            if turn.Status <> TurnStatus.InProgress then
                Error(TurnNotActive(threadId, turnId))
            else
                let status =
                    match decision with
                    | Accept -> ApprovalStatus.Accepted
                    | Decline -> ApprovalStatus.Declined
                    | AcceptForSession -> ApprovalStatus.AcceptedForSession
                applyApproval turn approvalId status
                |> Result.map (fun updated -> replaceThread session (replaceTurn thread updated)))

    | ApprovalDiscarded(threadId, turnId, approvalId) ->
        requireThread session threadId
        |> Result.bind (fun thread -> requireTurn thread turnId |> Result.map (fun turn -> thread, turn))
        |> Result.bind (fun (thread, turn) ->
            applyApproval turn approvalId ApprovalStatus.Declined
            |> Result.map (fun updated -> replaceThread session (replaceTurn thread updated)))

    | TurnCompleted(threadId, turnId) ->
        requireThread session threadId
        |> Result.bind (fun thread -> requireTurn thread turnId |> Result.map (fun turn -> thread, turn))
        |> Result.map (fun (thread, turn) ->
            replaceThread session (replaceTurn thread { turn with Status = TurnStatus.Completed }))

    | TurnFailed(threadId, turnId, _) ->
        requireThread session threadId
        |> Result.bind (fun thread -> requireTurn thread turnId |> Result.map (fun turn -> thread, turn))
        |> Result.map (fun (thread, turn) ->
            replaceThread session (replaceTurn thread { turn with Status = TurnStatus.Failed }))

    | TurnAborted(threadId, turnId) ->
        requireThread session threadId
        |> Result.bind (fun thread -> requireTurn thread turnId |> Result.map (fun turn -> thread, turn))
        |> Result.bind (fun (thread, turn) ->
            if turn.Status <> TurnStatus.InProgress then
                Error(TurnNotActive(threadId, turnId))
            else
                Ok(replaceThread session (replaceTurn thread { turn with Status = TurnStatus.Aborted })))

let apply session action =
    match reduce session action with
    | Ok next -> next
    | Error _ -> session

let replay actions =
    (Session.empty, actions) ||> List.fold apply



