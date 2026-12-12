module Janus.App.ChromeActions

open Elmish
open Janus.App.ShellModel


let toggleRail model =
    if Chrome.compactRail model.Chrome.WindowWidth then
        { model with Chrome = { model.Chrome with CompactRailOpen = not model.Chrome.CompactRailOpen; WorkspaceOpen = false } }, Cmd.none
    else
        let requested = Chrome.toggleRail model.Chrome
        let shownRail, _ = Chrome.visibleWidths model.Chrome.WindowWidth { model.Chrome with RailOpen = true }
        let next =
            if model.Chrome.WorkspaceOpen && shownRail = 0. then
                { model.Chrome with WorkspaceOpen = false; RailOpen = true }
            else requested
        { model with Chrome = next }, Cmd.none


let toggleWorkspace model =
    { model with Chrome = { (Chrome.toggleWorkspace model.Chrome) with CompactRailOpen = false } }, Cmd.none


let consoleSpaceChanged height model =
    { model with Chrome = { model.Chrome with ConsoleHeight = Chrome.consoleHeight height model.Chrome.ConsoleHeight } }, Cmd.none


let resizeConsole height model =
    { model with Chrome = { model.Chrome with ConsoleHeight = height } }, Cmd.none


let windowWidthChanged width model =
    { model with Chrome = { model.Chrome with WindowWidth = width; CompactRailOpen = model.Chrome.CompactRailOpen && Chrome.compactRail width } }, Cmd.none


let setRailWidth width model =
    { model with Chrome = Chrome.setRailWidth width model.Chrome }, Cmd.none


let setWorkspaceWidth width model =
    { model with Chrome = Chrome.setWorkspaceWidth width model.Chrome }, Cmd.none


let selectWorkspaceTab tab model =
    { model with Chrome = { model.Chrome with CompactRailOpen = false; WorkspaceTab = tab; WorkspaceOpen = true } }, Cmd.none


let toggleBottom model =
    { model with Chrome = Chrome.toggleBottom model.Chrome }, Cmd.none

