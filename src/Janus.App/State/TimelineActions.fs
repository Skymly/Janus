module Janus.App.TimelineActions

open Elmish
open Janus.App.ShellModel
open Janus.App.ShellQueries


let toggleActivityItem itemId model =
    { model with Timeline.ExpandedItems = toggleSetKey itemId model.Timeline.ExpandedItems }, Cmd.none


let toggleTurnActivity turnId model =
    { model with Timeline.ExpandedTurnActivities = toggleSetKey turnId model.Timeline.ExpandedTurnActivities }, Cmd.none


let toggleBeat beatId model =
    { model with Timeline.ExpandedBeats = toggleSetKey beatId model.Timeline.ExpandedBeats }, Cmd.none


let setTraceFilter filter model =
    { model with Timeline.TraceFilter = filter }, Cmd.none


let toggleTaskBoard sessionId model =
    { model with Timeline.CollapsedTaskBoards = toggleSetKey sessionId model.Timeline.CollapsedTaskBoards }, Cmd.none


let syncActiveTurnClocks (nowUtcMs: int64) (model: Model) =
    let liveTurnIds =
        model.Client.Snapshot.Sessions
        |> List.choose (fun t -> t.ActiveTurn |> Option.map (fun turn -> turn.Id))
        |> Set.ofList
    let updated =
        liveTurnIds
        |> Seq.fold
            (fun acc turnId ->
                if Map.containsKey turnId acc then acc
                else Map.add turnId nowUtcMs acc)
            (model.Timeline.ActiveTurnStartedUtcMs |> Map.filter (fun turnId _ -> Set.contains turnId liveTurnIds))
    { model with Timeline.ActiveTurnStartedUtcMs = updated }

