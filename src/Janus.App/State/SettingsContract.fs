module Janus.App.SettingsContract

open Janus.Runtime
open Janus.Host

type Section = General | Sidebar | Models | Providers | Customizations | Shortcuts | Monitor

type CustomizationReview =
    { SessionId: string
      Workspace: string
      DefinitionId: string
      ConfigHash: string
      Preview: string }

type Action =
    | SupportEvent of Support.Action
    | SelectSection of Section
    | Close
    | CopyBuildText of string
    | SetTheme of Theme.Mode
    | SetDefaultMode of string
    | SetEnterToSend of bool
    | SetWorkspaceGrouping of bool
    | SetSortOrder of SessionRail.SortOrder
    | ToggleCompactRail
    | ToggleRecentSection
    | ToggleForks
    | SetVisibleProperties of Set<SessionRail.RowProperty>
    | ToggleArchivedView
    | ResetRailView
    | RefreshModels
    | SetModelRoute of role: string * id: string option
    | RefreshCustomizations
    | PickPluginFolder of KnowledgeScope
    | EnablePlugin of PluginInfo * bool
    | UseSkill of id: string
    | ReviewMcp of McpDefinitionInfo
    | TrustMcp of McpDefinitionInfo * bool
    | EnableMcp of McpDefinitionInfo * bool
    | OverrideMcp of name: string * McpOverride
    | OpenCustomizationsDirectory of workspace: bool
    | EditMcpCredential of McpDefinitionInfo * variable: string
    | ForgetMcpCredential of McpDefinitionInfo * variable: string
    | ReviewHook of HookInfo
    | TrustHook of HookInfo * bool
    | OverrideHook of name: string * HookOverride
