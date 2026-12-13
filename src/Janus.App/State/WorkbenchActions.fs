module Janus.App.WorkbenchActions

open Elmish
open Janus.App.ShellModel


let mcpNameChanged text model =
    { model with Workbench.McpName = text; Workbench.McpReview = None }, Cmd.none


let mcpCommandChanged text model =
    { model with Workbench.McpCommand = text; Workbench.McpReview = None }, Cmd.none


let mcpArgsChanged text model =
    { model with Workbench.McpArgs = text; Workbench.McpReview = None }, Cmd.none


let togglePatch key model =
    let expanded =
        if List.contains key model.Workbench.ExpandedPatches then
            model.Workbench.ExpandedPatches |> List.filter (fun item -> item <> key)
        else
            key :: model.Workbench.ExpandedPatches
    { model with Workbench.ExpandedPatches = expanded }, Cmd.none


let expandAllPatches keys model =
    { model with Workbench.ExpandedPatches = keys |> List.distinct }, Cmd.none


let collapseAllPatches model =
    { model with Workbench.ExpandedPatches = [] }, Cmd.none


let dismissChangesetStrip threadId fingerprint model =
    { model with
        Workbench.DismissedChangesetFingerprints =
            Map.add threadId fingerprint model.Workbench.DismissedChangesetFingerprints },
    Cmd.none

