module Janus.App.ThreadRail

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

type Row =
    { Id: string
      Title: string
      Mode: string
      Label: string
      Workspace: string
      WorkspaceName: string
      TurnCount: int
      HasPendingApproval: bool
      LastTurnFailed: bool
      IsFork: bool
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

let pinLabel pinned = if pinned then "Unpin" else "Pin"

let archiveLabel archived = if archived then "Unarchive" else "Archive"

let archivedViewLabel showArchived =
    if showArchived then "Default" else "Archived"

let markText (row: Row) =
    if row.Pinned then "pinned" else ""

let normalizeWorkspacePath (workspace: string) =
    (if String.IsNullOrEmpty workspace then "" else workspace).Trim().TrimEnd('\\', '/')

let workspaceName (workspace: string) (mode: string) =
    let trimmed = normalizeWorkspacePath workspace
    if trimmed = "" then
        if String.Equals(mode, "cowork", StringComparison.OrdinalIgnoreCase) then "CoWork"
        else "Default"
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

let formatRelativeTime (nowMs: int64) (timestampMs: int64 option) : string =
    match timestampMs with
    | None -> ""
    | Some ts ->
        let diffSec = max 0L (nowMs - ts) / 1000L
        if diffSec < 60L then "<1m"
        elif diffSec < 3600L then sprintf "%dm" (diffSec / 60L)
        elif diffSec < 86400L then sprintf "%dh" (diffSec / 3600L)
        elif diffSec < 86400L * 30L then sprintf "%dd" (diffSec / 86400L)
        elif diffSec < 86400L * 365L then sprintf "%dmo" (diffSec / (86400L * 30L))
        else sprintf "%dy" (diffSec / (86400L * 365L))

let private hasPendingApproval (thread: Thread) =
    match thread.ActiveTurn with
    | None -> false
    | Some turn ->
        turn.Items
        |> List.exists (function
            | Approval(_, _, _, _, ApprovalStatus.Pending) -> true
            | _ -> false)

let private isLastTurnFailed (thread: Thread) =
    if thread.ActiveTurn.IsSome then
        false
    else
        match List.tryLast thread.Turns with
        | Some turn -> turn.Status = TurnStatus.Failed
        | None -> false

let rowWithIndex (orderIndex: int) (session: Session) selectedId (thread: Thread) : Row =
    { Id = thread.Id
      Title = thread.Title
      Mode = thread.Mode
      Label = ThreadLabel.threadLabel session thread
      Workspace = thread.Workspace
      WorkspaceName = workspaceName thread.Workspace thread.Mode
      TurnCount = thread.Turns.Length
      HasPendingApproval = hasPendingApproval thread
      LastTurnFailed = isLastTurnFailed thread
      IsFork = thread.ForkedFrom.IsSome
      Running = thread.ActiveTurn.IsSome
      Queued = not thread.QueuedText.IsEmpty
      Pinned = thread.Pinned
      Archived = thread.Archived
      Selected = selectedId = Some thread.Id
      CreatedAtUtc = thread.CreatedAtUtc
      UpdatedAtUtc = thread.UpdatedAtUtc
      OrderIndex = orderIndex }

let row (session: Session) selectedId (thread: Thread) : Row =
    rowWithIndex 0 session selectedId thread

let matches (filter: string) (thread: Thread) =
    let needle = filter.Trim()
    needle = ""
    || thread.Title.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0
    || (workspaceName thread.Workspace thread.Mode).IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0
    || (thread.Turns
        |> List.exists (fun turn ->
            turn.Items
            |> List.exists (function
                | UserMessage(_, text) -> text.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0
                | _ -> false)))

let rows (session: Session) selectedId filter showArchived =
    session.Threads
    |> List.filter (fun thread -> thread.Archived = showArchived && matches filter thread)
    |> List.sortBy (fun thread -> if thread.Pinned then 0 else 1)
    |> List.mapi (fun idx thread -> rowWithIndex idx session selectedId thread)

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

let private compareTimestampDesc (a: int64 option) (b: int64 option) =
    match a, b with
    | Some x, Some y -> compare y x
    | Some _, None -> -1
    | None, Some _ -> 1
    | None, None -> 0

let private compareByOrderOnly (sortOrder: SortOrder) (a: Row) (b: Row) =
    match sortOrder with
    | UpdatedDesc ->
        let c = compareTimestampDesc (Option.orElse a.CreatedAtUtc a.UpdatedAtUtc) (Option.orElse b.CreatedAtUtc b.UpdatedAtUtc)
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

let query
    (session: Session)
    selectedId
    filter
    showArchived
    (modeFilter: string option)
    (statusFilter: StatusFilter)
    (sortOrder: SortOrder)
    : Row list =
    session.Threads
    |> List.mapi (fun idx thread -> idx, thread)
    |> List.filter (fun (_, thread) -> thread.Archived = showArchived && matches filter thread)
    |> List.map (fun (idx, thread) -> rowWithIndex idx session selectedId thread)
    |> filterByMode modeFilter
    |> filterByStatus statusFilter
    |> sortRows sortOrder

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
    : WorkspaceLayout =
    let visibleItems =
        if hasActiveFilter || showArchived then
            items
        else
            items
            |> List.filter (fun item -> not (Set.contains (workspaceKey item.Workspace item.Mode) hiddenWorkspaces))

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
            visibleItems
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
