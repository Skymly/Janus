module Janus.App.CustomizationActions

open System
open Elmish
open Janus.Ahp
open Janus.Host
open Janus.App.SettingsContract
open Janus.App.ShellModel
open Janus.App.ShellQueries
open Janus.App.ShellServices


let installPluginFolder sessionId workspace scope path model =
    match model.Client.FindSession sessionId with
    | null -> notifyFailure Strings.pluginFolderClosed model, Cmd.none
    | session when session.Workspace = workspace ->
        let mutable error = null
        let installed = model.Client.InstallPlugin(sessionId, scope, path, &error)
        let next = refreshCustomizations model
        reportResult installed (if installed then Strings.pluginInstalled else Strings.pluginInstallFailed (string error)) next, Cmd.none
    | _ -> notifyFailure Strings.pluginFolderContextChanged model, Cmd.none


let customizationAction action model =
    let current = refreshCustomizations model
    match current.SelectedSessionId with
    | None -> notifyInfo Strings.selectSessionFirst current, Cmd.none
    | Some sessionId ->
        let mutable error: string | null = null
        let finish ok success =
            let next = refreshCustomizations { current with Overlay.CustomizationReview = None }
            reportResult ok (if ok then Strings.settingsAppliedPrefix + success else Strings.settingsFailedPrefix + string error) next, Cmd.none
        let storeReview definitionId configHash preview =
            match current.Client.FindSession sessionId with
            | null -> finish false ""
            | session ->
                let review : SettingsContract.CustomizationReview =
                    { SessionId = sessionId; Workspace = session.Workspace; DefinitionId = definitionId
                      ConfigHash = configHash; Preview = preview }
                { current with Overlay.CustomizationReview = Some review }, Cmd.none
        let describe (row: McpDefinitionInfo) =
            let mutable preview = ""
            let ok =
                if row.Source = McpDefinitionSource.SessionOverride then
                    current.Client.TryDescribeSessionMcp(sessionId, row.Name, row.DefinitionId, &preview, &error)
                else current.Client.TryDescribeMcpDefinition(sessionId, row.DefinitionId, row.ConfigHash, &preview, &error)
            if ok then storeReview row.DefinitionId row.ConfigHash preview else finish false ""
        let hasReview definitionId configHash =
            current.Overlay.CustomizationReview |> Option.exists (fun review ->
                review.SessionId = sessionId && review.DefinitionId = definitionId && review.ConfigHash = configHash)
        match action with
        | SettingsContract.UseSkill id ->
            if current.Catalog.Knowledge |> Option.exists (fun catalog -> catalog.Skills |> Seq.exists (fun skill -> skill.Id = id && skill.Applicable)) then
                { current with Composer.ChoosingSkill = false; Composer.Text = ComposerBar.selectSkill id current.Composer.Text; Overlay.SettingsOpen = false; Overlay.CustomizationReview = None }, Cmd.ofEffect (fun _ -> focusComposerEnd ())
            else notifyFailure Strings.skillUnavailableReload current, Cmd.none
        | SettingsContract.RefreshCustomizations ->
            finish (current.Client.ReloadCustomizations(sessionId, &error)) Strings.customizationsReloaded
        | SettingsContract.PickPluginFolder scope ->
            match current.Client.FindSession sessionId with
            | null -> notifyInfo Strings.selectSessionFirst current, Cmd.none
            | session ->
                current, Cmd.ofEffect (fun dispatch ->
                    pickFolder Strings.pluginFolderPickerTitle (fun path -> dispatch (InstallPluginFolder(sessionId, session.Workspace, scope, path))))
        | SettingsContract.EnablePlugin(plugin, enabled) ->
            let success = if enabled then Strings.pluginWillEnable else Strings.pluginWillDisable
            finish (current.Client.SetPluginEnabled(sessionId, plugin.Scope, plugin.Id, plugin.Revision, enabled, &error)) success
        | SettingsContract.ReviewMcp row -> describe row
        | SettingsContract.TrustMcp(row, trusted) ->
            if trusted && not (hasReview row.DefinitionId row.ConfigHash) then
                notifyFailure Strings.reviewCurrentMcpDefinition current, Cmd.none
            else
                let ok =
                    if row.Source = McpDefinitionSource.SessionOverride then
                        current.Client.SetSessionMcpTrust(sessionId, row.Name, row.DefinitionId, trusted, &error)
                    else current.Client.SetMcpDefinitionTrust(sessionId, row.DefinitionId, row.ConfigHash, trusted, &error)
                finish ok (if trusted then Strings.mcpDefinitionTrusted else Strings.mcpDefinitionTrustRevoked)
        | SettingsContract.EnableMcp(row, enabled) ->
            finish (current.Client.SetMcpDefinitionEnabled(sessionId, row.DefinitionId, row.ConfigHash, enabled, &error)) Strings.mcpEnabledNextTurn
        | SettingsContract.OverrideMcp(name, value) ->
            finish (current.Client.SetMcpOverride(sessionId, name, value, &error)) Strings.mcpOverrideNextTurn
        | SettingsContract.ReviewHook hook ->
            let mutable preview = ""
            if current.Client.TryDescribeHook(sessionId, hook.DefinitionId, hook.ConfigHash, &preview, &error) then
                storeReview hook.DefinitionId hook.ConfigHash preview
            else finish false ""
        | SettingsContract.TrustHook(hook, trusted) ->
            if trusted && not (hasReview hook.DefinitionId hook.ConfigHash) then
                notifyFailure Strings.reviewCurrentHookDefinition current, Cmd.none
            else finish (current.Client.SetHookTrust(sessionId, hook.DefinitionId, hook.ConfigHash, trusted, &error))
                     (if trusted then Strings.hookDefinitionTrusted else Strings.hookDefinitionTrustRevoked)
        | SettingsContract.OverrideHook(name, value) ->
            finish (current.Client.SetHookOverride(sessionId, name, value, &error)) Strings.hookOverrideNextTurn
        | SettingsContract.EditMcpCredential(row, variable) ->
            current, Cmd.ofEffect (fun dispatch ->
                match activeMainWindow () with
                | Some owner ->
                    let dialog = McpCredentialEditor.create current.Client sessionId row variable (fun () -> dispatch Snapshot)
                    dialog.ShowDialog<unit>(owner) |> ignore
                | None -> ())
        | SettingsContract.ForgetMcpCredential(row, variable) ->
            finish (current.Client.ForgetMcpCredential(sessionId, row.DefinitionId, row.ConfigHash, variable, &error)) Strings.mcpCredentialRemoved
        | SettingsContract.OpenCustomizationsDirectory workspace ->
            let mutable path = ""
            if current.Client.TryGetCustomizationsDirectory(sessionId, workspace, &path, &error) then
                try
                    System.Diagnostics.Process.Start(System.Diagnostics.ProcessStartInfo(FileName = path, UseShellExecute = true)) |> ignore
                    current, Cmd.none
                with _ -> notifyFailure Strings.openCustomizationsFailed current, Cmd.none
            else finish false ""
        | SettingsContract.SelectSection _
        | SettingsContract.Close
        | SettingsContract.CopyBuildText _
        | SettingsContract.SetTheme _
        | SettingsContract.SetDefaultMode _
        | SettingsContract.SetEnterToSend _
        | SettingsContract.SupportEvent _
        | SettingsContract.SetWorkspaceGrouping _
        | SettingsContract.SetSortOrder _
        | SettingsContract.ToggleCompactRail
        | SettingsContract.ToggleRecentSection
        | SettingsContract.ToggleForks
        | SettingsContract.SetVisibleProperties _
        | SettingsContract.ToggleArchivedView
        | SettingsContract.ResetRailView
        | SettingsContract.RefreshModels
        | SettingsContract.SetModelRoute _ -> current, Cmd.none


let reviewSessionMcp sessionId name definitionId model =
    let mutable preview = ""
    let mutable error: string | null = null
    let failed () =
        notifyFailure (if isNull error then "Could not review MCP." else string error) { model with Workbench.McpReview = None }, Cmd.none
    match model.Client.FindSession sessionId with
    | null -> failed ()
    | session ->
        if model.SelectedSessionId = Some sessionId
           && (session.McpBindings |> List.exists (fun binding ->
               binding.Name = name && binding.DefinitionId = definitionId && binding.Trust = McpTrust.Pending))
           && model.Client.TryDescribeSessionMcp(sessionId, name, definitionId, &preview, &error) then
            { model with Workbench.McpReview = Some { SessionId = sessionId; Workspace = session.Workspace; Name = name; DefinitionId = definitionId; Preview = preview } }, Cmd.none
        else
            failed ()


let setSessionMcpTrust sessionId name definitionId trusted model =
    let reviewed =
        match currentMcpReview model with
        | Some review -> review.SessionId = sessionId && review.Name = name && review.DefinitionId = definitionId
        | None -> false
    if model.SelectedSessionId <> Some sessionId || (trusted && not reviewed) then
        notifyFailure Strings.reviewMcpLaunchFirst { model with Workbench.McpReview = None }, Cmd.none
    else
        let mutable error: string | null = null
        let ok = model.Client.SetSessionMcpTrust(sessionId, name, definitionId, trusted, &error)
        let status = if ok then (if trusted then "MCP trusted and started." else "MCP trust revoked.") else (if isNull error then "Could not change MCP trust." else string error)
        reportResult ok status { model with Workbench.McpReview = None }, Cmd.none


let attach model =
    match model.SelectedSessionId with
    | None -> notifyInfo Strings.createSessionFirst model, Cmd.none
    | Some sessionId ->
        let ok, status = HostCommand.attachMcp model.Client sessionId model.Workbench.McpName model.Workbench.McpCommand model.Workbench.McpArgs
        let updated = if ok then { model with Workbench.McpName = ""; Workbench.McpCommand = ""; Workbench.McpArgs = ""; Workbench.McpReview = None } else model
        reportResult ok status updated, Cmd.none


let clearMcp model =
    match model.SelectedSessionId with
    | None -> notifyInfo Strings.createSessionFirst model, Cmd.none
    | Some sessionId ->
        let ok, status = HostCommand.clearMcp model.Client sessionId
        reportResult ok status (if ok then refreshKnowledge { model with Workbench.McpReview = None } else model), Cmd.none


let detach model =
    match model.SelectedSessionId with
    | None -> notifyInfo Strings.createSessionFirst model, Cmd.none
    | Some sessionId ->
        let ok, status = HostCommand.detachMcp model.Client sessionId model.Workbench.McpName
        reportResult ok status (if ok then { model with Workbench.McpReview = None } else model), Cmd.none


let detachMcpByName name model =
    match model.SelectedSessionId with
    | None -> notifyInfo Strings.createSessionFirst model, Cmd.none
    | Some sessionId ->
        let ok, status = HostCommand.detachMcp model.Client sessionId name
        reportResult ok status (if ok then { model with Workbench.McpReview = None } else model), Cmd.none
