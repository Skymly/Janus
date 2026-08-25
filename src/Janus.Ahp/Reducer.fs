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

let private remapId threadId oldId = threadId + ":" + oldId

let private remapItem threadId item =
    let mapId = remapId threadId

    match item with
    | UserMessage(id, text) -> UserMessage(mapId id, text)
    | AgentMessage(id, text) -> AgentMessage(mapId id, text)
    | Reasoning(id, text) -> Reasoning(mapId id, text)
    | CommandExecution(id, command, status, output) -> CommandExecution(mapId id, command, status, output)
    | FileChange(id, path, patch, status) -> FileChange(mapId id, path, patch, status)
    | Approval(id, approvalId, kind, summary, status) ->
        Approval(mapId id, mapId approvalId, kind, summary, status)

let private remapTurn threadId (turn: Turn) : Turn =
    { Id = remapId threadId turn.Id
      Status = turn.Status
      Items = turn.Items |> List.map (remapItem threadId) }

let private prefixThrough turnId (turns: Turn list) : Turn list option =
    let rec loop (acc: Turn list) (rest: Turn list) =
        match rest with
        | [] -> None
        | turn :: _ when turn.Id = turnId -> Some(List.rev (turn :: acc))
        | turn :: tail -> loop (turn :: acc) tail

    loop [] turns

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
    | ThreadCreated(threadId, title, workspace, mode) ->
        match session.TryThread threadId with
        | Some _ -> Ok session
        | None ->
            let thread =
                { Id = threadId
                  Title = title
                  Workspace = workspace
                  Mode = if System.String.IsNullOrWhiteSpace mode then "coding" else mode
                  ForkedFrom = None
                  Turns = [] }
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

    | ThreadForked(threadId, sourceThreadId, sourceTurnId) ->
        match session.TryThread threadId with
        | Some _ -> Ok session
        | None ->
            requireThread session sourceThreadId
            |> Result.bind (fun source ->
                match source.ActiveTurn with
                | Some _ -> Error(TurnAlreadyActive sourceThreadId)
                | None ->
                    match prefixThrough sourceTurnId source.Turns with
                    | None -> Error(TurnNotFound(sourceThreadId, sourceTurnId))
                    | Some prefix ->
                        let thread =
                            { Id = threadId
                              Title = source.Title
                              Workspace = source.Workspace
                              Mode = source.Mode
                              ForkedFrom = Some sourceThreadId
                              Turns = List.map (remapTurn threadId) prefix }
                        Ok { session with Threads = session.Threads @ [ thread ] })

    | ThreadRolledBack(threadId, count) ->
        requireThread session threadId
        |> Result.bind (fun thread ->
            match thread.ActiveTurn with
            | Some _ -> Error(TurnAlreadyActive threadId)
            | None when count > thread.Turns.Length -> Error(CannotRollbackPastStart threadId)
            | None when count < 1 -> Ok session
            | None ->
                let kept = List.take (thread.Turns.Length - count) thread.Turns
                Ok(replaceThread session { thread with Turns = kept }))

let apply session action =
    match reduce session action with
    | Ok next -> next
    | Error _ -> session

let replay actions =
    (Session.empty, actions) ||> List.fold apply


