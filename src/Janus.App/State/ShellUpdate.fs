module Janus.App.ShellUpdate

open Elmish
open Janus.App.ShellModel
open Janus.App.ShellQueries

let rec update (msg: Msg) (model: Model) =
    match msg with
    | LoadEarlier id when model.SelectedSessionId = Some id ->
        model.Client.LoadEarlier id
        update Snapshot model
    | LoadEarlier _ -> model, Cmd.none
    | SupportAction (Support.Visit id) -> update (SelectSession id) model
    | SupportAction (Support.Stop id) ->
        let mutable error = null
        if model.Client.StopTurn(id, &error) then update (SupportAction Support.Refresh) model
        else notifyFailure "无法停止，请刷新运行状态。" model, Cmd.none
    | SupportAction action ->
        let next =
            match action with
            | Support.Inspect _ | Support.OpenArticle _ when not model.Overlay.SettingsOpen ->
                { model with Overlay.SettingsOpen = true; Overlay.SettingsSection = SettingsContract.Monitor
                             Support = Support.empty }
            | _ -> model
        if next.Overlay.SettingsOpen && next.Overlay.SettingsSection = SettingsContract.Monitor then
            { next with Support = Support.update next.Client action next.Support }, Cmd.none
        else model, Cmd.none
    | Snapshot ->
        let nowMs = System.DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        let next =
            { model with
                Revision = model.Revision + 1
                RailUi.NowUtcMs = nowMs
                Workbench.McpReview = currentMcpReview model
                Workbench.DismissedChangesetFingerprints =
                    Inspector.retainDismissals model.Client.Snapshot model.Workbench.DismissedChangesetFingerprints }
            |> TimelineActions.syncActiveTurnClocks nowMs
        WorkbenchActions.checkFiles (next, Cmd.none)
    | CustomizationsInvalidated -> scheduleDiscovery model
    | CustomizationsLoaded(sessionId, catalog, prior, review) ->
        let idle = { model with Catalog.DiscoveryPending = false; Catalog.DiscoveryDirty = false }
        if not model.Overlay.SettingsOpen || model.Overlay.SettingsSection <> SettingsContract.Customizations then idle, Cmd.none
        elif model.Catalog.DiscoveryDirty || model.SelectedSessionId <> sessionId then scheduleDiscovery idle
        else
            { idle with
                Catalog.Knowledge = catalog.Knowledge
                Catalog.KnowledgeError = catalog.KnowledgeError
                Catalog.Plugins = catalog.Plugins
                Catalog.PluginsError = catalog.PluginsError
                Catalog.Customizations = catalog.Customizations
                Catalog.CustomizationsError = catalog.CustomizationsError
                Overlay.CustomizationReview = if model.Overlay.CustomizationReview = prior then review else model.Overlay.CustomizationReview }, Cmd.none
    | WorkspaceChanged path -> { model with Workspace = path }, Cmd.none
    | OpenSkillMenu -> ComposerActions.show (Some ComposerMenu.quickSkill) model
    | CloseComposerMenu -> { model with Composer.Menu = None }, Cmd.none
    | ComposerChanged text -> ComposerActions.edit text text.Length model
    | ComposerEdited(text, caret) -> ComposerActions.edit text caret model
    | MoveComposerSelection delta -> ComposerActions.move delta model
    | AcceptCompletion choice -> ComposerActions.accept choice model
    | MentionFilesLoaded(token, files) -> ComposerActions.loaded token files model
    | SelectSession id -> SessionActions.selectSession id model |> WorkbenchActions.checkFiles
    | TitleDraftChanged text -> SessionActions.titleDraftChanged text model
    | McpNameChanged text -> WorkbenchActions.mcpNameChanged text model
    | McpCommandChanged text -> WorkbenchActions.mcpCommandChanged text model
    | McpArgsChanged text -> WorkbenchActions.mcpArgsChanged text model
    | InstallPluginFolder(sessionId, workspace, scope, path) -> CustomizationActions.installPluginFolder sessionId workspace scope path model
    | CustomizationAction action -> CustomizationActions.customizationAction action model
    | ReviewSessionMcp(sessionId, name, definitionId) -> CustomizationActions.reviewSessionMcp sessionId name definitionId model
    | SetSessionMcpTrust(sessionId, name, definitionId, trusted) -> CustomizationActions.setSessionMcpTrust sessionId name definitionId trusted model
    | Attach -> CustomizationActions.attach model
    | ClearMcp -> CustomizationActions.clearMcp model
    | Detach -> CustomizationActions.detach model
    | DetachMcpByName name -> CustomizationActions.detachMcpByName name model
    | SetTitle -> SessionActions.setTitle model
    | SetModel(sessionId, modelId) -> SessionActions.setModel sessionId modelId model
    | SetThinkingLevel(sessionId, level) -> SessionActions.setThinkingLevel sessionId (Some level) model
    | ResetThinkingLevel sessionId -> SessionActions.setThinkingLevel sessionId None model
    | SetContextWindow(sessionId, tokens) -> SessionActions.setContextWindow sessionId tokens model
    | ToggleFastMode sessionId -> SessionActions.toggleFastMode sessionId model
    | RefreshModelCatalog -> SessionActions.refreshCatalog model
    | SetModelRoute(role, id) -> SessionActions.setModelRoute role id model
    | SetWorkMode(sessionId, workMode) -> SessionActions.setWorkMode sessionId workMode model
    | SetApprovalPolicy(sessionId, policy) -> SessionActions.setApprovalPolicy sessionId policy model
    | CycleWorkMode -> SessionActions.cycleWorkMode model
    | ImplementPlan sessionId -> SessionActions.implementPlan sessionId model
    | SetWorkspace -> SessionActions.setWorkspace model
    | ChooseDraftWorkspace(id, path, save) ->
        match model.Client.Snapshot.TrySession id with
        | Some session when model.SelectedSessionId = Some id && Janus.Ahp.Reducer.canSwitchModeInPlace session ->
            let ok, status = HostCommand.setWorkspace model.Client id path
            if not ok then notifyFailure status model, Cmd.none
            else
                let next = refreshKnowledge { model with Workspace = path; Workbench.McpReview = None; Revision = model.Revision + 1 }
                if save then RailActions.addWorkspaceFolder path next
                else notify status next, Cmd.none
        | _ -> model, Cmd.none
    | ApplyWorkspaceFolder path -> SessionActions.applyWorkspaceFolder path model
    | Delete sessionId -> SessionActions.delete sessionId model
    | ModeChanged mode -> SessionActions.modeChanged mode model
    | NewSession -> SessionActions.newSession model
    | NewSessionInWorkspace ws -> SessionActions.newSessionInWorkspace ws model
    | Send -> SessionActions.send model
    | Queue -> SessionActions.queue model
    | ClearQueue -> SessionActions.clearQueue model
    | DropQueue -> SessionActions.dropQueue model
    | StopTurn -> SessionActions.stopTurn model
    | RevokeKind(sessionId, kind) -> SessionActions.revokeKind sessionId kind model
    | AcceptForTurn(sessionId, approvalId) -> SessionActions.acceptForTurn sessionId approvalId model
    | ForgetGrant -> SessionActions.forgetGrant model
    | Cancel sessionId -> SessionActions.cancel sessionId model
    | Approve(sessionId, approvalId, accepted) -> SessionActions.approve sessionId approvalId accepted model
    | AcceptForSession(sessionId, approvalId) -> SessionActions.acceptForSession sessionId approvalId model
    | Fork(sessionId, turnId) -> SessionActions.fork sessionId turnId model
    | Rollback sessionId -> SessionActions.rollback sessionId model
    | RollbackTwo sessionId -> SessionActions.rollbackTwo sessionId model
    | Retry sessionId -> SessionActions.retry sessionId model
    | ContinueTurn(sessionId, turnId) -> SessionActions.recover sessionId turnId false model
    | RetryTurn(sessionId, turnId) -> SessionActions.recover sessionId turnId true model
    | Compact sessionId -> SessionActions.compact sessionId model
    | ToggleRail -> ChromeActions.toggleRail model
    | ToggleWorkspace -> ChromeActions.toggleWorkspace model
    | ConsoleSpaceChanged height -> ChromeActions.consoleSpaceChanged height model
    | ResizeConsole height -> ChromeActions.resizeConsole height model
    | WindowWidthChanged width -> ChromeActions.windowWidthChanged width model
    | SetRailWidth width -> ChromeActions.setRailWidth width model
    | SetWorkspaceWidth width -> ChromeActions.setWorkspaceWidth width model
    | RailFilterChanged text -> RailActions.railFilterChanged text model
    | StartRename sessionId -> RailActions.startRename sessionId model
    | CancelRename -> RailActions.cancelRename model
    | EditTitle -> RailActions.editTitle model
    | RestorePrompt -> ShellCommands.restorePrompt model
    | SelectWorkspaceTab tab -> ChromeActions.selectWorkspaceTab tab model
    | SelectCenterView centerView -> ChromeActions.selectCenterView centerView model
    | SetTraceFilter filter -> TimelineActions.setTraceFilter filter model
    | ToggleBeat beatId -> TimelineActions.toggleBeat beatId model
    | FilesCounted(key,count) ->
        if model.SelectedSessionId = Some key.SessionId && (model.Workbench.ExistingFiles |> Option.map fst) = Some key then
            { model with Workbench.ExistingFiles = Some(key,count) }, Cmd.none
        else model, Cmd.none
    | ShowArtifactFolder(id, root, path) ->
        match model.Client.Snapshot.TrySession id with
        | Some t when model.SelectedSessionId = Some id && t.Workspace = root && MarkdownView.validWorkspacePath path ->
            try
                let full = Janus.Runtime.WorkspacePath.Resolve(root, path)
                match System.IO.FileInfo(full).Directory with
                | NonNull folder when folder.Exists && System.IO.File.Exists full ->
                    use _process = System.Diagnostics.Process.Start(System.Diagnostics.ProcessStartInfo(folder.FullName, UseShellExecute = true))
                    model, Cmd.none
                | _ -> notifyFailure "文件已移除或无法访问。" model, Cmd.none
            with _ -> notifyFailure "无法打开文件所在目录。" model, Cmd.none
        | _ -> model, Cmd.none
    | OpenArtifact(id, root, path) ->
        match model.Client.Snapshot.TrySession id with
        | Some t when model.SelectedSessionId = Some id && t.Workspace = root && MarkdownView.validWorkspacePath path ->
            let next, cmd = ChromeActions.selectWorkspaceTab Chrome.Files model
            { next with Workbench.FileRequest = Some(id, root, path, System.Guid.NewGuid()) }, cmd
        | _ -> model, Cmd.none
    | RefreshWorkspaceReview id -> WorkbenchActions.refreshReview id model
    | WorkspaceReviewed(id, revision, review) -> WorkbenchActions.reviewed id revision review model
    | OpenFrame(id, turn, artifact) -> WorkbenchActions.openFrame id turn artifact model
    | FrameLoaded(id, turn, png) -> WorkbenchActions.frameLoaded id turn png model
    | TogglePatch key -> WorkbenchActions.togglePatch key model
    | DismissChangesetStrip(sessionId, fingerprint) -> WorkbenchActions.dismissChangesetStrip sessionId fingerprint model
    | ExpandAllPatches keys -> WorkbenchActions.expandAllPatches keys model
    | CollapseAllPatches -> WorkbenchActions.collapseAllPatches model
    | OpenRenameMenu ->
        ShellCommands.commandQueryChanged Strings.menuRenameSession { model with Overlay.CommandMenuOpen = true }
    | ToggleCommandMenu -> ShellCommands.toggleCommandMenu model
    | CloseCommandMenu -> ShellCommands.closeCommandMenu model
    | CommandQueryChanged text -> ShellCommands.commandQueryChanged text model
    | MoveCommandSelection delta -> ShellCommands.moveCommandSelection delta model
    | ToggleBottom -> ChromeActions.toggleBottom model
    | NextSession -> ShellCommands.nextSession update model
    | PrevSession -> ShellCommands.prevSession update model
    | TogglePin sessionId -> SessionActions.togglePin sessionId update model
    | SetPinned(sessionId, pinned) -> SessionActions.setPinned sessionId pinned model
    | SetArchived(sessionId, archived) -> SessionActions.setArchived sessionId archived model
    | ToggleArchivedView -> RailActions.toggleArchivedView model
    | ToggleTheme -> ShellCommands.toggleTheme update model
    | SetTheme next -> ShellCommands.setTheme next model
    | SetEnterToSend value -> ShellCommands.setEnterToSend value model
    | OpenSettings section ->
        let opened, cmd = ShellCommands.openSettings section { model with Support = Support.empty }
        if section = SettingsContract.Monitor then
            let action = model.SelectedSessionId |> Option.map Support.Inspect |> Option.defaultValue Support.Refresh
            update (SupportAction action) opened
        else opened, cmd
    | CloseSettings -> ShellCommands.closeSettings { model with Support = Support.empty }
    | ToggleGroupByWorkspace -> RailActions.toggleGroupByWorkspace update model
    | SetWorkspaceGrouping value -> RailActions.setWorkspaceGrouping value model
    | SetWorkspaceSort order -> ShellQueries.changeRail model { model.RailUi.Rail with WorkspaceSort = order }
    | SetSortOrder order -> RailActions.setSortOrder order model
    | SetStatusFilter filter -> RailActions.setStatusFilter filter model
    | SetModeFilter mode -> RailActions.setModeFilter mode model
    | SetWorkspaceFilter key -> RailActions.setWorkspaceFilter key model
    | SetCreatedFilter range -> RailActions.setCreatedFilter range model
    | SetUpdatedFilter range -> RailActions.setUpdatedFilter range model
    | SetVisibleProperties props -> RailActions.setVisibleProperties props model
    | ToggleForks -> RailActions.toggleForks model
    | ToggleCompactRail -> RailActions.toggleCompactRail model
    | ToggleRecentSection -> RailActions.toggleRecentSection model
    | ToggleWorkspaceGroup key -> RailActions.toggleWorkspaceGroup key model
    | ToggleWorkspaceVisibility key -> RailActions.toggleWorkspaceVisibility key model
    | MoveWorkspace(key, neighbor) -> RailActions.moveWorkspace key neighbor model
    | ResetRailView -> RailActions.resetRailView update model
    | AddWorkspaceFolder path -> RailActions.addWorkspaceFolder path model
    | TogglePinWorkspace key -> RailActions.togglePinWorkspace key model
    | RemoveWorkspaceGroup key -> RailActions.removeWorkspaceGroup key model
    | RestoreHiddenWorkspaces -> RailActions.restoreHiddenWorkspaces model
    | ArchiveWorkspace(workspaceKey, archived) -> RailActions.archiveWorkspace workspaceKey archived model
    | ExpandAllWorkspaces -> RailActions.expandAllWorkspaces model
    | CollapseAllWorkspaces -> RailActions.collapseAllWorkspaces model
    | ResetRailFilters -> RailActions.resetRailFilters model
    | TickClock nowMs -> ShellCommands.tickClock nowMs model
    | ToggleSearch -> RailActions.toggleSearch model
    | ToggleActivityItem itemId -> TimelineActions.toggleActivityItem itemId model
    | ToggleTurnActivity turnId -> TimelineActions.toggleTurnActivity turnId model
    | ToggleTaskBoard sessionId -> TimelineActions.toggleTaskBoard sessionId model
    | CopyText text -> ShellCommands.copyText text model
    | CopySessionLink id -> ShellCommands.copySessionLink id model
    | OpenSessionLink id ->
        match model.Client.Snapshot.TrySession id with
        | None -> notifyFailure Strings.sessionUnavailable model, Cmd.none
        | Some session ->
            let cleared, _ = RailActions.resetRailFilters model
            update (SelectSession id) { cleared with RailUi.ShowArchived = session.Archived; RailUi.HistoryMatches = Set.empty }
    | ExportSession(id, format) -> ShellCommands.exportSession id (Some format) model
    | CustomizeExport id -> ShellCommands.exportSession id None model
    | OpenSessionWorkspace id -> ShellCommands.openWorkspace id model
    | SessionActionFinished (Ok text) -> notify text model, Cmd.none
    | SessionActionFinished (Error error) -> notifyFailure error model, Cmd.none
    | ClipboardWritten (Error error) -> ShellCommands.clipboardError error model
    | ClipboardWritten (Ok ()) -> ShellCommands.clipboardOk model
    | DismissFeedback id -> ShellCommands.dismissFeedback id model
    | ExpireFeedback id -> ShellCommands.expireFeedback id model
    | JumpSession index -> ShellCommands.jumpSession index update model
    | RunCommand id -> ShellCommands.runCommand id update model
