module Janus.App.Shell

open System
open Avalonia
open Avalonia.Controls
open Avalonia.Controls.ApplicationLifetimes
open Avalonia.Controls.Primitives
open Avalonia.Controls.Shapes
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Input
open Avalonia.Input.Platform
open Avalonia.VisualTree
open Avalonia.Layout
open Avalonia.Media
open Avalonia.Platform.Storage
open Avalonia.Threading
open Elmish
open Janus.Ahp
open Janus.Host

let windowTitle = "Janus"

[<RequireQualifiedAccess>]
type StatusNotice = Hidden | Transient of Guid | Failure of string

type McpLaunchReview =
    { ThreadId: string
      Workspace: string
      Name: string
      DefinitionId: string
      Preview: string }

type Model =
    { Client: IAhpClient
      Workspace: string
      Composer: string
      Mode: string
      SelectedThreadId: string option
      TitleDraft: string
      McpName: string
      McpCommand: string
      McpArgs: string
      McpReview: McpLaunchReview option
      Status: string
      StatusNotice: StatusNotice
      Revision: int
      CompactRailOpen: bool
      ConsoleHeight: float
      WindowWidth: float
      Chrome: Chrome.State
      RailFilter: string
      RenamingId: string option
      EditingTitle: bool
      PromptHistory: string list
      HeaderMenuOpen: bool
      ComposerMenuOpen: bool
      ExpandedPatches: string list
      CommandMenuOpen: bool
      CommandQuery: string
      ModelCatalog: string list
      ModelDescriptors: Janus.Runtime.ModelDescriptor list
      ModelRoutes: Janus.Runtime.ModelRoutes option
      ModelSettingsError: string option
      Customizations: McpDiscoveryResult option
      Plugins: PluginDiscovery option
      PluginsError: string option
      Knowledge: Janus.Runtime.KnowledgeDiscovery option
      KnowledgeError: string option
      CustomizationsError: string option
      CustomizationReview: SettingsPage.CustomizationReview option
      ShowArchived: bool
      ThemeMode: Theme.Mode
      EnterToSend: bool
      SettingsOpen: bool
      SettingsSection: SettingsPage.Section
      SettingsPath: string option
      Rail: RailState.Persisted
      WorkspaceFilter: string option
      CreatedFilter: ThreadRail.TimeRange
      UpdatedFilter: ThreadRail.TimeRange
      StatusFilter: ThreadRail.StatusFilter
      NowUtcMs: int64
      RailStatePath: string option
      ModeFilter: string option
      ExpandedItems: Set<string>
      ExpandedTurnActivities: Set<string>
      CommandSelectedIndex: int
      SearchOpen: bool
      CopiedNotice: string option }

type Msg =
    | Snapshot
    | WorkspaceChanged of string
    | ComposerChanged of string
    | ModeChanged of string
    | SelectThread of string
    | TitleDraftChanged of string
    | SetTitle
    | SetModel of threadId: string * modelId: string option
    | SetWorkMode of threadId: string * workMode: string
    | CycleWorkMode
    | ImplementPlan of threadId: string
    | SetApprovalPolicy of threadId: string * policy: string
    | SetThinkingLevel of threadId: string * level: string
    | ResetThinkingLevel of threadId: string
    | SetContextWindow of threadId: string * tokens: int
    | ToggleFastMode of threadId: string
    | RefreshModelCatalog
    | SetModelRoute of role: string * id: string option
    | SetWorkspace
    | McpNameChanged of string
    | McpCommandChanged of string
    | McpArgsChanged of string
    | ReviewThreadMcp of threadId: string * name: string * definitionId: string
    | SetThreadMcpTrust of threadId: string * name: string * definitionId: string * trusted: bool
    | Attach
    | ClearMcp
    | Detach
    | Delete of threadId: string
    | NewThread
    | Send
    | Queue
    | ClearQueue
    | DropQueue
    | StopTurn
    | ForgetGrant
    | Cancel of threadId: string
    | Approve of threadId: string * approvalId: string * accepted: bool
    | AcceptForThread of threadId: string * approvalId: string
    | Fork of threadId: string * turnId: string
    | Rollback of threadId: string
    | RollbackTwo of threadId: string
    | Retry of threadId: string
    | Compact of threadId: string
    | ToggleRail
    | ToggleWorkspace
    | ConsoleSpaceChanged of float
    | ResizeConsole of float
    | WindowWidthChanged of float
    | SetRailWidth of float
    | SetWorkspaceWidth of float
    | RailFilterChanged of string
    | StartRename of threadId: string
    | CancelRename
    | EditTitle
    | ToggleHeaderMenu
    | ToggleComposerMenu
    | RestorePrompt
    | SelectWorkspaceTab of Chrome.WorkspaceTab
    | TogglePatch of string
    | ToggleCommandMenu
    | CloseCommandMenu
    | CommandQueryChanged of string
    | RunCommand of string
    | NextThread
    | PrevThread
    | JumpThread of int
    | ToggleBottom
    | TogglePin of threadId: string
    | SetPinned of threadId: string * pinned: bool
    | SetArchived of threadId: string * archived: bool
    | ToggleArchivedView
    | ToggleTheme
    | SetTheme of Theme.Mode
    | SetEnterToSend of bool
    | OpenSettings of SettingsPage.Section
    | CloseSettings
    | CustomizationAction of SettingsPage.Action
    | InstallPluginFolder of threadId: string * workspace: string * scope: Janus.Runtime.KnowledgeScope * path: string
    | ToggleGroupByWorkspace
    | SetWorkspaceGrouping of bool
    | SetSortOrder of ThreadRail.SortOrder
    | SetStatusFilter of ThreadRail.StatusFilter
    | SetWorkspaceFilter of string option
    | SetCreatedFilter of ThreadRail.TimeRange
    | SetUpdatedFilter of ThreadRail.TimeRange
    | SetVisibleProperties of Set<ThreadRail.RowProperty>
    | ToggleForks
    | ToggleWorkspaceVisibility of string
    | MoveWorkspace of key: string * neighbor: string
    | ResetRailView
    | ToggleCompactRail
    | ToggleRecentSection
    | SetModeFilter of string option
    | ToggleWorkspaceGroup of string
    | AddWorkspaceFolder of string
    | TogglePinWorkspace of string
    | RemoveWorkspaceGroup of string
    | RestoreHiddenWorkspaces
    | ArchiveWorkspace of workspaceKey: string * archived: bool
    | ExpandAllWorkspaces
    | CollapseAllWorkspaces
    | ResetRailFilters
    | TickClock of int64
    | ToggleSearch
    | ToggleActivityItem of string
    | ToggleTurnActivity of string
    | ExpandAllPatches of string list
    | CollapseAllPatches
    | NewThreadInWorkspace of string
    | ApplyWorkspaceFolder of string
    | DetachMcpByName of string
    | ClipboardWritten of Result<unit, string>
    | ClearCopyNotice of string
    | CopyText of string
    | DismissStatus
    | ExpireStatus of Guid
    | MoveCommandSelection of int

let private refreshModelCatalog (model: Model) =
    let mutable catalog = Unchecked.defaultof<HostModels>
    let mutable error = null
    if model.Client.TryGetModelCatalog(&catalog, &error) then
        { model with ModelCatalog = Array.toList catalog.Models
                     ModelDescriptors = Array.toList catalog.Descriptors
                     ModelRoutes = Option.ofObj catalog.Routes
                     ModelSettingsError = None }
    else
        { model with ModelSettingsError = Some ("读取模型目录失败。" + string error) }

let private refreshKnowledge (model: Model) =
    match model.SelectedThreadId with
    | None -> { model with Knowledge = None; KnowledgeError = None }
    | Some threadId ->
        let mutable discovery = Janus.Runtime.KnowledgeDiscovery.Empty
        let mutable error = null
        if model.Client.TryDiscoverKnowledge(threadId, &discovery, &error) then
            { model with Knowledge = Some discovery; KnowledgeError = None }
        else { model with Knowledge = None; KnowledgeError = Some ("读取本地 Customizations 失败。" + string error) }

let private refreshCustomizations (model: Model) =
    let model = refreshKnowledge model
    match model.SelectedThreadId with
    | None -> { model with Customizations = None; CustomizationsError = None; CustomizationReview = None; Plugins = None; PluginsError = None }
    | Some threadId ->
        let mutable plugins = PluginDiscovery.Empty
        let mutable pluginError = null
        let model =
            if model.Client.TryDiscoverPlugins(threadId, &plugins, &pluginError) then
                { model with Plugins = Some plugins; PluginsError = None }
            else { model with Plugins = None; PluginsError = Some ("读取 Plugins 失败。" + string pluginError) }
        let mutable discovery = McpDiscoveryResult.Empty
        let mutable error = null
        if model.Client.TryDiscoverThreadMcp(threadId, &discovery, &error) then
            let review =
                model.CustomizationReview
                |> Option.filter (fun review ->
                    let matches id hash trusted = id = review.DefinitionId && hash = review.ConfigHash && not trusted
                    review.ThreadId = threadId
                    && (match model.Client.FindThread threadId with null -> false | thread -> review.Workspace = thread.Workspace)
                    && ((discovery.Definitions |> Seq.exists (fun row -> matches row.DefinitionId row.ConfigHash row.Trusted))
                        || (model.Knowledge |> Option.exists (fun knowledge ->
                            knowledge.Hooks.Definitions |> Seq.exists (fun row -> matches row.DefinitionId row.ConfigHash row.Trusted)))))
            { model with Customizations = Some discovery; CustomizationsError = None; CustomizationReview = review }
        else
            { model with Customizations = None; CustomizationsError = Some ("读取 Customizations 失败。" + string error); CustomizationReview = None }

let private activeMainWindow () : Window option =
    match Application.Current with
    | null -> None
    | app ->
        match app.ApplicationLifetime with
        | :? IClassicDesktopStyleApplicationLifetime as desktop ->
            match desktop.MainWindow with
            | null -> None
            | win -> Some win
        | _ -> None

let private withInput className action =
    Dispatcher.UIThread.Post((fun () ->
        activeMainWindow () |> Option.iter (fun window ->
            window.GetVisualDescendants()
            |> Seq.tryPick (function :? TextBox as box when box.IsEffectivelyVisible && box.Classes.Contains className -> Some box | _ -> None)
            |> Option.iter action)), DispatcherPriority.Input)

let private focusInput className = withInput className (fun box -> box.Focus() |> ignore)

let private focusComposerEnd () =
    withInput "composerInput" (fun box ->
        box.Focus() |> ignore
        box.CaretIndex <- (string box.Text).Length
        box.SelectionStart <- box.CaretIndex
        box.SelectionEnd <- box.CaretIndex)

let private focusOnLoad selectText =
    TextBox.onLoaded (fun args ->
        match args.Source with
        | :? TextBox as box ->
            Dispatcher.UIThread.Post((fun () ->
                if box.IsEffectivelyVisible then
                    box.Focus() |> ignore
                    if selectText then box.SelectAll()), DispatcherPriority.Input)
        | _ -> ())

let private copyToClipboard (text: string) =
    task {
        match activeMainWindow () |> Option.bind (fun win -> Option.ofObj win.Clipboard) with
        | Some clipboard -> do! ClipboardExtensions.SetTextAsync(clipboard, text)
        | _ -> invalidOp "剪贴板不可用"
    }

let private pickFolder title (onPicked: string -> unit) =
    match activeMainWindow () with
    | None -> ()
    | Some win ->
        try
            match TopLevel.GetTopLevel(win) with
            | null -> ()
            | top ->
                let sp = top.StorageProvider
                if sp.CanPickFolder then
                    let opts = FolderPickerOpenOptions(Title = title, AllowMultiple = false)
                    task {
                        try
                            let! folders = sp.OpenFolderPickerAsync(opts)
                            if folders.Count > 0 then
                                match StorageProviderExtensions.TryGetLocalPath(folders[0]) with
                                | null -> ()
                                | path when not (String.IsNullOrWhiteSpace path) ->
                                    Dispatcher.UIThread.Post(fun () -> onPicked path)
                                | _ -> ()
                        with _ -> ()
                    }
                    |> ignore
        with _ -> ()

let private pickWorkspaceFolder onPicked = pickFolder "选择工作区文件夹" onPicked

let initWithSettings (client: IAhpClient) workspace (railState: RailState.Persisted) (railStatePath: string option)
    (preferences: UserPreferences.Persisted) (settingsPath: string option) =
    let threads = client.Snapshot.Threads
    let selected =
        match client.Snapshot.FocusedThreadId with
        | Some id when threads |> List.exists (fun thread -> thread.Id = id) -> Some id
        | _ ->
            threads
            |> List.tryLast
            |> Option.map (fun thread -> thread.Id)

    { Client = client
      Workspace = workspace
      Composer = ""
      Mode = preferences.DefaultMode
      SelectedThreadId = selected
      TitleDraft =
        match selected with
        | Some id ->
            match client.FindThread id with
            | null -> "Thread"
            | thread -> thread.Title
        | None -> ""
      McpName = ""
      McpCommand = ""
      McpArgs = ""
      McpReview = None
      Status = "Ready"
      StatusNotice = StatusNotice.Hidden
      Revision = 0
      CompactRailOpen = false
      ConsoleHeight = 210.
      WindowWidth = 1280.
      Chrome = Chrome.defaults
      RailFilter = ""
      RenamingId = None
      EditingTitle = false
      PromptHistory = []
      HeaderMenuOpen = false
      ComposerMenuOpen = false
      ExpandedPatches = []
      CommandMenuOpen = false
      CommandQuery = ""
      ModelCatalog = []
      ModelDescriptors = []
      ModelRoutes = None
      ModelSettingsError = None
      Customizations = None
      Plugins = None
      PluginsError = None
      Knowledge = None
      KnowledgeError = None
      CustomizationsError = None
      CustomizationReview = None
      ShowArchived = false
      ThemeMode = preferences.Theme
      EnterToSend = preferences.EnterToSend
      SettingsOpen = false
      SettingsSection = SettingsPage.General
      SettingsPath = settingsPath
      Rail = railState
      WorkspaceFilter = None
      CreatedFilter = ThreadRail.AnyTime
      UpdatedFilter = ThreadRail.AnyTime
      StatusFilter = ThreadRail.AllStatus
      NowUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
      RailStatePath = railStatePath
      ModeFilter = None
      ExpandedItems = Set.empty
      ExpandedTurnActivities = Set.empty
      CommandSelectedIndex = 0
      SearchOpen = false
      CopiedNotice = None }
    |> refreshModelCatalog, Cmd.none

let initWithRailState (client: IAhpClient) workspace (railState: RailState.Persisted) (railStatePath: string option) =
    initWithSettings client workspace railState railStatePath UserPreferences.defaults None

let init (client: IAhpClient) workspace =
    initWithRailState client workspace RailState.defaults None

let private newThreadTitle (model: Model) =
    let cleaned = model.TitleDraft.Replace("\r", "").Replace("\n", "").Trim()
    let selectedTitle =
        model.SelectedThreadId
        |> Option.bind (fun id ->
            match model.Client.FindThread id with
            | null -> None
            | thread -> Some (thread.Title.Trim()))
    if String.IsNullOrWhiteSpace cleaned
       || model.EditingTitle
       || model.RenamingId.IsSome
       || selectedTitle = Some cleaned then
        "Thread"
    else
        cleaned

let private firstUserText (turn: Turn) =
    turn.Items
    |> List.tryPick (function
        | UserMessage(_, text) -> Some text
        | _ -> None)

let private persistRail (model: Model) =
    model.RailStatePath |> Option.iter (fun path -> RailState.save path model.Rail)

let private changeRail model rail =
    let next = { model with Rail = rail }
    persistRail next
    next, Cmd.none

let private notify status model =
    let notice =
        match model.StatusNotice with
        | StatusNotice.Failure _ -> model.StatusNotice
        | _ -> StatusNotice.Transient(Guid.NewGuid())
    { model with Status = status; StatusNotice = notice }

let private notifyFailure status model =
    { model with Status = status; StatusNotice = StatusNotice.Failure status }

let private reportResult ok status model =
    if ok then notify status { model with Revision = model.Revision + 1 }
    else notifyFailure status model

let private currentMcpReview (model: Model) =
    model.McpReview
    |> Option.filter (fun review ->
        model.SelectedThreadId = Some review.ThreadId
        && match model.Client.FindThread review.ThreadId with
           | null -> false
           | thread ->
               thread.Workspace = review.Workspace
               && (thread.McpBindings |> List.exists (fun binding ->
                   binding.Name = review.Name && binding.DefinitionId = review.DefinitionId && binding.Trust = McpTrust.Pending)))

let private changeSettings (model: Model) =
    let preferences : UserPreferences.Persisted =
        { Theme = model.ThemeMode
          DefaultMode = model.Mode
          EnterToSend = model.EnterToSend }
    match model.SettingsPath with
    | Some path when not (UserPreferences.save path preferences) ->
        notifyFailure "设置已应用，但保存失败；重新启动后可能还原。" model, Cmd.none
    | _ when model.SettingsOpen -> notify "设置已应用" model, Cmd.none
    | _ -> model, Cmd.none

let private hasRailFilter model =
    not (String.IsNullOrWhiteSpace model.RailFilter)
    || model.StatusFilter <> ThreadRail.AllStatus || model.ModeFilter.IsSome || model.WorkspaceFilter.IsSome
    || model.CreatedFilter <> ThreadRail.AnyTime || model.UpdatedFilter <> ThreadRail.AnyTime

let private filteredRows (model: Model) =
    ThreadRail.query
        model.Client.Snapshot
        model.SelectedThreadId
        model.RailFilter
        model.ShowArchived
        model.ModeFilter
        model.StatusFilter
        model.Rail.SortOrder
    |> List.filter (fun row ->
        (model.Rail.ShowForks || row.ForkSource.IsNone)
        && (model.WorkspaceFilter |> Option.forall ((=) (ThreadRail.workspaceKey row.Workspace row.Mode)))
        && ThreadRail.withinTimeRange model.NowUtcMs model.CreatedFilter row.CreatedAtUtc
        && ThreadRail.withinTimeRange model.NowUtcMs model.UpdatedFilter (ThreadRail.updatedTime row))

let private workspaceLayout model items =
    let rail = model.Rail
    let recentLimit = if rail.ShowRecentSection && not model.ShowArchived then 8 else 0
    let layout =
        ThreadRail.buildWorkspaceLayout items rail.SavedWorkspaces rail.PinnedWorkspaces rail.HiddenWorkspaces
            model.ShowArchived (hasRailFilter model) recentLimit rail.CollapsedWorkspaces
    let ordered = ThreadRail.orderWorkspaces rail.WorkspaceOrder (fun (g: ThreadRail.WorkspaceGroup) -> g.Key)
    { layout with PinnedWorkspaces = ordered layout.PinnedWorkspaces; Workspaces = ordered layout.Workspaces }

let private visibleRows model =
    let items = filteredRows model
    if not model.Rail.GroupByWorkspace then items
    else
        let layout = workspaceLayout model items
        let expanded (group: ThreadRail.WorkspaceGroup) =
            if model.Rail.CollapsedWorkspaces.Contains group.Key then [] else group.Rows
        [ yield! List.collect expanded layout.PinnedWorkspaces
          yield! layout.PinnedRows
          yield! List.collect expanded layout.Workspaces
          yield! layout.RecentRows ]

let private workspaceChoices model =
    ThreadRail.workspaceChoices model.Client.Snapshot.Threads model.Rail.SavedWorkspaces
    |> ThreadRail.orderWorkspaces model.Rail.WorkspaceOrder fst

let private toggleSetKey key set =
    if Set.contains key set then Set.remove key set else Set.add key set

let private createThreadInWorkspaceWithMode (model: Model) (modeOverride: string option) (workspacePath: string) =
    let resolvedMode =
        match modeOverride with
        | Some m when not (String.IsNullOrWhiteSpace m) -> m
        | _ -> if String.IsNullOrWhiteSpace model.Mode then "coding" else model.Mode
    if String.Equals(resolvedMode, "cowork", StringComparison.OrdinalIgnoreCase) then
        let title = newThreadTitle model
        let id = model.Client.CreateThread(title, "", "cowork")
        let key = ThreadRail.workspaceKey "" "cowork"
        let next =
            { model with
                CompactRailOpen = false
                SelectedThreadId = Some id
                Knowledge = None
                KnowledgeError = None
                McpReview = None
                TitleDraft = title
                RenamingId = None
                EditingTitle = false
                HeaderMenuOpen = false
                Rail = { model.Rail with HiddenWorkspaces = Set.remove key model.Rail.HiddenWorkspaces; CollapsedWorkspaces = Set.remove key model.Rail.CollapsedWorkspaces }
                Revision = model.Revision + 1 }
        if next.Rail <> model.Rail then
            persistRail next
        notify "Thread created." next, Cmd.none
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
                    CompactRailOpen = false
                    SelectedThreadId = Some id
                    Knowledge = None
                    KnowledgeError = None
                    McpReview = None
                    TitleDraft = title
                    RenamingId = None
                    EditingTitle = false
                    HeaderMenuOpen = false
                    Rail = { model.Rail with HiddenWorkspaces = Set.remove key model.Rail.HiddenWorkspaces; CollapsedWorkspaces = Set.remove key model.Rail.CollapsedWorkspaces }
                    Revision = model.Revision + 1 }
            if next.Rail <> model.Rail then
                persistRail next
            notify "Thread created." next, Cmd.none
        else
            let status = if isNull error then WorkspacePath.MissingFolder else string error
            notifyFailure status model, Cmd.none

let rec update (msg: Msg) (model: Model) =

    match msg with
    | Snapshot ->
        let next = { model with Revision = model.Revision + 1; NowUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); McpReview = currentMcpReview model }
        (if model.SettingsOpen && model.SettingsSection = SettingsPage.Customizations then refreshCustomizations next else next), Cmd.none
    | WorkspaceChanged path -> { model with Workspace = path }, Cmd.none
    | ComposerChanged text ->
        let next = { model with Composer = text }
        (if (ComposerBar.skillQuery text).IsSome && ((ComposerBar.skillQuery model.Composer).IsNone || model.Knowledge.IsNone)
         then refreshKnowledge next else next), Cmd.none
    | SelectThread id ->
        let title =
            match model.Client.FindThread id with
            | null -> ""
            | thread -> thread.Title
        let next = { model with CompactRailOpen = false; SelectedThreadId = Some id; TitleDraft = title; RenamingId = None; EditingTitle = false; HeaderMenuOpen = false; SettingsOpen = false; McpReview = None; CustomizationReview = None; Knowledge = None; KnowledgeError = None }
        (if (ComposerBar.skillQuery next.Composer).IsSome then refreshKnowledge next else next), Cmd.none
    | TitleDraftChanged text -> { model with TitleDraft = text }, Cmd.none
    | McpNameChanged text -> { model with McpName = text; McpReview = None }, Cmd.none
    | McpCommandChanged text -> { model with McpCommand = text; McpReview = None }, Cmd.none
    | McpArgsChanged text -> { model with McpArgs = text; McpReview = None }, Cmd.none
    | InstallPluginFolder(threadId, workspace, scope, path) ->
        match model.Client.FindThread threadId with
        | null -> notifyFailure "对话已关闭，请重新选择 Plugin 文件夹。" model, Cmd.none
        | thread when thread.Workspace = workspace ->
            let mutable error = null
            let installed = model.Client.InstallPlugin(threadId, scope, path, &error)
            let next = refreshCustomizations model
            reportResult installed (if installed then "Plugin 已安装。启用后将在下一轮加载。" else "安装 Plugin 失败。" + string error) next, Cmd.none
        | _ -> notifyFailure "对话或工作区已更改，请重新选择 Plugin 文件夹。" model, Cmd.none
    | CustomizationAction action ->
        let current = refreshCustomizations model
        match current.SelectedThreadId with
        | None -> notifyFailure "请先选择一个对话。" current, Cmd.none
        | Some threadId ->
            let mutable error: string | null = null
            let finish ok success =
                let next = refreshCustomizations { current with CustomizationReview = None }
                reportResult ok (if ok then "设置已应用：" + success else "设置失败：" + string error) next, Cmd.none
            let storeReview definitionId configHash preview =
                match current.Client.FindThread threadId with
                | null -> finish false ""
                | thread ->
                    let review : SettingsPage.CustomizationReview =
                        { ThreadId = threadId; Workspace = thread.Workspace; DefinitionId = definitionId
                          ConfigHash = configHash; Preview = preview }
                    { current with CustomizationReview = Some review }, Cmd.none
            let describe (row: McpDefinitionInfo) =
                let mutable preview = ""
                let ok =
                    if row.Source = McpDefinitionSource.ThreadOverride then
                        current.Client.TryDescribeThreadMcp(threadId, row.Name, row.DefinitionId, &preview, &error)
                    else current.Client.TryDescribeMcpDefinition(threadId, row.DefinitionId, row.ConfigHash, &preview, &error)
                if ok then storeReview row.DefinitionId row.ConfigHash preview else finish false ""
            let hasReview definitionId configHash =
                current.CustomizationReview |> Option.exists (fun review ->
                    review.ThreadId = threadId && review.DefinitionId = definitionId && review.ConfigHash = configHash)
            match action with
            | SettingsPage.UseSkill id ->
                if current.Knowledge |> Option.exists (fun catalog -> catalog.Skills |> Seq.exists (fun skill -> skill.Id = id && skill.Applicable)) then
                    { current with Composer = ComposerBar.selectSkill id current.Composer; SettingsOpen = false; CustomizationReview = None }, Cmd.ofEffect (fun _ -> focusComposerEnd ())
                else notifyFailure "此 Skill 已不可用，请重载配置。" current, Cmd.none
            | SettingsPage.RefreshCustomizations ->
                finish (current.Client.ReloadCustomizations(threadId, &error)) "已重载 Customizations。"
            | SettingsPage.PickPluginFolder scope ->
                match current.Client.FindThread threadId with
                | null -> notifyFailure "请先选择一个对话。" current, Cmd.none
                | thread ->
                    current, Cmd.ofEffect (fun dispatch ->
                        pickFolder "选择包含 plugin.json 的文件夹" (fun path -> dispatch (InstallPluginFolder(threadId, thread.Workspace, scope, path))))
            | SettingsPage.EnablePlugin(plugin, enabled) ->
                let success = if enabled then "Plugin 将在下一轮启用。" else "Plugin 将在下一轮停用。"
                finish (current.Client.SetPluginEnabled(threadId, plugin.Scope, plugin.Id, plugin.Revision, enabled, &error)) success
            | SettingsPage.ReviewMcp row -> describe row
            | SettingsPage.TrustMcp(row, trusted) ->
                if trusted && not (hasReview row.DefinitionId row.ConfigHash) then
                    notifyFailure "设置失败：请先查看当前 MCP 启动定义。" current, Cmd.none
                else
                    let ok =
                        if row.Source = McpDefinitionSource.ThreadOverride then
                            current.Client.SetThreadMcpTrust(threadId, row.Name, row.DefinitionId, trusted, &error)
                        else current.Client.SetMcpDefinitionTrust(threadId, row.DefinitionId, row.ConfigHash, trusted, &error)
                    finish ok (if trusted then "MCP 定义已信任。" else "MCP 信任已撤销，新调用已阻止。")
            | SettingsPage.EnableMcp(row, enabled) ->
                finish (current.Client.SetMcpDefinitionEnabled(threadId, row.DefinitionId, row.ConfigHash, enabled, &error)) "MCP 启用状态将在下一轮生效。"
            | SettingsPage.OverrideMcp(name, value) ->
                finish (current.Client.SetMcpOverride(threadId, name, value, &error)) "当前对话的 MCP 覆盖将在下一轮生效。"
            | SettingsPage.ReviewHook hook ->
                let mutable preview = ""
                if current.Client.TryDescribeHook(threadId, hook.DefinitionId, hook.ConfigHash, &preview, &error) then
                    storeReview hook.DefinitionId hook.ConfigHash preview
                else finish false ""
            | SettingsPage.TrustHook(hook, trusted) ->
                if trusted && not (hasReview hook.DefinitionId hook.ConfigHash) then
                    notifyFailure "设置失败：请先查看当前 Hook 定义。" current, Cmd.none
                else finish (current.Client.SetHookTrust(threadId, hook.DefinitionId, hook.ConfigHash, trusted, &error))
                         (if trusted then "Hook 定义已信任。" else "Hook 信任已撤销，新调用已阻止。")
            | SettingsPage.OverrideHook(name, value) ->
                finish (current.Client.SetHookOverride(threadId, name, value, &error)) "当前对话的 Hook 覆盖将在下一轮生效。"
            | SettingsPage.EditMcpCredential(row, variable) ->
                current, Cmd.ofEffect (fun dispatch ->
                    match activeMainWindow () with
                    | Some owner ->
                        let dialog = McpCredentialEditor.create current.Client threadId row variable (fun () -> dispatch Snapshot)
                        dialog.ShowDialog<unit>(owner) |> ignore
                    | None -> ())
            | SettingsPage.ForgetMcpCredential(row, variable) ->
                finish (current.Client.ForgetMcpCredential(threadId, row.DefinitionId, row.ConfigHash, variable, &error)) "本机 MCP 凭据已移除，下一轮生效。"
            | SettingsPage.OpenCustomizationsDirectory workspace ->
                let mutable path = ""
                if current.Client.TryGetCustomizationsDirectory(threadId, workspace, &path, &error) then
                    try
                        System.Diagnostics.Process.Start(System.Diagnostics.ProcessStartInfo(FileName = path, UseShellExecute = true)) |> ignore
                        current, Cmd.none
                    with _ -> notifyFailure "设置失败：无法打开配置目录。" current, Cmd.none
                else finish false ""
            | _ -> current, Cmd.none
    | ReviewThreadMcp(threadId, name, definitionId) ->
        let mutable preview = ""
        let mutable error: string | null = null
        let failed () =
            notifyFailure (if isNull error then "Could not review MCP." else string error) { model with McpReview = None }, Cmd.none
        match model.Client.FindThread threadId with
        | null -> failed ()
        | thread ->
            if model.SelectedThreadId = Some threadId
               && (thread.McpBindings |> List.exists (fun binding ->
                   binding.Name = name && binding.DefinitionId = definitionId && binding.Trust = McpTrust.Pending))
               && model.Client.TryDescribeThreadMcp(threadId, name, definitionId, &preview, &error) then
                { model with McpReview = Some { ThreadId = threadId; Workspace = thread.Workspace; Name = name; DefinitionId = definitionId; Preview = preview } }, Cmd.none
            else
                failed ()
    | SetThreadMcpTrust(threadId, name, definitionId, trusted) ->
        let reviewed =
            match currentMcpReview model with
            | Some review -> review.ThreadId = threadId && review.Name = name && review.DefinitionId = definitionId
            | None -> false
        if model.SelectedThreadId <> Some threadId || (trusted && not reviewed) then
            notifyFailure "Review the MCP launch command first." { model with McpReview = None }, Cmd.none
        else
            let mutable error: string | null = null
            let ok = model.Client.SetThreadMcpTrust(threadId, name, definitionId, trusted, &error)
            let status = if ok then (if trusted then "MCP trusted and started." else "MCP trust revoked.") else (if isNull error then "Could not change MCP trust." else string error)
            reportResult ok status { model with McpReview = None }, Cmd.none
    | Attach ->
        match model.SelectedThreadId with
        | None -> notify "Create a thread first." model, Cmd.none
        | Some threadId ->
            let ok, status = HostCommand.attachMcp model.Client threadId model.McpName model.McpCommand model.McpArgs
            let updated = if ok then { model with McpName = ""; McpCommand = ""; McpArgs = ""; McpReview = None } else model
            reportResult ok status updated, Cmd.none
    | ClearMcp ->
        match model.SelectedThreadId with
        | None -> notify "Create a thread first." model, Cmd.none
        | Some threadId ->
            let ok, status = HostCommand.clearMcp model.Client threadId
            reportResult ok status (if ok then refreshKnowledge { model with McpReview = None } else model), Cmd.none
    | Detach ->
        match model.SelectedThreadId with
        | None -> notify "Create a thread first." model, Cmd.none
        | Some threadId ->
            let ok, status = HostCommand.detachMcp model.Client threadId model.McpName
            reportResult ok status (if ok then { model with McpReview = None } else model), Cmd.none
    | DetachMcpByName name ->
        match model.SelectedThreadId with
        | None -> notify "Create a thread first." model, Cmd.none
        | Some threadId ->
            let ok, status = HostCommand.detachMcp model.Client threadId name
            reportResult ok status (if ok then { model with McpReview = None } else model), Cmd.none
    | SetTitle ->
        match model.SelectedThreadId with
        | None -> notify "Create a thread first." model, Cmd.none
        | Some threadId ->
            let ok, status = HostCommand.setTitle model.Client threadId model.TitleDraft
            let updated = if ok then { model with RenamingId = None; EditingTitle = false } else model
            reportResult ok status updated, Cmd.none
    | SetModel(threadId, modelId) ->
        let ok, status = HostCommand.setModel model.Client threadId modelId
        reportResult ok status (refreshModelCatalog model), Cmd.none
    | SetThinkingLevel(threadId, _)
    | ResetThinkingLevel threadId ->
        match model.Client.Snapshot.TryThread threadId with
        | Some thread ->
            let level =
                match msg with
                | SetThinkingLevel(_, value) -> Some value
                | _ -> None
            let ok, status = HostCommand.setModelOptions model.Client threadId level thread.ContextWindowTokens thread.FastMode
            reportResult ok status model, Cmd.none
        | None -> notifyFailure "Thread not found." model, Cmd.none
    | SetContextWindow(threadId, tokens) ->
        match model.Client.Snapshot.TryThread threadId with
        | Some thread ->
            let ok, status = HostCommand.setModelOptions model.Client threadId thread.ThinkingLevel (Some tokens) thread.FastMode
            reportResult ok status model, Cmd.none
        | None -> notifyFailure "Thread not found." model, Cmd.none
    | ToggleFastMode threadId ->
        match model.Client.Snapshot.TryThread threadId with
        | Some thread ->
            let controls = ComposerBar.modelControlState thread model.ModelDescriptors
            let nextFast = not controls.EffectiveFast
            let ok, status = HostCommand.setModelOptions model.Client threadId thread.ThinkingLevel thread.ContextWindowTokens (Some nextFast)
            reportResult ok status model, Cmd.none
        | None -> notifyFailure "Thread not found." model, Cmd.none
    | RefreshModelCatalog ->
        refreshModelCatalog model, Cmd.none
    | SetModelRoute(role, id) ->
        let mutable error = null
        let saved = model.Client.SetModelRoute(role, Option.toObj id, &error)
        let refreshed = refreshModelCatalog model
        if saved then refreshed, Cmd.none
        else { refreshed with ModelSettingsError = Some ("模型设置保存失败。" + string error) }, Cmd.none
    | SetWorkMode(threadId, workMode) ->
        let ok, status = HostCommand.setWorkMode model.Client threadId (Some workMode)
        reportResult ok status model, Cmd.none
    | SetApprovalPolicy(threadId, policy) ->
        let ok, status = HostCommand.setApprovalPolicy model.Client threadId (Some policy)
        reportResult ok status model, Cmd.none
    | CycleWorkMode ->
        match model.SelectedThreadId |> Option.bind model.Client.Snapshot.TryThread with
        | Some thread when String.Equals(thread.Mode, "coding", StringComparison.OrdinalIgnoreCase) ->
            let current = ComposerBar.effectiveWorkMode thread
            let next = ComposerBar.nextWorkMode current.Id
            let ok, status = HostCommand.setWorkMode model.Client thread.Id (Some next.Id)
            reportResult ok status model, Cmd.none
        | _ -> model, Cmd.none
    | ImplementPlan threadId ->
        match model.Client.Snapshot.TryThread threadId with
        | Some thread when ComposerBar.canImplementPlan (Some thread) ->
            let ok, status = HostCommand.setWorkMode model.Client threadId (Some "code")
            if not ok then
                notifyFailure status model, Cmd.none
            else
                let started, startStatus = HostCommand.startTurn model.Client threadId "Execute the plan above."
                let updated = { model with Revision = model.Revision + 1 }
                if started then notify startStatus updated, Cmd.none
                else { updated with Status = status; StatusNotice = StatusNotice.Failure startStatus }, Cmd.none
        | _ -> model, Cmd.none
    | SetWorkspace ->
        match model.SelectedThreadId with
        | None -> notify "Create a thread first." model, Cmd.none
        | Some threadId ->
            let ok, status = HostCommand.setWorkspace model.Client threadId model.Workspace
            reportResult ok status (if ok then { model with McpReview = None } else model), Cmd.none
    | ApplyWorkspaceFolder path ->
        let updated = { model with Workspace = path }
        match updated.SelectedThreadId with
        | Some threadId ->
            match updated.Client.FindThread threadId with
            | null -> updated, Cmd.none
            | thread when thread.ActiveTurn.IsNone ->
                let ok, status = HostCommand.setWorkspace updated.Client threadId path
                reportResult ok status (if ok then refreshKnowledge updated else updated), Cmd.none
            | _ -> updated, Cmd.none
        | None -> updated, Cmd.none
    | Delete threadId ->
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
                    Knowledge = None
                    KnowledgeError = None
                    McpReview = None
                    TitleDraft = nextThread |> Option.map (fun thread -> thread.Title) |> Option.defaultValue ""
                    RenamingId = None
                    EditingTitle = false
                    HeaderMenuOpen = false }, Cmd.none
            | _ ->
                { deleted with
                    RenamingId = model.RenamingId |> Option.filter (fun id -> findRemaining id |> Option.isSome) }, Cmd.none
        else
            notifyFailure status model, Cmd.none
    | ModeChanged mode when List.contains mode ThreadRail.modeIds ->
        changeSettings { model with Mode = mode }
    | ModeChanged _ -> model, Cmd.none
    | NewThread -> createThreadInWorkspaceWithMode model None model.Workspace
    | NewThreadInWorkspace ws ->
        if String.Equals(ws, "mode:cowork", StringComparison.OrdinalIgnoreCase) then
            createThreadInWorkspaceWithMode model (Some "cowork") ""
        elif String.Equals(ws, "mode:external", StringComparison.OrdinalIgnoreCase) then
            createThreadInWorkspaceWithMode model (Some "external") model.Workspace
        elif String.Equals(ws, "mode:coding", StringComparison.OrdinalIgnoreCase) then
            createThreadInWorkspaceWithMode model (Some "coding") model.Workspace
        else
            let targetMode = if String.Equals(model.Mode, "external", StringComparison.OrdinalIgnoreCase) then "external" else "coding"
            createThreadInWorkspaceWithMode model (Some targetMode) ws
    | Send ->
        match model.SelectedThreadId with
        | None -> notify "Create a thread first." model, Cmd.none
        | Some _ when String.IsNullOrWhiteSpace model.Composer ->
            notify "Write a prompt first." model, Cmd.none
        | Some threadId when model.Client.IsTurnActive threadId ->
            let mutable error = null
            if model.Client.Steer(threadId, model.Composer, &error) then
                { model with
                    Composer = ""
                    PromptHistory = ComposerBar.remember model.Composer model.PromptHistory
                    Revision = model.Revision + 1 } |> notify "Steered.", Cmd.none
            else
                let status = if isNull error then "Could not steer." else string error
                notifyFailure status model, Cmd.none
        | Some threadId ->
            let mutable error = null
            if model.Client.TryStartTurn(threadId, model.Composer, &error) then
                { model with
                    Composer = ""
                    PromptHistory = ComposerBar.remember model.Composer model.PromptHistory
                    Revision = model.Revision + 1 } |> notify "Turn started.", Cmd.none
            else
                let status = if isNull error then "Could not start turn." else string error
                notifyFailure status (refreshModelCatalog model), Cmd.none
    | Queue ->
        match model.SelectedThreadId with
        | None -> notify "Create a thread first." model, Cmd.none
        | Some _ when String.IsNullOrWhiteSpace model.Composer ->
            notify "Write a prompt first." model, Cmd.none
        | Some threadId ->
            let mutable error = null
            if model.Client.QueueTurn(threadId, model.Composer, &error) then
                notify "Queued next turn." { model with Composer = ""; Revision = model.Revision + 1 }, Cmd.none
            else
                let status = if isNull error then "Could not queue." else string error
                notifyFailure status model, Cmd.none
    | ClearQueue ->
        match model.SelectedThreadId with
        | None -> notify "Create a thread first." model, Cmd.none
        | Some threadId ->
            let ok, status = HostCommand.clearQueue model.Client threadId
            reportResult ok status model, Cmd.none
    | DropQueue ->
        match model.SelectedThreadId with
        | None -> notify "Create a thread first." model, Cmd.none
        | Some threadId ->
            let ok, status = HostCommand.dropQueue model.Client threadId
            reportResult ok status model, Cmd.none
    | StopTurn ->
        match model.SelectedThreadId with
        | None -> notify "Create a thread first." model, Cmd.none
        | Some threadId ->
            let ok, status = HostCommand.stopTurn model.Client threadId
            reportResult ok status model, Cmd.none
    | ForgetGrant ->
        match model.SelectedThreadId with
        | None -> notify "Create a thread first." model, Cmd.none
        | Some threadId ->
            let ok, status = HostCommand.forgetGrant model.Client threadId
            reportResult ok status model, Cmd.none
    | Cancel threadId ->
        let mutable error = null
        if model.Client.Interrupt(threadId, &error) then
            reportResult true "Turn interrupted." model, Cmd.none
        else
            let status = if isNull error then "Could not interrupt." else string error
            notifyFailure status model, Cmd.none
    | Approve(threadId, approvalId, accepted) ->
        let ok = model.Client.ResolveApproval(threadId, approvalId, accepted)
        let status = if ok then "Approval sent." else "discard approval " + approvalId
        (if ok then notify else notifyFailure) status { model with Revision = model.Revision + 1 }, Cmd.none
    | AcceptForThread(threadId, approvalId) ->
        let ok = model.Client.ResolveApproval(threadId, approvalId, Janus.Runtime.ApprovalDecision.AcceptForSession)
        let status = if ok then "Approval sent." else "discard approval " + approvalId
        (if ok then notify else notifyFailure) status { model with Revision = model.Revision + 1 }, Cmd.none
    | Fork(threadId, turnId) ->
        let mutable error = null
        match model.Client.ForkThread(threadId, turnId, &error) with
        | null ->
            let status = if isNull error then "Could not fork." else string error
            notifyFailure status model, Cmd.none
        | forkedId ->
            { model with
                SelectedThreadId = Some forkedId
                Knowledge = None
                KnowledgeError = None
                McpReview = None
                Revision = model.Revision + 1 } |> notify "Thread forked.",
            Cmd.none
    | Rollback threadId ->
        let mutable error = null
        if model.Client.RollbackThread(threadId, 1, &error) then
            reportResult true "Rolled back." model, Cmd.none
        else
            let status = if isNull error then "Could not rollback." else string error
            notifyFailure status model, Cmd.none
    | RollbackTwo threadId ->
        let ok, status = HostCommand.rollbackTwo model.Client threadId
        reportResult ok status model, Cmd.none
    | Retry threadId ->
        match model.Client.FindThread threadId with
        | null -> notifyFailure "Thread missing." model, Cmd.none
        | thread when thread.ActiveTurn.IsSome ->
            notify "A turn is already in progress." model, Cmd.none
        | thread ->
            match List.tryLast thread.Turns with
            | Some turn when (turn.Status = Failed || turn.Status = Aborted || turn.Status = Completed) ->
                match firstUserText turn with
                | None -> notify "Nothing to retry." model, Cmd.none
                | Some text ->
                    let ok, status = HostCommand.startTurn model.Client threadId text
                    reportResult ok status model, Cmd.none
            | _ -> notify "Nothing to retry." model, Cmd.none
    | Compact threadId ->
        let ok, status = HostCommand.compact model.Client threadId
        reportResult ok status model, Cmd.none
    | ToggleRail when Chrome.compactRail model.WindowWidth ->
        { model with CompactRailOpen = not model.CompactRailOpen; Chrome = { model.Chrome with WorkspaceOpen = false } }, Cmd.none
    | ToggleRail ->
        let requested = Chrome.toggleRail model.Chrome
        let shownRail, _ = Chrome.visibleWidths model.WindowWidth { model.Chrome with RailOpen = true }
        let next =
            if model.Chrome.WorkspaceOpen && shownRail = 0. then
                { model.Chrome with WorkspaceOpen = false; RailOpen = true }
            else requested
        { model with Chrome = next }, Cmd.none
    | ToggleWorkspace ->
        { model with CompactRailOpen = false; Chrome = Chrome.toggleWorkspace model.Chrome }, Cmd.none
    | ConsoleSpaceChanged height ->
        { model with ConsoleHeight = Chrome.consoleHeight height model.ConsoleHeight }, Cmd.none
    | ResizeConsole height -> { model with ConsoleHeight = height }, Cmd.none
    | WindowWidthChanged width ->
        { model with WindowWidth = width; CompactRailOpen = model.CompactRailOpen && Chrome.compactRail width }, Cmd.none
    | SetRailWidth width ->
        { model with Chrome = Chrome.setRailWidth width model.Chrome }, Cmd.none
    | SetWorkspaceWidth width ->
        { model with Chrome = Chrome.setWorkspaceWidth width model.Chrome }, Cmd.none
    | RailFilterChanged text -> { model with RailFilter = text }, Cmd.none
    | StartRename threadId ->
        let title =
            match model.Client.FindThread threadId with
            | null -> ""
            | thread -> thread.Title
        { model with SelectedThreadId = Some threadId; TitleDraft = title; RenamingId = Some threadId; McpReview = None; Knowledge = None; KnowledgeError = None }, Cmd.none
    | CancelRename ->
        let title =
            match model.SelectedThreadId with
            | None -> ""
            | Some id ->
                match model.Client.FindThread id with
                | null -> ""
                | thread -> thread.Title
        { model with RenamingId = None; EditingTitle = false; TitleDraft = title }, Cmd.none
    | EditTitle ->
        match model.SelectedThreadId with
        | None -> notify "Create a thread first." model, Cmd.none
        | Some id ->
            let title =
                match model.Client.FindThread id with
                | null -> model.TitleDraft
                | thread -> thread.Title
            { model with EditingTitle = true; TitleDraft = title; HeaderMenuOpen = false }, Cmd.none
    | ToggleHeaderMenu ->
        { model with HeaderMenuOpen = not model.HeaderMenuOpen; ComposerMenuOpen = false }, Cmd.none
    | ToggleComposerMenu ->
        { model with ComposerMenuOpen = not model.ComposerMenuOpen; HeaderMenuOpen = false }, Cmd.none
    | RestorePrompt ->
        match ComposerBar.restore model.Composer model.PromptHistory with
        | Some text -> { model with Composer = text }, Cmd.none
        | None -> model, Cmd.none
    | SelectWorkspaceTab tab ->
        { model with CompactRailOpen = false; Chrome = { model.Chrome with WorkspaceTab = tab; WorkspaceOpen = true } }, Cmd.none
    | TogglePatch key ->
        let expanded =
            if List.contains key model.ExpandedPatches then
                model.ExpandedPatches |> List.filter (fun item -> item <> key)
            else
                key :: model.ExpandedPatches
        { model with ExpandedPatches = expanded }, Cmd.none
    | ExpandAllPatches keys ->
        { model with ExpandedPatches = keys |> List.distinct }, Cmd.none
    | CollapseAllPatches ->
        { model with ExpandedPatches = [] }, Cmd.none
    | ToggleCommandMenu ->
        { model with
            CommandMenuOpen = not model.CommandMenuOpen
            CommandQuery = ""
            CommandSelectedIndex = 0
            HeaderMenuOpen = false
            ComposerMenuOpen = false }, Cmd.none
    | CloseCommandMenu ->
        { model with CommandMenuOpen = false; CommandQuery = ""; CommandSelectedIndex = 0 }, Cmd.none
    | CommandQueryChanged text ->
        { model with CommandQuery = text; CommandSelectedIndex = 0 }, Cmd.none
    | MoveCommandSelection delta ->
        let count = (CommandMenu.filtered model.CommandQuery).Length
        let nextIndex = CommandMenu.clampSelection (model.CommandSelectedIndex + delta) count
        { model with CommandSelectedIndex = nextIndex }, Cmd.none
    | ToggleBottom ->
        { model with Chrome = Chrome.toggleBottom model.Chrome }, Cmd.none
    | NextThread ->
        let rows = visibleRows model
        match ThreadRail.neighbor rows model.SelectedThreadId 1 with
        | Some id -> update (SelectThread id) model
        | None -> model, Cmd.none
    | PrevThread ->
        let rows = visibleRows model
        match ThreadRail.neighbor rows model.SelectedThreadId -1 with
        | Some id -> update (SelectThread id) model
        | None -> model, Cmd.none
    | TogglePin threadId ->
        match model.Client.Snapshot.TryThread threadId with
        | Some thread -> update (SetPinned(threadId, not thread.Pinned)) model
        | None -> notifyFailure "Thread not found." model, Cmd.none
    | SetPinned(threadId, pinned) ->
        let ok, status = HostCommand.setPinned model.Client threadId pinned
        reportResult ok status model, Cmd.none
    | SetArchived(threadId, archived) ->
        let ok, status = HostCommand.setArchived model.Client threadId archived
        reportResult ok status model, Cmd.none
    | ToggleArchivedView ->
        { model with ShowArchived = not model.ShowArchived }, Cmd.none
    | ToggleTheme ->
        let next =
            match model.ThemeMode with
            | Theme.Dark -> Theme.Light
            | Theme.Light -> Theme.Dark
        update (SetTheme next) model
    | SetTheme next ->
        Theme.applyToApplication next
        changeSettings { model with ThemeMode = next }
    | SetEnterToSend value ->
        changeSettings { model with EnterToSend = value }
    | OpenSettings section ->
        let model = if section = SettingsPage.Models then refreshModelCatalog model else model
        let model = if section = SettingsPage.Customizations then refreshCustomizations model else { model with CustomizationReview = None }
        { model with
            SettingsOpen = true
            SettingsSection = section
            CommandMenuOpen = false
            CommandQuery = ""
            HeaderMenuOpen = false
            ComposerMenuOpen = false }, Cmd.none
    | CloseSettings -> { model with SettingsOpen = false; CustomizationReview = None }, Cmd.none
    | ToggleGroupByWorkspace -> update (SetWorkspaceGrouping (not model.Rail.GroupByWorkspace)) model
    | SetWorkspaceGrouping value -> changeRail model { model.Rail with GroupByWorkspace = value }
    | SetSortOrder order -> changeRail model { model.Rail with SortOrder = order }
    | SetStatusFilter filter -> { model with StatusFilter = filter }, Cmd.none
    | SetModeFilter mode -> { model with ModeFilter = mode }, Cmd.none
    | SetWorkspaceFilter key -> { model with WorkspaceFilter = key }, Cmd.none
    | SetCreatedFilter range -> { model with CreatedFilter = range }, Cmd.none
    | SetUpdatedFilter range -> { model with UpdatedFilter = range }, Cmd.none
    | SetVisibleProperties props -> changeRail model { model.Rail with VisibleProperties = props }
    | ToggleForks -> changeRail model { model.Rail with ShowForks = not model.Rail.ShowForks }
    | ToggleCompactRail -> changeRail model { model.Rail with CompactView = not model.Rail.CompactView }
    | ToggleRecentSection -> changeRail model { model.Rail with ShowRecentSection = not model.Rail.ShowRecentSection }
    | ToggleWorkspaceGroup key ->
        changeRail model { model.Rail with CollapsedWorkspaces = toggleSetKey key model.Rail.CollapsedWorkspaces }
    | ToggleWorkspaceVisibility key ->
        changeRail model { model.Rail with HiddenWorkspaces = toggleSetKey key model.Rail.HiddenWorkspaces }
    | MoveWorkspace(key, neighbor) ->
        let keys = workspaceChoices model |> List.map fst
        if List.contains key keys && List.contains neighbor keys then
            let swapped = keys |> List.map (fun k -> if k = key then neighbor elif k = neighbor then key else k)
            changeRail model { model.Rail with WorkspaceOrder = swapped }
        else model, Cmd.none
    | ResetRailView ->
        let cleared, _ = update ResetRailFilters model
        changeRail cleared { RailState.defaults with SavedWorkspaces = model.Rail.SavedWorkspaces; PinnedWorkspaces = model.Rail.PinnedWorkspaces }
    | AddWorkspaceFolder path ->
        let norm = ThreadRail.normalizeWorkspacePath path
        if String.IsNullOrWhiteSpace norm then
            model, Cmd.none
        else
            let key = ThreadRail.workspaceKey norm "coding"
            let exists =
                model.Rail.SavedWorkspaces
                |> List.exists (fun ws -> String.Equals(ThreadRail.normalizeWorkspacePath ws, norm, StringComparison.OrdinalIgnoreCase))
            let saved = if exists then model.Rail.SavedWorkspaces else model.Rail.SavedWorkspaces @ [ norm ]
            changeRail (notify "Workspace added." model)
                { model.Rail with SavedWorkspaces = saved
                                  HiddenWorkspaces = Set.remove key model.Rail.HiddenWorkspaces
                                  CollapsedWorkspaces = Set.remove key model.Rail.CollapsedWorkspaces }
    | TogglePinWorkspace key ->
        changeRail model { model.Rail with PinnedWorkspaces = toggleSetKey key model.Rail.PinnedWorkspaces }
    | RemoveWorkspaceGroup key ->
        let saved = model.Rail.SavedWorkspaces |> List.filter (fun ws -> ThreadRail.workspaceKey ws "coding" <> key)
        changeRail (notify "Workspace removed from sidebar." model)
            { model.Rail with SavedWorkspaces = saved
                              PinnedWorkspaces = Set.remove key model.Rail.PinnedWorkspaces
                              HiddenWorkspaces = Set.add key model.Rail.HiddenWorkspaces
                              WorkspaceOrder = List.filter ((<>) key) model.Rail.WorkspaceOrder }
    | RestoreHiddenWorkspaces ->
        changeRail model { model.Rail with HiddenWorkspaces = Set.empty }
    | ArchiveWorkspace(workspaceKey, archived) ->
        let targets =
            model.Client.Snapshot.Threads
            |> List.filter (fun thread ->
                ThreadRail.workspaceKey thread.Workspace thread.Mode = workspaceKey
                && thread.Archived <> archived)
        let mutable changed = 0
        let mutable skipped = 0
        for thread in targets do
            if thread.ActiveTurn.IsSome then
                skipped <- skipped + 1
            else
                let ok, _ = HostCommand.setArchived model.Client thread.Id archived
                if ok then changed <- changed + 1
        let verb = if archived then "Archived" else "Unarchived"
        let status =
            if skipped > 0 then sprintf "%s %d thread(s); skipped %d running." verb changed skipped
            elif changed > 0 then sprintf "%s %d thread(s)." verb changed
            else "No threads to update."
        notify status { model with Revision = if changed > 0 then model.Revision + 1 else model.Revision }, Cmd.none
    | ExpandAllWorkspaces ->
        changeRail model { model.Rail with CollapsedWorkspaces = Set.empty }
    | CollapseAllWorkspaces ->
        let layout = workspaceLayout model (filteredRows model)
        let keys = (layout.PinnedWorkspaces @ layout.Workspaces) |> List.map (fun g -> g.Key)
        changeRail model { model.Rail with CollapsedWorkspaces = Set.union model.Rail.CollapsedWorkspaces (Set.ofList keys) }
    | ResetRailFilters ->
        { model with
            RailFilter = ""
            WorkspaceFilter = None
            CreatedFilter = ThreadRail.AnyTime
            UpdatedFilter = ThreadRail.AnyTime
            ModeFilter = None
            StatusFilter = ThreadRail.AllStatus
            ShowArchived = false
            SearchOpen = false }, Cmd.none
    | TickClock nowMs ->
        { model with NowUtcMs = nowMs }, Cmd.none
    | ToggleSearch ->
        let next = not model.SearchOpen
        let chrome = { model.Chrome with RailOpen = true }
        let railWidth, _ = Chrome.visibleWidths model.WindowWidth chrome
        { model with
            CompactRailOpen = model.CompactRailOpen || (next && Chrome.compactRail model.WindowWidth)
            Chrome = if next && railWidth = 0. then { chrome with WorkspaceOpen = false } elif next then chrome else model.Chrome
            SearchOpen = next
            RailFilter = if next then model.RailFilter else "" }, Cmd.none
    | ToggleActivityItem itemId ->
        { model with ExpandedItems = toggleSetKey itemId model.ExpandedItems }, Cmd.none
    | ToggleTurnActivity turnId ->
        { model with ExpandedTurnActivities = toggleSetKey turnId model.ExpandedTurnActivities }, Cmd.none
    | CopyText text ->
        model, [ fun dispatch ->
            task {
                try
                    do! copyToClipboard text
                    dispatch (ClipboardWritten (Ok ()))
                with ex -> dispatch (ClipboardWritten (Error ex.Message))
            } |> ignore ]
    | ClipboardWritten (Error error) -> notifyFailure ("复制失败 · " + error) { model with CopiedNotice = None }, Cmd.none
    | ClipboardWritten (Ok ()) ->
        let id = Guid.NewGuid().ToString("N")
        { model with CopiedNotice = Some id }, [ fun dispatch ->
            DispatcherTimer.RunOnce((fun () -> dispatch (ClearCopyNotice id)), TimeSpan.FromSeconds 2.8) |> ignore ]
    | ClearCopyNotice id ->
        if model.CopiedNotice = Some id then { model with CopiedNotice = None }, Cmd.none
        else model, Cmd.none
    | DismissStatus ->
        { model with Status = "Ready"; StatusNotice = StatusNotice.Hidden; CopiedNotice = None }, Cmd.none
    | ExpireStatus id when model.StatusNotice = StatusNotice.Transient id ->
        { model with StatusNotice = StatusNotice.Hidden }, Cmd.none
    | ExpireStatus _ -> model, Cmd.none
    | JumpThread index ->
        let rows = visibleRows model
        if index >= 0 && index < rows.Length then update (SelectThread rows[index].Id) model
        else model, Cmd.none
    | RunCommand id ->
        let closed = { model with CommandMenuOpen = false; CommandQuery = ""; CommandSelectedIndex = 0 }
        match id with
        | "new-thread" -> update NewThread closed
        | "rename-thread" ->
            match closed.SelectedThreadId with
            | Some threadId ->
                let editing, cmd = update (StartRename threadId) closed
                let railVisible = closed.CompactRailOpen || fst (Chrome.visibleWidths closed.WindowWidth closed.Chrome) > 0.
                if railVisible && (visibleRows closed |> List.exists (fun row -> row.Id = threadId)) then editing, cmd
                else
                    let chrome = if Chrome.compactWorkspace closed.WindowWidth then { closed.Chrome with WorkspaceOpen = false } else closed.Chrome
                    { editing with Chrome = chrome; EditingTitle = true }, cmd
            | None -> notify "Create a thread first." closed, Cmd.none
        | "filter-threads" ->
            let opened, _ = update ToggleSearch { closed with SearchOpen = false }
            opened, [ fun _ -> focusInput "railSearch" ]
        | "toggle-rail" -> update ToggleRail closed
        | "toggle-workspace" -> update ToggleWorkspace closed
        | "open-changes" -> update (SelectWorkspaceTab Chrome.Changes) closed
        | "open-terminal" -> update (SelectWorkspaceTab Chrome.Terminal) closed
        | "open-files" -> update (SelectWorkspaceTab Chrome.Files) closed
        | "open-browser" -> update (SelectWorkspaceTab Chrome.Browser) closed
        | "toggle-bottom" -> update ToggleBottom closed
        | "open-settings" -> update (OpenSettings SettingsPage.General) closed
        | "toggle-theme" -> update ToggleTheme closed
        | "toggle-group-workspace" -> update ToggleGroupByWorkspace closed
        | "toggle-compact-rail" -> update ToggleCompactRail closed
        | "toggle-recent-section" -> update ToggleRecentSection closed
        | "add-workspace" ->
            closed, Cmd.ofEffect (fun dispatch -> pickWorkspaceFolder (fun path -> dispatch (AddWorkspaceFolder path)))
        | "toggle-archived" -> update ToggleArchivedView closed
        | "fork-last" ->
            match closed.SelectedThreadId |> Option.bind closed.Client.Snapshot.TryThread with
            | Some thread ->
                match Inspector.lastCompleted thread with
                | Some last -> update (Fork(thread.Id, last.Id)) closed
                | None -> notify "Nothing to fork." closed, Cmd.none
            | None -> notify "Create a thread first." closed, Cmd.none
        | "rollback-last" ->
            match closed.SelectedThreadId with
            | Some threadId -> update (Rollback threadId) closed
            | None -> notify "Create a thread first." closed, Cmd.none
        | "compact" ->
            match closed.SelectedThreadId with
            | Some threadId -> update (Compact threadId) closed
            | None -> notify "Create a thread first." closed, Cmd.none
        | "focus-composer" ->
            let chrome = if Chrome.compactWorkspace closed.WindowWidth then { closed.Chrome with WorkspaceOpen = false } else closed.Chrome
            { closed with Chrome = chrome; CompactRailOpen = false }, [ fun _ -> focusInput "composerInput" ]
        | _ -> closed, Cmd.none

let private iview (value: IView) = value

let private gridOf (control: Control) =
    let rec walk (current: Control) =
        match current.Parent with
        | :? Grid as grid -> Some grid
        | :? Control as parent -> walk parent
        | _ -> None
    walk control

let private paneSplitter (p: Theme.Palette) column readColumn minimum onWidth =
    let applyWidth (grid: Grid) width =
        if readColumn >= 0 && readColumn < grid.ColumnDefinitions.Count && width > 0. then
            let otherColumn = if readColumn = 0 then 4 else 0
            let otherWidth = grid.ColumnDefinitions[otherColumn].ActualWidth
            let maximum = grid.Bounds.Width - Chrome.minConversationWidth - otherWidth - 6.
            let clamped = max minimum (min width maximum)
            grid.ColumnDefinitions[readColumn].Width <- GridLength(clamped)
            clamped
        else
            0.
    Border.create [
        Grid.column column
        Border.classes [ "paneSplitter" ]
        Border.width 3.
        Border.minWidth 3.
        Border.background p.Line
        Border.onPointerPressed (fun args ->
            match args.Source with
            | :? IInputElement as source ->
                args.Pointer.Capture(source)
                args.Handled <- true
            | _ -> ())
        Border.onPointerMoved (fun args ->
            if isNull args.Pointer.Captured then
                ()
            else
                match args.Source with
                | :? Control as source ->
                    match gridOf source with
                    | Some grid ->
                        let x = args.GetPosition(grid).X
                        let width =
                            if readColumn = 0 then x
                            else grid.Bounds.Width - x
                        applyWidth grid width |> ignore
                    | None -> ()
                | _ -> ())
        Border.onPointerReleased (fun args ->
            match args.Source with
            | :? Control as source ->
                match gridOf source with
                | Some grid when readColumn >= 0 && readColumn < grid.ColumnDefinitions.Count ->
                    let width = grid.ColumnDefinitions[readColumn].ActualWidth
                    if width > 0. then onWidth width
                | _ -> ()
            | _ -> ()
            args.Pointer.Capture(null)
            args.Handled <- true)
    ]

let private itemDispatch (p: Theme.Palette) (expandedItems: Set<string>) threadId dispatch (block: ItemView.Block) =
    let expanded = Set.contains block.Surface.Id expandedItems
    ItemView.viewStyled
        p
        expanded
        (fun itemId -> dispatch (ToggleActivityItem itemId))
        (fun text -> dispatch (CopyText text))
        block
        (fun id -> dispatch (Approve(threadId, id, true)))
        (fun id -> dispatch (Approve(threadId, id, false)))
        (fun id -> dispatch (AcceptForThread(threadId, id)))
    |> iview

let private modePillSelector (p: Theme.Palette) (currentMode: string) dispatch =
    Border.create [
        Border.background p.SurfaceAlt
        Border.borderBrush p.Line
        Border.borderThickness (Thickness 1.)
        Border.cornerRadius 8.
        Border.padding 2.
        Border.child (
            Grid.create [
                Grid.columnDefinitions "*,*,*"
                Grid.children (
                    ThreadRail.modes
                    |> List.mapi (fun idx m ->
                        let active = String.Equals(currentMode, m.Id, StringComparison.OrdinalIgnoreCase)
                        Button.create [
                            Grid.column idx
                            Button.content m.Label
                            Button.fontSize 11.5
                            Button.fontWeight (if active then FontWeight.SemiBold else FontWeight.Normal)
                            Button.horizontalAlignment HorizontalAlignment.Stretch
                            Button.horizontalContentAlignment HorizontalAlignment.Center
                            Button.padding (Thickness(6., 4.))
                            Button.cornerRadius 6.
                            Button.borderThickness 0.
                            Button.background (if active then (p.Selected :> IBrush) else (Brushes.Transparent :> IBrush))
                            Button.foreground (if active then (p.Text :> IBrush) else (p.Muted :> IBrush))
                            Button.onClick (fun _ -> dispatch (ModeChanged m.Id))
                        ]
                        |> iview)
                )
            ]
        )
    ]

let private emptyState (model: Model) (p: Theme.Palette) dispatch (thread: Thread option) =
    let currentMode = thread |> Option.map (fun t -> t.Mode) |> Option.defaultValue model.Mode
    let headlineText =
        match thread with
        | None -> "从哪里开始工作？"
        | Some _ -> "想在这个工作区完成什么？"
    let hintText =
        match thread with
        | None -> "选择工作区和模式，创建第一条对话。"
        | Some _ when model.EnterToSend -> "描述要完成的任务，按 Enter 发送，Shift+Enter 换行。"
        | Some _ -> "描述要完成的任务，按 Ctrl+Enter 发送，Enter 换行。"
    let starterPrompts =
        if currentMode = "cowork" then
            [ Theme.folderGlyph, "梳理资料", "梳理工作区资料的主题。"
              Icons.plan, "整理待办", "从现有资料中提取待办事项。"
              Icons.file, "起草摘要", "根据工作区资料起草摘要。" ]
        else
            [ Theme.folderGlyph, "了解项目", "概括项目结构与近期改动。"
              Icons.search, "检查代码", "检查近期改动中的边界情况。"
              Icons.plan, "补充测试", "为核心模块设计并编写测试。" ]
    Border.create [
        Border.horizontalAlignment HorizontalAlignment.Center
        Border.verticalAlignment VerticalAlignment.Center
        Border.margin (Thickness(16., 12., 16., 28.))
        Border.maxWidth 640.
        Border.child (
            StackPanel.create [
                StackPanel.spacing 14.
                StackPanel.horizontalAlignment HorizontalAlignment.Center
                StackPanel.children (
                    [ Border.create [
                          Border.width 50.
                          Border.height 50.
                          Border.cornerRadius 15.
                          Border.boxShadow p.Elevation
                          Border.background p.AccentSoft
                          Border.borderBrush p.Accent
                          Border.borderThickness (Thickness 1.)
                          Border.horizontalAlignment HorizontalAlignment.Center
                          Border.child (
                              TextBlock.create [
                                  TextBlock.text "J"
                                  TextBlock.foreground p.RunningDot
                                  TextBlock.fontFamily Theme.display
                                  TextBlock.fontSize 28.
                                  TextBlock.fontWeight FontWeight.Bold
                                  TextBlock.horizontalAlignment HorizontalAlignment.Center
                                  TextBlock.verticalAlignment VerticalAlignment.Center
                              ]
                          )
                      ]
                      |> iview
                      TextBlock.create [
                          TextBlock.text headlineText
                          TextBlock.foreground p.Text
                          TextBlock.fontFamily Theme.display
                          TextBlock.fontSize 28.
                          TextBlock.fontWeight FontWeight.SemiBold
                          TextBlock.horizontalAlignment HorizontalAlignment.Center
                          TextBlock.textAlignment TextAlignment.Center
                          TextBlock.textWrapping TextWrapping.Wrap
                      ]
                      |> iview
                      TextBlock.create [
                          TextBlock.text hintText
                          TextBlock.foreground p.Muted
                          TextBlock.fontSize 13.5
                          TextBlock.horizontalAlignment HorizontalAlignment.Center
                          TextBlock.textAlignment TextAlignment.Center
                          TextBlock.textWrapping TextWrapping.Wrap
                      ]
                      |> iview ]
                    @ (match thread with
                       | None ->
                           [ StackPanel.create [
                                 StackPanel.spacing 10.
                                 StackPanel.horizontalAlignment HorizontalAlignment.Center
                                 StackPanel.maxWidth 280.
                                 StackPanel.children [
                                     Button.create [
                                         Button.content ("工作区 · " + ThreadRail.workspaceName model.Workspace model.Mode)
                                         Button.foreground p.TextSecondary
                                         Button.fontSize 12.
                                         Button.horizontalAlignment HorizontalAlignment.Center
                                         Control.tip model.Workspace
                                         Button.onClick (fun _ -> pickWorkspaceFolder (ApplyWorkspaceFolder >> dispatch))
                                     ] |> iview
                                     modePillSelector p model.Mode dispatch |> iview
                                     Button.create [
                                         Button.content "新建对话"
                                         Button.classes [ "evergreen" ]
                                         Button.horizontalAlignment HorizontalAlignment.Center
                                         Button.padding (Thickness(18., 9.))
                                         Button.onClick (fun _ -> dispatch NewThread)
                                     ]
                                     |> iview
                                 ]
                             ]
                             |> iview ]
                       | Some _ ->
                           [ WrapPanel.create [
                                 WrapPanel.orientation Orientation.Horizontal
                                 WrapPanel.horizontalAlignment HorizontalAlignment.Center
                                 WrapPanel.margin (Thickness(0., 6., 0., 0.))
                                 WrapPanel.itemsAlignment WrapPanelItemsAlignment.Center
                                 WrapPanel.itemSpacing 10.
                                 WrapPanel.lineSpacing 10.
                                 WrapPanel.children (
                                     starterPrompts
                                     |> List.map (fun (glyph, title, prompt) ->
                                         Button.create [
                                             Button.width 196.
                                             Button.height 90.
                                             Button.horizontalContentAlignment HorizontalAlignment.Stretch
                                             Button.content (StackPanel.create [
                                                 StackPanel.spacing 7.
                                                 StackPanel.children [
                                                     Icons.label glyph p.RunningDot title
                                                     TextBlock.create [
                                                         TextBlock.text prompt
                                                         TextBlock.foreground p.Muted
                                                         TextBlock.fontSize 12.
                                                         TextBlock.lineHeight 18.
                                                         TextBlock.textWrapping TextWrapping.Wrap
                                                     ]
                                                 ]
                                             ])
                                             Button.classes [ "subtle" ]
                                             Button.fontSize 12.
                                             Button.padding (Thickness(14., 12.))
                                             Button.onClick (fun _ -> dispatch (ComposerChanged prompt); focusInput "composerInput")
                                         ]
                                         |> iview)
                                 )
                             ]
                             |> iview ]))
            ]
        )
    ]
    |> iview

let private renderTurnActivityGroup
    (p: Theme.Palette)
    (model: Model)
    dispatch
    (threadId: string)
    (turn: Turn)
    (activityBlocks: ItemView.Block list)
    =
    if activityBlocks.IsEmpty then
        []
    else
        let count, anyRunning = Conversation.activitySummary activityBlocks
        let isActiveTurn = turn.Status = InProgress
        let groupOpen =
            isActiveTurn
            || anyRunning
            || Set.contains turn.Id model.ExpandedTurnActivities
        let summaryLabel = sprintf "%s · %d 个步骤" (if isActiveTurn || anyRunning then "执行中" else "执行记录") count
        let glyph = if isActiveTurn || anyRunning then Theme.statusGlyph else Icons.check
        let glyphBrush : IBrush = if isActiveTurn || anyRunning then p.RunningDot :> IBrush else p.Accent :> IBrush
        let chevron = if groupOpen then Icons.chevronDown else Icons.forward
        [ Border.create [
              Border.background p.Surface
              Border.borderBrush p.Line
              Border.borderThickness (Thickness 1.)
              Border.cornerRadius 10.
              Border.padding (Thickness(10., 6.))
              Border.child (
                  StackPanel.create [
                      StackPanel.spacing 4.
                      StackPanel.children (
                          [ Button.create [
                                Button.horizontalAlignment HorizontalAlignment.Stretch
                                Button.horizontalContentAlignment HorizontalAlignment.Stretch
                                Button.background Brushes.Transparent
                                Button.borderThickness 0.
                                Button.padding (Thickness(4., 3.))
                                Button.onClick (fun _ -> dispatch (ToggleTurnActivity turn.Id))
                                Button.content (
                                    DockPanel.create [
                                        DockPanel.children [
                                            Icons.viewSized 12. chevron p.Muted |> View.withAttrs [ DockPanel.dock Dock.Right ]
                                            StackPanel.create [
                                                StackPanel.orientation Orientation.Horizontal
                                                StackPanel.spacing 7.
                                                StackPanel.children [
                                                    Icons.view glyph glyphBrush
                                                    TextBlock.create [
                                                        TextBlock.text summaryLabel
                                                        TextBlock.foreground p.TextSecondary
                                                        TextBlock.fontSize 12.
                                                        TextBlock.fontWeight FontWeight.Medium
                                                        TextBlock.verticalAlignment VerticalAlignment.Center
                                                    ]
                                                ]
                                            ]
                                        ]
                                    ]
                                )
                            ]
                            |> iview ]
                          @ (if groupOpen then
                                 [ StackPanel.create [
                                       StackPanel.spacing 3.
                                       StackPanel.margin (Thickness(4., 2., 0., 2.))
                                       StackPanel.children (
                                           activityBlocks
                                           |> List.map (itemDispatch p model.ExpandedItems threadId dispatch))
                                   ]
                                   |> iview ]
                             else
                                 []))
                  ]
              )
          ]
          |> iview ]

let private renderTurnSection (model: Model) (p: Theme.Palette) dispatch (thread: Thread) (section: Conversation.TurnSection) =
    let turn = section.Turn
    let nonPending = section.Blocks |> List.filter (fun b -> not b.Pending)
    let userBlocks = nonPending |> List.filter (fun b -> b.Surface.Role = UserText)
    let activityBlocks = nonPending |> List.filter (fun b -> Conversation.isActivityRole b.Surface.Role)
    let planBlocks = nonPending |> List.filter (fun b -> b.Surface.Role = PlanView)
    let agentAndOther =
        nonPending
        |> List.filter (fun b ->
            b.Surface.Role <> UserText
            && not (Conversation.isActivityRole b.Surface.Role)
            && b.Surface.Role <> PlanView)

    let headline =
        match turn.Status, turn.Error with
        | InProgress, _ -> "执行中"
        | Completed, _ -> "已完成"
        | Aborted, Some "leftover" -> "已停止 · Host 在此轮次完成前重新启动"
        | status, error ->
            let label = if status = Failed then "失败" else "已停止"
            error |> Option.map (fun detail -> label + " · " + detail) |> Option.defaultValue label

    let statusBanner =
        match turn.Status with
        | Completed -> []
        | InProgress ->
            [ StackPanel.create [
                  StackPanel.orientation Orientation.Horizontal
                  StackPanel.spacing 7.
                  StackPanel.margin (Thickness(2., 2., 0., 0.))
                  StackPanel.children [
                      Icons.view Theme.statusGlyph p.RunningDot
                      TextBlock.create [
                          TextBlock.text headline
                          TextBlock.foreground p.Muted
                          TextBlock.fontSize 12.
                          TextBlock.fontWeight FontWeight.Medium
                      ]
                  ]
              ]
              |> iview ]
        | Failed ->
            [ Border.create [
                  Border.background p.DangerSoft
                  Border.borderBrush p.Danger
                  Border.borderThickness (Thickness 1.)
                  Border.cornerRadius 8.
                  Border.padding (Thickness(10., 7.))
                  Border.child (
                      SelectableTextBlock.create [
                          SelectableTextBlock.text headline
                          SelectableTextBlock.foreground p.Danger
                          SelectableTextBlock.fontSize 12.5
                          SelectableTextBlock.textWrapping TextWrapping.Wrap
                      ]
                  )
              ]
              |> iview ]
        | Aborted ->
            [ Border.create [
                  Border.background p.SurfaceAlt
                  Border.borderBrush p.Line
                  Border.borderThickness (Thickness 1.)
                  Border.cornerRadius 8.
                  Border.padding (Thickness(10., 6.))
                  Border.child (
                      TextBlock.create [
                          TextBlock.text headline
                          TextBlock.foreground p.Muted
                          TextBlock.fontSize 12.
                          TextBlock.textWrapping TextWrapping.Wrap
                      ]
                  )
              ]
              |> iview ]

    let footerActions =
        let replyText = Conversation.lastAgentText turn
        if not section.CanFork && not section.CanRetry && replyText.IsNone then
            []
        else
            [ StackPanel.create [
                  StackPanel.orientation Orientation.Horizontal
                  StackPanel.spacing 4.
                  StackPanel.margin (Thickness(0., 2., 0., 4.))
                  StackPanel.children [
                      match replyText with
                      | Some txt ->
                          Button.create [
                              Button.content "复制"
                              Button.fontSize 11.
                              Button.foreground p.Muted
                              Button.padding (Thickness(8., 3.))
                              Button.onClick ((fun _ -> dispatch (CopyText txt)), SubPatchOptions.OnChangeOf txt)
                          ]
                          |> iview
                      | None -> ()
                      if section.CanFork then
                          Button.create [
                              Button.content "Fork"
                              Button.fontSize 11.
                              Button.foreground p.Muted
                              Button.padding (Thickness(8., 3.))
                              Button.onClick ((fun _ -> dispatch (Fork(thread.Id, turn.Id))), SubPatchOptions.OnChangeOf (thread.Id, turn.Id))
                          ]
                          |> iview
                      if section.CanRetry then
                          Button.create [
                              Button.content "重试"
                              Button.fontSize 11.
                              Button.foreground p.Muted
                              Button.padding (Thickness(8., 3.))
                              Button.onClick ((fun _ -> dispatch (Retry thread.Id)), SubPatchOptions.OnChangeOf thread.Id)
                          ]
                          |> iview
                  ]
              ]
              |> iview ]

    let bodyViews =
        (userBlocks |> List.map (itemDispatch p model.ExpandedItems thread.Id dispatch))
        @ (renderTurnActivityGroup p model dispatch thread.Id turn activityBlocks)
        @ (planBlocks |> List.map (itemDispatch p model.ExpandedItems thread.Id dispatch))
        @ (agentAndOther |> List.map (itemDispatch p model.ExpandedItems thread.Id dispatch))
        @ statusBanner
        @ footerActions

    StackPanel.create [
        StackPanel.spacing 12.
        StackPanel.margin (Thickness(0., 4., 0., 16.))
        StackPanel.children bodyViews
    ]
    |> View.withKey turn.Id
    |> iview

let private inspectorChildren (model: Model) (p: Theme.Palette) dispatch (thread: Thread) =
    let busy = thread.ActiveTurn.IsSome
    let session = model.Client.Snapshot
    let files = Inspector.files session thread.Id
    let bindings = Inspector.mcpSummary thread
    let planDetails = Inspector.planDetails thread
    let grants = ThreadGrants.live thread |> List.ofSeq
    let totals = Inspector.diffTotals files

    let fileViews =
        if files.IsEmpty then
            [ Border.create [
                  Border.background p.Card
                  Border.borderBrush p.Line
                  Border.borderThickness (Thickness 1.)
                  Border.cornerRadius 8.
                  Border.padding 12.
                  Border.child (
                      TextBlock.create [
                          TextBlock.text "当前对话还没有文件变更。"
                          TextBlock.foreground p.Muted
                          TextBlock.fontSize 12.5
                      ]
                  )
              ]
              |> iview ]
        else
            files
            |> List.map (fun file ->
                let key = Inspector.fileKey file
                let expanded = List.contains key model.ExpandedPatches
                Border.create [
                    Border.background p.Card
                    Border.borderBrush p.Line
                    Border.borderThickness (Thickness 1.)
                    Border.cornerRadius 8.
                    Border.padding 8.
                    Border.child (
                        StackPanel.create [
                            StackPanel.spacing 6.
                            StackPanel.children [
                                Button.create [
                                    Button.horizontalAlignment HorizontalAlignment.Stretch
                                    Button.horizontalContentAlignment HorizontalAlignment.Stretch
                                    Button.background Brushes.Transparent
                                    Button.borderThickness 0.
                                    Button.padding (Thickness(4., 3.))
                                    Control.tip file.Path
                                    Button.onClick ((fun _ -> dispatch (TogglePatch key)), SubPatchOptions.OnChangeOf key)
                                    Button.content (
                                        Grid.create [
                                            Grid.columnDefinitions "*,Auto,Auto"
                                            Grid.children [
                                                TextBlock.create [
                                                    Grid.column 0
                                                    TextBlock.text file.Path
                                                    TextBlock.foreground p.Text
                                                    TextBlock.fontFamily Theme.mono
                                                    TextBlock.fontSize 11.5
                                                    TextBlock.maxLines 1
                                                    TextBlock.textWrapping TextWrapping.NoWrap
                                                    TextBlock.textTrimming TextTrimming.CharacterEllipsis
                                                    TextBlock.verticalAlignment VerticalAlignment.Center
                                                ]
                                                DiffView.badge p (DiffView.stats file.Patch) |> View.withAttrs [ Grid.column 1 ]
                                                Icons.viewSized 12. (if expanded then Icons.chevronDown else Icons.forward) p.Muted |> View.withAttrs [ Grid.column 2 ]
                                            ]
                                        ]
                                    )
                                ]
                                if expanded then DiffView.render p file.Patch
                            ]
                        ]
                    )
                ]
                |> iview)

    let changesHeader =
        DockPanel.create [
            DockPanel.children [
                if not files.IsEmpty then
                    StackPanel.create [
                        DockPanel.dock Dock.Right
                        StackPanel.orientation Orientation.Horizontal
                        StackPanel.spacing 4.
                        StackPanel.children [
                            Button.create [
                                Button.content "全部展开"
                                Button.fontSize 11.
                                Button.padding (Thickness(6., 2.))
                                let keys = files |> List.map Inspector.fileKey
                                Button.onClick ((fun _ -> dispatch (ExpandAllPatches keys)), SubPatchOptions.OnChangeOf keys)
                            ]
                            Button.create [
                                Button.content "收起"
                                Button.fontSize 11.
                                Button.padding (Thickness(6., 2.))
                                Button.onClick (fun _ -> dispatch CollapseAllPatches)
                            ]
                        ]
                    ]
                StackPanel.create [
                    StackPanel.orientation Orientation.Horizontal
                    StackPanel.spacing 6.
                    StackPanel.children [
                        TextBlock.create [
                            TextBlock.text "文件变更"
                            TextBlock.fontWeight FontWeight.SemiBold
                            TextBlock.foreground p.Text
                            TextBlock.verticalAlignment VerticalAlignment.Center
                        ]
                        DiffView.badge p totals
                    ]
                ]
            ]
        ]
        |> iview

    let planViews =
        if planDetails.IsEmpty then
            [ Border.create [
                  Border.background p.Card
                  Border.borderBrush p.Line
                  Border.borderThickness (Thickness 1.)
                  Border.cornerRadius 8.
                  Border.padding 12.
                  Border.child (
                      TextBlock.create [
                          TextBlock.text "当前对话还没有计划。"
                          TextBlock.foreground p.Muted
                          TextBlock.fontSize 12.5
                      ]
                  )
              ]
              |> iview ]
        else
            planDetails
            |> List.map (fun plan ->
                let ratio =
                    if plan.TotalCount = 0 then 0.
                    else float plan.CompletedCount / float plan.TotalCount
                Border.create [
                    Border.background p.Card
                    Border.borderBrush p.Line
                    Border.borderThickness (Thickness 1.)
                    Border.cornerRadius 8.
                    Border.padding 10.
                    Border.child (
                        StackPanel.create [
                            StackPanel.spacing 6.
                            StackPanel.children (
                                [ DockPanel.create [
                                      DockPanel.children [
                                          TextBlock.create [
                                              DockPanel.dock Dock.Right
                                              TextBlock.text (sprintf "%d/%d" plan.CompletedCount plan.TotalCount)
                                              TextBlock.foreground p.Accent
                                              TextBlock.fontSize 11.
                                              TextBlock.fontWeight FontWeight.SemiBold
                                              TextBlock.verticalAlignment VerticalAlignment.Center
                                          ]
                                          TextBlock.create [
                                              TextBlock.text plan.Title
                                              TextBlock.foreground p.Text
                                              TextBlock.fontSize 13.
                                              TextBlock.fontWeight FontWeight.SemiBold
                                              TextBlock.textWrapping TextWrapping.Wrap
                                          ]
                                      ]
                                  ]
                                  |> iview
                                  ProgressBar.create [
                                      ProgressBar.minimum 0.
                                      ProgressBar.maximum 1.
                                      ProgressBar.value ratio
                                      ProgressBar.height 4.
                                      ProgressBar.foreground p.Accent
                                      ProgressBar.background p.SurfaceAlt
                                  ]
                                  |> iview ]
                                @ (plan.Steps
                                   |> List.map (fun step ->
                                       let marker, markerBrush : Geometry * IBrush =
                                           match step.Status with
                                           | PlanStepStatus.Completed -> Icons.check, (p.RunningDot :> IBrush)
                                           | PlanStepStatus.InProgress -> Theme.statusGlyph, (p.RunningDot :> IBrush)
                                           | PlanStepStatus.Pending -> Icons.ring, (p.Muted :> IBrush)
                                       Grid.create [
                                           Grid.columnDefinitions "16,*"
                                           Grid.children [
                                               Icons.view marker markerBrush |> View.withAttrs [ Grid.column 0 ]
                                               TextBlock.create [
                                                   Grid.column 1
                                                   TextBlock.text step.Label
                                                   TextBlock.foreground (if step.Status = PlanStepStatus.Completed then (p.Muted :> IBrush) else (p.Text :> IBrush))
                                                   TextBlock.fontSize 12.
                                                   TextBlock.textWrapping TextWrapping.Wrap
                                               ]
                                           ]
                                       ]
                                       |> iview)))
                        ]
                    )
                ]
                |> iview)

    let mcpListViews =
        if thread.McpBindings.IsEmpty then
            [ TextBlock.create [
                  TextBlock.text "尚未连接 MCP 服务。"
                  TextBlock.foreground p.Muted
                  TextBlock.fontSize 12.
              ]
              |> iview ]
        else
            List.zip thread.McpBindings bindings
            |> List.map (fun (binding, summary) ->
                let preview =
                    match currentMcpReview model with
                    | Some review when review.ThreadId = thread.Id && review.Name = binding.Name && review.DefinitionId = binding.DefinitionId -> Some review.Preview
                    | _ -> None
                Border.create [
                    Border.background p.SurfaceAlt
                    Border.borderBrush p.Line
                    Border.borderThickness (Thickness 1.)
                    Border.cornerRadius 6.
                    Border.padding (Thickness(8., 5.))
                    Border.child (
                        StackPanel.create [
                            StackPanel.children [
                                yield DockPanel.create [
                                    DockPanel.children [
                                        Button.create [
                                            DockPanel.dock Dock.Right
                                            Button.content (Icons.viewSized 12. Icons.close p.Muted)
                                            Button.fontSize 12.
                                            Button.padding (Thickness(6., 1.))
                                            Control.tip ("Detach " + binding.Name)
                                            Button.onClick (fun _ -> dispatch (DetachMcpByName binding.Name))
                                        ]
                                        TextBlock.create [
                                            TextBlock.text summary
                                            TextBlock.foreground p.Text
                                            TextBlock.fontSize 11.5
                                            TextBlock.fontFamily Theme.mono
                                            TextBlock.textWrapping TextWrapping.Wrap
                                            TextBlock.verticalAlignment VerticalAlignment.Center
                                        ]
                                    ]
                                ]
                                match binding.Trust with
                                | McpTrust.Pending ->
                                    yield Button.create [
                                        Button.content "查看启动命令"
                                        Button.onClick (fun _ -> dispatch (ReviewThreadMcp(thread.Id, binding.Name, binding.DefinitionId)))
                                    ]
                                    match preview with
                                    | Some text ->
                                        yield TextBlock.create [
                                            TextBlock.text text
                                            TextBlock.foreground p.Text
                                            TextBlock.textWrapping TextWrapping.Wrap
                                        ]
                                        yield Button.create [
                                            Button.content "信任并启动"
                                            Button.onClick (fun _ -> dispatch (SetThreadMcpTrust(thread.Id, binding.Name, binding.DefinitionId, true)))
                                        ]
                                    | None -> ()
                                | McpTrust.Trusted ->
                                    yield Button.create [
                                        Button.content "撤销信任"
                                        Button.onClick (fun _ -> dispatch (SetThreadMcpTrust(thread.Id, binding.Name, binding.DefinitionId, false)))
                                    ]
                                | McpTrust.Missing ->
                                    yield TextBlock.create [
                                        TextBlock.text "定义缺失，请重新登记。"
                                        TextBlock.foreground p.Muted
                                        TextBlock.textWrapping TextWrapping.Wrap
                                    ]
                            ]
                        ]
                    )
                ]
                |> iview)

    let threadTab =
        [ Border.create [
              Border.background p.Card
              Border.borderBrush p.Line
              Border.borderThickness (Thickness 1.)
              Border.cornerRadius 8.
              Border.padding 10.
              Border.child (
                  StackPanel.create [
                      StackPanel.spacing 7.
                      StackPanel.children [
                          TextBlock.create [
                              TextBlock.text "工作区"
                              TextBlock.foreground p.Text
                              TextBlock.fontSize 12.5
                              TextBlock.fontWeight FontWeight.SemiBold
                          ]
                          TextBox.create [
                              TextBox.text model.Workspace
                              TextBox.fontSize 12.
                              TextBox.onTextChanged (WorkspaceChanged >> dispatch)
                          ]
                          StackPanel.create [
                              StackPanel.orientation Orientation.Horizontal
                              StackPanel.spacing 6.
                              StackPanel.children [
                                  Button.create [
                                      Button.content "选择文件夹…"
                                      Button.classes [ "subtle" ]
                                      Button.fontSize 12.
                                      Button.isEnabled (not busy)
                                      Button.onClick (fun _ -> pickWorkspaceFolder (fun path -> dispatch (ApplyWorkspaceFolder path)))
                                  ]
                                  Button.create [
                                      Button.content "应用工作区"
                                      Button.classes [ "subtle" ]
                                      Button.fontSize 12.
                                      Button.isEnabled (not busy)
                                      Button.onClick (fun _ -> dispatch SetWorkspace)
                                  ]
                              ]
                          ]
                      ]
                  ]
              )
          ]
          |> iview
          Border.create [
              Border.background p.Card
              Border.borderBrush p.Line
              Border.borderThickness (Thickness 1.)
              Border.cornerRadius 8.
              Border.padding 10.
              Border.child (
                  StackPanel.create [
                      StackPanel.spacing 7.
                      StackPanel.children [
                          DockPanel.create [
                              DockPanel.children [
                                  Button.create [
                                      DockPanel.dock Dock.Right
                                      Button.content "撤销授权"
                                      Button.classes [ "subtle" ]
                                      Button.fontSize 11.
                                      Button.padding (Thickness(7., 3.))
                                      Button.isEnabled (not grants.IsEmpty)
                                      Button.onClick (fun _ -> dispatch ForgetGrant)
                                  ]
                                  TextBlock.create [
                                      TextBlock.text "此对话的授权"
                                      TextBlock.foreground p.Text
                                      TextBlock.fontSize 12.5
                                      TextBlock.fontWeight FontWeight.SemiBold
                                      TextBlock.verticalAlignment VerticalAlignment.Center
                                  ]
                              ]
                          ]
                          if grants.IsEmpty then
                              TextBlock.create [
                                  TextBlock.text "此对话暂无持续授权。"
                                  TextBlock.foreground p.Muted
                                  TextBlock.fontSize 12.
                              ]
                              |> iview
                          else
                              WrapPanel.create [
                                  WrapPanel.orientation Orientation.Horizontal
                                  WrapPanel.children (
                                      grants
                                      |> List.map (fun g ->
                                          Border.create [
                                              Border.background p.AccentSoft
                                              Border.cornerRadius 6.
                                              Border.padding (Thickness(7., 3.))
                                              Border.margin (Thickness(0., 0., 5., 5.))
                                              Border.child (
                                                  TextBlock.create [
                                                      TextBlock.text g
                                                      TextBlock.foreground p.Accent
                                                      TextBlock.fontSize 11.
                                                      TextBlock.fontWeight FontWeight.Medium
                                                  ]
                                              )
                                          ]
                                          |> iview)
                                  )
                              ]
                              |> iview
                      ]
                  ]
              )
          ]
          |> iview
          Border.create [
              Border.background p.Card
              Border.borderBrush p.Line
              Border.borderThickness (Thickness 1.)
              Border.cornerRadius 8.
              Border.padding 10.
              Border.child (
                  StackPanel.create [
                      StackPanel.spacing 7.
                      StackPanel.children (
                          [ TextBlock.create [
                                TextBlock.text "MCP 服务"
                                TextBlock.fontWeight FontWeight.SemiBold
                                TextBlock.foreground p.Text
                                TextBlock.fontSize 12.5
                            ]
                            |> iview ]
                          @ mcpListViews
                          @ [ TextBox.create [
                                  TextBox.text model.McpName
                                  TextBox.placeHolderText "服务名称"
                                  TextBox.fontSize 12.
                                  TextBox.onTextChanged (McpNameChanged >> dispatch)
                              ]
                              |> iview
                              TextBox.create [
                                  TextBox.text model.McpCommand
                                  TextBox.placeHolderText "启动命令"
                                  TextBox.fontSize 12.
                                  TextBox.onTextChanged (McpCommandChanged >> dispatch)
                              ]
                              |> iview
                              TextBox.create [
                                  TextBox.text model.McpArgs
                                  TextBox.placeHolderText "MCP args"
                                  TextBox.fontSize 12.
                                  TextBox.onTextChanged (McpArgsChanged >> dispatch)
                              ]
                              |> iview
                              WrapPanel.create [
                                  WrapPanel.orientation Orientation.Horizontal
                                  WrapPanel.children [
                                      Button.create [
                                          Button.content "登记 MCP"
                                          Button.classes [ "evergreen" ]
                                          Button.fontSize 12.
                                          Button.margin (Thickness(0., 0., 6., 4.))
                                          Button.onClick (fun _ -> dispatch Attach)
                                      ]
                                      Button.create [
                                          Button.content "断开 MCP"
                                          Button.classes [ "subtle" ]
                                          Button.fontSize 12.
                                          Button.margin (Thickness(0., 0., 6., 4.))
                                          Button.onClick (fun _ -> dispatch Detach)
                                      ]
                                      Button.create [
                                          Button.content "清空 MCP"
                                          Button.classes [ "subtle" ]
                                          Button.fontSize 12.
                                          Button.margin (Thickness(0., 0., 0., 4.))
                                          Button.onClick (fun _ -> dispatch ClearMcp)
                                      ]
                                  ]
                              ]
                              |> iview ])
                  ]
              )
          ]
          |> iview ]

    match model.Chrome.WorkspaceTab with
    | Chrome.Changes -> changesHeader :: fileViews
    | Chrome.Plan -> planViews
    | Chrome.Thread -> threadTab
    | _ -> []

let private threadMenuItems (row: ThreadRail.Row) dispatch : IView list =
    [ MenuItem.create [
          MenuItem.header (ThreadRail.pinLabel row.Pinned)
          MenuItem.onClick (fun _ -> dispatch (SetPinned(row.Id, not row.Pinned)))
      ]
      |> iview
      MenuItem.create [
          MenuItem.header (ThreadRail.archiveLabel row.Archived)
          MenuItem.onClick (fun _ -> dispatch (SetArchived(row.Id, not row.Archived)))
      ]
      |> iview
      MenuItem.create [
          MenuItem.header "重命名"
          MenuItem.onClick (fun _ -> dispatch (StartRename row.Id))
      ]
      |> iview
      MenuItem.create [
          MenuItem.header "Delete"
          MenuItem.isEnabled (ThreadRail.canDelete row)
          MenuItem.onClick (fun _ -> dispatch (Delete row.Id))
      ]
      |> iview ]

let private threadRowMenu (row: ThreadRail.Row) dispatch =
    ContextMenu.create [ ContextMenu.viewItems (threadMenuItems row dispatch) ]

let private threadRowFlyout (row: ThreadRail.Row) dispatch =
    MenuFlyout.create [ MenuFlyout.viewItems (threadMenuItems row dispatch) ]

let private workspaceGroupFlyout (model: Model) dispatch (group: ThreadRail.WorkspaceGroup) previous following =
    let targetWs = if String.IsNullOrWhiteSpace group.FullPath then group.Key else group.FullPath
    MenuFlyout.create [
        MenuFlyout.viewItems [
            MenuItem.create [
                MenuItem.header (if group.Pinned then "取消置顶工作区" else "置顶工作区")
                MenuItem.onClick (fun _ -> dispatch (TogglePinWorkspace group.Key))
            ]
            |> iview
            MenuItem.create [
                MenuItem.header "在此新建对话"
                MenuItem.onClick (fun _ -> dispatch (NewThreadInWorkspace targetWs))
            ]
            |> iview
            for label, neighbor in [ "上移工作区", previous; "下移工作区", following ] do
                MenuItem.create [
                    MenuItem.header label
                    MenuItem.isEnabled (Option.isSome neighbor)
                    MenuItem.onClick ((fun _ -> neighbor |> Option.iter (fun key -> dispatch (MoveWorkspace(group.Key, key)))),
                                      SubPatchOptions.OnChangeOf (group.Key, neighbor))
                ]
                |> iview
            if not group.IsEmpty then
                MenuItem.create [
                    MenuItem.header (if model.ShowArchived then "取消归档全部对话" else "归档全部对话")
                    MenuItem.onClick (fun _ -> dispatch (ArchiveWorkspace(group.Key, not model.ShowArchived)))
                ]
                |> iview
            Separator.create [] |> iview
            MenuItem.create [
                MenuItem.header "从侧栏移除"
                MenuItem.onClick (fun _ -> dispatch (RemoveWorkspaceGroup group.Key))
            ]
            |> iview
        ]
    ]

let private railPropertyStrip (p: Theme.Palette) compact (details: ThreadRail.RowDetail list) =
    let glyph = function
        | ThreadRail.LastUpdated -> Theme.clockGlyph
        | ThreadRail.Status -> Theme.statusGlyph
        | ThreadRail.Mode -> Theme.modeGlyph
        | ThreadRail.Workspace -> Theme.folderGlyph
        | ThreadRail.Turns -> Theme.turnsGlyph
        | ThreadRail.ForkOrigin -> Theme.forkGlyph

    WrapPanel.create [
        Grid.row 1
        Grid.column 2
        Grid.columnSpan 2
        WrapPanel.itemSpacing 6.
        WrapPanel.lineSpacing 1.
        WrapPanel.margin (Thickness(0., (if compact then 1. else 3.), 0., 0.))
        WrapPanel.children [
            for detail in details do
                Grid.create [
                    Grid.columnDefinitions "Auto,*"
                    Grid.columnSpacing 2.5
                    Control.tip (detail.Label + " · " + detail.Value)
                    Grid.children [
                        Path.create [
                            Path.data (glyph detail.Property)
                            Path.stroke p.Muted
                            Path.strokeThickness 1.2
                            Path.stretch Stretch.Uniform
                            Path.width 10.
                            Path.height 10.
                            Path.verticalAlignment VerticalAlignment.Center
                        ]
                        TextBlock.create [
                            Grid.column 1
                            TextBlock.text detail.Value
                            TextBlock.fontSize (if compact then 10. else 10.5)
                            TextBlock.foreground p.Muted
                            TextBlock.textTrimming TextTrimming.CharacterEllipsis
                        ]
                    ]
                ] |> iview
        ]
    ]

let private renderRailRow (model: Model) (p: Theme.Palette) dispatch (keyPrefix: string) (row: ThreadRail.Row) =
    let rowKey = keyPrefix + row.Id
    if model.RenamingId = Some row.Id then
        TextBox.create [
            focusOnLoad true
            TextBox.text model.TitleDraft
            TextBox.fontSize 13.
            TextBox.onTextChanged (TitleDraftChanged >> dispatch)
            TextBox.onKeyDown (fun args ->
                if args.Key = Key.Enter && args.KeyModifiers = KeyModifiers.None then
                    args.Handled <- true
                    dispatch SetTitle
                elif args.Key = Key.Escape then
                    args.Handled <- true
                    dispatch CancelRename)
        ]
        |> View.withKey rowKey
        |> iview
    else
        let properties = model.Rail.VisibleProperties
        let showStatus = properties.Contains ThreadRail.Status
        let dotBrush : IBrush =
            if showStatus && row.HasPendingApproval then p.ApprovalBorder
            elif showStatus && row.Running then p.RunningDot
            elif showStatus && row.Queued then p.QueuedDot
            elif showStatus && row.LastTurnFailed then p.Danger
            elif row.Selected then p.Accent
            else p.LineStrong
        let compact = model.Rail.CompactView
        let details = ThreadRail.rowDetails model.NowUtcMs compact properties row
        let meta = details |> List.map (fun detail -> detail.Value) |> String.concat " · "
        let tipText = [ row.Title; row.Workspace; meta ] |> List.filter (String.IsNullOrWhiteSpace >> not) |> String.concat "\n"
        Button.create [
            Button.classes [ (if row.Selected then "railRowSelected" else "railRow") ]
            Button.horizontalAlignment HorizontalAlignment.Stretch
            Button.horizontalContentAlignment HorizontalAlignment.Stretch
            Button.margin (Thickness((if keyPrefix = "" && model.Rail.GroupByWorkspace then 12. else 0.), 1., 0., 1.))
            let inset = if compact then 3. else 6.
            Button.padding (Thickness(3., inset, 8., inset))
            Control.tip tipText
            Button.onClick (fun _ -> dispatch (SelectThread row.Id))
            Button.contextMenu (threadRowMenu row dispatch)
            Button.content (
                Grid.create [
                    Grid.columnDefinitions "6,12,*,Auto"
                    Grid.rowDefinitions "Auto,Auto"
                    Grid.children [
                        if row.Selected then
                            Border.create [
                                Grid.rowSpan 2
                                Border.width 3.
                                Border.height 16.
                                Border.cornerRadius 1.5
                                Border.background p.Accent
                                Border.verticalAlignment VerticalAlignment.Center
                                Border.horizontalAlignment HorizontalAlignment.Left
                            ]
                        Border.create [
                            Grid.column 1
                            Border.width 6.
                            Border.height 6.
                            Border.cornerRadius 3.
                            Control.tip (if row.HasPendingApproval then "待审批" elif row.Running then "执行中" elif row.Queued then "已排队" elif row.LastTurnFailed then "失败" else "空闲")
                            Border.background dotBrush
                            Border.verticalAlignment VerticalAlignment.Center
                            Border.horizontalAlignment HorizontalAlignment.Left
                        ]
                        TextBlock.create [
                            Grid.column 2
                            TextBlock.text row.Title
                            TextBlock.foreground p.Text
                            TextBlock.fontSize 13.
                            TextBlock.fontWeight (if row.Selected then FontWeight.SemiBold else FontWeight.Normal)
                            TextBlock.verticalAlignment VerticalAlignment.Center
                            TextBlock.textTrimming TextTrimming.CharacterEllipsis
                            TextBlock.maxLines 1
                        ]
                        if not details.IsEmpty then railPropertyStrip p compact details
                        Button.create [
                            Grid.column 3
                            Button.classes [ "railRowAction"; "railAccessory" ]
                            Button.content (Icons.viewSized 15. Icons.more p.TextSecondary)
                            Button.fontSize 11.5
                            Button.padding (Thickness(4., 1.))
                            Button.margin (Thickness(2., 0., 0., 0.))
                            Button.verticalAlignment VerticalAlignment.Center
                            Control.tip "对话操作"
                            Button.onClick (fun args -> args.Handled <- true)
                            Button.flyout (threadRowFlyout row dispatch)
                        ]
                    ]
                ]
            )
        ]
        |> View.withKey rowKey
        |> iview

let private renderWorkspaceGroup (model: Model) (p: Theme.Palette) dispatch (group: ThreadRail.WorkspaceGroup) previous following =
    let collapsed = Set.contains group.Key model.Rail.CollapsedWorkspaces
    let chevron = if collapsed then Icons.forward else Icons.chevronDown
    let targetWs = if String.IsNullOrWhiteSpace group.FullPath then group.Key else group.FullPath
    let groupHeader =
        DockPanel.create [
            DockPanel.classes [ "railWorkspace" ]
            DockPanel.margin (Thickness(2., 6., 2., 1.))
            DockPanel.children [
                StackPanel.create [
                    DockPanel.dock Dock.Right
                    StackPanel.orientation Orientation.Horizontal
                    StackPanel.spacing 1.
                    StackPanel.verticalAlignment VerticalAlignment.Center
                    StackPanel.children [
                        Button.create [
                            Button.classes [ "railIconBtn"; "railAccessory" ]
                            Button.content (Icons.viewSized 15. Icons.more p.TextSecondary)
                            Button.fontSize 11.5
                            Button.padding (Thickness(5., 1.))
                            Button.foreground p.Muted
                            Control.tip "工作区操作"
                            Button.flyout (workspaceGroupFlyout model dispatch group previous following)
                        ]
                        Button.create [
                            Button.classes [ "railIconBtn"; "railAccessory" ]
                            Button.content (Icons.viewSized 13. Icons.plus p.TextSecondary)
                            Button.fontSize 12.5
                            Button.padding (Thickness(5., 1.))
                            Button.foreground p.Muted
                            Control.tip ("在此新建对话: " + group.Name)
                            Button.onClick (fun _ -> dispatch (NewThreadInWorkspace targetWs))
                        ]
                    ]
                ]
                Button.create [
                    Button.classes [ "railGroupHeader" ]
                    Button.horizontalAlignment HorizontalAlignment.Stretch
                    Button.horizontalContentAlignment HorizontalAlignment.Stretch
                    Button.padding (Thickness(4., 3.))
                    Control.tip (if String.IsNullOrWhiteSpace group.FullPath then group.Name else group.FullPath)
                    Button.onClick (fun _ -> dispatch (ToggleWorkspaceGroup group.Key))
                    Button.content (
                        Grid.create [
                            Grid.columnDefinitions "18,*,Auto,Auto"
                            Grid.children [
                                Icons.viewSized 12. chevron p.Muted
                                TextBlock.create [
                                    Grid.column 1
                                    TextBlock.text group.Name
                                    TextBlock.foreground p.TextSecondary
                                    TextBlock.fontSize 12.
                                    TextBlock.fontWeight FontWeight.SemiBold
                                    TextBlock.textTrimming TextTrimming.CharacterEllipsis
                                    TextBlock.verticalAlignment VerticalAlignment.Center
                                ]
                                if collapsed && (group.HasRunning || group.HasPendingApproval) then
                                    Border.create [
                                        Grid.column 2
                                        Border.width 6.
                                        Border.height 6.
                                        Border.cornerRadius 3.
                                        Border.margin (Thickness(4., 0.))
                                        Border.background (if group.HasPendingApproval then p.ApprovalBorder else p.RunningDot)
                                        Border.verticalAlignment VerticalAlignment.Center
                                    ]
                                if not group.IsEmpty then
                                    TextBlock.create [
                                        Grid.column 3
                                        TextBlock.margin (Thickness(4., 0., 0., 0.))
                                        TextBlock.text (sprintf "%d" group.Rows.Length)
                                        TextBlock.foreground p.Muted
                                        TextBlock.fontSize 10.5
                                        TextBlock.verticalAlignment VerticalAlignment.Center
                                    ]
                            ]
                        ]
                    )
                ]
            ]
        ]
        |> View.withKey ("workspace:" + group.Key)
        |> iview
    if collapsed then
        [ groupHeader ]
    elif group.IsEmpty then
        [ groupHeader
          TextBlock.create [
              TextBlock.text "暂无对话"
              TextBlock.foreground p.Muted
              TextBlock.fontSize 11.5
              TextBlock.margin (Thickness(24., 3., 6., 4.))
          ]
          |> iview ]
    else
        groupHeader :: (group.Rows |> List.map (renderRailRow model p dispatch ""))

let private railRows (model: Model) (p: Theme.Palette) dispatch =
    let items = filteredRows model
    let emptyState () =
        [ TextBlock.create [
              TextBlock.text (if hasRailFilter model then "没有符合筛选条件的对话" elif model.ShowArchived then "暂无已归档对话" else "暂无可见对话")
              TextBlock.foreground p.Muted
              TextBlock.fontSize 12.
              TextBlock.margin (Thickness(6., 10., 6., 0.))
          ] |> iview ]
    if not model.Rail.GroupByWorkspace then
        if items.IsEmpty then emptyState ()
        else
            items |> List.map (renderRailRow model p dispatch "")
    else
        let layout = workspaceLayout model items
        let renderGroups (groups: ThreadRail.WorkspaceGroup list) =
            let keys = groups |> List.map (fun g -> g.Key) |> List.toArray
            groups |> List.mapi (fun i group ->
                let previous = if i = 0 then None else Some keys[i - 1]
                let following = if i + 1 = keys.Length then None else Some keys[i + 1]
                renderWorkspaceGroup model p dispatch group previous following)
            |> List.concat
        if layout.PinnedRows.IsEmpty && layout.PinnedWorkspaces.IsEmpty && layout.Workspaces.IsEmpty then
            emptyState ()
        else
            let pinnedSection =
                if layout.PinnedWorkspaces.IsEmpty && layout.PinnedRows.IsEmpty then
                    []
                else
                    [ TextBlock.create [
                          TextBlock.text "置顶"
                          TextBlock.foreground p.Muted
                          TextBlock.fontSize 11.
                          TextBlock.fontWeight FontWeight.SemiBold
                          TextBlock.margin (Thickness(6., 4., 6., 2.))
                      ]
                      |> iview ]
                    @ (renderGroups layout.PinnedWorkspaces)
                    @ (layout.PinnedRows |> List.map (renderRailRow model p dispatch ""))

            let recentSection =
                if layout.RecentRows.IsEmpty then
                    []
                else
                    [ TextBlock.create [
                          TextBlock.text "最近"
                          TextBlock.foreground p.Muted
                          TextBlock.fontSize 11.
                          TextBlock.fontWeight FontWeight.SemiBold
                          TextBlock.margin (Thickness(6., 10., 6., 2.))
                      ]
                      |> iview ]
                    @ (layout.RecentRows |> List.map (renderRailRow model p dispatch "recent:"))

            pinnedSection @ renderGroups layout.Workspaces @ recentSection

let private railOptions model (p: Theme.Palette) dispatch workspaces rangeLabel filterCount =
    let rail = model.Rail
    let separator () = Separator.create [] |> iview
    let action (label: string) enabled msg =
        MenuItem.create [
            MenuItem.header label
            MenuItem.isEnabled enabled
            MenuItem.onClick ((fun _ -> dispatch msg), SubPatchOptions.OnChangeOf msg)
        ] |> iview
    let check kind (label: string) selected msg =
        MenuItem.create [
            MenuItem.header label
            MenuItem.toggleType kind
            MenuItem.isChecked selected
            MenuItem.staysOpenOnClick (MenuItemToggleType.CheckBox = kind)
            MenuItem.onClick ((fun _ -> dispatch msg), SubPatchOptions.OnChangeOf msg)
        ] |> iview
    let toggle = check MenuItemToggleType.CheckBox
    let choice = check MenuItemToggleType.Radio
    let submenuWithIcon icon (label: string) (summary: string) items =
        MenuItem.create [
            Avalonia.FuncUI.Builder.AttrBuilder<MenuItem>.CreateProperty(Avalonia.Automation.AutomationProperties.NameProperty, label, ValueNone)
            match icon with
            | Some (geometry: Geometry) ->
                MenuItem.icon (
                    Path.create [
                        Path.data geometry
                        Path.stroke p.TextSecondary
                        Path.strokeThickness 1.45
                        Path.width 16.
                        Path.height 16.
                    ] |> iview)
            | None -> ()
            MenuItem.header (
                Grid.create [
                    Grid.columnDefinitions "Auto,*"
                    Grid.width 152.
                    Grid.children [
                        TextBlock.create [ TextBlock.text label; TextBlock.verticalAlignment VerticalAlignment.Center ]
                        TextBlock.create [
                            Grid.column 1
                            TextBlock.text summary
                            TextBlock.foreground p.Muted
                            TextBlock.fontSize 12.
                            TextBlock.margin (Thickness(12., 0., 0., 0.))
                            TextBlock.horizontalAlignment HorizontalAlignment.Right
                            TextBlock.verticalAlignment VerticalAlignment.Center
                            TextBlock.textTrimming TextTrimming.CharacterEllipsis
                        ]
                    ]
                ] |> iview)
            MenuItem.viewItems items
        ] |> iview
    let submenu label summary items = submenuWithIcon None label summary items
    let timeMenu label range message =
        submenu label (rangeLabel range) [
            for value, text in ThreadRail.timeRanges -> choice text (value = range) (message value)
        ]
    let workspaceLabel =
        workspaces |> List.tryPick (fun (key, label) -> if Some key = model.WorkspaceFilter then Some label else None)
    let allProperties = ThreadRail.properties |> List.map (fun (prop, _, _) -> prop) |> Set.ofList
    MenuFlyout.create [
        MenuFlyout.placement PlacementMode.BottomEdgeAlignedLeft
        MenuFlyout.viewItems [
            submenuWithIcon (Some Theme.sortGlyph) "排序" (ThreadRail.sortOrderLabel rail.SortOrder) [
                for order in [ ThreadRail.UpdatedDesc; ThreadRail.CreatedDesc; ThreadRail.TitleAsc ] ->
                    choice (ThreadRail.sortOrderLabel order) (rail.SortOrder = order) (SetSortOrder order)
            ]
            submenuWithIcon (Some Theme.filtersGlyph) "筛选" (if filterCount = 0 then "全部" else string filterCount) [
                submenu "模式" (model.ModeFilter |> Option.map ThreadRail.modeLabel |> Option.defaultValue "全部") [
                    choice "全部" model.ModeFilter.IsNone (SetModeFilter None)
                    for mode in ThreadRail.modes do choice mode.Label (model.ModeFilter = Some mode.Id) (SetModeFilter (Some mode.Id))
                ]
                submenu "状态" (ThreadRail.statusFilterLabel model.StatusFilter) [
                    for status in [ ThreadRail.AllStatus; ThreadRail.RunningOnly; ThreadRail.PendingApprovalOnly
                                    ThreadRail.QueuedOnly; ThreadRail.FailedOnly; ThreadRail.IdleOnly ] ->
                        choice (ThreadRail.statusFilterLabel status) (model.StatusFilter = status) (SetStatusFilter status)
                ]
                submenu "工作区" (defaultArg workspaceLabel "全部") [
                    choice "全部" model.WorkspaceFilter.IsNone (SetWorkspaceFilter None)
                    for key, label in workspaces do
                        if not rail.GroupByWorkspace || not (rail.HiddenWorkspaces.Contains key) then
                            choice label (model.WorkspaceFilter = Some key) (SetWorkspaceFilter (Some key))
                ]
                timeMenu "创建时间" model.CreatedFilter SetCreatedFilter
                timeMenu "更新时间" model.UpdatedFilter SetUpdatedFilter
                separator ()
                toggle "仅看已归档对话" model.ShowArchived ToggleArchivedView
                action "清除筛选" (filterCount > 0) ResetRailFilters
            ]
            submenuWithIcon (Some Theme.groupsGlyph) "分组" (if rail.GroupByWorkspace then "工作区" else "不分组") [
                choice "按工作区分组" rail.GroupByWorkspace (SetWorkspaceGrouping true)
                choice "不分组" (not rail.GroupByWorkspace) (SetWorkspaceGrouping false)
                if rail.GroupByWorkspace then
                    separator ()
                    for key, label in workspaces do toggle label (not (rail.HiddenWorkspaces.Contains key)) (ToggleWorkspaceVisibility key)
                    if not rail.HiddenWorkspaces.IsEmpty then action "显示所有工作区" true RestoreHiddenWorkspaces
                    separator ()
                    toggle "显示折叠工作区的最近对话" rail.ShowRecentSection ToggleRecentSection
                    action "全部展开" (not rail.CollapsedWorkspaces.IsEmpty) ExpandAllWorkspaces
                    action "全部折叠" (not workspaces.IsEmpty) CollapseAllWorkspaces
            ]
            submenuWithIcon (Some Theme.propertiesGlyph) "显示属性" (string rail.VisibleProperties.Count) [
                for prop, _, label in ThreadRail.properties do
                    toggle label (rail.VisibleProperties.Contains prop) (SetVisibleProperties (toggleSetKey prop rail.VisibleProperties))
                separator ()
                if rail.VisibleProperties.IsEmpty then action "全部显示" true (SetVisibleProperties allProperties)
                else action "全部隐藏" true (SetVisibleProperties Set.empty)
            ]
            separator ()
            toggle "紧凑视图" rail.CompactView ToggleCompactRail
            toggle "显示分支对话" rail.ShowForks ToggleForks
            separator ()
            action "添加工作区文件夹…" true (RunCommand "add-workspace")
            action "重置列表视图" true ResetRailView
        ]
    ]

let view (model: Model) dispatch =
    let p = Theme.palette model.ThemeMode
    let session = model.Client.Snapshot
    let selected =
        model.SelectedThreadId
        |> Option.bind session.TryThread
    let primary = ComposerBar.primary selected
    let queued = ComposerBar.queued selected
    let pendingApprovals =
        match selected with
        | Some t -> Conversation.pending t
        | None -> []
    let refreshAndCheckProviderModel qualifiedId =
        dispatch RefreshModelCatalog
        match qualifiedId with
        | None -> true
        | Some id ->
            let mutable ids: string[] = [||]
            let mutable listError = null
            model.Client.TryListModels(&ids, &listError) && (ids |> Array.contains id)

    let workModePicker =
        match selected with
        | Some thread when String.Equals(thread.Mode, "coding", StringComparison.OrdinalIgnoreCase) ->
            let current = ComposerBar.effectiveWorkMode thread
            let items =
                ComposerBar.workModeChoices
                |> List.map (fun choice ->
                    MenuItem.create [
                        MenuItem.header choice.Label
                        Control.tip choice.Description
                        MenuItem.isEnabled (choice.Id <> current.Id)
                        MenuItem.onClick (
                            (fun _ -> dispatch (SetWorkMode(thread.Id, choice.Id))),
                            SubPatchOptions.OnChangeOf (thread.Id, choice.Id))
                    ] |> iview)
            [ Button.create [
                Button.classes [ "subtle"; "composerCapsule" ]
                Control.tip (current.Description + " (Shift+Tab)")
                Button.content (
                    Icons.trailing Icons.chevronDown p.Text current.Label)
                Button.flyout (MenuFlyout.create [ MenuFlyout.viewItems items ])
              ] |> iview ]
        | _ -> []

    let approvalPolicyPicker =
        match selected with
        | Some thread when thread.Mode <> "external" ->
            let current = ComposerBar.effectiveApprovalPolicy thread
            let items =
                ComposerBar.approvalPolicyChoices
                |> List.map (fun choice ->
                    MenuItem.create [
                        MenuItem.header choice.Label
                        Control.tip choice.Description
                        MenuItem.isEnabled (choice.Id <> current.Id)
                        MenuItem.onClick (
                            (fun _ -> dispatch (SetApprovalPolicy(thread.Id, choice.Id))),
                            SubPatchOptions.OnChangeOf (thread.Id, choice.Id))
                    ] |> iview)
            [ Button.create [
                Button.classes [ "subtle"; "composerCapsule" ]
                Control.tip current.Description
                Button.content (
                    Icons.trailing Icons.chevronDown (if current.IsElevated then p.Danger else p.Text) current.Label)
                Button.flyout (MenuFlyout.create [ MenuFlyout.viewItems items ])
              ] |> iview ]
        | _ -> []

    let modelPicker =
        match selected with
        | Some thread when thread.Mode <> "external" ->
            let current, choices = ComposerBar.modelChoices thread.Model model.ModelCatalog
            let label = ComposerBar.modelChoiceLabel model.ModelDescriptors
            let defaultModel = model.ModelDescriptors |> List.tryFind (fun descriptor -> descriptor.IsDefault)
            let name, detail =
                match current.Id, defaultModel with
                | None, Some descriptor -> descriptor.DisplayName, "默认 · " + descriptor.Id
                | _ -> label current, defaultArg current.Id "默认"
            let menuItems =
                choices
                |> List.map (fun choice ->
                    MenuItem.create [
                        MenuItem.header (label choice)
                        Control.tip (choice.Id |> Option.defaultValue "默认模型")
                        MenuItem.isEnabled (choice.Available && choice.Id <> current.Id)
                        MenuItem.onClick (
                            (fun _ -> dispatch (SetModel(thread.Id, choice.Id))),
                            SubPatchOptions.OnChangeOf (thread.Id, choice.Id))
                    ] |> iview)
            [ Button.create [
                  Button.classes [ "subtle"; "composerCapsule" ]
                  Control.tip ("模型 · " + detail)
                  Button.content (
                      Icons.trailing Icons.chevronDown p.Text ("模型 · " + name)
                      |> View.withAttrs [ DockPanel.maxWidth 230. ])
                  Button.onClick (fun _ -> dispatch RefreshModelCatalog)
                  Button.flyout (
                      MenuFlyout.create [
                          MenuFlyout.viewItems (
                              menuItems
                              @ [ MenuItem.create [
                                      MenuItem.header "管理提供商"
                                      MenuItem.onClick (fun _ -> dispatch (OpenSettings SettingsPage.Providers))
                                  ] |> iview ]
                          )
                      ])
              ] |> iview ]
        | _ -> []

    let modelCapabilityControls =
        match selected with
        | Some thread when thread.Mode <> "external" ->
            let controls = ComposerBar.modelControlState thread model.ModelDescriptors
            let thinkingBtn =
                match controls.ThinkingLevels, controls.EffectiveThinking with
                | [], _ -> []
                | levels, current ->
                    let activeLabel = current |> Option.map ComposerBar.thinkingLevelLabel |> Option.defaultValue "默认"
                    let items =
                        [ MenuItem.create [
                              MenuItem.header "跟随模型默认"
                              MenuItem.isEnabled thread.ThinkingLevel.IsSome
                              MenuItem.onClick (
                                  (fun _ -> dispatch (ResetThinkingLevel thread.Id)),
                                  SubPatchOptions.OnChangeOf thread.Id)
                          ] |> iview
                          for level in levels do
                            MenuItem.create [
                                MenuItem.header (ComposerBar.thinkingLevelLabel level)
                                MenuItem.isEnabled (thread.ThinkingLevel <> Some level)
                                MenuItem.onClick (
                                    (fun _ -> dispatch (SetThinkingLevel(thread.Id, level))),
                                    SubPatchOptions.OnChangeOf (thread.Id, level))
                            ] |> iview ]
                    [ Button.create [
                        Button.classes [ "subtle"; "composerCapsule" ]
                        Control.tip "思考级别"
                        Button.content (
                            Icons.trailing Icons.chevronDown p.Text ("思考 · " + activeLabel))
                        Button.flyout (MenuFlyout.create [ MenuFlyout.viewItems items ])
                      ] |> iview ]
            let contextControl =
                match controls.ContextOptions with
                | [] -> []
                | [ single ] ->
                    [ Border.create [
                        Border.background p.SurfaceAlt
                        Border.cornerRadius 7.
                        Border.height 28.
                        Border.borderBrush p.Line
                        Border.borderThickness 1.
                        Border.padding (Thickness(9., 0.))
                        Control.tip "固定上下文长度"
                        Border.child (
                            TextBlock.create [
                                TextBlock.text single.Label
                                TextBlock.foreground p.TextSecondary
                                TextBlock.fontSize 12.
                                TextBlock.verticalAlignment VerticalAlignment.Center
                            ])
                      ] |> iview ]
                | options ->
                    let active = defaultArg controls.EffectiveContext options.Head
                    let items =
                        options
                        |> List.map (fun opt ->
                            let label =
                                match opt.Hint with
                                | null | "" -> opt.Label
                                | hint -> opt.Label + " · " + hint
                            MenuItem.create [
                                MenuItem.header label
                                MenuItem.isEnabled (opt.Tokens <> active.Tokens)
                                MenuItem.onClick (
                                    (fun _ -> dispatch (SetContextWindow(thread.Id, opt.Tokens))),
                                    SubPatchOptions.OnChangeOf (thread.Id, opt.Tokens))
                            ] |> iview)
                    [ Button.create [
                        Button.classes [ "subtle"; "composerCapsule" ]
                        Control.tip "上下文长度"
                        Button.content (
                            Icons.trailing Icons.chevronDown p.Text active.Label)
                        Button.flyout (MenuFlyout.create [ MenuFlyout.viewItems items ])
                      ] |> iview ]
            let fastToggle =
                if controls.FastSupported then
                    let tipText =
                        match controls.FastHint with
                        | Some hint -> "Fast 模式（" + hint + "）"
                        | None -> "Fast 模式"
                    [ Button.create [
                        Button.classes [ "subtle"; "composerCapsule" ]
                        Control.tip tipText
                        Button.content (
                            Icons.label Icons.bolt (if controls.EffectiveFast then p.RunningDot else p.Muted) "Fast")
                        Button.onClick (
                            (fun _ -> dispatch (ToggleFastMode thread.Id)),
                            SubPatchOptions.OnChangeOf thread.Id)
                      ] |> iview ]
                else []
            thinkingBtn @ contextControl @ fastToggle
        | _ -> []

    let conversation =
        match selected with
        | Some t when not t.Turns.IsEmpty ->
            StackPanel.create [
                StackPanel.horizontalAlignment HorizontalAlignment.Stretch
                StackPanel.maxWidth 800.
                StackPanel.margin (Thickness(24., 20., 24., 22.))
                StackPanel.spacing 12.
                StackPanel.children (Conversation.sections t |> List.map (renderTurnSection model p dispatch t))
            ] |> ConversationViewport.viewWithPalette p t.Id |> iview
        | _ ->
            ScrollViewer.create [
                ScrollViewer.verticalAlignment VerticalAlignment.Center
                ScrollViewer.horizontalScrollBarVisibility ScrollBarVisibility.Disabled
                ScrollViewer.content (emptyState model p dispatch selected)
            ] |> iview

    let pendingOverlay =
        match selected with
        | Some t when not pendingApprovals.IsEmpty ->
            [ Border.create [
                  Border.horizontalAlignment HorizontalAlignment.Stretch
                  Border.maxWidth 820.
                  Border.margin (Thickness(24., 6., 24., 2.))
                  Border.child (
                      ScrollViewer.create [
                          ScrollViewer.maxHeight 200.
                          ScrollViewer.horizontalScrollBarVisibility ScrollBarVisibility.Disabled
                          ScrollViewer.content (StackPanel.create [
                              StackPanel.spacing 8.
                              StackPanel.children (pendingApprovals |> List.map (itemDispatch p model.ExpandedItems t.Id dispatch))
                          ])
                      ]
                  )
              ]
              |> iview ]
        | _ -> []

    let composer =
        let contextStrip =
            if not (ComposerBar.canStop selected) && queued.IsEmpty then []
            else
                [ Border.create [
                      Border.background (if queued.IsEmpty then p.RunningSoft else p.QueuedSoft)
                      Border.padding (Thickness(12., 4.))
                      Border.cornerRadius 6.
                      Border.child (DockPanel.create [
                          DockPanel.children [
                              if not queued.IsEmpty then
                                  for label, action in [ "移除首条", DropQueue; "清空", ClearQueue ] do
                                      Button.create [
                                          DockPanel.dock Dock.Right
                                          Button.content label
                                          Button.fontSize 11.
                                          Button.padding (Thickness(6., 2.))
                                          Button.onClick (fun _ -> dispatch action)
                                      ] |> iview
                              TextBlock.create [
                                  TextBlock.text (if queued.IsEmpty then "执行中 · 可追加指令" else sprintf "排队 %d 条 · %s" queued.Length queued.Head)
                                  TextBlock.foreground (if queued.IsEmpty then p.RunningDot else p.Warning)
                                  TextBlock.textTrimming TextTrimming.CharacterEllipsis
                                  TextBlock.verticalAlignment VerticalAlignment.Center
                                  TextBlock.fontSize Theme.captionSize
                              ] |> iview
                          ]
                      ])
                  ] |> iview ]
        let input =
            let canQueue = ComposerBar.canQueue selected model.Composer
            let empty = String.IsNullOrWhiteSpace model.Composer
            TextBox.create [
                TextBox.classes [ "composerInput" ]
                TextBox.placeHolderText (ComposerBar.inputHint model.EnterToSend selected)
                TextBox.text model.Composer
                TextBox.foreground p.Text
                TextBox.fontSize 14.
                TextBox.minHeight 44.
                TextBox.maxHeight 160.
                TextBox.padding (Thickness 4.)
                TextBox.background Brushes.Transparent
                TextBox.borderThickness 0.
                TextBox.acceptsReturn true
                TextBox.textWrapping TextWrapping.Wrap
                TextBox.isEnabled (ComposerBar.sendEnabled primary)
                TextBox.onTextChanged (ComposerChanged >> dispatch)
                TextBox.onKeyDown ((fun args ->
                    if args.Key = Input.Key.Tab && args.KeyModifiers = Input.KeyModifiers.Shift then
                        args.Handled <- true
                        dispatch CycleWorkMode
                    else
                        match ComposerBar.keyAction model.EnterToSend canQueue
                            args.Key args.KeyModifiers with
                        | Some ComposerBar.Submit ->
                            args.Handled <- true
                            dispatch Send
                        | Some ComposerBar.QueueNext ->
                            args.Handled <- true
                            dispatch Queue
                        | None when args.Key = Input.Key.Up && args.KeyModifiers = Input.KeyModifiers.None
                                    && empty ->
                            args.Handled <- true
                            dispatch RestorePrompt
                        | None -> ()), SubPatchOptions.OnChangeOf (model.EnterToSend, canQueue, empty))
            ]
            |> iview
        let skillPicker =
            if (ComposerBar.skillQuery model.Composer).IsNone then []
            else
                [ StackPanel.create [
                      StackPanel.spacing 3.
                      StackPanel.children [
                          for skill in ComposerBar.skillSuggestions model.Composer model.Knowledge do
                              Button.create [
                                  Button.classes [ "subtle" ]
                                  Button.horizontalContentAlignment HorizontalAlignment.Left
                                  Button.content (
                                      TextBlock.create [
                                          TextBlock.text (skill.Id + " · " + skill.Description)
                                          TextBlock.textWrapping TextWrapping.Wrap
                                          TextBlock.maxHeight 42.
                                      ])
                                  Avalonia.FuncUI.Builder.AttrBuilder<Button>.CreateProperty(Avalonia.Automation.AutomationProperties.NameProperty, "选择 Skill · " + skill.Id, ValueNone)
                                  Button.onClick ((fun _ -> dispatch (ComposerChanged (ComposerBar.selectSkill skill.Id model.Composer)); focusComposerEnd ()), SubPatchOptions.OnChangeOf (skill.Id, model.Composer))
                              ] |> iview
                          if (ComposerBar.skillSuggestions model.Composer model.Knowledge).IsEmpty then
                              TextBlock.create [ TextBlock.text (model.KnowledgeError |> Option.defaultValue "没有匹配的 Skill，可在 Customizations 中添加或重载。")
                                                 TextBlock.foreground p.Muted; TextBlock.textWrapping TextWrapping.Wrap ] |> iview
                      ]
                  ] |> iview ]
        let composerFlyout =
            MenuFlyout.create [
                MenuFlyout.viewItems [
                    MenuItem.create [
                        MenuItem.header (
                            if model.EnterToSend then "排队下一条 (Ctrl+Enter)"
                            else "排队下一条 (Ctrl+Shift+Enter)")
                        MenuItem.isEnabled (ComposerBar.canQueue selected model.Composer)
                        MenuItem.onClick (fun _ -> dispatch Queue)
                    ]
                    MenuItem.create [
                        MenuItem.header "停止当前轮次"
                        MenuItem.isEnabled (ComposerBar.canStop selected)
                        MenuItem.onClick (fun _ -> dispatch StopTurn)
                    ]
                    MenuItem.create [
                        MenuItem.header "中断当前轮次"
                        MenuItem.isEnabled (ComposerBar.canStop selected)
                        MenuItem.onClick (fun _ ->
                            match model.SelectedThreadId with
                            | Some threadId -> dispatch (Cancel threadId)
                            | None -> ())
                    ]
                ]
            ]
        let footer =
            Grid.create [
                Grid.columnDefinitions "*,Auto"
                Grid.columnSpacing 10.
                Grid.children [
                    WrapPanel.create [
                        Grid.column 0
                        WrapPanel.verticalAlignment VerticalAlignment.Bottom
                        WrapPanel.itemSpacing 6.
                        WrapPanel.lineSpacing 6.
                        WrapPanel.children (workModePicker @ approvalPolicyPicker @ modelPicker @ modelCapabilityControls)
                    ]
                    StackPanel.create [
                        Grid.column 1
                        StackPanel.orientation Orientation.Horizontal
                        StackPanel.verticalAlignment VerticalAlignment.Bottom
                        StackPanel.spacing 6.
                        StackPanel.children [
                              if ComposerBar.canImplementPlan selected then
                                  match selected with
                                  | Some thread ->
                                      Button.create [
                                          Button.content "切到 Code 执行"
                                          Button.classes [ "subtle" ]
                                          Button.fontSize 12.
                                          Button.height 32.
                                          Button.padding (Thickness(9., 0.))
                                          Control.tip "切到 Code 并执行计划"
                                          Button.onClick (fun _ -> dispatch (ImplementPlan thread.Id))
                                      ]
                                      |> iview
                                  | None -> ()
                              if ComposerBar.canQueue selected model.Composer then
                                  Button.create [
                                      Button.content "排队"
                                      Button.classes [ "subtle" ]
                                      Button.fontSize 12.
                                      Button.height 32.
                                      Button.padding (Thickness(9., 0.))
                                      Control.tip (
                                          if model.EnterToSend then "当前轮次结束后执行 (Ctrl+Enter)"
                                          else "当前轮次结束后执行 (Ctrl+Shift+Enter)")
                                      Button.onClick (fun _ -> dispatch Queue)
                                  ]
                                  |> iview
                              if ComposerBar.canStop selected then
                                  Button.create [
                                      Button.content (Icons.label Icons.stop p.Danger "停止")
                                      Button.classes [ "danger" ]
                                      Button.fontSize 12.
                                      Button.height 32.
                                      Button.padding (Thickness(9., 0.))
                                      Control.tip "中断正在执行的轮次"
                                      Button.onClick (fun _ ->
                                          match model.SelectedThreadId with
                                          | Some threadId -> dispatch (Cancel threadId)
                                          | None -> ())
                                  ]
                                  |> iview
                              Button.create [
                                  Button.content (if primary = ComposerBar.Steer then "追加" else "发送")
                                  Button.classes [ "evergreen" ]
                                  Button.minWidth 72.
                                  Button.height 32.
                                  Button.cornerRadius 8.
                                  Button.fontWeight FontWeight.SemiBold
                                  Button.padding (Thickness(12., 0.))
                                  Button.isEnabled (ComposerBar.sendEnabled primary)
                                  Button.onClick (fun _ -> dispatch Send)
                              ]
                              |> iview
                              Button.create [
                                  Button.content (Icons.viewSized 15. Icons.more p.TextSecondary)
                                  Button.height 32.
                                  Button.padding (Thickness(6., 0.))
                                  Control.tip "更多输入操作"
                                  Button.flyout composerFlyout
                              ]
                              |> iview
                        ]
                    ]
                ]
            ]
            |> iview
        StackPanel.create [
            DockPanel.dock Dock.Bottom
            StackPanel.spacing 4.
            StackPanel.children (
                pendingOverlay
                @ [ Border.create [
                        Border.horizontalAlignment HorizontalAlignment.Stretch
                        Border.maxWidth 820.
                        Border.margin (Thickness(24., 4., 24., 14.))
                        Border.classes [ "composerFrame" ]
                        Border.background p.Card
                        Border.borderThickness (Thickness 1.)
                        Border.cornerRadius 14.
                        Border.padding (Thickness(14., 10., 14., 10.))
                        Border.child (
                            StackPanel.create [
                                StackPanel.spacing 8.
                                StackPanel.children (
                                    contextStrip @ skillPicker @ [ input; footer ])
                            ]
                        )
                    ]
                    |> iview ])
        ]

    let hasFilterOrArchive = hasRailFilter model || model.ShowArchived
    let workspaces = workspaceChoices model
    let workspaceLabel key = workspaces |> List.tryFind (fst >> (=) key) |> Option.map snd |> Option.defaultValue key
    let rangeLabel range = ThreadRail.timeRanges |> List.find (fst >> (=) range) |> snd
    let activeFilters =
        [ if model.RailFilter.Trim() <> "" then "搜索 · " + model.RailFilter.Trim(), RailFilterChanged ""
          if model.ShowArchived then "已归档", ToggleArchivedView
          match model.ModeFilter with
          | Some mode -> ThreadRail.modeLabel mode, SetModeFilter None
          | None -> ()
          match model.WorkspaceFilter with
          | Some key -> workspaceLabel key, SetWorkspaceFilter None
          | None -> ()
          if model.StatusFilter <> ThreadRail.AllStatus then ThreadRail.statusFilterLabel model.StatusFilter, SetStatusFilter ThreadRail.AllStatus
          if model.CreatedFilter <> ThreadRail.AnyTime then "创建 · " + rangeLabel model.CreatedFilter, SetCreatedFilter ThreadRail.AnyTime
          if model.UpdatedFilter <> ThreadRail.AnyTime then "更新 · " + rangeLabel model.UpdatedFilter, SetUpdatedFilter ThreadRail.AnyTime ]
    let railOptionsFlyout = railOptions model p dispatch workspaces rangeLabel activeFilters.Length

    let railModeFlyout =
        MenuFlyout.create [
            MenuFlyout.viewItems [
                for m in ThreadRail.modes do
                    let active = String.Equals(model.Mode, m.Id, StringComparison.OrdinalIgnoreCase)
                    MenuItem.create [
                        MenuItem.header m.Label
                        MenuItem.toggleType MenuItemToggleType.Radio
                        MenuItem.isChecked active
                        MenuItem.onClick (fun _ -> dispatch (ModeChanged m.Id))
                    ]
                    |> iview
            ]
        ]

    let activeFilterChips =
        [ for label, clear in activeFilters do
              Button.create [
                  Button.content (Icons.trailing Icons.close p.TextSecondary label)
                  Button.classes [ "subtle" ]
                  Button.maxWidth (model.Chrome.RailWidth - 24.)
                  Button.fontSize 10.5
                  Button.padding (Thickness(6., 2.))
                  Button.margin (Thickness(0., 0., 4., 4.))
                  Control.tip ("移除筛选 · " + label)
                  Button.onClick ((fun _ -> dispatch clear), SubPatchOptions.OnChangeOf clear)
              ]
              |> iview
          if hasFilterOrArchive then
              Button.create [
                  Button.content "清空筛选"
                  Button.classes [ "railIconBtn" ]
                  Button.fontSize 10.5
                  Button.foreground p.Muted
                  Button.padding (Thickness(5., 2.))
                  Button.margin (Thickness(0., 0., 0., 4.))
                  Button.onClick (fun _ -> dispatch ResetRailFilters)
              ]
              |> iview ]

    let rail =
        Border.create [
            Border.background p.Surface
            Border.child (
                DockPanel.create [
                    DockPanel.margin (Thickness(10., 0., 10., 10.))
                    DockPanel.children [
                        StackPanel.create [
                            DockPanel.dock Dock.Top
                            StackPanel.spacing 8.
                            StackPanel.children [
                                Border.create [
                                    Border.height Theme.headerHeight
                                    Border.margin (Thickness(-10., 0., -10., 0.))
                                    Border.padding (Thickness(10., 0.))
                                    Border.borderBrush p.Line
                                    Border.borderThickness (Thickness(0., 0., 0., 1.))
                                    Border.child (
                                        DockPanel.create [
                                            DockPanel.children [
                                                StackPanel.create [
                                                    DockPanel.dock Dock.Right
                                                    StackPanel.orientation Orientation.Horizontal
                                                    StackPanel.spacing 2.
                                                    StackPanel.children [
                                                        if model.CompactRailOpen then
                                                            Button.create [
                                                                Button.content (Icons.label Icons.back p.TextSecondary "返回对话")
                                                                Button.onClick (fun _ -> dispatch ToggleRail)
                                                            ] |> iview
                                                        Button.create [
                                                            Button.classes [ (if model.SearchOpen then "railRowSelected" else "railIconBtn") ]
                                                            Button.content (Icons.viewSized 15. Icons.search p.TextSecondary)
                                                            Button.fontSize 13.
                                                            Button.padding (Thickness(6., 3.))
                                                            Control.tip "搜索对话 (Ctrl+Shift+F)"
                                                            Button.onClick (fun _ -> dispatch ToggleSearch)
                                                        ]
                                                        Button.create [
                                                            Button.classes [ "railIconBtn" ]
                                                            Button.padding (Thickness(6., 3.))
                                                            Avalonia.FuncUI.Builder.AttrBuilder<Button>.CreateProperty(Avalonia.Automation.AutomationProperties.NameProperty, "对话视图选项", ValueNone)
                                                            Control.tip "视图与筛选选项"
                                                            Button.flyout railOptionsFlyout
                                                            Button.content (
                                                                StackPanel.create [
                                                                    StackPanel.orientation Orientation.Horizontal
                                                                    StackPanel.spacing 3.
                                                                    StackPanel.children [
                                                                        Icons.viewSized 15. Icons.more p.TextSecondary
                                                                        if hasFilterOrArchive then
                                                                            Border.create [
                                                                                Border.width 5.
                                                                                Border.height 5.
                                                                                Border.cornerRadius 2.5
                                                                                Border.background p.Accent
                                                                                Border.verticalAlignment VerticalAlignment.Top
                                                                            ]
                                                                    ]
                                                                ]
                                                            )
                                                        ]
                                                    ]
                                                ]
                                                StackPanel.create [
                                                    StackPanel.orientation Orientation.Horizontal
                                                    StackPanel.spacing 7.
                                                    StackPanel.children [
                                                        Border.create [
                                                            Border.width 8.
                                                            Border.height 8.
                                                            Border.cornerRadius 4.
                                                            Border.background p.Accent
                                                            Border.verticalAlignment VerticalAlignment.Center
                                                        ]
                                                        TextBlock.create [
                                                            TextBlock.text "对话"
                                                            TextBlock.foreground p.Text
                                                            TextBlock.fontFamily Theme.display
                                                            TextBlock.fontSize 18.
                                                            TextBlock.fontWeight FontWeight.SemiBold
                                                            TextBlock.verticalAlignment VerticalAlignment.Center
                                                        ]
                                                    ]
                                                ]
                                            ]
                                        ]
                                    )
                                ]
                                Grid.create [
                                    Grid.columnDefinitions "*,Auto"
                                    Grid.children [
                                        Button.create [
                                            Grid.column 0
                                            Button.classes [ "railNewBtn" ]
                                            Button.height 34.
                                            Button.content (Icons.label Icons.plus p.TextSecondary "新对话")
                                            Button.horizontalAlignment HorizontalAlignment.Stretch
                                            Button.horizontalContentAlignment HorizontalAlignment.Left
                                            Button.padding (Thickness(10., 0.))
                                            Button.fontSize 13.
                                            Button.fontWeight FontWeight.Medium
                                            Control.tip "新建对话 (Ctrl+N)"
                                            Button.onClick (fun _ -> dispatch NewThread)
                                        ]
                                        Button.create [
                                            Grid.column 1
                                            Button.classes [ "subtle" ]
                                            Button.height 34.
                                            Button.cornerRadius 8.
                                            Button.margin (Thickness(6., 0., 0., 0.))
                                            Button.padding (Thickness(9., 0.))
                                            Button.fontSize 13.
                                            Control.tip (Chrome.modeShell + " · 下一条新对话的默认模式")
                                            Button.content (Icons.trailing Icons.chevronDown p.Text (ThreadRail.modeLabel model.Mode))
                                            Button.flyout railModeFlyout
                                        ]
                                    ]
                                ]
                                if model.SearchOpen || not (String.IsNullOrEmpty model.RailFilter) then
                                    DockPanel.create [
                                        DockPanel.children [
                                            if not (String.IsNullOrEmpty model.RailFilter) then
                                                Button.create [
                                                    DockPanel.dock Dock.Right
                                                    Button.classes [ "railIconBtn" ]
                                                    Button.content (Icons.viewSized 12. Icons.close p.Muted)
                                                    Button.fontSize 12.
                                                    Button.padding (Thickness(6., 2.))
                                                    Button.onClick (fun _ -> dispatch (RailFilterChanged ""))
                                                ]
                                            TextBox.create [
                                                TextBox.classes [ "railSearch" ]
                                                focusOnLoad false
                                                TextBox.placeHolderText "搜索对话、工作区或内容…"
                                                TextBox.fontSize 12.
                                                TextBox.minHeight 28.
                                                TextBox.text model.RailFilter
                                                TextBox.onTextChanged (RailFilterChanged >> dispatch)
                                                TextBox.onKeyDown (fun args ->
                                                    if args.Key = Key.Escape then
                                                        args.Handled <- true
                                                        if model.SearchOpen then dispatch ToggleSearch
                                                        else dispatch (RailFilterChanged ""))
                                            ]
                                        ]
                                    ]
                                    |> iview
                                if not activeFilterChips.IsEmpty then
                                    WrapPanel.create [
                                        WrapPanel.orientation Orientation.Horizontal
                                        WrapPanel.children activeFilterChips
                                    ]
                                    |> iview
                            ]
                        ]
                        Border.create [
                            DockPanel.dock Dock.Bottom
                            Border.borderBrush p.Line
                            Border.borderThickness (Thickness(0., 1., 0., 0.))
                            Border.padding (Thickness(0., 8., 0., 0.))
                            Border.margin (Thickness(0., 6., 0., 0.))
                            Border.child (
                                DockPanel.create [
                                    DockPanel.children [
                                        for glyph, label, action in [
                                            Icons.keyboard, "命令面板 (Ctrl+K)", ToggleCommandMenu
                                            (if model.ThemeMode = Theme.Dark then Icons.sun else Icons.moon), "切换深浅主题", ToggleTheme
                                        ] do
                                            Button.create [
                                                DockPanel.dock Dock.Right
                                                Button.classes [ "railIconBtn" ]
                                                Button.content (Icons.viewSized 15. glyph p.TextSecondary)
                                                Button.padding 7.
                                                Control.tip label
                                                Avalonia.FuncUI.Builder.AttrBuilder<Button>.CreateProperty(Avalonia.Automation.AutomationProperties.NameProperty, label, ValueNone)
                                                Button.onClick (fun _ -> dispatch action)
                                            ] |> iview
                                        Button.create [
                                            Button.horizontalContentAlignment HorizontalAlignment.Left
                                            Button.content (Icons.label Icons.settings p.TextSecondary "设置")
                                            Control.tip "打开设置 (Ctrl+,)"
                                            Button.onClick (fun _ -> dispatch (OpenSettings SettingsPage.General))
                                        ] |> iview
                                    ]
                                ]
                            )
                        ]
                        ScrollViewer.create [
                            ScrollViewer.horizontalScrollBarVisibility Primitives.ScrollBarVisibility.Disabled
                            ScrollViewer.content (
                                StackPanel.create [
                                    StackPanel.spacing 2.
                                    StackPanel.margin (Thickness(0., 8., 0., 0.))
                                    StackPanel.children (railRows model p dispatch)
                                ]
                            )
                        ]
                    ]
                ]
            )
        ]

    let changeCount =
        selected |> Option.map (fun thread -> (Inspector.files session thread.Id).Length) |> Option.defaultValue 0

    let inspector =
        let active = model.Chrome.WorkspaceOpen && not model.SettingsOpen
        let tab = model.Chrome.WorkspaceTab
        let tool =
            match tab with
            | Chrome.Files | Chrome.Terminal | Chrome.Browser when active && not model.CommandMenuOpen -> Some tab
            | _ -> None
        let context : WorkspaceToolsPane.Context =
            { Workspaces =
                session.Threads
                |> Seq.map (fun t -> t.Id, t.Workspace)
                |> Map.ofSeq
                |> Map.add "" model.Workspace
              CurrentId = selected |> Option.map (fun t -> t.Id) |> Option.defaultValue ""
              Tool = tool }
        WorkspacePanel.view p tab context active changeCount (SelectWorkspaceTab >> dispatch) (fun () -> dispatch ToggleWorkspace) (fun () ->
            match selected with
            | Some thread -> inspectorChildren model p dispatch thread
            | None -> [ TextBlock.create [ TextBlock.text "选择或创建对话以查看详情。"; TextBlock.foreground p.Muted ] |> iview ])

    let headerInfo = Chrome.header selected

    let hiddenHotkeys =
        [ Button.create [
              Button.width 0.
              Button.height 0.
              Button.opacity 0.
              Button.isHitTestVisible false
              Button.focusable false
              Button.hotKey CommandMenu.settingsGesture
              Button.onClick (fun _ -> dispatch (OpenSettings SettingsPage.General))
          ]
          |> iview
          Button.create [
              Button.width 0.
              Button.height 0.
              Button.opacity 0.
              Button.isHitTestVisible false
              Button.focusable false
              Button.hotKey CommandMenu.commandGesture
              Button.onClick (fun _ -> dispatch ToggleCommandMenu)
          ]
          |> iview
          Button.create [
              Button.width 0.
              Button.height 0.
              Button.opacity 0.
              Button.isHitTestVisible false
              Button.focusable false
              Button.hotKey CommandMenu.paletteGesture
              Button.onClick (fun _ -> dispatch ToggleCommandMenu)
          ]
          |> iview
          Button.create [
              Button.width 0.
              Button.height 0.
              Button.opacity 0.
              Button.isHitTestVisible false
              Button.focusable false
              Button.hotKey CommandMenu.newThreadGesture
              Button.onClick (fun _ -> dispatch NewThread)
          ]
          |> iview
          Button.create [
              Button.width 0.
              Button.height 0.
              Button.opacity 0.
              Button.isHitTestVisible false
              Button.focusable false
              Button.hotKey CommandMenu.bottomGesture
              Button.onClick (fun _ -> dispatch ToggleBottom)
          ]
          |> iview ]

    let headerMenuFlyout =
        MenuFlyout.create [
            MenuFlyout.viewItems (
                match selected with
                | None -> []
                | Some thread ->
                    let busy = thread.ActiveTurn.IsSome
                    [ MenuItem.create [
                          MenuItem.header "重命名"
                          MenuItem.onClick (fun _ -> dispatch EditTitle)
                      ]
                      |> iview
                      MenuItem.create [
                          MenuItem.header (ThreadRail.pinLabel thread.Pinned)
                          MenuItem.onClick (fun _ -> dispatch (SetPinned(thread.Id, not thread.Pinned)))
                      ]
                      |> iview
                      MenuItem.create [
                          MenuItem.header (ThreadRail.archiveLabel thread.Archived)
                          MenuItem.onClick (fun _ -> dispatch (SetArchived(thread.Id, not thread.Archived)))
                      ]
                      |> iview
                      Separator.create [] |> iview
                      match Inspector.lastCompleted thread with
                      | Some lastCompleted ->
                          MenuItem.create [
                              MenuItem.header "从最近完成的一轮 Fork"
                              MenuItem.isEnabled (not busy)
                              MenuItem.onClick (fun _ -> dispatch (Fork(thread.Id, lastCompleted.Id)))
                          ]
                          |> iview
                      | None -> ()
                      MenuItem.create [
                          MenuItem.header "回退最近一轮"
                          MenuItem.isEnabled (not busy && not thread.Turns.IsEmpty)
                          MenuItem.onClick (fun _ -> dispatch (Rollback thread.Id))
                      ]
                      |> iview
                      MenuItem.create [
                          MenuItem.header "回退最近两轮"
                          MenuItem.isEnabled (not busy && thread.Turns.Length >= 2)
                          MenuItem.onClick (fun _ -> dispatch (RollbackTwo thread.Id))
                      ]
                      |> iview
                      MenuItem.create [
                          MenuItem.header "压缩上下文"
                          MenuItem.isEnabled (not busy && not thread.Turns.IsEmpty)
                          MenuItem.onClick (fun _ -> dispatch (Compact thread.Id))
                      ]
                      |> iview
                      MenuItem.create [
                          MenuItem.header "撤销授权"
                          MenuItem.isEnabled (not (List.isEmpty (ThreadGrants.live thread)))
                          MenuItem.onClick (fun _ -> dispatch ForgetGrant)
                      ]
                      |> iview
                      MenuItem.create [
                          MenuItem.header "选择工作区文件夹…"
                          MenuItem.isEnabled (not busy)
                          MenuItem.onClick (fun _ -> pickWorkspaceFolder (fun path -> dispatch (ApplyWorkspaceFolder path)))
                      ]
                      |> iview
                      Separator.create [] |> iview
                      MenuItem.create [
                          MenuItem.header "Delete thread"
                          MenuItem.foreground p.Danger
                          MenuItem.isEnabled (not busy)
                          MenuItem.onClick (fun _ -> dispatch (Delete thread.Id))
                      ]
                      |> iview ]
            )
        ]

    let actionsKey =
        match selected with
        | Some thread -> "thread-actions:" + thread.Id
        | None -> "no-thread-actions"

    let headerActions =
        StackPanel.create [
            DockPanel.dock Dock.Right
            StackPanel.orientation Orientation.Horizontal
            StackPanel.spacing 4.
            StackPanel.verticalAlignment VerticalAlignment.Center
            StackPanel.children (
                hiddenHotkeys
                @ [ Button.create [
                        Button.content "⋯"
                        Button.contentTemplate (Icons.template Icons.more)
                        Avalonia.FuncUI.Builder.AttrBuilder<Button>.CreateProperty(Avalonia.Automation.AutomationProperties.NameProperty, "对话操作", ValueNone)
                        Button.classes [ "headerIcon" ]
                        Button.isEnabled selected.IsSome
                        Control.tip (if selected.IsSome then "对话操作" else "请选择对话")
                        Button.flyout headerMenuFlyout
                    ]
                    |> View.withKey actionsKey
                    |> iview
                    Button.create [
                        Button.content ">_"
                        Button.contentTemplate (Icons.template Icons.terminal)
                        Avalonia.FuncUI.Builder.AttrBuilder<Button>.CreateProperty(Avalonia.Automation.AutomationProperties.NameProperty, "控制台", ValueNone)
                        Button.classes [ "headerIcon" ]
                        Button.background (if model.Chrome.BottomOpen then (p.Selected :> IBrush) else (Brushes.Transparent :> IBrush))
                        Control.tip "控制台 (Ctrl+J)"
                        Button.onClick (fun _ -> dispatch ToggleBottom)
                    ]
                    |> iview
                    Button.create [
                        Button.content (StackPanel.create [
                            StackPanel.orientation Orientation.Horizontal
                            StackPanel.spacing 5.
                            StackPanel.children [
                                WorkspacePanel.toggleIcon p
                                if changeCount > 0 then
                                    TextBlock.create [
                                        TextBlock.text (string changeCount)
                                        TextBlock.foreground p.Accent
                                        TextBlock.fontSize 11.
                                        TextBlock.verticalAlignment VerticalAlignment.Center
                                    ]
                            ]
                        ])
                        Avalonia.FuncUI.Builder.AttrBuilder<Button>.CreateProperty(
                            Avalonia.Automation.AutomationProperties.NameProperty, "工作面板", ValueNone)
                        Button.classes [ "headerIcon" ]
                        Button.background (if model.Chrome.WorkspaceOpen then (p.Selected :> IBrush) else (Brushes.Transparent :> IBrush))
                        Control.tip "工作面板 (Ctrl+Alt+B)"
                        Button.hotKey Chrome.workspaceGesture
                        Button.onClick (fun _ -> dispatch ToggleWorkspace)
                    ]
                    |> iview
 ])
        ]
        |> iview

    let railToggleBtn =
        Button.create [
            DockPanel.dock Dock.Left
            Button.content (Icons.viewSized 15. Icons.rail p.TextSecondary)
            Button.classes [ "headerIcon" ]
            Button.margin (Thickness(0., 0., 10., 0.))
            Button.background (if fst (Chrome.visibleWidths model.WindowWidth model.Chrome) > 0. then (p.Selected :> IBrush) else (Brushes.Transparent :> IBrush))
            Control.tip "对话侧栏 (Ctrl+B)"
            Button.hotKey Chrome.railGesture
            Button.verticalAlignment VerticalAlignment.Center
            Button.onClick (fun _ -> dispatch ToggleRail)
        ]
        |> iview

    let titleContent =
        if headerInfo.Empty then
            TextBlock.create [
                TextBlock.text "尚未选择对话"
                TextBlock.foreground p.Muted
                TextBlock.fontSize 15.
                TextBlock.fontWeight FontWeight.Medium
                TextBlock.verticalAlignment VerticalAlignment.Center
            ]
            |> iview
        else
            let titleEditor =
                if model.EditingTitle then
                    TextBox.create [
                        TextBox.text model.TitleDraft
                        TextBox.fontSize 15.
                        focusOnLoad true
                        TextBox.minWidth 0.
                        TextBox.padding (Thickness(6., 3.))
                        TextBox.onTextChanged (TitleDraftChanged >> dispatch)
                        TextBox.onKeyDown (fun args ->
                            if args.Key = Key.Enter && args.KeyModifiers = KeyModifiers.None then
                                args.Handled <- true
                                dispatch SetTitle
                            elif args.Key = Key.Escape then
                                args.Handled <- true
                                dispatch CancelRename)
                    ]
                    |> iview
                else
                    Button.create [
                        Button.horizontalAlignment HorizontalAlignment.Left
                        Button.background Brushes.Transparent
                        Button.borderThickness 0.
                        Button.padding (Thickness(4., 2.))
                        Control.tip (headerInfo.Title + " · 点击重命名")
                        Button.content (
                            TextBlock.create [
                                TextBlock.text headerInfo.Title
                                TextBlock.foreground p.Text
                                TextBlock.fontSize 15.5
                                TextBlock.fontWeight FontWeight.SemiBold
                                TextBlock.maxLines 1
                                TextBlock.textWrapping TextWrapping.NoWrap
                                TextBlock.textTrimming TextTrimming.CharacterEllipsis
                            ])
                        Button.onClick (fun _ -> dispatch EditTitle)
                    ]
                    |> iview
            let wsLeaf = ThreadRail.workspaceName headerInfo.Workspace headerInfo.Mode
            Grid.create [
                Grid.columnDefinitions "*,Auto,Auto"
                Grid.columnSpacing 6.
                Grid.verticalAlignment VerticalAlignment.Center
                Grid.children [
                    titleEditor
                    Border.create [
                        Grid.column 1
                        Border.background p.SurfaceAlt
                        Border.borderBrush p.Line
                        Border.borderThickness (Thickness 1.)
                        Border.cornerRadius 6.
                        Border.padding (Thickness(7., 2.))
                        Border.verticalAlignment VerticalAlignment.Center
                        Border.child (
                            TextBlock.create [
                                TextBlock.text (Chrome.modeShell + " · " + ThreadRail.modeLabel headerInfo.Mode)
                                TextBlock.foreground p.Muted
                                TextBlock.fontSize 11.
                            ]
                        )
                    ]
                    Button.create [
                        Grid.column 2
                        Button.maxWidth 126.
                        Button.content (Icons.label Theme.folderGlyph p.TextSecondary wsLeaf)
                        Button.classes [ "subtle" ]
                        Button.fontSize 11.
                        Button.padding (Thickness(7., 2.))
                        Button.verticalAlignment VerticalAlignment.Center
                        Control.tip (if String.IsNullOrWhiteSpace headerInfo.Workspace then "选择工作区文件夹" else headerInfo.Workspace)
                        Button.onClick (fun _ -> pickWorkspaceFolder (fun path -> dispatch (ApplyWorkspaceFolder path)))
                    ]
                ]
            ]
            |> iview

    let header =
        Border.create [
            DockPanel.dock Dock.Top
            Border.background p.Surface
            Border.borderBrush p.Line
            Border.borderThickness (Thickness(0., 0., 0., 1.))
            Border.height Theme.headerHeight
            Border.padding (Thickness(12., 5.))
            Border.child (
                DockPanel.create [
                    DockPanel.children [
                        railToggleBtn
                        headerActions
                        titleContent
                    ]
                ]
            )
        ]

    let consoleEntries =
        match selected with
        | Some t -> Inspector.consoleEntries t
        | None -> []

    let bottomSlot =
        Border.create [
            DockPanel.dock Dock.Bottom
            Border.height (if model.Chrome.BottomOpen then model.ConsoleHeight else 0.)
            Border.clipToBounds true
            Border.background p.Surface
            Border.borderBrush p.Line
            Border.borderThickness (Thickness(0., 1., 0., 0.))
            Border.child (
                DockPanel.create [
                    DockPanel.isVisible model.Chrome.BottomOpen
                    DockPanel.children [
                        Thumb.create [
                            DockPanel.dock Dock.Top
                            Thumb.height 5.
                            Thumb.classes [ "consoleSplitter" ]
                            Thumb.background p.Line
                            Control.tip "拖动调整控制台高度"
                            Thumb.onDragDelta (fun e ->
                                match e.Source with
                                | :? Control as handle ->
                                    match handle.FindAncestorOfType<Border>(true), TopLevel.GetTopLevel handle with
                                    | NonNull frame, NonNull window ->
                                        dispatch (ResizeConsole (Chrome.consoleHeight window.Bounds.Height (frame.Bounds.Height - e.Vector.Y)))
                                    | _ -> ()
                                | _ -> ())
                        ]
                        Border.create [
                            DockPanel.dock Dock.Top
                            Border.background p.SurfaceAlt
                            Border.borderBrush p.Line
                            Border.borderThickness (Thickness(0., 0., 0., 1.))
                            Border.padding (Thickness(12., 5.))
                            Border.child (
                                DockPanel.create [
                                    DockPanel.children [
                                        Button.create [
                                            DockPanel.dock Dock.Right
                                            Button.content (Icons.viewSized 12. Icons.close p.Muted)
                                            Button.fontSize 13.
                                            Button.padding (Thickness(6., 1.))
                                            Control.tip "收起控制台 (Ctrl+J)"
                                            Button.onClick (fun _ -> dispatch ToggleBottom)
                                        ]
                                        StackPanel.create [
                                            StackPanel.orientation Orientation.Horizontal
                                            StackPanel.spacing 8.
                                            StackPanel.children [
                                                TextBlock.create [
                                                    TextBlock.text "控制台"
                                                    TextBlock.foreground p.Text
                                                    TextBlock.fontSize 12.
                                                    TextBlock.fontWeight FontWeight.SemiBold
                                                    TextBlock.verticalAlignment VerticalAlignment.Center
                                                ]
                                                TextBlock.create [
                                                    TextBlock.text (sprintf "%d 条记录" consoleEntries.Length)
                                                    TextBlock.foreground p.Muted
                                                    TextBlock.fontSize 11.
                                                    TextBlock.verticalAlignment VerticalAlignment.Center
                                                ]
                                            ]
                                        ]
                                    ]
                                ]
                            )
                        ]
                        ScrollViewer.create [
                            ScrollViewer.padding (Thickness(12., 8.))
                            ScrollViewer.content (
                                if consoleEntries.IsEmpty then
                                    TextBlock.create [
                                        TextBlock.text "此对话的命令和工具输出会显示在这里。"
                                        TextBlock.foreground p.Muted
                                        TextBlock.fontSize 12.
                                    ]
                                    |> iview
                                else
                                    StackPanel.create [
                                        StackPanel.spacing 8.
                                        StackPanel.children (
                                            consoleEntries
                                            |> List.map (fun entry ->
                                                Border.create [
                                                    Border.background p.CodeBg
                                                    Border.borderBrush p.Line
                                                    Border.borderThickness (Thickness 1.)
                                                    Border.cornerRadius 7.
                                                    Border.padding (Thickness(10., 6.))
                                                    Border.child (
                                                        StackPanel.create [
                                                            StackPanel.spacing 4.
                                                            StackPanel.children [
                                                                DockPanel.create [
                                                                    DockPanel.children [
                                                                        StackPanel.create [
                                                                            DockPanel.dock Dock.Right
                                                                            StackPanel.orientation Orientation.Horizontal
                                                                            StackPanel.spacing 6.
                                                                            StackPanel.children [
                                                                                let background, foreground =
                                                                                    match entry.Status with
                                                                                    | "Failed" | "Declined" -> p.DangerSoft, p.Danger
                                                                                    | "Running" | "InProgress" -> p.RunningSoft, p.RunningDot
                                                                                    | "Pending" | "Queued" -> p.QueuedSoft, p.Warning
                                                                                    | _ -> p.SurfaceAlt, p.TextSecondary
                                                                                Border.create [
                                                                                    Border.background background
                                                                                    Border.cornerRadius 5.
                                                                                    Border.padding (Thickness(6., 2.))
                                                                                    Border.child (TextBlock.create [
                                                                                        TextBlock.text (ItemView.statusText entry.Status)
                                                                                        TextBlock.foreground foreground
                                                                                        TextBlock.fontSize 11.
                                                                                    ])
                                                                                ]
                                                                                Button.create [
                                                                                    Button.content "复制"
                                                                                    Button.fontSize 10.5
                                                                                    Button.padding (Thickness(6., 1.))
                                                                                    Button.onClick (fun _ -> dispatch (CopyText (if String.IsNullOrWhiteSpace entry.Output then entry.Title else entry.Output)))
                                                                                ]
                                                                            ]
                                                                        ]
                                                                        TextBlock.create [
                                                                            TextBlock.text ((if entry.Kind = "Command" then "命令" else "工具") + " · " + entry.Title)
                                                                            TextBlock.foreground p.Text
                                                                            TextBlock.fontFamily Theme.mono
                                                                            TextBlock.fontSize 11.5
                                                                            TextBlock.fontWeight FontWeight.SemiBold
                                                                        ]
                                                                    ]
                                                                ]
                                                                if not (String.IsNullOrWhiteSpace entry.Output) then
                                                                    SelectableTextBlock.create [
                                                                        SelectableTextBlock.text entry.Output
                                                                        SelectableTextBlock.foreground p.TextSecondary
                                                                        SelectableTextBlock.fontFamily Theme.mono
                                                                        SelectableTextBlock.fontSize 11.5
                                                                        SelectableTextBlock.textWrapping TextWrapping.Wrap
                                                                    ]
                                                                    |> iview
                                                            ]
                                                        ]
                                                    )
                                                ]
                                                |> iview)
                                        )
                                    ]
                                    |> iview
                            )
                        ]
                    ]
                ]
            )
        ]

    let statusToast () =
        let status, failed =
            match model.StatusNotice with
            | StatusNotice.Failure error -> error, true
            | _ -> model.Status, false
        let statusText =
            match status with
            | "Thread created." -> "对话已创建"
            | "Turn started." -> "已开始执行"
            | "Steered." -> "已追加到当前轮次"
            | "Queued next turn." -> "已加入队列"
            | "Workspace updated." -> "工作区已更新"
            | "Thread forked." -> "已创建分支对话"
            | "Turn interrupted." -> "当前轮次已中断"
            | "Write a prompt first." -> "请先输入任务"
            | "Create a thread first." -> "请先创建对话"
            | "Work mode updated." -> "工作模式已更新"
            | "Approval policy updated." -> "审批策略已更新"
            | "Model options updated." -> "模型选项已更新"
            | "Next Turn model updated." -> "模型已更新"
            | "Thread deleted." -> "对话已删除"
            | other -> other
        let foreground = if failed then p.Danger else p.TextSecondary
        Border.create [
            Border.horizontalAlignment HorizontalAlignment.Center
            Border.verticalAlignment VerticalAlignment.Bottom
            Border.maxWidth 560.
            Border.margin (Thickness(12., 0., 12., 4.))
            Border.padding (Thickness(12., 3., 4., 3.))
            Border.cornerRadius 15.
            Border.background (if failed then p.DangerSoft else p.SurfaceElevated)
            Border.borderBrush (if failed then p.Danger else p.Line)
            Border.borderThickness 1.
            Border.boxShadow p.Elevation
            Border.child (DockPanel.create [
                DockPanel.children [
                    Button.create [
                        DockPanel.dock Dock.Right
                        Button.content (Icons.viewSized 12. Icons.close foreground)
                        Button.padding 4.
                        Avalonia.FuncUI.Builder.AttrBuilder<Button>.CreateProperty(Avalonia.Automation.AutomationProperties.NameProperty, "关闭提示", ValueNone)
                        Control.tip "关闭提示"
                        Button.onClick (fun _ -> dispatch DismissStatus)
                    ]
                    TextBlock.create [
                        TextBlock.text statusText
                        TextBlock.foreground foreground
                        TextBlock.fontSize 12.
                        TextBlock.margin (Thickness(0., 0., 6., 0.))
                        TextBlock.verticalAlignment VerticalAlignment.Center
                        TextBlock.maxLines 2
                        TextBlock.textWrapping TextWrapping.Wrap
                        TextBlock.textTrimming TextTrimming.CharacterEllipsis
                        Control.tip statusText
                    ]
                ]
            ])
        ]

    let center =
        DockPanel.create [
            DockPanel.children [
                header
                composer
                Grid.create [
                    Grid.children [
                        conversation
                        if model.StatusNotice <> StatusNotice.Hidden then statusToast () |> iview
                    ]
                ]
            ]
        ]

    let chromeGrid =
        // Retain all three columns' controls so collapsing a pane doesn't recreate a PTY or WebView.
        let railWidth, panelWidth = Chrome.visibleWidths model.WindowWidth model.Chrome
        let singleRail = model.CompactRailOpen && Chrome.compactRail model.WindowWidth
        let singleWorkspace = model.Chrome.WorkspaceOpen && Chrome.compactWorkspace model.WindowWidth
        let railVisible = singleRail || railWidth > 0.
        let defs =
            if singleRail then "*,0,0,0,0"
            elif singleWorkspace then "0,0,0,0,*"
            else sprintf "%d,%d,*,%d,%d" (int railWidth) (if railVisible then 3 else 0) (if panelWidth > 0. then 3 else 0) (int panelWidth)
        Grid.create [
            Grid.columnDefinitions defs
            Grid.onSizeChanged (fun e -> if e.NewSize.Width > 0. then dispatch (WindowWidthChanged e.NewSize.Width))
            Grid.children [
                Border.create [ Grid.column 0; Border.isVisible railVisible; Border.child rail ]
                paneSplitter p 1 0 Chrome.minRailWidth (SetRailWidth >> dispatch)
                |> View.withAttrs [ Border.isVisible (railVisible && not singleRail) ]
                Border.create [ Grid.column 2; Border.isVisible (not singleRail && not singleWorkspace); Border.child center ]
                paneSplitter p 3 4 Chrome.minWorkspaceWidth (SetWorkspaceWidth >> dispatch)
                |> View.withAttrs [ Border.isVisible (model.Chrome.WorkspaceOpen && not singleWorkspace) ]
                Border.create [ Grid.column 4; Border.isVisible model.Chrome.WorkspaceOpen; Border.child inspector ]
            ]
        ]

    let settingsState : SettingsPage.State =
        { Section = model.SettingsSection
          Theme = model.ThemeMode
          DefaultMode = model.Mode
          EnterToSend = model.EnterToSend
          Rail = model.Rail
          ShowArchived = model.ShowArchived
          ModelIds = model.ModelCatalog
          Descriptors = model.ModelDescriptors
          Routes = model.ModelRoutes
          ModelError = model.ModelSettingsError
          Customizations = model.Customizations
          Plugins = model.Plugins
          PluginsError = model.PluginsError
          Knowledge = model.Knowledge
          KnowledgeError = model.KnowledgeError
          CustomizationsError = model.CustomizationsError
          CustomizationReview = model.CustomizationReview
          Status = model.Status }
    let onSettingsAction (action: SettingsPage.Action) =
        match action with
        | SettingsPage.SelectSection section -> dispatch (OpenSettings section)
        | SettingsPage.Close -> dispatch CloseSettings
        | SettingsPage.SetTheme theme -> dispatch (SetTheme theme)
        | SettingsPage.SetDefaultMode mode -> dispatch (ModeChanged mode)
        | SettingsPage.SetEnterToSend value -> dispatch (SetEnterToSend value)
        | SettingsPage.SetWorkspaceGrouping value -> dispatch (SetWorkspaceGrouping value)
        | SettingsPage.SetSortOrder order -> dispatch (SetSortOrder order)
        | SettingsPage.ToggleCompactRail -> dispatch ToggleCompactRail
        | SettingsPage.ToggleRecentSection -> dispatch ToggleRecentSection
        | SettingsPage.ToggleForks -> dispatch ToggleForks
        | SettingsPage.SetVisibleProperties properties -> dispatch (SetVisibleProperties properties)
        | SettingsPage.ToggleArchivedView -> dispatch ToggleArchivedView
        | SettingsPage.ResetRailView -> dispatch ResetRailView
        | SettingsPage.RefreshModels -> dispatch RefreshModelCatalog
        | SettingsPage.SetModelRoute(role, id) -> dispatch (SetModelRoute(role, id))
        | SettingsPage.RefreshCustomizations
        | SettingsPage.PickPluginFolder _
        | SettingsPage.EnablePlugin _
        | SettingsPage.UseSkill _
        | SettingsPage.ReviewMcp _
        | SettingsPage.TrustMcp _
        | SettingsPage.EnableMcp _
        | SettingsPage.OverrideMcp _
        | SettingsPage.EditMcpCredential _
        | SettingsPage.ForgetMcpCredential _
        | SettingsPage.ReviewHook _
        | SettingsPage.TrustHook _
        | SettingsPage.OverrideHook _
        | SettingsPage.OpenCustomizationsDirectory _ -> dispatch (CustomizationAction action)

    let shell =
        DockPanel.create [
            DockPanel.background p.Background
            DockPanel.onSizeChanged (fun e ->
                if e.NewSize.Height > 0. && e.PreviousSize.Height <> e.NewSize.Height then dispatch (ConsoleSpaceChanged e.NewSize.Height))
            DockPanel.fontFamily Theme.ui
            DockPanel.focusable true
            DockPanel.onKeyDown ((fun args ->
                if model.SettingsOpen then
                    if CommandMenu.isEscape args.Key || CommandMenu.isSettings args.Key args.KeyModifiers then
                        args.Handled <- true
                        dispatch CloseSettings
                elif CommandMenu.isSettings args.Key args.KeyModifiers then
                    args.Handled <- true
                    dispatch (OpenSettings SettingsPage.General)
                elif model.CommandMenuOpen && CommandMenu.isEscape args.Key then
                    args.Handled <- true
                    dispatch CloseCommandMenu
                elif CommandMenu.isCommandMenu args.Key args.KeyModifiers then
                    args.Handled <- true
                    dispatch ToggleCommandMenu
                elif CommandMenu.isNewThread args.Key args.KeyModifiers then
                    args.Handled <- true
                    dispatch NewThread
                elif CommandMenu.isSearchThreads args.Key args.KeyModifiers then
                    args.Handled <- true
                    dispatch ToggleSearch
                elif CommandMenu.isPrevThread args.Key args.KeyModifiers then
                    args.Handled <- true
                    dispatch PrevThread
                elif CommandMenu.isNextThread args.Key args.KeyModifiers then
                    args.Handled <- true
                    dispatch NextThread
                elif CommandMenu.isToggleBottom args.Key args.KeyModifiers then
                    args.Handled <- true
                    dispatch ToggleBottom
                elif CommandMenu.isTogglePin args.Key args.KeyModifiers then
                    args.Handled <- true
                    match model.SelectedThreadId with
                    | Some threadId -> dispatch (TogglePin threadId)
                    | None -> ()
                elif CommandMenu.isRename args.Key args.KeyModifiers then
                    args.Handled <- true
                    dispatch (RunCommand "rename-thread")
                else
                    match CommandMenu.jumpIndex args.Key args.KeyModifiers with
                    | Some index ->
                        args.Handled <- true
                        dispatch (JumpThread index)
                    | None -> ()), SubPatchOptions.OnChangeOf (model.SettingsOpen, model.CommandMenuOpen, model.SelectedThreadId))
            DockPanel.children [
                Grid.create [
                    Grid.children [
                        DockPanel.create [
                            DockPanel.isVisible (not model.SettingsOpen)
                            DockPanel.children [ bottomSlot |> iview; chromeGrid |> iview ]
                        ]
                        if model.SettingsOpen then
                            SettingsPage.view settingsState p onSettingsAction refreshAndCheckProviderModel
                    ]
                ]
            ]
        ]

    Grid.create [
        Grid.children [
            shell |> iview
            if model.CopiedNotice.IsSome then
                Border.create [
                    Border.horizontalAlignment HorizontalAlignment.Center
                    Border.verticalAlignment VerticalAlignment.Top
                    Border.margin (Thickness(0., 56., 0., 0.))
                    Border.cornerRadius Theme.controlRadius
                    Border.background p.RunningSoft
                    Border.borderBrush p.RunningDot
                    Border.borderThickness 1.
                    Border.padding (Thickness(12., 6.))
                    Border.isHitTestVisible false
                    Border.child (Icons.label Icons.check p.RunningDot "已复制")
                ] |> iview
            if model.CommandMenuOpen then
                CommandPalette.view p model.CommandQuery model.CommandSelectedIndex (focusOnLoad false)
                    (CommandQueryChanged >> dispatch) (MoveCommandSelection >> dispatch)
                    (fun () -> dispatch CloseCommandMenu) (RunCommand >> dispatch) |> iview
        ]
    ]

let subscriptions (model: Model) : Sub<Msg> =
    let snapshotSub dispatch =
        let handler =
            EventHandler(fun _ _ -> Dispatcher.UIThread.Post(fun () -> dispatch Snapshot))
        model.Client.SnapshotChanged.AddHandler handler
        let onModel = EventHandler<Janus.Ahp.Action>(fun _ action ->
            match action with
            | ThreadModelSet _ -> Dispatcher.UIThread.Post(fun () -> dispatch RefreshModelCatalog)
            | _ -> ())
        model.Client.ActionApplied.AddHandler onModel
        { new IDisposable with
            member _.Dispose() =
                model.Client.SnapshotChanged.RemoveHandler handler
                model.Client.ActionApplied.RemoveHandler onModel }

    let clockSub dispatch =
        let timer = DispatcherTimer(Interval = TimeSpan.FromSeconds 30.)
        let handler = EventHandler(fun _ _ -> dispatch (TickClock (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())))
        timer.Tick.AddHandler handler
        timer.Start()
        { new IDisposable with
            member _.Dispose() =
                timer.Stop()
                timer.Tick.RemoveHandler handler }

    [ [ "snapshot" ], snapshotSub
      [ "rail-clock" ], clockSub
      match model.StatusNotice with
      | StatusNotice.Transient id ->
          [ "status-toast"; string id ], fun dispatch ->
              DispatcherTimer.RunOnce((fun () -> dispatch (ExpireStatus id)), TimeSpan.FromSeconds 2.8)
      | _ -> () ]
