module Janus.App.ShellInit

open System
open Elmish
open Janus.Ahp
open Janus.Host
open Janus.App.ShellModel
open Janus.App.ShellQueries

let initWithSettings (client: IAhpClient) workspace (railState: RailState.Persisted) (railStatePath: string option)
    (preferences: UserPreferences.Persisted) (settingsPath: string option) =
    let threads = client.Snapshot.Threads
    let selected =
        match client.Snapshot.FocusedThreadId with
        | Some id when threads |> List.exists (fun thread -> thread.Id = id) -> Some id
        | _ ->
            threads
            |> List.filter (fun thread -> thread.Parent.IsNone)
            |> List.tryLast
            |> Option.orElseWith (fun () -> List.tryLast threads)
            |> Option.map (fun thread -> thread.Id)

    let initial: Model =
        { Client = client
          Workspace = workspace
          SelectedThreadId = selected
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
              ShowArchived = false
              ModeFilter = None
              WorkspaceFilter = None
              CreatedFilter = ThreadRail.AnyTime
              UpdatedFilter = ThreadRail.AnyTime
              StatusFilter = ThreadRail.AllStatus
              NowUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
              SearchOpen = false
              RenamingId = None
              EditingTitle = false
              NewTitleEdited = false
              TitleDraft =
                match selected with
                | Some id ->
                    match client.FindThread id with
                    | null -> "Thread"
                    | thread -> thread.Title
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

    WorkbenchActions.checkFiles (refreshModelCatalog initial, Cmd.none)

let initWithRailState (client: IAhpClient) workspace (railState: RailState.Persisted) (railStatePath: string option) =
    initWithSettings client workspace railState railStatePath UserPreferences.defaults None

let init (client: IAhpClient) workspace =
    initWithRailState client workspace RailState.defaults None

