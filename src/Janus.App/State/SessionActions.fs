module Janus.App.SessionActions

open System
open Elmish
open Janus.Ahp
open Janus.App.ShellModel
open Janus.App.ShellQueries


let setThinkingLevel sessionId level model =
    match model.Client.Snapshot.TrySession sessionId with
    | Some session ->
        let ok, status = HostCommand.setModelOptions model.Client sessionId level session.ContextWindowTokens session.FastMode
        reportResult ok status model, Cmd.none
    | None -> notifyFailure "Thread not found." model, Cmd.none

let modeChanged mode model =
    if List.contains mode SessionRail.modeIds then
        changeSettings { model with Preferences.Mode = mode }
    else model, Cmd.none


let composerChanged text model =
    let next = { model with Composer.Text = text; Composer.ChoosingSkill = model.Composer.ChoosingSkill && text = model.Composer.Text }
    (if (ComposerBar.skillQuery text).IsSome && ((ComposerBar.skillQuery model.Composer.Text).IsNone || model.Catalog.Knowledge.IsNone)
     then refreshKnowledge next else next), Cmd.none


let selectSession id model =
    let title =
        match model.Client.FindSession id with
        | null -> ""
        | session -> session.Title
    let next = { model with Composer.ChoosingSkill = false; Chrome = { model.Chrome with CompactRailOpen = false }; SelectedSessionId = Some id; RailUi.TitleDraft = title; RailUi.NewTitleEdited = false; RailUi.RenamingId = None; RailUi.EditingTitle = false; Overlay.SettingsOpen = false; Workbench.McpReview = None; Overlay.CustomizationReview = None; Catalog.Knowledge = None; Catalog.KnowledgeError = None }
    (if (ComposerBar.skillQuery next.Composer.Text).IsSome then refreshKnowledge next else next), Cmd.none


let titleDraftChanged text model =
    { model with RailUi.TitleDraft = text; RailUi.NewTitleEdited = model.RailUi.RenamingId.IsNone && not model.RailUi.EditingTitle }, Cmd.none


let setTitle model =
    match model.SelectedSessionId with
    | None -> notifyInfo Strings.createSessionFirst model, Cmd.none
    | Some sessionId ->
        let ok, status = HostCommand.setTitle model.Client sessionId model.RailUi.TitleDraft
        let updated = if ok then { model with RailUi.RenamingId = None; RailUi.EditingTitle = false; RailUi.NewTitleEdited = false } else model
        reportResult ok status updated, Cmd.none


let setModel sessionId modelId model =
    let ok, status = HostCommand.setModel model.Client sessionId modelId
    reportResult ok status (refreshModelCatalog model), Cmd.none


let setContextWindow sessionId tokens model =
    match model.Client.Snapshot.TrySession sessionId with
    | Some session ->
        let ok, status = HostCommand.setModelOptions model.Client sessionId session.ThinkingLevel (Some tokens) session.FastMode
        reportResult ok status model, Cmd.none
    | None -> notifyFailure "Thread not found." model, Cmd.none


let toggleFastMode sessionId model =
    match model.Client.Snapshot.TrySession sessionId with
    | Some session ->
        let controls = ComposerBar.modelControlState session model.Catalog.ModelDescriptors
        let nextFast = not controls.EffectiveFast
        let ok, status = HostCommand.setModelOptions model.Client sessionId session.ThinkingLevel session.ContextWindowTokens (Some nextFast)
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


let setWorkMode sessionId workMode model =
    match model.Client.Snapshot.TrySession sessionId with
    | Some session when model.SelectedSessionId = Some sessionId ->
        match ComposerBar.currentComposerMode session with
        | None -> model, Cmd.none
        | Some current when current.Id = workMode -> model, Cmd.none
        | Some current when ComposerBar.crossesMode current.Id workMode ->
            // Keep the project path while CoWork uses its own personal workspace.
            let project =
                if current.Id = "cowork" && session.Workspace = model.Client.DefaultCoworkWorkspace then model.Workspace
                else session.Workspace
            let mutable error = null
            match model.Client.SwitchSessionMode(sessionId, workMode, project, newSessionTitle model, &error) with
            | null -> notifyFailure (error |> Option.ofObj |> Option.defaultValue "Could not set work mode.") model, Cmd.none
            | id ->
                let selected, _ = selectSession id { model with Workspace = project; Revision = model.Revision + 1 }
                let status = if id = sessionId then "Work mode updated." else "已新建对话，原对话已保留"
                notify status selected, Cmd.none
        | Some _ ->
            let ok, status = HostCommand.setWorkMode model.Client sessionId (Some workMode)
            reportResult ok status model, Cmd.none
    | _ -> model, Cmd.none


let setApprovalPolicy sessionId policy model =
    let ok, status = HostCommand.setApprovalPolicy model.Client sessionId (Some policy)
    reportResult ok status model, Cmd.none


let cycleWorkMode model =
    match model.SelectedSessionId |> Option.bind model.Client.Snapshot.TrySession with
    | Some session when String.Equals(session.Mode, "coding", StringComparison.OrdinalIgnoreCase) ->
        let current = ComposerBar.effectiveWorkMode session
        let next = ComposerBar.nextWorkMode current.Id
        let ok, status = HostCommand.setWorkMode model.Client session.Id (Some next.Id)
        reportResult ok status model, Cmd.none
    | _ -> model, Cmd.none


let implementPlan sessionId model =
    match model.Client.Snapshot.TrySession sessionId with
    | Some session when ComposerBar.canImplementPlan (Some session) ->
        let ok, status = HostCommand.setWorkMode model.Client sessionId (Some "code")
        if not ok then
            notifyFailure status model, Cmd.none
        else
            let started, startStatus = HostCommand.startTurn model.Client sessionId "Execute the plan above."
            let updated = { model with Revision = model.Revision + 1 }
            if started then notify startStatus updated, Cmd.none
            else notifyFailure startStatus updated, Cmd.none
    | _ -> model, Cmd.none


let setWorkspace model =
    match model.SelectedSessionId with
    | None -> notifyInfo Strings.createSessionFirst model, Cmd.none
    | Some sessionId ->
        let ok, status = HostCommand.setWorkspace model.Client sessionId model.Workspace
        reportResult ok status (if ok then { model with Workbench.McpReview = None } else model), Cmd.none


let applyWorkspaceFolder path (model: Model) =
    let updated = { model with Workspace = path }
    match updated.SelectedSessionId with
    | Some sessionId ->
        match updated.Client.FindSession sessionId with
        | null -> notifyFailure "当前对话已不存在，工作区未更改。" model, Cmd.none
        | session when session.ActiveTurn.IsNone ->
            let ok, status = HostCommand.setWorkspace updated.Client sessionId path
            reportResult ok status (if ok then refreshKnowledge { updated with Workbench.McpReview = None } else model), Cmd.none
        | _ -> notifyInfo "本轮进行中，工作区未更改。" model, Cmd.none
    | None -> updated, Cmd.none


let delete sessionId model =
    let ok, status = HostCommand.delete model.Client sessionId
    if ok then
        let snapshot = model.Client.Snapshot
        // An attached client can acknowledge deletion before its snapshot drops the Session.
        let remaining = snapshot.Sessions |> List.filter (fun session -> session.Id <> sessionId)
        let findRemaining id = remaining |> List.tryFind (fun session -> session.Id = id)
        let deleted = reportResult ok status model
        match model.SelectedSessionId with
        | Some id when findRemaining id |> Option.isNone ->
            let nextSession =
                match snapshot.FocusedSessionId |> Option.bind findRemaining with
                | Some session -> Some session
                | None -> List.tryLast remaining
            { deleted with
                SelectedSessionId = nextSession |> Option.map (fun session -> session.Id)
                Catalog.Knowledge = None
                Catalog.KnowledgeError = None
                Workbench.McpReview = None
                RailUi.TitleDraft = nextSession |> Option.map (fun session -> session.Title) |> Option.defaultValue ""
                RailUi.NewTitleEdited = false
                RailUi.RenamingId = None
                RailUi.EditingTitle = false }, Cmd.none
        | _ ->
            { deleted with
                RailUi.RenamingId = model.RailUi.RenamingId |> Option.filter (fun id -> findRemaining id |> Option.isSome) }, Cmd.none
    else
        notifyFailure status model, Cmd.none


let newSession model =
    createSessionInWorkspaceWithMode model None model.Workspace


let newSessionInWorkspace ws model =
    if String.Equals(ws, "mode:cowork", StringComparison.OrdinalIgnoreCase) then
        createSessionInWorkspaceWithMode model (Some "cowork") ""
    elif String.Equals(ws, "mode:external", StringComparison.OrdinalIgnoreCase) then
        createSessionInWorkspaceWithMode model (Some "external") model.Workspace
    elif String.Equals(ws, "mode:coding", StringComparison.OrdinalIgnoreCase) then
        createSessionInWorkspaceWithMode model (Some "coding") model.Workspace
    else
        let targetMode = if String.Equals(model.Preferences.Mode, "external", StringComparison.OrdinalIgnoreCase) then "external" else "coding"
        createSessionInWorkspaceWithMode model (Some targetMode) ws


let send model =
    match model.SelectedSessionId with
    | None -> notifyInfo Strings.createSessionFirst model, Cmd.none
    | Some _ when String.IsNullOrWhiteSpace model.Composer.Text ->
        notifyInfo Strings.writePromptFirst model, Cmd.none
    | Some sessionId when model.Client.IsTurnActive sessionId ->
        let mutable error = null
        if model.Client.Steer(sessionId, model.Composer.Text, &error) then
            { model with
                Composer.ChoosingSkill = false; Composer.Text = ""
                Composer.PromptHistory = ComposerBar.remember model.Composer.Text model.Composer.PromptHistory
                Revision = model.Revision + 1 } |> notify Strings.steered, Cmd.none
        else
            let status = if isNull error then "Could not steer." else string error
            notifyFailure status model, Cmd.none
    | Some sessionId ->
        let mutable error = null
        if model.Client.TryStartTurn(sessionId, model.Composer.Text, &error) then
            { model with
                Composer.ChoosingSkill = false; Composer.Text = ""
                Composer.PromptHistory = ComposerBar.remember model.Composer.Text model.Composer.PromptHistory
                Revision = model.Revision + 1 } |> notify Strings.turnStarted, Cmd.none
        else
            let status = if isNull error then "Could not start turn." else string error
            notifyFailure status (refreshModelCatalog model), Cmd.none


let queue model =
    match model.SelectedSessionId with
    | None -> notifyInfo Strings.createSessionFirst model, Cmd.none
    | Some _ when String.IsNullOrWhiteSpace model.Composer.Text ->
        notifyInfo Strings.writePromptFirst model, Cmd.none
    | Some sessionId ->
        let mutable error = null
        if model.Client.QueueTurn(sessionId, model.Composer.Text, &error) then
            notify Strings.queuedNextTurn { model with Composer.ChoosingSkill = false; Composer.Text = ""; Revision = model.Revision + 1 }, Cmd.none
        else
            let status = if isNull error then "Could not queue." else string error
            notifyFailure status model, Cmd.none


let clearQueue model =
    match model.SelectedSessionId with
    | None -> notifyInfo Strings.createSessionFirst model, Cmd.none
    | Some sessionId ->
        let ok, status = HostCommand.clearQueue model.Client sessionId
        reportResult ok status model, Cmd.none


let dropQueue model =
    match model.SelectedSessionId with
    | None -> notifyInfo Strings.createSessionFirst model, Cmd.none
    | Some sessionId ->
        let ok, status = HostCommand.dropQueue model.Client sessionId
        reportResult ok status model, Cmd.none


let stopTurn model =
    match model.SelectedSessionId with
    | None -> notifyInfo Strings.createSessionFirst model, Cmd.none
    | Some sessionId ->
        let ok, status = HostCommand.stopTurn model.Client sessionId
        reportResult ok status model, Cmd.none


let revokeKind sessionId kind model =
    let mutable error = null
    let ok = model.Client.ForgetGrantKind(sessionId, kind, &error)
    reportResult ok (if ok then "Grant forgotten." else string error) model, Cmd.none

let forgetGrant model =
    match model.SelectedSessionId with
    | None -> notifyInfo Strings.createSessionFirst model, Cmd.none
    | Some sessionId ->
        let ok, status = HostCommand.forgetGrant model.Client sessionId
        reportResult ok status model, Cmd.none


let cancel sessionId model =
    let mutable error = null
    if model.Client.Interrupt(sessionId, &error) then
        reportResult true "Turn interrupted." model, Cmd.none
    else
        let status = if isNull error then "Could not interrupt." else string error
        notifyFailure status model, Cmd.none


let approve sessionId approvalId (accepted: bool) model =
    let ok = model.Client.ResolveApproval(sessionId, approvalId, accepted)
    let status = if ok then "Approval sent." else "discard approval " + approvalId
    (if ok then notify else notifyFailure) status { model with Revision = model.Revision + 1 }, Cmd.none


let acceptForTurn sessionId approvalId model =
    let ok = model.Client.ResolveApproval(sessionId, approvalId, Janus.Runtime.ApprovalDecision.AcceptForTurn)
    reportResult ok (if ok then "Approval sent." else "discard approval " + approvalId) model, Cmd.none

let acceptForSession sessionId approvalId model =
    let ok = model.Client.ResolveApproval(sessionId, approvalId, Janus.Runtime.ApprovalDecision.AcceptForSession)
    let status = if ok then "Approval sent." else "discard approval " + approvalId
    (if ok then notify else notifyFailure) status { model with Revision = model.Revision + 1 }, Cmd.none


let fork sessionId turnId model =
    let mutable error = null
    match model.Client.ForkSession(sessionId, turnId, &error) with
    | null ->
        let status = if isNull error then "Could not fork." else string error
        notifyFailure status model, Cmd.none
    | forkedId ->
        { model with
            SelectedSessionId = Some forkedId
            Catalog.Knowledge = None
            Catalog.KnowledgeError = None
            Workbench.McpReview = None
            Revision = model.Revision + 1 } |> notify Strings.forked,
        Cmd.none


let rollback sessionId model =
    let mutable error = null
    if model.Client.RollbackSession(sessionId, 1, &error) then
        reportResult true "Rolled back." model, Cmd.none
    else
        let status = if isNull error then "Could not rollback." else string error
        notifyFailure status model, Cmd.none


let rollbackTwo sessionId model =
    let ok, status = HostCommand.rollbackTwo model.Client sessionId
    reportResult ok status model, Cmd.none


let recover sessionId turnId retry model =
    if model.SelectedSessionId <> Some sessionId then
        notifyInfo "对话已切换，请重新选择操作。" model, Cmd.none
    else
        let mutable error = null
        let ok = model.Client.TryRecoverTurn(sessionId, turnId, retry, &error)
        reportResult ok (if ok then "Turn started." else string error) model, Cmd.none

let retry sessionId model =
    match model.Client.Snapshot.TrySession sessionId |> Option.bind (fun t -> List.tryLast t.Turns) with
    | Some turn -> recover sessionId turn.Id true model
    | None -> notifyInfo "Nothing to retry." model, Cmd.none


let compact sessionId model =
    let ok, status = HostCommand.compact model.Client sessionId
    reportResult ok status model, Cmd.none


let togglePin sessionId recurse model =
    match model.Client.Snapshot.TrySession sessionId with
    | Some session -> recurse (SetPinned(sessionId, not session.Pinned)) model
    | None -> notifyFailure "Thread not found." model, Cmd.none


let setPinned sessionId pinned model =
    let ok, status = HostCommand.setPinned model.Client sessionId pinned
    reportResult ok status model, Cmd.none


let setArchived sessionId archived model =
    let ok, status = HostCommand.setArchived model.Client sessionId archived
    reportResult ok status model, Cmd.none

