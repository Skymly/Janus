module Janus.App.ShellModel

open Janus.Ahp
open Janus.Host
open Janus.Runtime
open Janus.App.SettingsContract

type McpLaunchReview =
    { ThreadId: string
      Workspace: string
      Name: string
      DefinitionId: string
      Preview: string }

type ComposerState =
    { Text: string
      ChoosingSkill: bool
      PromptHistory: string list }

type FileCheck =
    { ThreadId: string
      Workspace: string
      Contributors: (string * string option * int64 option) list }

type ReviewScope =
    { ThreadId: string
      Workspace: string
      LatestTurns: (string * Turn option) list }

type WorkbenchState =
    { McpName: string
      McpCommand: string
      McpArgs: string
      McpReview: McpLaunchReview option
      ExistingFiles: (FileCheck * int option) option
      FileRequest: (string * string * string * System.Guid) option
      Review: (ReviewScope * WorkspaceReview) option
      Reviewing: (ReviewScope * System.Guid) option
      ExpandedPatches: string list
      DismissedChangesetFingerprints: Map<string, string> }

type TraceFilter =
    | AllTrace
    | ReasoningTrace
    | CommandTrace
    | FileTrace
    | ToolTrace
    | ApprovalTrace
    | CustomizationTrace

type TimelineState =
    { ExpandedItems: Set<string>
      ExpandedTurnActivities: Set<string>
      ExpandedBeats: Set<string>
      CollapsedTaskBoards: Set<string>
      ActiveTurnStartedUtcMs: Map<string, int64>
      TraceFilter: TraceFilter }

type RailUiState =
    { Rail: RailState.Persisted
      RailStatePath: string option
      RailFilter: string
      ShowArchived: bool
      ModeFilter: string option
      WorkspaceFilter: string option
      CreatedFilter: ThreadRail.TimeRange
      UpdatedFilter: ThreadRail.TimeRange
      StatusFilter: ThreadRail.StatusFilter
      NowUtcMs: int64
      SearchOpen: bool
      RenamingId: string option
      EditingTitle: bool
      NewTitleEdited: bool
      TitleDraft: string }

type OverlayState =
    { SettingsOpen: bool
      SettingsSection: Section
      CommandMenuOpen: bool
      CommandQuery: string
      CommandSelectedIndex: int
      CustomizationReview: CustomizationReview option }

type PreferencesState =
    { ThemeMode: Theme.Mode
      Mode: string
      EnterToSend: bool
      SettingsPath: string option }

type CatalogState =
    { ModelCatalog: string list
      ModelDescriptors: ModelDescriptor list
      ModelRoutes: ModelRoutes option
      ModelSettingsError: string option
      Customizations: McpDiscoveryResult option
      Plugins: PluginDiscovery option
      PluginsError: string option
      Knowledge: KnowledgeDiscovery option
      KnowledgeError: string option
      CustomizationsError: string option
      DiscoveryPending: bool
      DiscoveryDirty: bool }

type Model =
    { Client: IAhpClient
      Workspace: string
      SelectedThreadId: string option
      Revision: int
      Chrome: Chrome.State
      RailUi: RailUiState
      Composer: ComposerState
      Workbench: WorkbenchState
      Overlay: OverlayState
      Feedback: FeedbackState.State
      Catalog: CatalogState
      Preferences: PreferencesState
      Timeline: TimelineState }

type Msg =
    | Snapshot
    | CustomizationsInvalidated
    | CustomizationsLoaded of threadId: string option * catalog: CatalogState * prior: CustomizationReview option * review: CustomizationReview option
    | WorkspaceChanged of string
    | ComposerChanged of string
    | ChooseSkill of bool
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
    | RevokeKind of string * string
    | AcceptForTurn of string * string
    | Cancel of threadId: string
    | Approve of threadId: string * approvalId: string * accepted: bool
    | AcceptForThread of threadId: string * approvalId: string
    | Fork of threadId: string * turnId: string
    | Rollback of threadId: string
    | RollbackTwo of threadId: string
    | Retry of threadId: string
    | ContinueTurn of threadId: string * turnId: string
    | RetryTurn of threadId: string * turnId: string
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
    | RestorePrompt
    | SelectWorkspaceTab of Chrome.WorkspaceTab
    | SelectCenterView of Chrome.CenterView
    | SetTraceFilter of TraceFilter
    | ToggleBeat of string
    | ShowArtifactFolder of threadId: string * workspace: string * path: string
    | FilesCounted of FileCheck * int option
    | OpenArtifact of threadId: string * workspace: string * path: string
    | RefreshWorkspaceReview of string
    | WorkspaceReviewed of string * System.Guid * WorkspaceReview
    | OpenFrame of threadId:string * turnId:string * artifactId:string
    | FrameLoaded of threadId:string * turnId:string * png:byte[] option
    | TogglePatch of string
    | DismissChangesetStrip of threadId: string * fingerprint: string
    | OpenRenameMenu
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
    | OpenSettings of Section
    | CloseSettings
    | CustomizationAction of Action
    | InstallPluginFolder of threadId: string * workspace: string * scope: KnowledgeScope * path: string
    | ToggleGroupByWorkspace
    | SetWorkspaceGrouping of bool
    | SetWorkspaceSort of ThreadRail.SortOrder option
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
    | ToggleTaskBoard of string
    | ExpandAllPatches of string list
    | CollapseAllPatches
    | NewThreadInWorkspace of string
    | ChooseDraftWorkspace of threadId: string * path: string * save: bool
    | ApplyWorkspaceFolder of string
    | DetachMcpByName of string
    | ClipboardWritten of Result<unit, string>
    | CopyText of string
    | DismissFeedback of System.Guid
    | ExpireFeedback of System.Guid
    | MoveCommandSelection of int
