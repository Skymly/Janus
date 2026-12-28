module Janus.App.ShellInit

open System
open Elmish
open Janus.Ahp
open Janus.Host
open Janus.App.ShellModel
open Janus.App.ShellQueries

let initWithSettings (client: IAhpClient) workspace (railState: RailState.Persisted) (railStatePath: string option)
    (preferences: UserPreferences.Persisted) (settingsPath: string option) =
    let sessions = client.Snapshot.Sessions
    let selected =
        match client.Snapshot.FocusedSessionId with
        | Some id when sessions |> List.exists (fun session -> session.Id = id) -> Some id
        | _ ->
            sessions
            |> List.filter (fun session -> session.Parent.IsNone)
            |> List.tryLast
            |> Option.orElseWith (fun () -> List.tryLast sessions)
            |> Option.map (fun session -> session.Id)

    let initial: Model =
        { Client = client
          Support = Support.empty
          Workspace = workspace
          SelectedSessionId = selected
          Revision = 0
          Chrome =
            { Chrome.defaults with
                WindowWidth = 1360.
                CompactRailOpen = false
                ConsoleHeight = 220. }
          RailUi =
            { Rail = railState
              RailStatePath = railStatePath
              RailFilter = ""
              HistoryMatches = Set.empty
              ShowArchived = false
              ModeFilter = None
              WorkspaceFilter = None
              CreatedFilter = SessionRail.AnyTime
              UpdatedFilter = SessionRail.AnyTime
              StatusFilter = SessionRail.AllStatus
              NowUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
              SearchOpen = false
              RenamingId = None
              EditingTitle = false
              NewTitleEdited = false
              TitleDraft =
                match selected with
                | Some id ->
                    match client.FindSession id with
                    | null -> "Thread"
                    | session -> session.Title
                | None -> "" }
          Composer = { Text = ""; ChoosingSkill = false; PromptHistory = [] }
          Workbench =
            { McpName = ""
              McpCommand = ""
              McpArgs = ""
              McpReview = None
              Review = None
              ExistingFiles = None
              FileRequest = None
              Reviewing = None
              ExpandedPatches = []
              DismissedChangesetFingerprints = Map.empty }
          Overlay =
            { SettingsOpen = false
              SettingsSection = SettingsContract.General
              CommandMenuOpen = false
              CommandQuery = ""
              CommandSelectedIndex = 0
              CustomizationReview = None }
          Feedback = FeedbackState.empty
          Catalog =
            { ModelCatalog = []
              ModelDescriptors = []
              ModelRoutes = None
              ModelSettingsError = None
              Customizations = None
              Plugins = None
              PluginsError = None
              Knowledge = None
              KnowledgeError = None
              CustomizationsError = None
              DiscoveryPending = false
              DiscoveryDirty = false }
          Preferences =
            { ThemeMode = preferences.Theme
              Mode = preferences.DefaultMode
              EnterToSend = preferences.EnterToSend
              SettingsPath = settingsPath }
          Timeline =
            { ExpandedItems = Set.empty
              ExpandedTurnActivities = Set.empty
              ExpandedBeats = Set.empty
              CollapsedTaskBoards = Set.empty
              ActiveTurnStartedUtcMs = Map.empty
              TraceFilter = AllTrace } }

    if client.UsesTransport then WorkbenchActions.checkFiles (initial, Cmd.ofMsg RefreshModelCatalog)
    else WorkbenchActions.checkFiles (refreshModelCatalog initial, Cmd.none)

let initWithRailState (client: IAhpClient) workspace (railState: RailState.Persisted) (railStatePath: string option) =
    initWithSettings client workspace railState railStatePath UserPreferences.defaults None

let init (client: IAhpClient) workspace =
    initWithRailState client workspace RailState.defaults None
