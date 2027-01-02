module Janus.App.ShellModel

open Janus.Ahp
open Janus.Host
open Janus.Runtime
open Janus.App.SettingsContract

type McpLaunchReview =
    { SessionId: string
      Workspace: string
      Name: string
      DefinitionId: string
      Preview: string }

type ComposerState =
    { Text: string
      Menu: ComposerMenu.Menu option
      PromptHistory: string list }

type FileCheck =
    { SessionId: string
      Workspace: string
      Contributors: (string * string option * int64 option) list }

type ReviewScope =
    { SessionId: string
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
      HistoryMatches: Set<string>
      ShowArchived: bool
      ModeFilter: string option
      WorkspaceFilter: string option
      CreatedFilter: SessionRail.TimeRange
      UpdatedFilter: SessionRail.TimeRange
      StatusFilter: SessionRail.StatusFilter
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
      Support: Support.State
      Workspace: string
      SelectedSessionId: string option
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
    | SupportAction of Support.Action
    | LoadEarlier of string
    | CustomizationsInvalidated
    | CustomizationsLoaded of sessionId: string option * catalog: CatalogState * prior: CustomizationReview option * review: CustomizationReview option
    | WorkspaceChanged of string
    | ComposerChanged of string
    | ComposerEdited of string * caret: int
    | OpenSkillMenu
    | CloseComposerMenu
    | MoveComposerSelection of int
    | AcceptCompletion of ComposerMenu.Choice
    | MentionFilesLoaded of System.Guid * ComposerMenu.FileList
    | ModeChanged of string
    | SelectSession of string
    | TitleDraftChanged of string
    | SetTitle
    | SetModel of sessionId: string * modelId: string option
    | SetWorkMode of sessionId: string * workMode: string
    | CycleWorkMode
    | ImplementPlan of sessionId: string
    | SetApprovalPolicy of sessionId: string * policy: string
    | SetThinkingLevel of sessionId: string * level: string
    | ResetThinkingLevel of sessionId: string
    | SetContextWindow of sessionId: string * tokens: int
    | ToggleFastMode of sessionId: string
    | RefreshModelCatalog
    | SetModelRoute of role: string * id: string option
    | SetWorkspace
    | McpNameChanged of string
    | McpCommandChanged of string
    | McpArgsChanged of string
    | ReviewSessionMcp of sessionId: string * name: string * definitionId: string
    | SetSessionMcpTrust of sessionId: string * name: string * definitionId: string * trusted: bool
    | Attach
    | ClearMcp
    | Detach
    | Delete of sessionId: string
    | NewSession
    | Send
    | Queue
    | ClearQueue
    | DropQueue
    | StopTurn
    | ForgetGrant
    | RevokeKind of string * string
    | AcceptForTurn of string * string
    | Cancel of sessionId: string
    | Approve of sessionId: string * approvalId: string * accepted: bool
    | AcceptForSession of sessionId: string * approvalId: string
    | Fork of sessionId: string * turnId: string
    | Rollback of sessionId: string
    | RollbackTwo of sessionId: string
    | Retry of sessionId: string
    | ContinueTurn of sessionId: string * turnId: string
    | RetryTurn of sessionId: string * turnId: string
    | Compact of sessionId: string
    | ToggleRail
    | ToggleWorkspace
    | ConsoleSpaceChanged of float
    | ResizeConsole of float
    | WindowWidthChanged of float
    | SetRailWidth of float
    | SetWorkspaceWidth of float
    | RailFilterChanged of string
    | StartRename of sessionId: string
    | CancelRename
    | EditTitle
    | RestorePrompt
    | SelectWorkspaceTab of Chrome.WorkspaceTab
    | SelectCenterView of Chrome.CenterView
    | SetTraceFilter of TraceFilter
    | ToggleBeat of string
    | ShowArtifactFolder of sessionId: string * workspace: string * path: string
    | FilesCounted of FileCheck * int option
    | OpenArtifact of sessionId: string * workspace: string * path: string
    | RefreshWorkspaceReview of string
    | WorkspaceReviewed of string * System.Guid * WorkspaceReview
    | OpenFrame of sessionId:string * turnId:string * artifactId:string
    | FrameLoaded of sessionId:string * turnId:string * png:byte[] option
    | TogglePatch of string
    | DismissChangesetStrip of sessionId: string * fingerprint: string
    | OpenRenameMenu
    | ToggleCommandMenu
    | CloseCommandMenu
    | CommandQueryChanged of string
    | RunCommand of string
    | NextSession
    | PrevSession
    | JumpSession of int
    | ToggleBottom
    | TogglePin of sessionId: string
    | SetPinned of sessionId: string * pinned: bool
    | SetArchived of sessionId: string * archived: bool
    | ToggleArchivedView
    | ToggleTheme
    | SetTheme of Theme.Mode
    | SetEnterToSend of bool
    | OpenSettings of Section
    | CloseSettings
    | CustomizationAction of Action
    | InstallPluginFolder of sessionId: string * workspace: string * scope: KnowledgeScope * path: string
    | ToggleGroupByWorkspace
    | SetWorkspaceGrouping of bool
    | SetWorkspaceSort of SessionRail.SortOrder option
    | SetSortOrder of SessionRail.SortOrder
    | SetStatusFilter of SessionRail.StatusFilter
    | SetWorkspaceFilter of string option
    | SetCreatedFilter of SessionRail.TimeRange
    | SetUpdatedFilter of SessionRail.TimeRange
    | SetVisibleProperties of Set<SessionRail.RowProperty>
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
    | NewSessionInWorkspace of string
    | ChooseDraftWorkspace of sessionId: string * path: string * save: bool
    | ApplyWorkspaceFolder of string
    | DetachMcpByName of string
    | ClipboardWritten of Result<unit, string>
    | CopyText of string
    | CopySessionLink of string
    | OpenSessionLink of string
    | ExportSession of sessionId: string * format: SessionExport.Format
    | CustomizeExport of sessionId: string
    | OpenSessionWorkspace of string
    | SessionActionFinished of Result<string, string>
    | DismissFeedback of System.Guid
    | ExpireFeedback of System.Guid
    | MoveCommandSelection of int
