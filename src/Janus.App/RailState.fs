module Janus.App.RailState

open System
open System.IO
open System.Text.Json
open Janus.Host

type Persisted =
    { SavedWorkspaces: string list
      HiddenWorkspaces: Set<string>
      PinnedWorkspaces: Set<string>
      CollapsedWorkspaces: Set<string>
      GroupByWorkspace: bool
      WorkspaceSort: SessionRail.SortOrder option
      SortOrder: SessionRail.SortOrder
      CompactView: bool
      ShowRecentSection: bool
      ShowForks: bool
      VisibleProperties: Set<SessionRail.RowProperty>
      WorkspaceOrder: string list }

let defaults =
    { SavedWorkspaces = []
      HiddenWorkspaces = Set.empty
      PinnedWorkspaces = Set.empty
      CollapsedWorkspaces = Set.empty
      GroupByWorkspace = true
      WorkspaceSort = None
      SortOrder = SessionRail.UpdatedDesc
      CompactView = false
      ShowRecentSection = false
      ShowForks = true
      VisibleProperties = Set.empty
      WorkspaceOrder = [] }

[<CLIMutable>]
type PersistedDto =
    { SavedWorkspaces: string[] | null
      HiddenWorkspaces: string[] | null
      PinnedWorkspaces: string[] | null
      CollapsedWorkspaces: string[] | null
      GroupByWorkspace: Nullable<bool>
      WorkspaceSort: string | null
      SortOrder: string | null
      CompactView: Nullable<bool>
      ShowRecentSection: Nullable<bool>
      ShowForks: Nullable<bool>
      VisibleProperties: string[] | null
      WorkspaceOrder: string[] | null }

let private jsonOptions =
    JsonSerializerOptions(PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true)

let private sortToString sortOrder =
    match sortOrder with
    | SessionRail.UpdatedDesc -> "updated_desc"
    | SessionRail.CreatedDesc -> "created_desc"
    | SessionRail.TitleAsc -> "title_asc"

let private sortFromString (value: string | null) =
    match value with
    | "created_desc" -> SessionRail.CreatedDesc
    | "title_asc" -> SessionRail.TitleAsc
    | _ -> SessionRail.UpdatedDesc

let private cleanList (items: string[] | null) =
    match items with
    | null -> []
    | arr ->
        arr
        |> Array.choose (fun item ->
            if String.IsNullOrWhiteSpace item then None
            else Some(item.Trim()))
        |> Array.distinct
        |> Array.toList

let private cleanSet (items: string[] | null) =
    cleanList items |> Set.ofList

let defaultPath () =
    Path.Combine(LocalAhp.DefaultDataDirectory, "ui-rail.json")

let load (path: string) : Persisted =
    try
        if String.IsNullOrWhiteSpace path || not (File.Exists path) then
            defaults
        else
            let raw = File.ReadAllText path
            if String.IsNullOrWhiteSpace raw then
                defaults
            else
                match JsonSerializer.Deserialize<PersistedDto>(raw, jsonOptions) with
                | null -> defaults
                | dto ->
                    { SavedWorkspaces = cleanList dto.SavedWorkspaces
                      HiddenWorkspaces = cleanSet dto.HiddenWorkspaces
                      PinnedWorkspaces = cleanSet dto.PinnedWorkspaces
                      CollapsedWorkspaces = cleanSet dto.CollapsedWorkspaces
                      GroupByWorkspace = if dto.GroupByWorkspace.HasValue then dto.GroupByWorkspace.Value else defaults.GroupByWorkspace
                      WorkspaceSort = dto.WorkspaceSort |> Option.ofObj |> Option.map sortFromString
                      SortOrder = sortFromString dto.SortOrder
                      CompactView = if dto.CompactView.HasValue then dto.CompactView.Value else defaults.CompactView
                      ShowRecentSection = dto.ShowRecentSection.GetValueOrDefault(defaults.ShowRecentSection)
                      ShowForks = dto.ShowForks.GetValueOrDefault(defaults.ShowForks)
                      VisibleProperties =
                        match dto.VisibleProperties with
                        | null -> defaults.VisibleProperties
                        | ids ->
                            let known = Set.ofArray ids
                            SessionRail.properties |> List.choose (fun (prop, id, _) -> if known.Contains id then Some prop else None) |> Set.ofList
                      WorkspaceOrder = cleanList dto.WorkspaceOrder }
    with _ ->
        defaults

let save (path: string) (state: Persisted) : unit =
    try
        if not (String.IsNullOrWhiteSpace path) then
            match Path.GetDirectoryName path with
            | null | "" -> ()
            | dir -> Directory.CreateDirectory dir |> ignore
            let dto =
                { SavedWorkspaces = state.SavedWorkspaces |> List.toArray
                  HiddenWorkspaces = state.HiddenWorkspaces |> Set.toArray
                  PinnedWorkspaces = state.PinnedWorkspaces |> Set.toArray
                  CollapsedWorkspaces = state.CollapsedWorkspaces |> Set.toArray
                  GroupByWorkspace = Nullable state.GroupByWorkspace
                  WorkspaceSort = state.WorkspaceSort |> Option.map sortToString |> Option.toObj
                  SortOrder = sortToString state.SortOrder
                  CompactView = Nullable state.CompactView
                  ShowRecentSection = Nullable state.ShowRecentSection
                  ShowForks = Nullable state.ShowForks
                  VisibleProperties =
                    SessionRail.properties |> List.choose (fun (prop, id, _) -> if state.VisibleProperties.Contains prop then Some id else None) |> List.toArray
                  WorkspaceOrder = List.toArray state.WorkspaceOrder }
            let json = JsonSerializer.Serialize(dto, jsonOptions)
            let tempPath = path + ".tmp"
            File.WriteAllText(tempPath, json)
            File.Move(tempPath, path, true)
    with _ ->
        ()
