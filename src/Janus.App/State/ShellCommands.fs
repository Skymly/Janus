module Janus.App.ShellCommands

open System
open Elmish
open Janus.App.ShellModel
open Janus.App.ShellQueries
open Janus.App.ShellServices


let restorePrompt model =
    match ComposerBar.restore model.Composer.Text model.Composer.PromptHistory with
    | Some text -> { model with Composer.Text = text }, Cmd.none
    | None -> model, Cmd.none


let toggleCommandMenu model =
    { model with
        Overlay.CommandMenuOpen = not model.Overlay.CommandMenuOpen
        Overlay.CommandQuery = ""
        Overlay.CommandSelectedIndex = 0 }, Cmd.none


let closeCommandMenu model =
    { model with Overlay.CommandMenuOpen = false; Overlay.CommandQuery = ""; Overlay.CommandSelectedIndex = 0 }, Cmd.none


let commandQueryChanged text model =
    { model with Overlay.CommandQuery = text; Overlay.CommandSelectedIndex = 0 }, Cmd.none


let moveCommandSelection delta model =
    let count = (CommandMenu.filtered model.Overlay.CommandQuery).Length
    let nextIndex = CommandMenu.clampSelection (model.Overlay.CommandSelectedIndex + delta) count
    { model with Overlay.CommandSelectedIndex = nextIndex }, Cmd.none


let nextSession recurse model =
    let rows = visibleRows model
    match SessionRail.neighbor rows model.SelectedSessionId 1 with
    | Some id -> recurse (SelectSession id) model
    | None -> model, Cmd.none


let prevSession recurse model =
    let rows = visibleRows model
    match SessionRail.neighbor rows model.SelectedSessionId -1 with
    | Some id -> recurse (SelectSession id) model
    | None -> model, Cmd.none


let toggleTheme recurse model =
    let next =
        match model.Preferences.ThemeMode with
        | Theme.Dark -> Theme.Light
        | Theme.Light -> Theme.Dark
    recurse (SetTheme next) model


let setTheme next model =
    Theme.applyToApplication next
    changeSettings { model with Preferences.ThemeMode = next }


let setEnterToSend value model =
    changeSettings { model with Preferences.EnterToSend = value }


let openSettings section model =
    let model = if section = SettingsContract.Models then refreshModelCatalog model else model
    let model = if section = SettingsContract.Customizations then refreshCustomizations model else { model with Overlay.CustomizationReview = None }
    { model with
        Overlay.SettingsOpen = true
        Overlay.SettingsSection = section
        Overlay.CommandMenuOpen = false
        Overlay.CommandQuery = "" }, Cmd.none


let closeSettings model =
    { model with Overlay.SettingsOpen = false; Overlay.CustomizationReview = None }, Cmd.none


let tickClock nowMs model =
    { model with RailUi.NowUtcMs = nowMs }, Cmd.none


let copyText text model =
    model, [ fun dispatch ->
        task {
            try
                do! copyToClipboard text
                dispatch (ClipboardWritten (Ok ()))
            with ex -> dispatch (ClipboardWritten (Error ex.Message))
        } |> ignore ]


let clipboardError error model =
    notifyFailure (Strings.copyFailed error) model, Cmd.none


let clipboardOk model =
    notify Strings.copied model, Cmd.none

let copySessionLink id model =
    model, Cmd.ofEffect (fun dispatch ->
        task {
            try
                do! copyToClipboard (SessionLink.create id)
                if SessionLink.registerForCurrentUser () then dispatch (ClipboardWritten (Ok ()))
                else dispatch (SessionActionFinished (Ok Strings.linkCopiedFallback))
            with ex -> dispatch (ClipboardWritten (Error ex.Message))
        } |> ignore)

let exportSession id format model =
    match model.Client.Snapshot.TrySession id with
    | None -> notifyFailure Strings.sessionUnavailable model, Cmd.none
    | Some session ->
        model, Cmd.ofEffect (fun dispatch ->
            task {
                try
                    let! picked =
                        match format with
                        | Some fmt -> Threading.Tasks.Task.FromResult(Some (ExportOptions.defaults fmt))
                        | None -> ExportDialog.choose session model.Preferences.SettingsPath
                    match picked with
                    | None -> ()
                    | Some options ->
                        let! saved = saveSession model.Client session options
                        if saved then dispatch (SessionActionFinished (Ok Strings.exportDone))
                with ex -> dispatch (SessionActionFinished (Error (Strings.exportFailed ex.Message)))
            } |> ignore)

let openWorkspace id model =
    match model.Client.Snapshot.TrySession id with
    | None -> notifyFailure Strings.sessionUnavailable model, Cmd.none
    | Some session ->
        model, Cmd.ofEffect (fun dispatch ->
            task {
                let failed = SessionActionFinished (Error Strings.workspaceUnavailable)
                try
                    let! opened = openDirectory session.Workspace
                    if not opened then dispatch failed
                with _ -> dispatch failed
            } |> ignore)


let dismissFeedback id model =
    { model with Feedback = FeedbackState.dismiss id model.Feedback }, Cmd.none


let expireFeedback id model =
    { model with Feedback = FeedbackState.expire id model.Feedback }, Cmd.none


let jumpSession index recurse model =
    let rows = visibleRows model
    if index >= 0 && index < rows.Length then recurse (SelectSession rows[index].Id) model
    else model, Cmd.none


let runCommand id recurse model =
    let closed = { model with Overlay.CommandMenuOpen = false; Overlay.CommandQuery = ""; Overlay.CommandSelectedIndex = 0 }
    match id with
    | "new-thread" -> recurse NewSession closed
    | "rename-thread" ->
        match closed.SelectedSessionId with
        | Some sessionId ->
            let editing, cmd = recurse (StartRename sessionId) closed
            let railVisible = closed.Chrome.CompactRailOpen || fst (Chrome.visibleWidths closed.Chrome.WindowWidth closed.Chrome) > 0.
            if railVisible && (visibleRows closed |> List.exists (fun row -> row.Id = sessionId)) then editing, cmd
            else
                let chrome = if Chrome.compactWorkspace closed.Chrome.WindowWidth then { closed.Chrome with WorkspaceOpen = false } else closed.Chrome
                { editing with Chrome = chrome; RailUi.EditingTitle = true }, cmd
        | None -> notifyInfo Strings.createSessionFirst closed, Cmd.none
    | "filter-threads" ->
        let opened, _ = recurse ToggleSearch { closed with RailUi.SearchOpen = false }
        opened, [ fun _ -> focus RailSearch ]
    | "toggle-rail" -> recurse ToggleRail closed
    | "toggle-workspace" -> recurse ToggleWorkspace closed
    | "open-changes" -> recurse (SelectWorkspaceTab Chrome.Changes) closed
    | "open-terminal" ->
        if closed.Chrome.BottomOpen then closed, Cmd.none
        else recurse ToggleBottom closed
    | "open-files" -> recurse (SelectWorkspaceTab Chrome.Files) closed
    | "open-plan" -> recurse (SelectWorkspaceTab Chrome.Plan) closed
    | "open-browser" -> recurse (SelectWorkspaceTab Chrome.Browser) closed
    | "open-trace" -> recurse (SelectCenterView Chrome.Trace) closed
    | "toggle-bottom" -> recurse ToggleBottom closed
    | "open-settings" -> recurse (OpenSettings SettingsContract.General) closed
    | "toggle-theme" -> recurse ToggleTheme closed
    | "toggle-group-workspace" -> recurse ToggleGroupByWorkspace closed
    | "toggle-compact-rail" -> recurse ToggleCompactRail closed
    | "toggle-recent-section" -> recurse ToggleRecentSection closed
    | "add-workspace" ->
        closed, Cmd.ofEffect (fun dispatch -> pickWorkspaceFolder (fun path -> dispatch (AddWorkspaceFolder path)))
    | "toggle-archived" -> recurse ToggleArchivedView closed
    | "fork-last" ->
        match closed.SelectedSessionId |> Option.bind closed.Client.Snapshot.TrySession with
        | Some session ->
            match Inspector.lastCompleted session with
            | Some last -> recurse (Fork(session.Id, last.Id)) closed
            | None -> notifyInfo Strings.noForkContent closed, Cmd.none
        | None -> notifyInfo Strings.createSessionFirst closed, Cmd.none
    | "rollback-last" ->
        match closed.SelectedSessionId with
        | Some sessionId -> recurse (Rollback sessionId) closed
        | None -> notifyInfo Strings.createSessionFirst closed, Cmd.none
    | "compact" ->
        match closed.SelectedSessionId with
        | Some sessionId -> recurse (Compact sessionId) closed
        | None -> notifyInfo Strings.createSessionFirst closed, Cmd.none
    | "focus-composer" ->
        let chrome = if Chrome.compactWorkspace closed.Chrome.WindowWidth then { closed.Chrome with WorkspaceOpen = false } else closed.Chrome
        { closed with Chrome = { chrome with CompactRailOpen = false } }, [ fun _ -> focus Composer ]
    | _ -> closed, Cmd.none

