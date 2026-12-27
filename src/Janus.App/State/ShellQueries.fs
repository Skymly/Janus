module Janus.App.ShellQueries

open System
open Elmish
open Janus.Ahp
open Janus.Host
open Janus.App.ShellModel

let refreshModelCatalog (model: Model) =
    let mutable catalog = Unchecked.defaultof<HostModels>
    let mutable error = null
    if model.Client.TryGetModelCatalog(&catalog, &error) then
        { model with Catalog.ModelCatalog = Array.toList catalog.Models
                     Catalog.ModelDescriptors = Array.toList catalog.Descriptors
                     Catalog.ModelRoutes = Option.ofObj catalog.Routes
                     Catalog.ModelSettingsError = None }
    else
        { model with Catalog.ModelSettingsError = Some (Strings.readModelCatalogFailed (string error)) }

let affectsCustomizations = function
    | CustomizationsChanged | ThreadModeSwitched _ | ThreadWorkspaceSet _ | ThreadWorkModeSet _
    | ThreadMcpAttached _ | ThreadMcpRegistered _ | ThreadMcpTrustChanged _
    | ThreadMcpCleared _ | ThreadMcpDetached _ -> true
    | _ -> false

let customizationAlert (catalog: CatalogState) =
    catalog.CustomizationsError.IsSome || catalog.PluginsError.IsSome || catalog.KnowledgeError.IsSome
    || (catalog.Plugins |> Option.exists (fun result -> not result.Diagnostics.IsEmpty))
    || (catalog.Customizations |> Option.exists (fun result ->
        not result.Diagnostics.IsEmpty || (result.Definitions |> Seq.exists (fun row -> not row.Trusted))))
    || (catalog.Knowledge |> Option.exists (fun result ->
        not result.Diagnostics.IsEmpty || not result.Hooks.Diagnostics.IsEmpty
        || (result.Hooks.Definitions |> Seq.exists (fun row -> not row.Trusted))))

let refreshKnowledge (model: Model) =
    match model.SelectedThreadId with
    | None -> { model with Catalog.Knowledge = None; Catalog.KnowledgeError = None }
    | Some threadId ->
        let mutable discovery = Janus.Runtime.KnowledgeDiscovery.Empty
        let mutable error = null
        if model.Client.TryDiscoverKnowledge(threadId, &discovery, &error) then
            { model with Catalog.Knowledge = Some discovery; Catalog.KnowledgeError = None }
        else { model with Catalog.Knowledge = None; Catalog.KnowledgeError = Some (Strings.readKnowledgeFailed (string error)) }

let refreshCustomizations (model: Model) =
    let model = refreshKnowledge model
    match model.SelectedThreadId with
    | None -> { model with Catalog.Customizations = None; Catalog.CustomizationsError = None; Overlay.CustomizationReview = None; Catalog.Plugins = None; Catalog.PluginsError = None }
    | Some threadId ->
        let mutable plugins = PluginDiscovery.Empty
        let mutable pluginError = null
        let model =
            if model.Client.TryDiscoverPlugins(threadId, &plugins, &pluginError) then
                { model with Catalog.Plugins = Some plugins; Catalog.PluginsError = None }
            else { model with Catalog.Plugins = None; Catalog.PluginsError = Some (Strings.readPluginsFailed (string pluginError)) }
        let mutable discovery = McpDiscoveryResult.Empty
        let mutable error = null
        if model.Client.TryDiscoverThreadMcp(threadId, &discovery, &error) then
            let review =
                model.Overlay.CustomizationReview
                |> Option.filter (fun review ->
                    let matches id hash trusted = id = review.DefinitionId && hash = review.ConfigHash && not trusted
                    review.ThreadId = threadId
                    && (match model.Client.FindThread threadId with null -> false | thread -> review.Workspace = thread.Workspace)
                    && ((discovery.Definitions |> Seq.exists (fun row -> matches row.DefinitionId row.ConfigHash row.Trusted))
                        || (model.Catalog.Knowledge |> Option.exists (fun knowledge ->
                            knowledge.Hooks.Definitions |> Seq.exists (fun row -> matches row.DefinitionId row.ConfigHash row.Trusted)))))
            { model with Catalog.Customizations = Some discovery; Catalog.CustomizationsError = None; Overlay.CustomizationReview = review }
        else
            { model with Catalog.Customizations = None; Catalog.CustomizationsError = Some (Strings.readCustomizationsFailed (string error)); Overlay.CustomizationReview = None }

let scheduleDiscovery (model: Model) =
    if not model.Overlay.SettingsOpen || model.Overlay.SettingsSection <> SettingsContract.Customizations then model, Cmd.none
    elif model.Catalog.DiscoveryPending then { model with Catalog.DiscoveryDirty = true }, Cmd.none
    else
        let load () =
            System.Threading.Tasks.Task.Run(fun () ->
                try
                    let fresh = refreshCustomizations model
                    CustomizationsLoaded(model.SelectedThreadId, fresh.Catalog, model.Overlay.CustomizationReview, fresh.Overlay.CustomizationReview)
                with _ ->
                    let failed = { model.Catalog with CustomizationsError = Some "无法刷新配置，请检查 Host 连接。" }
                    CustomizationsLoaded(model.SelectedThreadId, failed, model.Overlay.CustomizationReview, None))
        { model with Catalog.DiscoveryPending = true; Catalog.DiscoveryDirty = false }, Cmd.OfTask.perform load () id

let newThreadTitle (model: Model) =
    let cleaned = model.RailUi.TitleDraft.Replace("\r", "").Replace("\n", "").Trim()
    let selectedTitle =
        model.SelectedThreadId
        |> Option.bind (fun id ->
            match model.Client.FindThread id with
            | null -> None
            | thread -> Some (thread.Title.Trim()))
    if String.IsNullOrWhiteSpace cleaned || not model.RailUi.NewTitleEdited
       || model.RailUi.EditingTitle
       || model.RailUi.RenamingId.IsSome
       || selectedTitle = Some cleaned then
        "Thread"
    else
        cleaned

let persistRail (model: Model) =
    model.RailUi.RailStatePath |> Option.iter (fun path -> RailState.save path model.RailUi.Rail)

let changeRail model rail =
    let next = { model with RailUi.Rail = rail }
    persistRail next
    next, Cmd.none

let publishFeedback tone status model =
    { model with Feedback = FeedbackState.publish tone (Strings.hostStatus status) model.Feedback }

let notify status model =
    publishFeedback FeedbackState.Success status model

let notifyInfo status model =
    publishFeedback FeedbackState.Info status model

let notifyWarning status model =
    publishFeedback FeedbackState.Warning status model

let notifyFailure status model =
    publishFeedback FeedbackState.Error status model

let reportResult ok status model =
    if ok then notify status { model with Revision = model.Revision + 1 }
    else notifyFailure status model

let currentMcpReview (model: Model) =
    model.Workbench.McpReview
    |> Option.filter (fun review ->
        model.SelectedThreadId = Some review.ThreadId
        && match model.Client.FindThread review.ThreadId with
           | null -> false
           | thread ->
               thread.Workspace = review.Workspace
               && (thread.McpBindings |> List.exists (fun binding ->
                   binding.Name = review.Name && binding.DefinitionId = review.DefinitionId && binding.Trust = McpTrust.Pending)))

let changeSettings (model: Model) =
    let preferences : UserPreferences.Persisted =
        { Theme = model.Preferences.ThemeMode
          DefaultMode = model.Preferences.Mode
          EnterToSend = model.Preferences.EnterToSend }
    match model.Preferences.SettingsPath with
    | Some path when not (UserPreferences.save path preferences) ->
        { model with Feedback = FeedbackState.publishPersistent FeedbackState.Warning Strings.settingsSaveFailed model.Feedback }, Cmd.none
    | _ when model.Overlay.SettingsOpen -> notify Strings.settingsApplied model, Cmd.none
    | _ -> model, Cmd.none

let hasRailFilter model =
    not (String.IsNullOrWhiteSpace model.RailUi.RailFilter)
    || model.RailUi.StatusFilter <> ThreadRail.AllStatus || model.RailUi.ModeFilter.IsSome || model.RailUi.WorkspaceFilter.IsSome
    || model.RailUi.CreatedFilter <> ThreadRail.AnyTime || model.RailUi.UpdatedFilter <> ThreadRail.AnyTime

let filteredRowsFor (session: Session) (model: Model) =
    ThreadRail.query
        session
        model.SelectedThreadId
        model.RailUi.RailFilter
        model.RailUi.ShowArchived
        model.RailUi.ModeFilter
        model.RailUi.StatusFilter
        model.RailUi.Rail.SortOrder
    |> List.filter (fun row ->
        (model.RailUi.Rail.ShowForks || row.ForkSource.IsNone)
        && (model.RailUi.WorkspaceFilter |> Option.forall ((=) (ThreadRail.workspaceKey row.Workspace row.Mode)))
        && ThreadRail.withinTimeRange model.RailUi.NowUtcMs model.RailUi.CreatedFilter row.CreatedAtUtc
        && ThreadRail.withinTimeRange model.RailUi.NowUtcMs model.RailUi.UpdatedFilter (ThreadRail.updatedTime row))

let workspaceLayout model items =
    let rail = model.RailUi.Rail
    let recentLimit = if rail.ShowRecentSection && not model.RailUi.ShowArchived then 8 else 0
    let query = model.RailUi.RailFilter.Trim()
    let saved =
        rail.SavedWorkspaces
        |> List.filter (fun path -> (ThreadRail.workspaceName path "coding").Contains(query, StringComparison.OrdinalIgnoreCase))
    let otherFilters = hasRailFilter { model with RailUi.RailFilter = "" }
    let layout =
        ThreadRail.buildWorkspaceLayout items saved rail.PinnedWorkspaces rail.HiddenWorkspaces
            model.RailUi.ShowArchived otherFilters recentLimit rail.CollapsedWorkspaces
    let ordered (groups: ThreadRail.WorkspaceGroup list) =
        match rail.WorkspaceSort with
        | None -> ThreadRail.orderWorkspaces rail.WorkspaceOrder (fun (g: ThreadRail.WorkspaceGroup) -> g.Key) groups
        | Some ThreadRail.TitleAsc -> groups
        | Some order ->
            let time (row: ThreadRail.Row) = if order = ThreadRail.CreatedDesc then row.CreatedAtUtc else ThreadRail.updatedTime row
            groups |> List.sortByDescending (fun group -> group.Rows |> List.fold (fun latest row -> max latest (time row)) None)
    { layout with PinnedWorkspaces = ordered layout.PinnedWorkspaces; Workspaces = ordered layout.Workspaces }

let filteredRows model = filteredRowsFor model.Client.Snapshot model

let visibleRows model =
    let items = filteredRows model
    if not model.RailUi.Rail.GroupByWorkspace then items
    else
        let layout = workspaceLayout model items
        let expanded (group: ThreadRail.WorkspaceGroup) =
            if model.RailUi.Rail.CollapsedWorkspaces.Contains group.Key then [] else group.Rows
        [ yield! List.collect expanded layout.PinnedWorkspaces
          yield! layout.PinnedRows
          yield! List.collect expanded layout.Workspaces
          yield! layout.RecentRows ]

let workspaceChoicesFor (session: Session) model =
    ThreadRail.workspaceChoices session.Threads model.RailUi.Rail.SavedWorkspaces
    |> ThreadRail.orderWorkspaces model.RailUi.Rail.WorkspaceOrder fst

let workspaceChoices model = workspaceChoicesFor model.Client.Snapshot model

let toggleSetKey key set =
    if Set.contains key set then Set.remove key set else Set.add key set

let createThreadInWorkspaceWithMode (model: Model) (modeOverride: string option) (workspacePath: string) =
    let resolvedMode =
        match modeOverride with
        | Some m when not (String.IsNullOrWhiteSpace m) -> m
        | _ -> if String.IsNullOrWhiteSpace model.Preferences.Mode then "coding" else model.Preferences.Mode
    if String.Equals(resolvedMode, "cowork", StringComparison.OrdinalIgnoreCase) then
        let title = newThreadTitle model
        let id = model.Client.CreateThread(title, "", "cowork")
        let key = ThreadRail.workspaceKey "" "cowork"
        let next =
            { model with
                Chrome = { model.Chrome with CompactRailOpen = false }
                SelectedThreadId = Some id
                Catalog.Knowledge = None
                Catalog.KnowledgeError = None
                Workbench.McpReview = None
                RailUi.TitleDraft = title
                RailUi.NewTitleEdited = false
                RailUi.RenamingId = None
                RailUi.EditingTitle = false
                RailUi.Rail = { (model.RailUi.Rail) with HiddenWorkspaces = Set.remove key model.RailUi.Rail.HiddenWorkspaces; CollapsedWorkspaces = Set.remove key model.RailUi.Rail.CollapsedWorkspaces }
                Revision = model.Revision + 1 }
        if next.RailUi.Rail <> model.RailUi.Rail then
            persistRail next
        notify Strings.threadCreated next, Cmd.none
    else
        let mutable accepted = ""
        let mutable error = null
        if WorkspacePath.TryAccept(resolvedMode, workspacePath, &accepted, &error) then
            let title = newThreadTitle model
            let id = model.Client.CreateThread(title, accepted, resolvedMode)
            let key = ThreadRail.workspaceKey accepted resolvedMode
            let next =
                { model with
                    Workspace = accepted
                    Chrome = { model.Chrome with CompactRailOpen = false }
                    SelectedThreadId = Some id
                    Catalog.Knowledge = None
                    Catalog.KnowledgeError = None
                    Workbench.McpReview = None
                    RailUi.TitleDraft = title
                    RailUi.NewTitleEdited = false
                    RailUi.RenamingId = None
                    RailUi.EditingTitle = false
                    RailUi.Rail = { (model.RailUi.Rail) with HiddenWorkspaces = Set.remove key model.RailUi.Rail.HiddenWorkspaces; CollapsedWorkspaces = Set.remove key model.RailUi.Rail.CollapsedWorkspaces }
                    Revision = model.Revision + 1 }
            if next.RailUi.Rail <> model.RailUi.Rail then
                persistRail next
            notify Strings.threadCreated next, Cmd.none
        else
            let status = if isNull error then WorkspacePath.MissingFolder else string error
            notifyFailure status model, Cmd.none

