module Janus.App.ShellKeyboard

open Avalonia.Input
open Avalonia.Interactivity
open Janus.App.ShellModel

let route (model: Model) (key: Key) (modifiers: KeyModifiers) =
    if model.Overlay.SettingsOpen then
        if CommandMenu.isEscape key || CommandMenu.isSettings key modifiers then Some CloseSettings
        else None
    elif CommandMenu.isSettings key modifiers then Some (OpenSettings SettingsContract.General)
    elif model.Overlay.CommandMenuOpen && CommandMenu.isEscape key then Some CloseCommandMenu
    elif CommandMenu.isCommandMenu key modifiers then Some ToggleCommandMenu
    elif CommandMenu.isNewSession key modifiers then Some NewSession
    elif CommandMenu.isSearchSessions key modifiers then Some ToggleSearch
    elif CommandMenu.isPrevSession key modifiers then Some PrevSession
    elif CommandMenu.isNextSession key modifiers then Some NextSession
    elif CommandMenu.isToggleBottom key modifiers then Some ToggleBottom
    elif Chrome.isToggleRail key modifiers then Some ToggleRail
    elif Chrome.isToggleWorkspace key modifiers then Some ToggleWorkspace
    elif CommandMenu.isTogglePin key modifiers then
        model.SelectedSessionId |> Option.map TogglePin
    elif CommandMenu.isRename key modifiers then Some OpenRenameMenu
    else
        CommandMenu.jumpIndex key modifiers |> Option.map JumpSession

let handleKeyDown model dispatch (args: KeyEventArgs) =
    // FuncUI also forwards the tunnel phase, before the focused control has had its turn.
    if not args.Handled && args.Route <> RoutingStrategies.Tunnel then
        match route model args.Key args.KeyModifiers with
        | Some msg ->
            args.Handled <- true
            dispatch msg
        | None -> ()
