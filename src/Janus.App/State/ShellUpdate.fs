module Janus.App.ShellUpdate

open Elmish
open Janus.App.ShellModel
open Janus.App.ShellQueries

let rec update (msg: Msg) (model: Model) =
    match msg with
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
    | CustomizationsLoaded(threadId, catalog, prior, review) ->
        let idle = { model with Catalog.DiscoveryPending = false; Catalog.DiscoveryDirty = false }
        if not model.Overlay.SettingsOpen || model.Overlay.SettingsSection <> SettingsContract.Customizations then idle, Cmd.none
        elif model.Catalog.DiscoveryDirty || model.SelectedThreadId <> threadId then scheduleDiscovery idle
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
    | ChooseSkill show ->
        let next = { model with Composer.ChoosingSkill = show }
        (if show then refreshKnowledge next else next), Cmd.none
    | ComposerChanged text -> ThreadActions.composerChanged text model
    | SelectThread id -> ThreadActions.selectThread id model |> WorkbenchActions.checkFiles
    | TitleDraftChanged text -> ThreadActions.titleDraftChanged text model
    | McpNameChanged text -> WorkbenchActions.mcpNameChanged text model
    | McpCommandChanged text -> WorkbenchActions.mcpCommandChanged text model
    | McpArgsChanged text -> WorkbenchActions.mcpArgsChanged text model
    | InstallPluginFolder(threadId, workspace, scope, path) -> CustomizationActions.installPluginFolder threadId workspace scope path model
    | CustomizationAction action -> CustomizationActions.customizationAction action model
    | ReviewThreadMcp(threadId, name, definitionId) -> CustomizationActions.reviewThreadMcp threadId name definitionId model
    | SetThreadMcpTrust(threadId, name, definitionId, trusted) -> CustomizationActions.setThreadMcpTrust threadId name definitionId trusted model
    | Attach -> CustomizationActions.attach model
    | ClearMcp -> CustomizationActions.clearMcp model
    | Detach -> CustomizationActions.detach model
    | DetachMcpByName name -> CustomizationActions.detachMcpByName name model
    | SetTitle -> ThreadActions.setTitle model
    | SetModel(threadId, modelId) -> ThreadActions.setModel threadId modelId model
    | SetThinkingLevel(threadId, level) -> ThreadActions.setThinkingLevel threadId (Some level) model
    | ResetThinkingLevel threadId -> ThreadActions.setThinkingLevel threadId None model
    | SetContextWindow(threadId, tokens) -> ThreadActions.setContextWindow threadId tokens model
    | ToggleFastMode threadId -> ThreadActions.toggleFastMode threadId model
    | RefreshModelCatalog -> ThreadActions.refreshCatalog model
    | SetModelRoute(role, id) -> ThreadActions.setModelRoute role id model
    | SetWorkMode(threadId, workMode) -> ThreadActions.setWorkMode threadId workMode model
    | SetApprovalPolicy(threadId, policy) -> ThreadActions.setApprovalPolicy threadId policy model
    | CycleWorkMode -> ThreadActions.cycleWorkMode model
    | ImplementPlan threadId -> ThreadActions.implementPlan threadId model
    | SetWorkspace -> ThreadActions.setWorkspace model
    | ChooseDraftWorkspace(id, path, save) ->
        match model.Client.Snapshot.TryThread id with
        | Some thread when model.SelectedThreadId = Some id && Janus.Ahp.Reducer.canSwitchModeInPlace thread ->
            let ok, status = HostCommand.setWorkspace model.Client id path
            if not ok then notifyFailure status model, Cmd.none
            else
                let next = refreshKnowledge { model with Workspace = path; Workbench.McpReview = None; Revision = model.Revision + 1 }
                if save then RailActions.addWorkspaceFolder path next
                else notify status next, Cmd.none
        | _ -> model, Cmd.none
    | ApplyWorkspaceFolder path -> ThreadActions.applyWorkspaceFolder path model
    | Delete threadId -> ThreadActions.delete threadId model
    | ModeChanged mode -> ThreadActions.modeChanged mode model
    | NewThread -> ThreadActions.newThread model
    | NewThreadInWorkspace ws -> ThreadActions.newThreadInWorkspace ws model
    | Send -> ThreadActions.send model
    | Queue -> ThreadActions.queue model
    | ClearQueue -> ThreadActions.clearQueue model
    | DropQueue -> ThreadActions.dropQueue model
    | StopTurn -> ThreadActions.stopTurn model
    | RevokeKind(threadId, kind) -> ThreadActions.revokeKind threadId kind model
    | AcceptForTurn(threadId, approvalId) -> ThreadActions.acceptForTurn threadId approvalId model
    | ForgetGrant -> ThreadActions.forgetGrant model
    | Cancel threadId -> ThreadActions.cancel threadId model
    | Approve(threadId, approvalId, accepted) -> ThreadActions.approve threadId approvalId accepted model
    | AcceptForThread(threadId, approvalId) -> ThreadActions.acceptForThread threadId approvalId model
    | Fork(threadId, turnId) -> ThreadActions.fork threadId turnId model
    | Rollback threadId -> ThreadActions.rollback threadId model
    | RollbackTwo threadId -> ThreadActions.rollbackTwo threadId model
    | Retry threadId -> ThreadActions.retry threadId model
    | ContinueTurn(threadId, turnId) -> ThreadActions.recover threadId turnId false model
    | RetryTurn(threadId, turnId) -> ThreadActions.recover threadId turnId true model
    | Compact threadId -> ThreadActions.compact threadId model
    | ToggleRail -> ChromeActions.toggleRail model
    | ToggleWorkspace -> ChromeActions.toggleWorkspace model
    | ConsoleSpaceChanged height -> ChromeActions.consoleSpaceChanged height model
    | ResizeConsole height -> ChromeActions.resizeConsole height model
    | WindowWidthChanged width -> ChromeActions.windowWidthChanged width model
    | SetRailWidth width -> ChromeActions.setRailWidth width model
    | SetWorkspaceWidth width -> ChromeActions.setWorkspaceWidth width model
    | RailFilterChanged text -> RailActions.railFilterChanged text model
    | StartRename threadId -> RailActions.startRename threadId model
    | CancelRename -> RailActions.cancelRename model
    | EditTitle -> RailActions.editTitle model
    | RestorePrompt -> ShellCommands.restorePrompt model
    | SelectWorkspaceTab tab -> ChromeActions.selectWorkspaceTab tab model
    | SelectCenterView centerView -> ChromeActions.selectCenterView centerView model
    | SetTraceFilter filter -> TimelineActions.setTraceFilter filter model
    | ToggleBeat beatId -> TimelineActions.toggleBeat beatId model
    | FilesCounted(key,count) ->
        if model.SelectedThreadId = Some key.ThreadId && (model.Workbench.ExistingFiles |> Option.map fst) = Some key then
            { model with Workbench.ExistingFiles = Some(key,count) }, Cmd.none
        else model, Cmd.none
    | ShowArtifactFolder(id, root, path) ->
        match model.Client.Snapshot.TryThread id with
        | Some t when model.SelectedThreadId = Some id && t.Workspace = root && MarkdownView.validWorkspacePath path ->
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
        match model.Client.Snapshot.TryThread id with
        | Some t when model.SelectedThreadId = Some id && t.Workspace = root && MarkdownView.validWorkspacePath path ->
            let next, cmd = ChromeActions.selectWorkspaceTab Chrome.Files model
            { next with Workbench.FileRequest = Some(id, root, path, System.Guid.NewGuid()) }, cmd
        | _ -> model, Cmd.none
    | RefreshWorkspaceReview id -> WorkbenchActions.refreshReview id model
    | WorkspaceReviewed(id, revision, review) -> WorkbenchActions.reviewed id revision review model
    | OpenFrame(id, turn, artifact) -> WorkbenchActions.openFrame id turn artifact model
    | FrameLoaded(id, turn, png) -> WorkbenchActions.frameLoaded id turn png model
    | TogglePatch key -> WorkbenchActions.togglePatch key model
    | DismissChangesetStrip(threadId, fingerprint) -> WorkbenchActions.dismissChangesetStrip threadId fingerprint model
    | ExpandAllPatches keys -> WorkbenchActions.expandAllPatches keys model
    | CollapseAllPatches -> WorkbenchActions.collapseAllPatches model
    | OpenRenameMenu ->
        ShellCommands.commandQueryChanged Strings.menuRenameThread { model with Overlay.CommandMenuOpen = true }
    | ToggleCommandMenu -> ShellCommands.toggleCommandMenu model
    | CloseCommandMenu -> ShellCommands.closeCommandMenu model
    | CommandQueryChanged text -> ShellCommands.commandQueryChanged text model
    | MoveCommandSelection delta -> ShellCommands.moveCommandSelection delta model
    | ToggleBottom -> ChromeActions.toggleBottom model
    | NextThread -> ShellCommands.nextThread update model
    | PrevThread -> ShellCommands.prevThread update model
    | TogglePin threadId -> ThreadActions.togglePin threadId update model
    | SetPinned(threadId, pinned) -> ThreadActions.setPinned threadId pinned model
    | SetArchived(threadId, archived) -> ThreadActions.setArchived threadId archived model
    | ToggleArchivedView -> RailActions.toggleArchivedView model
    | ToggleTheme -> ShellCommands.toggleTheme update model
    | SetTheme next -> ShellCommands.setTheme next model
    | SetEnterToSend value -> ShellCommands.setEnterToSend value model
    | OpenSettings section -> ShellCommands.openSettings section model
    | CloseSettings -> ShellCommands.closeSettings model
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
    | ToggleTaskBoard threadId -> TimelineActions.toggleTaskBoard threadId model
    | CopyText text -> ShellCommands.copyText text model
    | ClipboardWritten (Error error) -> ShellCommands.clipboardError error model
    | ClipboardWritten (Ok ()) -> ShellCommands.clipboardOk model
    | DismissFeedback id -> ShellCommands.dismissFeedback id model
    | ExpireFeedback id -> ShellCommands.expireFeedback id model
    | JumpThread index -> ShellCommands.jumpThread index update model
    | RunCommand id -> ShellCommands.runCommand id update model
