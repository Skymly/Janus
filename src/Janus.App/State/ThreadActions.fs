module Janus.App.ThreadActions

open System
open Elmish
open Janus.Ahp
open Janus.App.ShellModel
open Janus.App.ShellQueries


let setThinkingLevel threadId level model =
    match model.Client.Snapshot.TryThread threadId with
    | Some thread ->
        let ok, status = HostCommand.setModelOptions model.Client threadId level thread.ContextWindowTokens thread.FastMode
        reportResult ok status model, Cmd.none
    | None -> notifyFailure "Thread not found." model, Cmd.none

let modeChanged mode model =
    if List.contains mode ThreadRail.modeIds then
        changeSettings { model with Preferences.Mode = mode }
    else model, Cmd.none


let composerChanged text model =
    let next = { model with Composer.Text = text; Composer.ChoosingSkill = model.Composer.ChoosingSkill && text = model.Composer.Text }
    (if (ComposerBar.skillQuery text).IsSome && ((ComposerBar.skillQuery model.Composer.Text).IsNone || model.Catalog.Knowledge.IsNone)
     then refreshKnowledge next else next), Cmd.none


let selectThread id model =
    let title =
        match model.Client.FindThread id with
        | null -> ""
        | thread -> thread.Title
    let next = { model with Composer.ChoosingSkill = false; Chrome = { model.Chrome with CompactRailOpen = false }; SelectedThreadId = Some id; RailUi.TitleDraft = title; RailUi.NewTitleEdited = false; RailUi.RenamingId = None; RailUi.EditingTitle = false; Overlay.SettingsOpen = false; Workbench.McpReview = None; Overlay.CustomizationReview = None; Catalog.Knowledge = None; Catalog.KnowledgeError = None }
    (if (ComposerBar.skillQuery next.Composer.Text).IsSome then refreshKnowledge next else next), Cmd.none


let titleDraftChanged text model =
    { model with RailUi.TitleDraft = text; RailUi.NewTitleEdited = model.RailUi.RenamingId.IsNone && not model.RailUi.EditingTitle }, Cmd.none


let setTitle model =
    match model.SelectedThreadId with
    | None -> notifyInfo Strings.createThreadFirst model, Cmd.none
    | Some threadId ->
        let ok, status = HostCommand.setTitle model.Client threadId model.RailUi.TitleDraft
        let updated = if ok then { model with RailUi.RenamingId = None; RailUi.EditingTitle = false; RailUi.NewTitleEdited = false } else model
        reportResult ok status updated, Cmd.none


let setModel threadId modelId model =
    let ok, status = HostCommand.setModel model.Client threadId modelId
    reportResult ok status (refreshModelCatalog model), Cmd.none


let setContextWindow threadId tokens model =
    match model.Client.Snapshot.TryThread threadId with
    | Some thread ->
        let ok, status = HostCommand.setModelOptions model.Client threadId thread.ThinkingLevel (Some tokens) thread.FastMode
        reportResult ok status model, Cmd.none
    | None -> notifyFailure "Thread not found." model, Cmd.none


let toggleFastMode threadId model =
    match model.Client.Snapshot.TryThread threadId with
    | Some thread ->
        let controls = ComposerBar.modelControlState thread model.Catalog.ModelDescriptors
        let nextFast = not controls.EffectiveFast
        let ok, status = HostCommand.setModelOptions model.Client threadId thread.ThinkingLevel thread.ContextWindowTokens (Some nextFast)
        reportResult ok status model, Cmd.none
    | None -> notifyFailure "Thread not found." model, Cmd.none


let refreshCatalog model =
    refreshModelCatalog model, Cmd.none


let setModelRoute role id model =
    let mutable error = null
    let saved = model.Client.SetModelRoute(role, Option.toObj id, &error)
    let refreshed = refreshModelCatalog model
    if saved then refreshed, Cmd.none
    else { refreshed with Catalog.ModelSettingsError = Some (Strings.modelSettingsSaveFailed (string error)) }, Cmd.none


let setWorkMode threadId workMode model =
    match model.Client.Snapshot.TryThread threadId with
    | Some thread when model.SelectedThreadId = Some threadId ->
        match ComposerBar.currentComposerMode thread with
        | None -> model, Cmd.none
        | Some current when current.Id = workMode -> model, Cmd.none
        | Some current when ComposerBar.crossesMode current.Id workMode ->
            // Keep the project path while CoWork uses its own personal workspace.
            let project =
                if current.Id = "cowork" && thread.Workspace = model.Client.DefaultCoworkWorkspace then model.Workspace
                else thread.Workspace
            let mutable error = null
            match model.Client.SwitchThreadMode(threadId, workMode, project, newThreadTitle model, &error) with
            | null -> notifyFailure (error |> Option.ofObj |> Option.defaultValue "Could not set work mode.") model, Cmd.none
            | id ->
                let selected, _ = selectThread id { model with Workspace = project; Revision = model.Revision + 1 }
                let status = if id = threadId then "Work mode updated." else "已新建对话，原对话已保留"
                notify status selected, Cmd.none
        | Some _ ->
            let ok, status = HostCommand.setWorkMode model.Client threadId (Some workMode)
            reportResult ok status model, Cmd.none
    | _ -> model, Cmd.none


let setApprovalPolicy threadId policy model =
    let ok, status = HostCommand.setApprovalPolicy model.Client threadId (Some policy)
    reportResult ok status model, Cmd.none


let cycleWorkMode model =
    match model.SelectedThreadId |> Option.bind model.Client.Snapshot.TryThread with
    | Some thread when String.Equals(thread.Mode, "coding", StringComparison.OrdinalIgnoreCase) ->
        let current = ComposerBar.effectiveWorkMode thread
        let next = ComposerBar.nextWorkMode current.Id
        let ok, status = HostCommand.setWorkMode model.Client thread.Id (Some next.Id)
        reportResult ok status model, Cmd.none
    | _ -> model, Cmd.none


let implementPlan threadId model =
    match model.Client.Snapshot.TryThread threadId with
    | Some thread when ComposerBar.canImplementPlan (Some thread) ->
        let ok, status = HostCommand.setWorkMode model.Client threadId (Some "code")
        if not ok then
            notifyFailure status model, Cmd.none
        else
            let started, startStatus = HostCommand.startTurn model.Client threadId "Execute the plan above."
            let updated = { model with Revision = model.Revision + 1 }
            if started then notify startStatus updated, Cmd.none
            else notifyFailure startStatus updated, Cmd.none
    | _ -> model, Cmd.none


let setWorkspace model =
    match model.SelectedThreadId with
    | None -> notifyInfo Strings.createThreadFirst model, Cmd.none
    | Some threadId ->
        let ok, status = HostCommand.setWorkspace model.Client threadId model.Workspace
        reportResult ok status (if ok then { model with Workbench.McpReview = None } else model), Cmd.none


let applyWorkspaceFolder path (model: Model) =
    let updated = { model with Workspace = path }
    match updated.SelectedThreadId with
    | Some threadId ->
        match updated.Client.FindThread threadId with
        | null -> notifyFailure "当前对话已不存在，工作区未更改。" model, Cmd.none
        | thread when thread.ActiveTurn.IsNone ->
            let ok, status = HostCommand.setWorkspace updated.Client threadId path
            reportResult ok status (if ok then refreshKnowledge { updated with Workbench.McpReview = None } else model), Cmd.none
        | _ -> notifyInfo "本轮进行中，工作区未更改。" model, Cmd.none
    | None -> updated, Cmd.none


let delete threadId model =
    let ok, status = HostCommand.delete model.Client threadId
    if ok then
        let snapshot = model.Client.Snapshot
        // An attached client can acknowledge deletion before its snapshot drops the Thread.
        let remaining = snapshot.Threads |> List.filter (fun thread -> thread.Id <> threadId)
        let findRemaining id = remaining |> List.tryFind (fun thread -> thread.Id = id)
        let deleted = reportResult ok status model
        match model.SelectedThreadId with
        | Some id when findRemaining id |> Option.isNone ->
            let nextThread =
                match snapshot.FocusedThreadId |> Option.bind findRemaining with
                | Some thread -> Some thread
                | None -> List.tryLast remaining
            { deleted with
                SelectedThreadId = nextThread |> Option.map (fun thread -> thread.Id)
                Catalog.Knowledge = None
                Catalog.KnowledgeError = None
                Workbench.McpReview = None
                RailUi.TitleDraft = nextThread |> Option.map (fun thread -> thread.Title) |> Option.defaultValue ""
                RailUi.NewTitleEdited = false
                RailUi.RenamingId = None
                RailUi.EditingTitle = false }, Cmd.none
        | _ ->
            { deleted with
                RailUi.RenamingId = model.RailUi.RenamingId |> Option.filter (fun id -> findRemaining id |> Option.isSome) }, Cmd.none
    else
        notifyFailure status model, Cmd.none


let newThread model =
    createThreadInWorkspaceWithMode model None model.Workspace


let newThreadInWorkspace ws model =
    if String.Equals(ws, "mode:cowork", StringComparison.OrdinalIgnoreCase) then
        createThreadInWorkspaceWithMode model (Some "cowork") ""
    elif String.Equals(ws, "mode:external", StringComparison.OrdinalIgnoreCase) then
        createThreadInWorkspaceWithMode model (Some "external") model.Workspace
    elif String.Equals(ws, "mode:coding", StringComparison.OrdinalIgnoreCase) then
        createThreadInWorkspaceWithMode model (Some "coding") model.Workspace
    else
        let targetMode = if String.Equals(model.Preferences.Mode, "external", StringComparison.OrdinalIgnoreCase) then "external" else "coding"
        createThreadInWorkspaceWithMode model (Some targetMode) ws


let send model =
    match model.SelectedThreadId with
    | None -> notifyInfo Strings.createThreadFirst model, Cmd.none
    | Some _ when String.IsNullOrWhiteSpace model.Composer.Text ->
        notifyInfo Strings.writePromptFirst model, Cmd.none
    | Some threadId when model.Client.IsTurnActive threadId ->
        let mutable error = null
        if model.Client.Steer(threadId, model.Composer.Text, &error) then
            { model with
                Composer.ChoosingSkill = false; Composer.Text = ""
                Composer.PromptHistory = ComposerBar.remember model.Composer.Text model.Composer.PromptHistory
                Revision = model.Revision + 1 } |> notify Strings.steered, Cmd.none
        else
            let status = if isNull error then "Could not steer." else string error
            notifyFailure status model, Cmd.none
    | Some threadId ->
        let mutable error = null
        if model.Client.TryStartTurn(threadId, model.Composer.Text, &error) then
            { model with
                Composer.ChoosingSkill = false; Composer.Text = ""
                Composer.PromptHistory = ComposerBar.remember model.Composer.Text model.Composer.PromptHistory
                Revision = model.Revision + 1 } |> notify Strings.turnStarted, Cmd.none
        else
            let status = if isNull error then "Could not start turn." else string error
            notifyFailure status (refreshModelCatalog model), Cmd.none


let queue model =
    match model.SelectedThreadId with
    | None -> notifyInfo Strings.createThreadFirst model, Cmd.none
    | Some _ when String.IsNullOrWhiteSpace model.Composer.Text ->
        notifyInfo Strings.writePromptFirst model, Cmd.none
    | Some threadId ->
        let mutable error = null
        if model.Client.QueueTurn(threadId, model.Composer.Text, &error) then
            notify Strings.queuedNextTurn { model with Composer.ChoosingSkill = false; Composer.Text = ""; Revision = model.Revision + 1 }, Cmd.none
        else
            let status = if isNull error then "Could not queue." else string error
            notifyFailure status model, Cmd.none


let clearQueue model =
    match model.SelectedThreadId with
    | None -> notifyInfo Strings.createThreadFirst model, Cmd.none
    | Some threadId ->
        let ok, status = HostCommand.clearQueue model.Client threadId
        reportResult ok status model, Cmd.none


let dropQueue model =
    match model.SelectedThreadId with
    | None -> notifyInfo Strings.createThreadFirst model, Cmd.none
    | Some threadId ->
        let ok, status = HostCommand.dropQueue model.Client threadId
        reportResult ok status model, Cmd.none


let stopTurn model =
    match model.SelectedThreadId with
    | None -> notifyInfo Strings.createThreadFirst model, Cmd.none
    | Some threadId ->
        let ok, status = HostCommand.stopTurn model.Client threadId
        reportResult ok status model, Cmd.none


let revokeKind threadId kind model =
    let mutable error = null
    let ok = model.Client.ForgetGrantKind(threadId, kind, &error)
    reportResult ok (if ok then "Grant forgotten." else string error) model, Cmd.none

let forgetGrant model =
    match model.SelectedThreadId with
    | None -> notifyInfo Strings.createThreadFirst model, Cmd.none
    | Some threadId ->
        let ok, status = HostCommand.forgetGrant model.Client threadId
        reportResult ok status model, Cmd.none


let cancel threadId model =
    let mutable error = null
    if model.Client.Interrupt(threadId, &error) then
        reportResult true "Turn interrupted." model, Cmd.none
    else
        let status = if isNull error then "Could not interrupt." else string error
        notifyFailure status model, Cmd.none


let approve threadId approvalId (accepted: bool) model =
    let ok = model.Client.ResolveApproval(threadId, approvalId, accepted)
    let status = if ok then "Approval sent." else "discard approval " + approvalId
    (if ok then notify else notifyFailure) status { model with Revision = model.Revision + 1 }, Cmd.none


let acceptForTurn threadId approvalId model =
    let ok = model.Client.ResolveApproval(threadId, approvalId, Janus.Runtime.ApprovalDecision.AcceptForTurn)
    reportResult ok (if ok then "Approval sent." else "discard approval " + approvalId) model, Cmd.none

let acceptForThread threadId approvalId model =
    let ok = model.Client.ResolveApproval(threadId, approvalId, Janus.Runtime.ApprovalDecision.AcceptForSession)
    let status = if ok then "Approval sent." else "discard approval " + approvalId
    (if ok then notify else notifyFailure) status { model with Revision = model.Revision + 1 }, Cmd.none


let fork threadId turnId model =
    let mutable error = null
    match model.Client.ForkThread(threadId, turnId, &error) with
    | null ->
        let status = if isNull error then "Could not fork." else string error
        notifyFailure status model, Cmd.none
    | forkedId ->
        { model with
            SelectedThreadId = Some forkedId
            Catalog.Knowledge = None
            Catalog.KnowledgeError = None
            Workbench.McpReview = None
            Revision = model.Revision + 1 } |> notify Strings.forked,
        Cmd.none


let rollback threadId model =
    let mutable error = null
    if model.Client.RollbackThread(threadId, 1, &error) then
        reportResult true "Rolled back." model, Cmd.none
    else
        let status = if isNull error then "Could not rollback." else string error
        notifyFailure status model, Cmd.none


let rollbackTwo threadId model =
    let ok, status = HostCommand.rollbackTwo model.Client threadId
    reportResult ok status model, Cmd.none


let recover threadId turnId retry model =
    if model.SelectedThreadId <> Some threadId then
        notifyInfo "对话已切换，请重新选择操作。" model, Cmd.none
    else
        let mutable error = null
        let ok = model.Client.TryRecoverTurn(threadId, turnId, retry, &error)
        reportResult ok (if ok then "Turn started." else string error) model, Cmd.none

let retry threadId model =
    match model.Client.Snapshot.TryThread threadId |> Option.bind (fun t -> List.tryLast t.Turns) with
    | Some turn -> recover threadId turn.Id true model
    | None -> notifyInfo "Nothing to retry." model, Cmd.none


let compact threadId model =
    let ok, status = HostCommand.compact model.Client threadId
    reportResult ok status model, Cmd.none


let togglePin threadId recurse model =
    match model.Client.Snapshot.TryThread threadId with
    | Some thread -> recurse (SetPinned(threadId, not thread.Pinned)) model
    | None -> notifyFailure "Thread not found." model, Cmd.none


let setPinned threadId pinned model =
    let ok, status = HostCommand.setPinned model.Client threadId pinned
    reportResult ok status model, Cmd.none


let setArchived threadId archived model =
    let ok, status = HostCommand.setArchived model.Client threadId archived
    reportResult ok status model, Cmd.none

