module Janus.App.TimelineActions

open Elmish
open Janus.App.ShellModel
open Janus.App.ShellQueries


let toggleActivityItem itemId model =
    { model with Timeline.ExpandedItems = toggleSetKey itemId model.Timeline.ExpandedItems }, Cmd.none


let toggleTurnActivity turnId model =
    { model with Timeline.ExpandedTurnActivities = toggleSetKey turnId model.Timeline.ExpandedTurnActivities }, Cmd.none

