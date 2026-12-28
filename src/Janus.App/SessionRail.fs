module Janus.App.SessionRail

open System
open System.IO
open Janus.Ahp

type SortOrder =
    | UpdatedDesc
    | CreatedDesc
    | TitleAsc

type StatusFilter =
    | AllStatus
    | RunningOnly
    | PendingApprovalOnly
    | QueuedOnly
    | FailedOnly
    | IdleOnly

type TimeRange = AnyTime | LastDay | LastWeek | LastMonth

let timeRanges = [ AnyTime, "不限"; LastDay, "最近 24 小时"; LastWeek, "最近 7 天"; LastMonth, "最近 30 天" ]

type RowProperty = LastUpdated | Status | Mode | Workspace | Turns | ForkOrigin

// The IDs are persisted in ui-rail.json, independently of the display language.
let properties =
    [ LastUpdated, "updated", "最近更新"
      Status, "status", "状态"
      Mode, "mode", "模式"
      Workspace, "workspace", "工作区"
      Turns, "turns", "轮次数"
      ForkOrigin, "fork", "Fork 来源" ]

type Row =
    { Id: string
      Title: string
      Mode: string
      Label: string
      Workspace: string
      WorkspaceName: string
      TurnCount: int
      LastBuild: JanusBuild option
      HasPendingApproval: bool
      LastTurnFailed: bool
      Stopped: bool
      NeedsReview: bool
      ForkSource: string option
      Running: bool
      Queued: bool
      Pinned: bool
      Archived: bool
      Selected: bool
      CreatedAtUtc: int64 option
      UpdatedAtUtc: int64 option
      OrderIndex: int }

type ModeChoice =
    { Id: string
      Label: string }

type WorkspaceGroup =
    { Key: string
      Name: string
      FullPath: string
      Rows: Row list
      Pinned: bool
      HasRunning: bool
      HasPendingApproval: bool
      IsEmpty: bool }

type WorkspaceLayout =
    { PinnedWorkspaces: WorkspaceGroup list
      PinnedRows: Row list
      Workspaces: WorkspaceGroup list
      RecentRows: Row list }

let modes =
    [ { Id = "coding"; Label = "Coding" }
      { Id = "cowork"; Label = "CoWork" }
      { Id = "external"; Label = "External" } ]

let modeIds = modes |> List.map (fun mode -> mode.Id)

let modeLabel mode =
    match modes |> List.tryFind (fun item -> item.Id = mode) with
    | Some item -> item.Label
    | None -> mode

let sortOrderLabel sortOrder =
    match sortOrder with
    | UpdatedDesc -> "最近更新"
    | CreatedDesc -> "创建时间"
    | TitleAsc -> "标题 A–Z"

let statusFilterLabel statusFilter =
    match statusFilter with
    | AllStatus -> "全部"
    | RunningOnly -> "运行中"
    | PendingApprovalOnly -> "待审批"
    | QueuedOnly -> "已排队"
    | FailedOnly -> "失败"
    | IdleOnly -> "空闲"

let pinLabel = Strings.menuPinSession

let archiveLabel = Strings.menuArchiveSession

let archivedViewLabel showArchived =
    Strings.menuArchivedView showArchived

let markText (row: Row) =
    if row.Pinned then "pinned" else ""

let normalizeWorkspacePath (workspace: string) =
    let path = if String.IsNullOrEmpty workspace then "" else workspace.Trim()
    let root = Path.GetPathRoot path |> Option.ofObj |> Option.defaultValue ""
    let trimmed = path.TrimEnd('\\', '/')
    if trimmed.Length < root.Length then root else trimmed

let workspaceName (workspace: string) (mode: string) =
    let trimmed = normalizeWorkspacePath workspace
    if trimmed = "" then
        if String.Equals(mode, "cowork", StringComparison.OrdinalIgnoreCase) then "CoWork"
        else "默认"
    else
        let leaf = Path.GetFileName trimmed
        if String.IsNullOrWhiteSpace leaf then trimmed else leaf

let workspaceKey (workspace: string) (mode: string) =
    let norm = normalizeWorkspacePath workspace
    if norm = "" then
        let resolvedMode = if String.IsNullOrWhiteSpace mode then "coding" else mode.Trim().ToLowerInvariant()
        "mode:" + resolvedMode
    else
        norm.ToLowerInvariant()

let workspaceChoices (sessions: Session list) saved =
    [ for session in sessions do
          if session.Parent.IsNone then
              yield session.Workspace, session.Mode
      for path in saved -> path, "coding" ]
    |> List.map (fun (path, mode) -> workspaceKey path mode, workspaceName path mode, path)
    |> List.distinctBy (fun (key, _, _) -> key)
    |> List.sortBy (fun (key, name, _) -> name.ToLowerInvariant(), key)
    |> List.groupBy (fun (_, name, _) -> name.ToLowerInvariant())
    |> List.collect (fun (_, group) ->
        let ambiguous = group.Length > 1
        group |> List.map (fun (key, name, path) ->
            key, if not ambiguous then name elif path = "" then key else path))

let orderWorkspaces (order: string list) key groups =
    let ranks = order |> List.indexed |> List.map (fun (i, id) -> id, i) |> Map.ofList
    groups |> List.sortBy (fun group -> ranks.TryFind(key group) |> Option.defaultValue Int32.MaxValue)

let private relativeTimeLabels (nowMs: int64) (timestampMs: int64 option) =
    match timestampMs with
    | None -> "", ""
    | Some ts ->
        let diffSec = max 0L (nowMs - ts) / 1000L
        let labels count shortUnit unit = sprintf "%d%s" count shortUnit, sprintf "%d %s前" count unit
        if diffSec < 60L then "<1m", "刚刚"
        elif diffSec < 3600L then labels (diffSec / 60L) "m" "分钟"
        elif diffSec < 86400L then labels (diffSec / 3600L) "h" "小时"
        elif diffSec < 86400L * 30L then labels (diffSec / 86400L) "d" "天"
        elif diffSec < 86400L * 365L then labels (diffSec / (86400L * 30L)) "mo" "个月"
        else labels (diffSec / (86400L * 365L)) "y" "年"

let formatRelativeTime now timestamp = relativeTimeLabels now timestamp |> fst

let private hasPendingApproval (session: Session) =
    match session.ActiveTurn with
    | None -> false
    | Some turn ->
        turn.Items
        |> List.exists (function
            | Approval(_, _, _, _, ApprovalStatus.Pending) -> true
            | _ -> false)

let rowWithIndex (orderIndex: int) (hostState: HostState) selectedId (session: Session) : Row =
    let source = SessionLabel.forkSource hostState session
    let lastTurn = List.tryLast session.Turns
    { Id = session.Id
      Title = session.Title
      Mode = session.Mode
      Label = SessionLabel.labelWithSource session (source |> Option.map Strings.displaySessionTitle)
      Workspace = session.Workspace
      WorkspaceName = workspaceName session.Workspace session.Mode
      TurnCount = session.Turns.Length
      LastBuild = lastTurn |> Option.bind _.JanusBuild
      HasPendingApproval = hasPendingApproval session
      LastTurnFailed = session.ActiveTurn.IsNone && (lastTurn |> Option.exists (fun turn -> turn.Status = Failed))
      Stopped = lastTurn |> Option.exists (fun turn -> turn.Status = Aborted)
      NeedsReview =
        match lastTurn with
        | Some last when last.Status = Completed -> (GoalProgress.current session).NeedsReview
        | _ -> false
      ForkSource = source
      Running = session.ActiveTurn.IsSome
      Queued = not session.QueuedText.IsEmpty
      Pinned = session.Pinned
      Archived = session.Archived
      Selected = selectedId = Some session.Id
      CreatedAtUtc = session.CreatedAtUtc
      UpdatedAtUtc = session.UpdatedAtUtc
      OrderIndex = orderIndex }

let row (hostState: HostState) selectedId (session: Session) : Row =
    rowWithIndex 0 hostState selectedId session

let matches (filter: string) (session: Session) =
    let needle = filter.Trim()
    needle = ""
    || session.Title.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0
    || (workspaceName session.Workspace session.Mode).IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0
    || (session.Turns
        |> List.exists (fun turn ->
            turn.Items
            |> List.exists (function
                | UserMessage(_, text) -> text.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0
                | _ -> false)))

let rows (hostState: HostState) selectedId filter showArchived =
    hostState.Sessions
    |> List.filter (fun session -> session.Parent.IsNone && session.Archived = showArchived && matches filter session)
    |> List.sortBy (fun session -> if session.Pinned then 0 else 1)
    |> List.mapi (fun idx session -> rowWithIndex idx hostState selectedId session)

let filterByMode (modeFilter: string option) (items: Row list) =
    match modeFilter with
    | None -> items
    | Some mode when String.IsNullOrWhiteSpace mode -> items
    | Some mode ->
        items
        |> List.filter (fun item -> String.Equals(item.Mode, mode, StringComparison.OrdinalIgnoreCase))

let filterByStatus (statusFilter: StatusFilter) (items: Row list) =
    match statusFilter with
    | AllStatus -> items
    | RunningOnly -> items |> List.filter (fun item -> item.Running)
    | PendingApprovalOnly -> items |> List.filter (fun item -> item.HasPendingApproval)
    | QueuedOnly -> items |> List.filter (fun item -> item.Queued)
    | FailedOnly -> items |> List.filter (fun item -> item.LastTurnFailed)
    | IdleOnly -> items |> List.filter (fun item -> not (item.Running || item.Queued || item.LastTurnFailed))

let updatedTime (row: Row) = Option.orElse row.CreatedAtUtc row.UpdatedAtUtc

let withinTimeRange now range timestamp =
    match range with
    | AnyTime -> true
    | LastDay | LastWeek | LastMonth ->
        let days = match range with LastDay -> 1L | LastWeek -> 7L | _ -> 30L
        timestamp |> Option.exists (fun ts -> ts >= now - days * 86_400_000L && ts <= now)

type RowDetail = { Property: RowProperty; Label: string; Value: string }

let private statusText (row: Row) =
    let states =
        [ if row.HasPendingApproval then PendingApprovalOnly
          elif row.Running then RunningOnly
          elif row.LastTurnFailed then FailedOnly
          if row.Queued then QueuedOnly ]
    if states.IsEmpty && row.Stopped then "已停止"
    elif states.IsEmpty && row.NeedsReview then "待核验"
    elif states.IsEmpty then statusFilterLabel IdleOnly
    else states |> List.map statusFilterLabel |> String.concat "、"

let rowDetails now compact (visible: Set<RowProperty>) (row: Row) =
    [ for prop, _, label in properties do
          if visible.Contains prop then
              let value =
                  match prop with
                  | LastUpdated ->
                      let timestamp = updatedTime row
                      if compact then formatRelativeTime now timestamp else relativeTimeLabels now timestamp |> snd
                  | Status -> statusText row
                  | Mode -> modeLabel row.Mode
                  | Workspace -> row.WorkspaceName
                  | Turns -> sprintf "%d 轮" row.TurnCount
                  | ForkOrigin -> row.ForkSource |> Option.map (sprintf "Fork 自 %s") |> Option.defaultValue ""
              if not (String.IsNullOrWhiteSpace value) then
                  { Property = prop; Label = label; Value = value } ]

let private compareTimestampDesc (a: int64 option) (b: int64 option) =
    match a, b with
    | Some x, Some y -> compare y x
    | Some _, None -> -1
    | None, Some _ -> 1
    | None, None -> 0

let private compareByOrderOnly (sortOrder: SortOrder) (a: Row) (b: Row) =
    match sortOrder with
    | UpdatedDesc ->
        let c = compareTimestampDesc (updatedTime a) (updatedTime b)
        if c <> 0 then c else compare b.OrderIndex a.OrderIndex
    | CreatedDesc ->
        let c = compareTimestampDesc a.CreatedAtUtc b.CreatedAtUtc
        if c <> 0 then c else compare b.OrderIndex a.OrderIndex
    | TitleAsc ->
        let c = StringComparer.OrdinalIgnoreCase.Compare(a.Title, b.Title)
        if c <> 0 then c else compare b.OrderIndex a.OrderIndex

let sortRows (sortOrder: SortOrder) (items: Row list) =
    items
    |> List.sortWith (fun a b ->
        let pinCmp = compare (if a.Pinned then 0 else 1) (if b.Pinned then 0 else 1)
        if pinCmp <> 0 then pinCmp else compareByOrderOnly sortOrder a b)

let queryIncluding (historyMatches: Set<string>)
    (hostState: HostState)
    selectedId
    filter
    showArchived
    (modeFilter: string option)
    (statusFilter: StatusFilter)
    (sortOrder: SortOrder)
    : Row list =
    hostState.Sessions
    |> List.filter (fun session -> session.Parent.IsNone)
    |> List.mapi (fun idx session -> idx, session)
    |> List.filter (fun (_, session) -> session.Archived = showArchived && (historyMatches.Contains session.Id || matches filter session))
    |> List.map (fun (idx, session) -> rowWithIndex idx hostState selectedId session)
    |> filterByMode modeFilter
    |> filterByStatus statusFilter
    |> sortRows sortOrder

let query = queryIncluding Set.empty

let private makeGroup (key: string) (name: string) (fullPath: string) (pinned: bool) (groupRows: Row list) : WorkspaceGroup =
    { Key = key
      Name = name
      FullPath = fullPath
      Rows = groupRows
      Pinned = pinned
      HasRunning = groupRows |> List.exists (fun r -> r.Running)
      HasPendingApproval = groupRows |> List.exists (fun r -> r.HasPendingApproval)
      IsEmpty = groupRows.IsEmpty }

let groupByWorkspace (items: Row list) : Row list * WorkspaceGroup list =
    let pinned = items |> List.filter (fun item -> item.Pinned)
    let unpinned = items |> List.filter (fun item -> not item.Pinned)
    let groups =
        unpinned
        |> List.groupBy (fun item -> workspaceKey item.Workspace item.Mode)
        |> List.map (fun (key, groupRows) ->
            let first = groupRows.Head
            makeGroup key first.WorkspaceName first.Workspace false groupRows)
        |> List.sortBy (fun g -> g.Name.ToLowerInvariant(), g.Key)
    pinned, groups

let buildWorkspaceLayout
    (items: Row list)
    (savedWorkspaces: string list)
    (pinnedWorkspaces: Set<string>)
    (hiddenWorkspaces: Set<string>)
    (showArchived: bool)
    (hasActiveFilter: bool)
    (recentLimit: int)
    (collapsedWorkspaces: Set<string>)
    : WorkspaceLayout =
    let visibleItems =
        items |> List.filter (fun item -> not (Set.contains (workspaceKey item.Workspace item.Mode) hiddenWorkspaces))

    let pinnedRows =
        visibleItems
        |> List.filter (fun item -> item.Pinned && not (Set.contains (workspaceKey item.Workspace item.Mode) pinnedWorkspaces))

    let groupableItems =
        visibleItems
        |> List.filter (fun item -> not item.Pinned || Set.contains (workspaceKey item.Workspace item.Mode) pinnedWorkspaces)

    let populatedGroups =
        groupableItems
        |> List.groupBy (fun item -> workspaceKey item.Workspace item.Mode)
        |> List.map (fun (key, groupRows) ->
            let first = groupRows.Head
            let isPinned = Set.contains key pinnedWorkspaces
            key, makeGroup key first.WorkspaceName first.Workspace isPinned groupRows)
        |> Map.ofList

    let allGroupsMap =
        if showArchived || hasActiveFilter then
            populatedGroups
        else
            (populatedGroups, savedWorkspaces)
            ||> List.fold (fun acc ws ->
                let norm = normalizeWorkspacePath ws
                if norm = "" then
                    acc
                else
                    let key = workspaceKey norm "coding"
                    if Set.contains key hiddenWorkspaces || Map.containsKey key acc then
                        acc
                    else
                        let name = workspaceName norm "coding"
                        let isPinned = Set.contains key pinnedWorkspaces
                        Map.add key (makeGroup key name norm isPinned []) acc)

    let allGroups =
        allGroupsMap
        |> Map.toList
        |> List.map snd
        |> List.sortBy (fun g -> g.Name.ToLowerInvariant(), g.Key)

    let pinnedWorkspacesList = allGroups |> List.filter (fun g -> g.Pinned)
    let workspacesList = allGroups |> List.filter (fun g -> not g.Pinned)

    let recentRows =
        if recentLimit <= 0 then
            []
        else
            allGroups
            |> List.filter (fun group -> collapsedWorkspaces.Contains group.Key)
            |> List.collect (fun group -> group.Rows)
            |> List.sortWith (compareByOrderOnly UpdatedDesc)
            |> List.truncate recentLimit

    { PinnedWorkspaces = pinnedWorkspacesList
      PinnedRows = pinnedRows
      Workspaces = workspacesList
      RecentRows = recentRows }

let badge (row: Row) =
    if row.HasPendingApproval then "approval"
    elif row.Running then "running"
    elif row.Queued then "queued"
    elif row.LastTurnFailed then "failed"
    else ""

let canDelete (row: Row) = not row.Running

let neighbor (rows: Row list) selectedId direction =
    match rows with
    | [] -> None
    | _ ->
        let current =
            selectedId
            |> Option.bind (fun id -> rows |> List.tryFindIndex (fun row -> row.Id = id))
        let index =
            match current, direction with
            | None, n when n < 0 -> rows.Length - 1
            | None, _ -> 0
            | Some i, n when n < 0 -> (i - 1 + rows.Length) % rows.Length
            | Some i, _ -> (i + 1) % rows.Length
        Some rows[index].Id
