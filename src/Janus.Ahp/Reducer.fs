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

let private changesetId threadId turnId = turnId + ":changeset"

let private upsertChangesetFile workspace (files: ChangesetFile list) (file: ChangesetFile) =
    let rec loop acc found rest =
        match rest with
        | [] -> if found then List.rev acc else List.rev (file :: acc)
        | head :: tail when WorkspaceFile.key workspace head.Path = WorkspaceFile.key workspace file.Path -> loop ({ file with Path = head.Path } :: acc) true tail
        | head :: tail -> loop (head :: acc) found tail

    loop [] false files

let private applyFileChange (session: Session) workspace threadId turnId path patch status =
    let id = changesetId threadId turnId
    let file = { Path = WorkspaceFile.display workspace path; Patch = patch; Status = status }

    let rec loop acc found rest =
        match rest with
        | [] ->
            if found then List.rev acc
            else List.rev ({ Id = id; ThreadId = threadId; TurnId = turnId; Files = [ file ] } :: acc)
        | head :: tail when head.ThreadId = threadId && head.TurnId = turnId ->
            loop ({ head with Files = upsertChangesetFile workspace head.Files file } :: acc) true tail
        | head :: tail -> loop (head :: acc) found tail

    { session with Changesets = loop [] false session.Changesets }

let private remapChangeset threadId (changeset: Changeset) : Changeset =
    { Id = remapId threadId changeset.Id
      ThreadId = threadId
      TurnId = remapId threadId changeset.TurnId
      Files = changeset.Files }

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
    | Plan(id, title, steps) -> Plan(mapId id, title, steps)
    | ModelAttempt(id, phase, metadata, status, summary) ->
        ModelAttempt(mapId id, phase, metadata, status, summary)
    | ToolCall(id, server, name, arguments, status, output) ->
        ToolCall(mapId id, server, name, arguments, status, output)
    | Compaction(id, summary, compactedThroughTurnId) ->
        Compaction(mapId id, summary, mapId compactedThroughTurnId)

let private remapTurn threadId (turn: Turn) : Turn =
    { Id = remapId threadId turn.Id
      Status = turn.Status
      Items = turn.Items |> List.map (remapItem threadId)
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

let private touch (ts: int64 option) (thread: Thread) =
    match ts with
    | Some now -> { thread with UpdatedAtUtc = Some now }
    | None -> thread

let private pendingQueueInputs (thread: Thread) =
    thread.Inputs
    |> List.filter (fun input ->
        input.Kind = ThreadInputKind.Queue && input.Status = ThreadInputStatus.Pending)

let private syncQueueProjection (thread: Thread) =
    { thread with
        QueuedText = pendingQueueInputs thread |> List.map _.Text }

let private legacyQueueInputId (thread: Thread) =
    thread.Id + ":legacy-queue:" + string thread.Inputs.Length

let private replaceInputStatus (thread: Thread) inputId status =
    let mutable found = false
    let inputs =
        thread.Inputs
        |> List.map (fun input ->
            if input.Id <> inputId then
                input
            else
                found <- true
                match input.Status, status with
                | ThreadInputStatus.Cancelled, ThreadInputStatus.Delivered
                | ThreadInputStatus.Delivered, ThreadInputStatus.Cancelled -> input
                | _ -> { input with Status = status })

    if found then
        Ok(syncQueueProjection { thread with Inputs = inputs })
    else
        Error(InputNotFound(thread.Id, inputId))

let canSwitchModeInPlace (thread: Thread) =
    thread.Turns.IsEmpty && thread.QueuedText.IsEmpty && thread.Parent.IsNone && thread.ForkedFrom.IsNone

let rec reduceAt (timestampUtc: int64 option) (session: Session) (action: Action) : Result<Session, ReduceError> =
    match action with
    | ThreadCreated(threadId, title, workspace, mode) ->
        match session.TryThread threadId with
        | Some _ -> Ok session
        | None ->
            let thread : Thread =
                { Id = threadId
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
            Ok { session with Threads = session.Threads @ [ thread ] }

    | SubagentThreadCreated(threadId, title, workspace, mode, parent) ->
        match session.TryThread threadId with
        | Some _ -> Ok session
        | None ->
            let thread : Thread =
                { Id = threadId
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
            Ok { session with Threads = session.Threads @ [ thread ] }

    | TurnStartedFromInput(threadId, turnId, userText, intent, build, inputId) ->
        // One durable frame ties the input to its Turn even if the Host stops here.
        reduceAt timestampUtc session (ThreadInputDelivered(threadId, inputId))
        |> Result.bind (fun next -> reduceAt timestampUtc next (TurnStartedWithIntent(threadId, turnId, userText, intent, build)))

    | TurnStartedWithIntent(threadId, turnId, userText, _, _)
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
                      Items = [ UserMessage(turnId + ":user", userText) ]
                      Error = None
                      Usage = None
                      Origin =
                        match action with
                        | TurnStartedWithIntent(_, _, _, intent, build) -> Some { TurnOrigin.empty with Intent = intent; Build = build }
                        | _ -> None }
                let titled =
                    if System.String.IsNullOrWhiteSpace thread.Title || thread.Title = "Thread" then
                        titleFromUserText userText
                    else
                        thread.Title
                let nextFocus =
                    if thread.Parent.IsSome then session.FocusedThreadId
                    else Some threadId
                Ok
                    { replaceThread session (touch timestampUtc { thread with Title = titled; Turns = thread.Turns @ [ turn ] }) with
                        FocusedThreadId = nextFocus })

    | ItemUpserted(threadId, turnId, item) ->
        requireThread session threadId
        |> Result.bind (fun thread -> requireTurn thread turnId |> Result.map (fun turn -> thread, turn))
        |> Result.bind (fun (thread, turn) ->
            if turn.Status <> TurnStatus.InProgress then
                Error(TurnNotActive(threadId, turnId))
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
                let updatedThread =
                    touch timestampUtc (replaceTurn thread { turn with Items = Item.upsert turn.Items item; Origin = origin })
                let next = replaceThread session updatedThread
                match item with
                | FileChange(_, path, patch, FileChangeStatus.Applied) when not (System.String.IsNullOrWhiteSpace path) ->
                    Ok(applyFileChange next thread.Workspace threadId turnId path patch FileChangeStatus.Applied)
                | _ -> Ok next)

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
                    | AcceptForTurn -> ApprovalStatus.AcceptedForTurn
                    | AcceptForSession -> ApprovalStatus.AcceptedForSession
                applyApproval turn approvalId status
                |> Result.map (fun updated ->
                    let next = replaceTurn thread updated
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
                                { next with ForgottenKinds = ThreadGrants.remember next.ForgottenKinds (if decision = AcceptForTurn then "turn:" + granted else granted) }
                            | None -> next
                        | _ -> next
                    replaceThread session (touch timestampUtc next)))

    | ApprovalDiscarded(threadId, turnId, approvalId) ->
        requireThread session threadId
        |> Result.bind (fun thread -> requireTurn thread turnId |> Result.map (fun turn -> thread, turn))
        |> Result.bind (fun (thread, turn) ->
            applyApproval turn approvalId ApprovalStatus.Declined
            |> Result.map (fun updated -> replaceThread session (touch timestampUtc (replaceTurn thread updated))))

    | TurnCompleted(threadId, turnId) ->
        requireThread session threadId
        |> Result.bind (fun thread -> requireTurn thread turnId |> Result.map (fun turn -> thread, turn))
        |> Result.map (fun (thread, turn) ->
            replaceThread session (touch timestampUtc (replaceTurn thread { turn with Status = TurnStatus.Completed; Error = None })))

    | TurnFailed(threadId, turnId, error) ->
        requireThread session threadId
        |> Result.bind (fun thread -> requireTurn thread turnId |> Result.map (fun turn -> thread, turn))
        |> Result.map (fun (thread, turn) ->
            replaceThread session (touch timestampUtc (replaceTurn thread { turn with Status = TurnStatus.Failed; Error = Some error })))

    | TurnAborted(threadId, turnId, error) ->
        requireThread session threadId
        |> Result.bind (fun thread -> requireTurn thread turnId |> Result.map (fun turn -> thread, turn))
        |> Result.bind (fun (thread, turn) ->
            if turn.Status <> TurnStatus.InProgress then
                Error(TurnNotActive(threadId, turnId))
            else
                let reason = if System.String.IsNullOrEmpty error then None else Some error
                Ok(replaceThread session (touch timestampUtc (replaceTurn thread { turn with Status = TurnStatus.Aborted; Error = reason }))))

    | TurnUsageUpdated(threadId, turnId, usage) ->
        requireThread session threadId
        |> Result.bind (fun thread -> requireTurn thread turnId |> Result.map (fun turn -> thread, turn))
        |> Result.map (fun (thread, turn) ->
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
            replaceThread session (replaceTurn thread { turn with Usage = Some updated }))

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
                        let thread : Thread =
                            { Id = threadId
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
                              ForkedFrom = Some sourceThreadId
                              Parent = None
                              CreatedAtUtc = timestampUtc
                              UpdatedAtUtc = timestampUtc
                              Turns = List.map (remapTurn threadId) prefix
                              QueuedText = []
                              Inputs = []
                              McpBindings = ThreadMcp.untrust source.McpBindings
                              ForgottenKinds = List.distinct (source.ForgottenKinds @ ThreadGrants.acceptedKinds prefix) }
                        let copied =
                            prefix
                            |> List.collect (fun turn ->
                                session.Changesets
                                |> List.filter (fun changeset ->
                                    changeset.ThreadId = sourceThreadId && changeset.TurnId = turn.Id)
                                |> List.map (remapChangeset threadId))
                        Ok
                            { session with
                                Threads = session.Threads @ [ thread ]
                                Changesets = session.Changesets @ copied })

    | ThreadRolledBack(threadId, count) ->
        requireThread session threadId
        |> Result.bind (fun thread ->
            match thread.ActiveTurn with
            | Some _ -> Error(TurnAlreadyActive threadId)
            | None when count > thread.Turns.Length -> Error(CannotRollbackPastStart threadId)
            | None when count < 1 -> Ok session
            | None ->
                let kept = List.take (thread.Turns.Length - count) thread.Turns
                let keptIds = kept |> List.map (fun turn -> turn.Id) |> Set.ofList
                let removed = thread.Turns |> List.skip kept.Length |> ThreadGrants.acceptedKinds
                let forgotten = List.distinct (thread.ForgottenKinds @ removed)
                let next = replaceThread session (touch timestampUtc { thread with Turns = kept; ForgottenKinds = forgotten })
                Ok
                    { next with
                        Changesets =
                            next.Changesets
                            |> List.filter (fun changeset ->
                                changeset.ThreadId <> threadId || keptIds.Contains changeset.TurnId) })

    | ThreadPromptQueued(threadId, text) ->
        requireThread session threadId
        |> Result.map (fun thread ->
            let input =
                { Id = legacyQueueInputId thread
                  Kind = ThreadInputKind.Queue
                  Text = text
                  Status = ThreadInputStatus.Pending
                  MediaId = None }
            replaceThread session (touch timestampUtc (syncQueueProjection { thread with Inputs = thread.Inputs @ [ input ] })))

    | ThreadPromptCleared(threadId) ->
        requireThread session threadId
        |> Result.map (fun thread ->
            let inputs =
                thread.Inputs
                |> List.map (fun input ->
                    if input.Kind = ThreadInputKind.Queue && input.Status = ThreadInputStatus.Pending then
                        { input with Status = ThreadInputStatus.Cancelled }
                    else
                        input)
            replaceThread session (syncQueueProjection { thread with Inputs = inputs }))

    | ThreadPromptConsumed(threadId) ->
        requireThread session threadId
        |> Result.map (fun thread ->
            match pendingQueueInputs thread with
            | input :: _ ->
                match replaceInputStatus thread input.Id ThreadInputStatus.Delivered with
                | Ok updated -> replaceThread session updated
                | Error _ -> session
            | [] ->
                match ThreadQueue.head thread.QueuedText with
                | null -> session
                | _ -> replaceThread session { thread with QueuedText = ThreadQueue.drop thread.QueuedText })

    | ThreadInputSubmitted(threadId, inputId, kind, text, mediaId) ->
        requireThread session threadId
        |> Result.bind (fun thread ->
            match thread.Inputs |> List.tryFind (fun input -> input.Id = inputId) with
            | Some existing when existing.Kind = kind && existing.Text = text && existing.MediaId = mediaId ->
                Ok session
            | Some _ -> Error(InputConflict(threadId, inputId))
            | None ->
                let input =
                    { Id = inputId
                      Kind = kind
                      Text = text
                      Status = ThreadInputStatus.Pending
                      MediaId = mediaId }
                let updated = syncQueueProjection { thread with Inputs = thread.Inputs @ [ input ] }
                Ok(replaceThread session (touch timestampUtc updated)))

    | ThreadInputDelivered(threadId, inputId) ->
        requireThread session threadId
        |> Result.bind (fun thread ->
            replaceInputStatus thread inputId ThreadInputStatus.Delivered
            |> Result.map (fun updated -> replaceThread session (touch timestampUtc updated)))

    | ThreadInputCancelled(threadId, inputId) ->
        requireThread session threadId
        |> Result.bind (fun thread ->
            replaceInputStatus thread inputId ThreadInputStatus.Cancelled
            |> Result.map (fun updated -> replaceThread session (touch timestampUtc updated)))

    | ThreadTitleSet(threadId, title) ->
        requireThread session threadId
        |> Result.bind (fun thread ->
            let cleaned =
                title.Replace("\r", "").Replace("\n", "").Trim()
            if System.String.IsNullOrWhiteSpace cleaned then
                Error(EmptyTitle threadId)
            else
                Ok(replaceThread session (touch timestampUtc { thread with Title = cleaned })))

    | ThreadModeSwitched(source, id, title, workspace, mode, workMode) ->
        // Publish the destination and its work mode together, including on replay.
        if source <> id then
            match session.TryThread id with
            | Some _ -> Ok session
            | None ->
                reduceAt timestampUtc session (ThreadCreated(id, title, workspace, mode))
                |> Result.bind (fun created -> reduceAt timestampUtc created (ThreadWorkModeSet(id, workMode)))
        else
            requireThread session id
            |> Result.bind (fun thread ->
                if thread.Mode = mode then Ok session
                elif not (canSwitchModeInPlace thread) then Error(TurnAlreadyActive id)
                else
                    let switched =
                        { thread with Mode = mode; WorkMode = workMode; Workspace = workspace
                                      ApprovalPolicy = None; McpBindings = ThreadMcp.untrust thread.McpBindings }
                    Ok(replaceThread session (touch timestampUtc switched)))

    | ThreadWorkModeSet(threadId, workMode) ->
        requireThread session threadId
        |> Result.map (fun thread ->
            if thread.WorkMode = workMode then session
            else replaceThread session { thread with WorkMode = workMode })

    | ThreadApprovalPolicySet(threadId, approvalPolicy) ->
        requireThread session threadId
        |> Result.map (fun thread ->
            if thread.ApprovalPolicy = approvalPolicy then session
            else replaceThread session { thread with ApprovalPolicy = approvalPolicy })

    | ThreadModelSet(threadId, modelId) ->
        requireThread session threadId
        |> Result.map (fun thread ->
            if thread.Model = modelId then session
            else replaceThread session { thread with Model = modelId })

    | ThreadModelOptionsSet(threadId, thinkingLevel, contextWindowTokens, fastMode) ->
        requireThread session threadId
        |> Result.map (fun thread ->
            if thread.ThinkingLevel = thinkingLevel
               && thread.ContextWindowTokens = contextWindowTokens
               && thread.FastMode = fastMode then
                session
            else
                replaceThread
                    session
                    { thread with
                        ThinkingLevel = thinkingLevel
                        ContextWindowTokens = contextWindowTokens
                        FastMode = fastMode })

    | ThreadPinnedSet(threadId, pinned) ->
        requireThread session threadId
        |> Result.map (fun thread ->
            if thread.Pinned = pinned then session
            else replaceThread session { thread with Pinned = pinned })

    | ThreadArchivedSet(threadId, archived) ->
        requireThread session threadId
        |> Result.map (fun thread ->
            if thread.Archived = archived then session
            else replaceThread session { thread with Archived = archived })

    | ThreadWorkspaceSet(threadId, workspace) ->
        requireThread session threadId
        |> Result.bind (fun thread ->
            match thread.ActiveTurn with
            | Some _ -> Error(TurnAlreadyActive threadId)
            | None ->
                let cleaned = workspace.Trim()
                let bindings = if cleaned = thread.Workspace then thread.McpBindings else ThreadMcp.untrust thread.McpBindings
                let turns =
                    if cleaned = thread.Workspace then thread.Turns
                    else
                        thread.Turns |> List.map (fun turn ->
                            let origin = defaultArg turn.Origin TurnOrigin.empty
                            let root = origin.PreviousWorkspace |> Option.defaultValue thread.Workspace
                            { turn with Origin = Some { origin with PreviousWorkspace = Some root } })
                Ok(replaceThread session (touch timestampUtc { thread with Workspace = cleaned; McpBindings = bindings; Turns=turns })))

    | ThreadDeleted threadId ->
        requireThread session threadId
        |> Result.bind (fun thread ->
            match thread.ActiveTurn with
            | Some _ -> Error(TurnAlreadyActive threadId)
            | None ->
                let removedIds =
                    session.Threads
                    |> List.choose (fun item ->
                        if item.Id = threadId then Some item.Id
                        else
                            match item.Parent with
                            | Some p when p.ParentThreadId = threadId -> Some item.Id
                            | _ -> None)
                    |> Set.ofList
                let remaining = session.Threads |> List.filter (fun item -> not (Set.contains item.Id removedIds))
                let focus =
                    match session.FocusedThreadId with
                    | Some id when Set.contains id removedIds ->
                        remaining
                        |> List.filter (fun item -> item.Parent.IsNone)
                        |> List.tryLast
                        |> Option.map (fun item -> item.Id)
                    | other -> other
                Ok
                    { session with
                        Threads = remaining
                        Changesets = session.Changesets |> List.filter (fun changeset -> not (Set.contains changeset.ThreadId removedIds))
                        FocusedThreadId = focus })

    | CustomizationsChanged -> Ok session

    | ThreadMcpAttached(threadId, name, command, arguments) ->
        requireThread session threadId
        |> Result.map (fun thread ->
            replaceThread session
                { thread with
                    McpBindings = ThreadMcp.attach thread.McpBindings name command arguments })

    | ThreadMcpRegistered(threadId, name, definitionId) ->
        requireThread session threadId
        |> Result.map (fun thread ->
            replaceThread session { thread with McpBindings = ThreadMcp.register thread.McpBindings name definitionId })

    | ThreadMcpTrustChanged(threadId, name, definitionId, trust) ->
        requireThread session threadId
        |> Result.map (fun thread ->
            replaceThread session { thread with McpBindings = ThreadMcp.setTrust thread.McpBindings name definitionId trust })

    | ThreadMcpCleared threadId ->
        requireThread session threadId
        |> Result.map (fun thread ->
            replaceThread session
                { thread with McpBindings = ThreadMcp.clear })

    | ThreadMcpDetached(threadId, name) ->
        requireThread session threadId
        |> Result.map (fun thread ->
            replaceThread session
                { thread with McpBindings = ThreadMcp.detach thread.McpBindings name })

    | ThreadGrantRevoked(threadId, kind) ->
        requireThread session threadId
        |> Result.map (fun thread ->
            replaceThread session { thread with ForgottenKinds = ThreadGrants.forget (ThreadGrants.forget thread.ForgottenKinds kind) ("turn:" + kind) })

let reduce session action = reduceAt None session action

let applyAt timestampUtc session action =
    match reduceAt timestampUtc session action with
    | Ok next -> next
    | Error _ -> session

let apply session action = applyAt None session action

let replayStamped (entries: (Action * int64 option) list) =
    (Session.empty, entries) ||> List.fold (fun s (a, ts) -> applyAt ts s a)

let replay actions =
    (Session.empty, actions) ||> List.fold apply
