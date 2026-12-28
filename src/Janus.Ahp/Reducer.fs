module Janus.Ahp.Reducer

open Janus.Ahp

let private replaceSession (hostState: HostState) (session: Session) =
    { hostState with
        Sessions =
            hostState.Sessions
            |> List.map (fun existing -> if existing.Id = session.Id then session else existing) }

let private replaceTurn (session: Session) (turn: Turn) =
    { session with
        Turns =
            session.Turns
            |> List.map (fun existing -> if existing.Id = turn.Id then turn else existing) }

let private requireSession (hostState: HostState) sessionId =
    match hostState.TrySession sessionId with
    | Some session -> Ok session
    | None -> Error(SessionNotFound sessionId)

let private requireTurn (session: Session) turnId =
    match session.Turns |> List.tryFind (fun turn -> turn.Id = turnId) with
    | Some turn -> Ok turn
    | None -> Error(TurnNotFound(session.Id, turnId))

let private remapId sessionId oldId = sessionId + ":" + oldId

let private changesetId sessionId turnId = turnId + ":changeset"

let private upsertChangesetFile workspace (files: ChangesetFile list) (file: ChangesetFile) =
    let rec loop acc found rest =
        match rest with
        | [] -> if found then List.rev acc else List.rev (file :: acc)
        | head :: tail when WorkspaceFile.key workspace head.Path = WorkspaceFile.key workspace file.Path -> loop ({ file with Path = head.Path } :: acc) true tail
        | head :: tail -> loop (head :: acc) found tail

    loop [] false files

let private applyFileChange (hostState: HostState) workspace sessionId turnId path patch status =
    let id = changesetId sessionId turnId
    let file = { Path = WorkspaceFile.display workspace path; Patch = patch; Status = status }

    let rec loop acc found rest =
        match rest with
        | [] ->
            if found then List.rev acc
            else List.rev ({ Id = id; SessionId = sessionId; TurnId = turnId; Files = [ file ] } :: acc)
        | head :: tail when head.SessionId = sessionId && head.TurnId = turnId ->
            loop ({ head with Files = upsertChangesetFile workspace head.Files file } :: acc) true tail
        | head :: tail -> loop (head :: acc) found tail

    { hostState with Changesets = loop [] false hostState.Changesets }

let private remapChangeset sessionId (changeset: Changeset) : Changeset =
    { Id = remapId sessionId changeset.Id
      SessionId = sessionId
      TurnId = remapId sessionId changeset.TurnId
      Files = changeset.Files }

let private remapItem sessionId item =
    let mapId = remapId sessionId

    match item with
    | UserMessage(id, text) -> UserMessage(mapId id, text)
    | AgentMessage(id, text) -> AgentMessage(mapId id, text)
    | Reasoning(id, text) -> Reasoning(mapId id, text)
    | CommandExecution(id, command, status, output) -> CommandExecution(mapId id, command, status, output)
    | FileChange(id, path, patch, status) -> FileChange(mapId id, path, patch, status)
    | Approval(id, approvalId, kind, summary, status) ->
        Approval(mapId id, mapId approvalId, kind, summary, status)
    | Plan(id, title, steps) -> Plan(mapId id, title, steps)
    | ModelAttempt(id, phase, metadata, status, summary) ->
        ModelAttempt(mapId id, phase, metadata, status, summary)
    | ToolCall(id, server, name, arguments, status, output) ->
        ToolCall(mapId id, server, name, arguments, status, output)
    | Compaction(id, summary, compactedThroughTurnId) ->
        Compaction(mapId id, summary, mapId compactedThroughTurnId)

let private remapTurn sessionId (turn: Turn) : Turn =
    { Id = remapId sessionId turn.Id
      Status = turn.Status
      Items = turn.Items |> List.map (remapItem sessionId)
      Error = turn.Error
      Usage = turn.Usage
      Origin = turn.Origin }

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


let private titleFromUserText (userText: string) =
    let oneLine =
        userText.Replace("\r", "").Replace("\n", "").Trim()
    if oneLine.Length <= 60 then oneLine
    else oneLine.Substring(0, 60)

let private touch (ts: int64 option) (session: Session) =
    match ts with
    | Some now -> { session with UpdatedAtUtc = Some now }
    | None -> session

let private pendingQueueInputs (session: Session) =
    session.Inputs
    |> List.filter (fun input ->
        input.Kind = SessionInputKind.Queue && input.Status = SessionInputStatus.Pending)

let private syncQueueProjection (session: Session) =
    { session with
        QueuedText = pendingQueueInputs session |> List.map _.Text }

let private legacyQueueInputId (session: Session) =
    session.Id + ":legacy-queue:" + string session.Inputs.Length

let private replaceInputStatus (session: Session) inputId status =
    let mutable found = false
    let inputs =
        session.Inputs
        |> List.map (fun input ->
            if input.Id <> inputId then
                input
            else
                found <- true
                match input.Status, status with
                | SessionInputStatus.Cancelled, SessionInputStatus.Delivered
                | SessionInputStatus.Delivered, SessionInputStatus.Cancelled -> input
                | _ -> { input with Status = status })

    if found then
        Ok(syncQueueProjection { session with Inputs = inputs })
    else
        Error(InputNotFound(session.Id, inputId))

let canSwitchModeInPlace (session: Session) =
    session.Turns.IsEmpty && session.QueuedText.IsEmpty && session.Parent.IsNone && session.ForkedFrom.IsNone

let rec reduceAt (timestampUtc: int64 option) (hostState: HostState) (action: Action) : Result<HostState, ReduceError> =
    match action with
    | SessionCreated(sessionId, title, workspace, mode) ->
        match hostState.TrySession sessionId with
        | Some _ -> Ok hostState
        | None ->
            let session : Session =
                { Id = sessionId
                  Title = title
                  Workspace = workspace
                  Mode = if System.String.IsNullOrWhiteSpace mode then "coding" else mode
                  WorkMode = None
                  ApprovalPolicy = None
                  Model = None
                  ThinkingLevel = None
                  ContextWindowTokens = None
                  FastMode = None
                  Pinned = false
                  Archived = false
                  ForkedFrom = None
                  Parent = None
                  CreatedAtUtc = timestampUtc
                  UpdatedAtUtc = timestampUtc
                  Turns = []
                  QueuedText = []
                  Inputs = []
                  McpBindings = []
                  ForgottenKinds = [] }
            Ok { hostState with Sessions = hostState.Sessions @ [ session ] }

    | SubagentSessionCreated(sessionId, title, workspace, mode, parent) ->
        match hostState.TrySession sessionId with
        | Some _ -> Ok hostState
        | None ->
            let session : Session =
                { Id = sessionId
                  Title = title
                  Workspace = workspace
                  Mode = if System.String.IsNullOrWhiteSpace mode then "coding" else mode
                  WorkMode = None
                  ApprovalPolicy = None
                  Model = None
                  ThinkingLevel = None
                  ContextWindowTokens = None
                  FastMode = None
                  Pinned = false
                  Archived = false
                  ForkedFrom = None
                  Parent = Some parent
                  CreatedAtUtc = timestampUtc
                  UpdatedAtUtc = timestampUtc
                  Turns = []
                  QueuedText = []
                  Inputs = []
                  McpBindings = []
                  ForgottenKinds = [] }
            Ok { hostState with Sessions = hostState.Sessions @ [ session ] }

    | TurnStartedFromInput(sessionId, turnId, userText, intent, build, inputId) ->
        // One durable frame ties the input to its Turn even if the Host stops here.
        reduceAt timestampUtc hostState (SessionInputDelivered(sessionId, inputId))
        |> Result.bind (fun next -> reduceAt timestampUtc next (TurnStartedWithIntent(sessionId, turnId, userText, intent, build)))

    | TurnStartedWithIntent(sessionId, turnId, userText, _, _)
    | TurnStarted(sessionId, turnId, userText) ->
        requireSession hostState sessionId
        |> Result.bind (fun (session: Session) ->
            match session.ActiveTurn with
            | Some active when active.Id <> turnId -> Error(TurnAlreadyActive sessionId)
            | Some _ -> Ok hostState
            | None ->
                let turn =
                    { Id = turnId
                      Status = TurnStatus.InProgress
                      Items = [ UserMessage(turnId + ":user", userText) ]
                      Error = None
                      Usage = None
                      Origin =
                        match action with
                        | TurnStartedWithIntent(_, _, _, intent, build) -> Some { TurnOrigin.empty with Intent = intent; Build = build }
                        | _ -> None }
                let titled =
                    if System.String.IsNullOrWhiteSpace session.Title || session.Title = "Thread" then
                        titleFromUserText userText
                    else
                        session.Title
                let nextFocus =
                    if session.Parent.IsSome then hostState.FocusedSessionId
                    else Some sessionId
                Ok
                    { replaceSession hostState (touch timestampUtc { session with Title = titled; Turns = session.Turns @ [ turn ] }) with
                        FocusedSessionId = nextFocus })

    | ItemUpserted(sessionId, turnId, item) ->
        requireSession hostState sessionId
        |> Result.bind (fun session -> requireTurn session turnId |> Result.map (fun turn -> session, turn))
        |> Result.bind (fun (session, turn) ->
            if turn.Status <> TurnStatus.InProgress then
                Error(TurnNotActive(sessionId, turnId))
            else
                let origin =
                    match item with
                    | Plan(_, _, steps) when not steps.IsEmpty ->
                        let initial = defaultArg turn.Origin TurnOrigin.empty
                        let next = List.map PlanStep.normalize steps
                        let labels = next |> List.map _.Label |> Set.ofList
                        // TaskCreate appends incrementally. Freeze scope when an open deliverable disappears.
                        if initial.FirstPlan |> List.forall (fun s -> s.Status = PlanStepStatus.Completed || labels.Contains s.Label) then
                            Some { initial with FirstPlan = next }
                        else turn.Origin
                    | _ -> turn.Origin
                let updatedSession =
                    touch timestampUtc (replaceTurn session { turn with Items = Item.upsert turn.Items item; Origin = origin })
                let next = replaceSession hostState updatedSession
                match item with
                | FileChange(_, path, patch, FileChangeStatus.Applied) when not (System.String.IsNullOrWhiteSpace path) ->
                    Ok(applyFileChange next session.Workspace sessionId turnId path patch FileChangeStatus.Applied)
                | _ -> Ok next)

    | ApprovalResolved(sessionId, turnId, approvalId, decision) ->
        requireSession hostState sessionId
        |> Result.bind (fun session -> requireTurn session turnId |> Result.map (fun turn -> session, turn))
        |> Result.bind (fun (session, turn) ->
            if turn.Status <> TurnStatus.InProgress then
                Error(TurnNotActive(sessionId, turnId))
            else
                let status =
                    match decision with
                    | Accept -> ApprovalStatus.Accepted
                    | Decline -> ApprovalStatus.Declined
                    | AcceptForTurn -> ApprovalStatus.AcceptedForTurn
                    | AcceptForSession -> ApprovalStatus.AcceptedForSession
                applyApproval turn approvalId status
                |> Result.map (fun updated ->
                    let next = replaceTurn session updated
                    let next =
                        match decision with
                        | AcceptForTurn | AcceptForSession ->
                            let kind =
                                turn.Items
                                |> List.tryPick (function
                                    | Approval(_, currentId, kind, _, ApprovalStatus.Pending) when currentId = approvalId ->
                                        Some kind
                                    | _ -> None)
                            match kind with
                            | Some granted ->
                                { next with ForgottenKinds = SessionGrants.remember next.ForgottenKinds (if decision = AcceptForTurn then "turn:" + granted else granted) }
                            | None -> next
                        | _ -> next
                    replaceSession hostState (touch timestampUtc next)))

    | ApprovalDiscarded(sessionId, turnId, approvalId) ->
        requireSession hostState sessionId
        |> Result.bind (fun session -> requireTurn session turnId |> Result.map (fun turn -> session, turn))
        |> Result.bind (fun (session, turn) ->
            applyApproval turn approvalId ApprovalStatus.Declined
            |> Result.map (fun updated -> replaceSession hostState (touch timestampUtc (replaceTurn session updated))))

    | TurnCompleted(sessionId, turnId) ->
        requireSession hostState sessionId
        |> Result.bind (fun session -> requireTurn session turnId |> Result.map (fun turn -> session, turn))
        |> Result.map (fun (session, turn) ->
            replaceSession hostState (touch timestampUtc (replaceTurn session { turn with Status = TurnStatus.Completed; Error = None })))

    | TurnFailed(sessionId, turnId, error) ->
        requireSession hostState sessionId
        |> Result.bind (fun session -> requireTurn session turnId |> Result.map (fun turn -> session, turn))
        |> Result.map (fun (session, turn) ->
            replaceSession hostState (touch timestampUtc (replaceTurn session { turn with Status = TurnStatus.Failed; Error = Some error })))

    | TurnAborted(sessionId, turnId, error) ->
        requireSession hostState sessionId
        |> Result.bind (fun session -> requireTurn session turnId |> Result.map (fun turn -> session, turn))
        |> Result.bind (fun (session, turn) ->
            if turn.Status <> TurnStatus.InProgress then
                Error(TurnNotActive(sessionId, turnId))
            else
                let reason = if System.String.IsNullOrEmpty error then None else Some error
                Ok(replaceSession hostState (touch timestampUtc (replaceTurn session { turn with Status = TurnStatus.Aborted; Error = reason }))))

    | TurnUsageUpdated(sessionId, turnId, usage) ->
        requireSession hostState sessionId
        |> Result.bind (fun session -> requireTurn session turnId |> Result.map (fun turn -> session, turn))
        |> Result.map (fun (session, turn) ->
            let updated =
                match turn.Usage, usage.Metrics with
                | Some previous, None when usage.Iterations > previous.Iterations ->
                    // Older rollouts have cumulative usage but no route metadata.
                    let prior = previous.Metrics |> Option.defaultValue
                                    { Provider = ""; Model = ""; Thinking = ""; Window = 0; GrowthStep = 0; Growth = 0L; Timing = null }
                    let growth = usage.ContextTokens - previous.ContextTokens
                    let metrics =
                        if growth > prior.Growth then Some { prior with Growth = growth; GrowthStep = usage.Iterations }
                        else previous.Metrics
                    { usage with Metrics = metrics }
                | _ -> usage
            replaceSession hostState (replaceTurn session { turn with Usage = Some updated }))

    | SessionForked(sessionId, sourceSessionId, sourceTurnId) ->
        match hostState.TrySession sessionId with
        | Some _ -> Ok hostState
        | None ->
            requireSession hostState sourceSessionId
            |> Result.bind (fun source ->
                match source.ActiveTurn with
                | Some _ -> Error(TurnAlreadyActive sourceSessionId)
                | None ->
                    match prefixThrough sourceTurnId source.Turns with
                    | None -> Error(TurnNotFound(sourceSessionId, sourceTurnId))
                    | Some prefix ->
                        let session : Session =
                            { Id = sessionId
                              Title = source.Title
                              Workspace = source.Workspace
                              Mode = source.Mode
                              WorkMode = source.WorkMode
                              ApprovalPolicy = source.ApprovalPolicy
                              Model = source.Model
                              ThinkingLevel = source.ThinkingLevel
                              ContextWindowTokens = source.ContextWindowTokens
                              FastMode = source.FastMode
                              Pinned = false
                              Archived = false
                              ForkedFrom = Some sourceSessionId
                              Parent = None
                              CreatedAtUtc = timestampUtc
                              UpdatedAtUtc = timestampUtc
                              Turns = List.map (remapTurn sessionId) prefix
                              QueuedText = []
                              Inputs = []
                              McpBindings = SessionMcp.untrust source.McpBindings
                              ForgottenKinds = List.distinct (source.ForgottenKinds @ SessionGrants.acceptedKinds prefix) }
                        let copied =
                            prefix
                            |> List.collect (fun turn ->
                                hostState.Changesets
                                |> List.filter (fun changeset ->
                                    changeset.SessionId = sourceSessionId && changeset.TurnId = turn.Id)
                                |> List.map (remapChangeset sessionId))
                        Ok
                            { hostState with
                                Sessions = hostState.Sessions @ [ session ]
                                Changesets = hostState.Changesets @ copied })

    | SessionRolledBack(sessionId, count) ->
        requireSession hostState sessionId
        |> Result.bind (fun session ->
            match session.ActiveTurn with
            | Some _ -> Error(TurnAlreadyActive sessionId)
            | None when count > session.Turns.Length -> Error(CannotRollbackPastStart sessionId)
            | None when count < 1 -> Ok hostState
            | None ->
                let kept = List.take (session.Turns.Length - count) session.Turns
                let keptIds = kept |> List.map (fun turn -> turn.Id) |> Set.ofList
                let removed = session.Turns |> List.skip kept.Length |> SessionGrants.acceptedKinds
                let forgotten = List.distinct (session.ForgottenKinds @ removed)
                let next = replaceSession hostState (touch timestampUtc { session with Turns = kept; ForgottenKinds = forgotten })
                Ok
                    { next with
                        Changesets =
                            next.Changesets
                            |> List.filter (fun changeset ->
                                changeset.SessionId <> sessionId || keptIds.Contains changeset.TurnId) })

    | SessionPromptQueued(sessionId, text) ->
        requireSession hostState sessionId
        |> Result.map (fun session ->
            let input =
                { Id = legacyQueueInputId session
                  Kind = SessionInputKind.Queue
                  Text = text
                  Status = SessionInputStatus.Pending
                  MediaId = None }
            replaceSession hostState (touch timestampUtc (syncQueueProjection { session with Inputs = session.Inputs @ [ input ] })))

    | SessionPromptCleared(sessionId) ->
        requireSession hostState sessionId
        |> Result.map (fun session ->
            let inputs =
                session.Inputs
                |> List.map (fun input ->
                    if input.Kind = SessionInputKind.Queue && input.Status = SessionInputStatus.Pending then
                        { input with Status = SessionInputStatus.Cancelled }
                    else
                        input)
            replaceSession hostState (syncQueueProjection { session with Inputs = inputs }))

    | SessionPromptConsumed(sessionId) ->
        requireSession hostState sessionId
        |> Result.map (fun session ->
            match pendingQueueInputs session with
            | input :: _ ->
                match replaceInputStatus session input.Id SessionInputStatus.Delivered with
                | Ok updated -> replaceSession hostState updated
                | Error _ -> hostState
            | [] ->
                match SessionQueue.head session.QueuedText with
                | null -> hostState
                | _ -> replaceSession hostState { session with QueuedText = SessionQueue.drop session.QueuedText })

    | SessionInputSubmitted(sessionId, inputId, kind, text, mediaId) ->
        requireSession hostState sessionId
        |> Result.bind (fun session ->
            match session.Inputs |> List.tryFind (fun input -> input.Id = inputId) with
            | Some existing when existing.Kind = kind && existing.Text = text && existing.MediaId = mediaId ->
                Ok hostState
            | Some _ -> Error(InputConflict(sessionId, inputId))
            | None ->
                let input =
                    { Id = inputId
                      Kind = kind
                      Text = text
                      Status = SessionInputStatus.Pending
                      MediaId = mediaId }
                let updated = syncQueueProjection { session with Inputs = session.Inputs @ [ input ] }
                Ok(replaceSession hostState (touch timestampUtc updated)))

    | SessionInputDelivered(sessionId, inputId) ->
        requireSession hostState sessionId
        |> Result.bind (fun session ->
            replaceInputStatus session inputId SessionInputStatus.Delivered
            |> Result.map (fun updated -> replaceSession hostState (touch timestampUtc updated)))

    | SessionInputCancelled(sessionId, inputId) ->
        requireSession hostState sessionId
        |> Result.bind (fun session ->
            replaceInputStatus session inputId SessionInputStatus.Cancelled
            |> Result.map (fun updated -> replaceSession hostState (touch timestampUtc updated)))

    | SessionTitleSet(sessionId, title) ->
        requireSession hostState sessionId
        |> Result.bind (fun session ->
            let cleaned =
                title.Replace("\r", "").Replace("\n", "").Trim()
            if System.String.IsNullOrWhiteSpace cleaned then
                Error(EmptyTitle sessionId)
            else
                Ok(replaceSession hostState (touch timestampUtc { session with Title = cleaned })))

    | SessionModeSwitched(source, id, title, workspace, mode, workMode) ->
        // Publish the destination and its work mode together, including on replay.
        if source <> id then
            match hostState.TrySession id with
            | Some _ -> Ok hostState
            | None ->
                reduceAt timestampUtc hostState (SessionCreated(id, title, workspace, mode))
                |> Result.bind (fun created -> reduceAt timestampUtc created (SessionWorkModeSet(id, workMode)))
        else
            requireSession hostState id
            |> Result.bind (fun session ->
                if session.Mode = mode then Ok hostState
                elif not (canSwitchModeInPlace session) then Error(TurnAlreadyActive id)
                else
                    let switched =
                        { session with Mode = mode; WorkMode = workMode; Workspace = workspace
                                       ApprovalPolicy = None; McpBindings = SessionMcp.untrust session.McpBindings }
                    Ok(replaceSession hostState (touch timestampUtc switched)))

    | SessionWorkModeSet(sessionId, workMode) ->
        requireSession hostState sessionId
        |> Result.map (fun session ->
            if session.WorkMode = workMode then hostState
            else replaceSession hostState { session with WorkMode = workMode })

    | SessionApprovalPolicySet(sessionId, approvalPolicy) ->
        requireSession hostState sessionId
        |> Result.map (fun session ->
            if session.ApprovalPolicy = approvalPolicy then hostState
            else replaceSession hostState { session with ApprovalPolicy = approvalPolicy })

    | SessionModelSet(sessionId, modelId) ->
        requireSession hostState sessionId
        |> Result.map (fun session ->
            if session.Model = modelId then hostState
            else replaceSession hostState { session with Model = modelId })

    | SessionModelOptionsSet(sessionId, thinkingLevel, contextWindowTokens, fastMode) ->
        requireSession hostState sessionId
        |> Result.map (fun session ->
            if session.ThinkingLevel = thinkingLevel
               && session.ContextWindowTokens = contextWindowTokens
               && session.FastMode = fastMode then
                hostState
            else
                replaceSession
                    hostState
                    { session with
                        ThinkingLevel = thinkingLevel
                        ContextWindowTokens = contextWindowTokens
                        FastMode = fastMode })

    | SessionPinnedSet(sessionId, pinned) ->
        requireSession hostState sessionId
        |> Result.map (fun session ->
            if session.Pinned = pinned then hostState
            else replaceSession hostState { session with Pinned = pinned })

    | SessionArchivedSet(sessionId, archived) ->
        requireSession hostState sessionId
        |> Result.map (fun session ->
            if session.Archived = archived then hostState
            else replaceSession hostState { session with Archived = archived })

    | SessionWorkspaceSet(sessionId, workspace) ->
        requireSession hostState sessionId
        |> Result.bind (fun session ->
            match session.ActiveTurn with
            | Some _ -> Error(TurnAlreadyActive sessionId)
            | None ->
                let cleaned = workspace.Trim()
                let bindings = if cleaned = session.Workspace then session.McpBindings else SessionMcp.untrust session.McpBindings
                let turns =
                    if cleaned = session.Workspace then session.Turns
                    else
                        session.Turns |> List.map (fun turn ->
                            let origin = defaultArg turn.Origin TurnOrigin.empty
                            let root = origin.PreviousWorkspace |> Option.defaultValue session.Workspace
                            { turn with Origin = Some { origin with PreviousWorkspace = Some root } })
                Ok(replaceSession hostState (touch timestampUtc { session with Workspace = cleaned; McpBindings = bindings; Turns=turns })))

    | SessionDeleted sessionId ->
        requireSession hostState sessionId
        |> Result.bind (fun session ->
            match session.ActiveTurn with
            | Some _ -> Error(TurnAlreadyActive sessionId)
            | None ->
                let removedIds =
                    hostState.Sessions
                    |> List.choose (fun item ->
                        if item.Id = sessionId then Some item.Id
                        else
                            match item.Parent with
                            | Some p when p.ParentSessionId = sessionId -> Some item.Id
                            | _ -> None)
                    |> Set.ofList
                let remaining = hostState.Sessions |> List.filter (fun item -> not (Set.contains item.Id removedIds))
                let focus =
                    match hostState.FocusedSessionId with
                    | Some id when Set.contains id removedIds ->
                        remaining
                        |> List.filter (fun item -> item.Parent.IsNone)
                        |> List.tryLast
                        |> Option.map (fun item -> item.Id)
                    | other -> other
                Ok
                    { hostState with
                        Sessions = remaining
                        Changesets = hostState.Changesets |> List.filter (fun changeset -> not (Set.contains changeset.SessionId removedIds))
                        FocusedSessionId = focus })

    | CustomizationsChanged -> Ok hostState

    | SessionMcpAttached(sessionId, name, command, arguments) ->
        requireSession hostState sessionId
        |> Result.map (fun session ->
            replaceSession hostState
                { session with
                    McpBindings = SessionMcp.attach session.McpBindings name command arguments })

    | SessionMcpRegistered(sessionId, name, definitionId) ->
        requireSession hostState sessionId
        |> Result.map (fun session ->
            replaceSession hostState { session with McpBindings = SessionMcp.register session.McpBindings name definitionId })

    | SessionMcpTrustChanged(sessionId, name, definitionId, trust) ->
        requireSession hostState sessionId
        |> Result.map (fun session ->
            replaceSession hostState { session with McpBindings = SessionMcp.setTrust session.McpBindings name definitionId trust })

    | SessionMcpCleared sessionId ->
        requireSession hostState sessionId
        |> Result.map (fun session ->
            replaceSession hostState
                { session with McpBindings = SessionMcp.clear })

    | SessionMcpDetached(sessionId, name) ->
        requireSession hostState sessionId
        |> Result.map (fun session ->
            replaceSession hostState
                { session with McpBindings = SessionMcp.detach session.McpBindings name })

    | SessionGrantRevoked(sessionId, kind) ->
        requireSession hostState sessionId
        |> Result.map (fun session ->
            replaceSession hostState { session with ForgottenKinds = SessionGrants.forget (SessionGrants.forget session.ForgottenKinds kind) ("turn:" + kind) })

let reduce hostState action = reduceAt None hostState action

let applyAt timestampUtc hostState action =
    match reduceAt timestampUtc hostState action with
    | Ok next -> next
    | Error _ -> hostState

let apply hostState action = applyAt None hostState action

let replayStamped (entries: (Action * int64 option) list) =
    (HostState.empty, entries) ||> List.fold (fun s (a, ts) -> applyAt ts s a)

let replay actions =
    (HostState.empty, actions) ||> List.fold apply
