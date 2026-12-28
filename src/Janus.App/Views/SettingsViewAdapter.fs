module Janus.App.SettingsViewAdapter

open Janus.App.ShellModel

let state (model: Model) : SettingsPage.State =
    { Section = model.Overlay.SettingsSection
      Support = model.Support
      Directory = model.Client.Snapshot
      HostBuild = Option.ofObj model.Client.HostBuild
      Theme = model.Preferences.ThemeMode
      DefaultMode = model.Preferences.Mode
      EnterToSend = model.Preferences.EnterToSend
      Rail = model.RailUi.Rail
      ShowArchived = model.RailUi.ShowArchived
      ModelIds = model.Catalog.ModelCatalog
      Descriptors = model.Catalog.ModelDescriptors
      Routes = model.Catalog.ModelRoutes
      ModelError = model.Catalog.ModelSettingsError
      Customizations = model.Catalog.Customizations
      Plugins = model.Catalog.Plugins
      PluginsError = model.Catalog.PluginsError
      Knowledge = model.Catalog.Knowledge
      KnowledgeError = model.Catalog.KnowledgeError
      CustomizationsError = model.Catalog.CustomizationsError
      CustomizationReview = model.Overlay.CustomizationReview }

let dispatchAction (dispatch: Msg -> unit) (action: SettingsContract.Action) =
    match action with
    | SettingsContract.SupportEvent event -> dispatch (SupportAction event)
    | SettingsContract.SelectSection section -> dispatch (OpenSettings section)
    | SettingsContract.Close -> dispatch CloseSettings
    | SettingsContract.CopyBuildText text -> dispatch (CopyText text)
    | SettingsContract.SetTheme theme -> dispatch (SetTheme theme)
    | SettingsContract.SetDefaultMode mode -> dispatch (ModeChanged mode)
    | SettingsContract.SetEnterToSend value -> dispatch (SetEnterToSend value)
    | SettingsContract.SetWorkspaceGrouping value -> dispatch (SetWorkspaceGrouping value)
    | SettingsContract.SetSortOrder order -> dispatch (SetSortOrder order)
    | SettingsContract.ToggleCompactRail -> dispatch ToggleCompactRail
    | SettingsContract.ToggleRecentSection -> dispatch ToggleRecentSection
    | SettingsContract.ToggleForks -> dispatch ToggleForks
    | SettingsContract.SetVisibleProperties properties -> dispatch (SetVisibleProperties properties)
    | SettingsContract.ToggleArchivedView -> dispatch ToggleArchivedView
    | SettingsContract.ResetRailView -> dispatch ResetRailView
    | SettingsContract.RefreshModels -> dispatch RefreshModelCatalog
    | SettingsContract.SetModelRoute(role, id) -> dispatch (SetModelRoute(role, id))
    | SettingsContract.RefreshCustomizations
    | SettingsContract.PickPluginFolder _
    | SettingsContract.EnablePlugin _
    | SettingsContract.UseSkill _
    | SettingsContract.ReviewMcp _
    | SettingsContract.TrustMcp _
    | SettingsContract.EnableMcp _
    | SettingsContract.OverrideMcp _
    | SettingsContract.EditMcpCredential _
    | SettingsContract.ForgetMcpCredential _
    | SettingsContract.ReviewHook _
    | SettingsContract.TrustHook _
    | SettingsContract.OverrideHook _
    | SettingsContract.OpenCustomizationsDirectory _ -> dispatch (CustomizationAction action)

let hostUsesCatalog (path: string) (catalog: Janus.Host.HostModels) qualifiedId =
    let comparison = if System.OperatingSystem.IsWindows() then System.StringComparison.OrdinalIgnoreCase else System.StringComparison.Ordinal
    not (System.String.IsNullOrWhiteSpace catalog.CatalogPath)
    && System.String.Equals(System.IO.Path.GetFullPath path, catalog.CatalogPath, comparison)
    && (qualifiedId |> Option.forall (fun id -> catalog.Models |> Array.contains id))

let refreshAndCheckProviderModel (model: Model) (dispatch: Msg -> unit) qualifiedId =
    dispatch RefreshModelCatalog
    let mutable catalog = Unchecked.defaultof<Janus.Host.HostModels>
    let mutable listError = null
    model.Client.TryGetModelCatalog(&catalog, &listError)
    && hostUsesCatalog (Janus.Runtime.ProviderCatalog.ResolvePath()) catalog qualifiedId
