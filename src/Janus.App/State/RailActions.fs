module Janus.App.RailActions

open System
open Elmish
open Janus.App.ShellModel
open Janus.App.ShellQueries


let railFilterChanged (text: string) model =
    let matches =
        match SessionLink.tryParse (text.Trim()) with
        | Some id -> Set.singleton id
        | None -> model.Client.SearchHistory(text.Trim()) |> Set.ofArray
    { model with RailUi.RailFilter = text; RailUi.HistoryMatches = matches }, Cmd.none


let startRename sessionId model =
    let title =
        match model.Client.FindSession sessionId with
        | null -> ""
        | session -> session.Title
    { model with SelectedSessionId = Some sessionId; RailUi.TitleDraft = title; RailUi.NewTitleEdited = false; RailUi.RenamingId = Some sessionId; Workbench.McpReview = None; Catalog.Knowledge = None; Catalog.KnowledgeError = None }, Cmd.none


let cancelRename model =
    let title =
        match model.SelectedSessionId with
        | None -> ""
        | Some id ->
            match model.Client.FindSession id with
            | null -> ""
            | session -> session.Title
    { model with RailUi.RenamingId = None; RailUi.EditingTitle = false; RailUi.TitleDraft = title; RailUi.NewTitleEdited = false }, Cmd.none


let editTitle model =
    match model.SelectedSessionId with
    | None -> notifyInfo Strings.createSessionFirst model, Cmd.none
    | Some id ->
        let title =
            match model.Client.FindSession id with
            | null -> model.RailUi.TitleDraft
            | session -> session.Title
        { model with RailUi.EditingTitle = true; RailUi.TitleDraft = title; RailUi.NewTitleEdited = false }, Cmd.none


let toggleArchivedView model =
    { model with RailUi.ShowArchived = not model.RailUi.ShowArchived }, Cmd.none


let toggleGroupByWorkspace recurse model =
    recurse (SetWorkspaceGrouping (not model.RailUi.Rail.GroupByWorkspace)) model


let setWorkspaceGrouping value model =
    changeRail model { (model.RailUi.Rail) with GroupByWorkspace = value }


let setSortOrder order model =
    changeRail model { (model.RailUi.Rail) with SortOrder = order }


let setStatusFilter filter model =
    { model with RailUi.StatusFilter = filter }, Cmd.none


let setModeFilter mode model =
    { model with RailUi.ModeFilter = mode }, Cmd.none


let setWorkspaceFilter key model =
    { model with RailUi.WorkspaceFilter = key }, Cmd.none


let setCreatedFilter range model =
    { model with RailUi.CreatedFilter = range }, Cmd.none


let setUpdatedFilter range model =
    { model with RailUi.UpdatedFilter = range }, Cmd.none


let setVisibleProperties props model =
    changeRail model { (model.RailUi.Rail) with VisibleProperties = props }


let toggleForks model =
    changeRail model { (model.RailUi.Rail) with ShowForks = not model.RailUi.Rail.ShowForks }


let toggleCompactRail model =
    changeRail model { (model.RailUi.Rail) with CompactView = not model.RailUi.Rail.CompactView }


let toggleRecentSection model =
    changeRail model { (model.RailUi.Rail) with ShowRecentSection = not model.RailUi.Rail.ShowRecentSection }


let toggleWorkspaceGroup key model =
    changeRail model { (model.RailUi.Rail) with CollapsedWorkspaces = toggleSetKey key model.RailUi.Rail.CollapsedWorkspaces }


let toggleWorkspaceVisibility key model =
    changeRail model { (model.RailUi.Rail) with HiddenWorkspaces = toggleSetKey key model.RailUi.Rail.HiddenWorkspaces }


let moveWorkspace key neighbor model =
    let layout = workspaceLayout model (filteredRows model)
    let displayed =
        (layout.PinnedWorkspaces @ layout.Workspaces)
        |> List.map (fun group -> group.Key)
    let keys =
        if List.contains key displayed && List.contains neighbor displayed then
            displayed @ (workspaceChoices model |> List.map fst |> List.except displayed)
        else workspaceChoices model |> List.map fst
    if List.contains key keys && List.contains neighbor keys then
        let swapped = keys |> List.map (fun k -> if k = key then neighbor elif k = neighbor then key else k)
        changeRail model { (model.RailUi.Rail) with WorkspaceOrder = swapped; WorkspaceSort = None }
    else model, Cmd.none


let resetRailView recurse model =
    let cleared, _ = recurse ResetRailFilters model
    changeRail cleared { RailState.defaults with SavedWorkspaces = model.RailUi.Rail.SavedWorkspaces; PinnedWorkspaces = model.RailUi.Rail.PinnedWorkspaces }


let addWorkspaceFolder path model =
    let norm = SessionRail.normalizeWorkspacePath path
    if String.IsNullOrWhiteSpace norm then
        model, Cmd.none
    else
        let key = SessionRail.workspaceKey norm "coding"
        let exists =
            model.RailUi.Rail.SavedWorkspaces
            |> List.exists (fun ws -> String.Equals(SessionRail.normalizeWorkspacePath ws, norm, StringComparison.OrdinalIgnoreCase))
        let saved = if exists then model.RailUi.Rail.SavedWorkspaces else model.RailUi.Rail.SavedWorkspaces @ [ norm ]
        changeRail (notify "Workspace added." model)
            { (model.RailUi.Rail) with
                SavedWorkspaces = saved
                HiddenWorkspaces = Set.remove key model.RailUi.Rail.HiddenWorkspaces
                CollapsedWorkspaces = Set.remove key model.RailUi.Rail.CollapsedWorkspaces }


let togglePinWorkspace key model =
    changeRail model { (model.RailUi.Rail) with PinnedWorkspaces = toggleSetKey key model.RailUi.Rail.PinnedWorkspaces }


let removeWorkspaceGroup key model =
    let saved = model.RailUi.Rail.SavedWorkspaces |> List.filter (fun ws -> SessionRail.workspaceKey ws "coding" <> key)
    changeRail (notify "Workspace removed from sidebar." model)
        { (model.RailUi.Rail) with
            SavedWorkspaces = saved
            PinnedWorkspaces = Set.remove key model.RailUi.Rail.PinnedWorkspaces
            HiddenWorkspaces = Set.add key model.RailUi.Rail.HiddenWorkspaces
            WorkspaceOrder = List.filter ((<>) key) model.RailUi.Rail.WorkspaceOrder }


let restoreHiddenWorkspaces model =
    changeRail model { (model.RailUi.Rail) with HiddenWorkspaces = Set.empty }


let archiveWorkspace workspaceKey archived model =
    let targets =
        model.Client.Snapshot.Sessions
        |> List.filter (fun session ->
            SessionRail.workspaceKey session.Workspace session.Mode = workspaceKey
            && session.Archived <> archived)
    let mutable changed = 0
    let mutable skipped = 0
    for session in targets do
        if session.ActiveTurn.IsSome then
            skipped <- skipped + 1
        else
            let ok, _ = HostCommand.setArchived model.Client session.Id archived
            if ok then changed <- changed + 1
    let status = Strings.archiveSummary archived changed skipped
    notify status { model with Revision = if changed > 0 then model.Revision + 1 else model.Revision }, Cmd.none


let expandAllWorkspaces model =
    changeRail model { (model.RailUi.Rail) with CollapsedWorkspaces = Set.empty }


let collapseAllWorkspaces model =
    let layout = workspaceLayout model (filteredRows model)
    let keys = (layout.PinnedWorkspaces @ layout.Workspaces) |> List.map (fun g -> g.Key)
    changeRail model { (model.RailUi.Rail) with CollapsedWorkspaces = Set.union model.RailUi.Rail.CollapsedWorkspaces (Set.ofList keys) }


let resetRailFilters model =
    { model with
        RailUi.RailFilter = ""
        RailUi.WorkspaceFilter = None
        RailUi.CreatedFilter = SessionRail.AnyTime
        RailUi.UpdatedFilter = SessionRail.AnyTime
        RailUi.ModeFilter = None
        RailUi.StatusFilter = SessionRail.AllStatus
        RailUi.ShowArchived = false
        RailUi.SearchOpen = false }, Cmd.none


let toggleSearch model =
    let next = not model.RailUi.SearchOpen
    let chrome = { model.Chrome with RailOpen = true }
    let railWidth, _ = Chrome.visibleWidths model.Chrome.WindowWidth chrome
    let baseChrome = if next && railWidth = 0. then { chrome with WorkspaceOpen = false } elif next then chrome else model.Chrome
    { model with
        Chrome = { baseChrome with CompactRailOpen = model.Chrome.CompactRailOpen || (next && Chrome.compactRail model.Chrome.WindowWidth) }
        RailUi.SearchOpen = next
        RailUi.RailFilter = if next then model.RailUi.RailFilter else "" }, Cmd.none
