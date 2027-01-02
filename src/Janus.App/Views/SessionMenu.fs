module Janus.App.SessionMenu

open System
open Avalonia.Controls
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Janus.App.Design.Controls
open Janus.App.ShellModel

let items id title workspace dispatch : IView list =
    let action label enabled msg =
        MenuItem.create [
            automationName<MenuItem> label
            MenuItem.header label
            MenuItem.isEnabled enabled
            MenuItem.onClick ((fun _ -> dispatch msg), SubPatchOptions.OnChangeOf msg)
        ] |> iview
    let group label children =
        MenuItem.create [
            automationName<MenuItem> label
            MenuItem.header label
            MenuItem.viewItems children
        ] |> iview
    let hasWorkspace = not (String.IsNullOrWhiteSpace workspace)
    [ group Strings.menuCopy [
          action Strings.copyLink true (CopySessionLink id)
          action Strings.copyWorkspace hasWorkspace (CopyText workspace)
          action Strings.copySessionId true (CopyText id)
          action Strings.copyTitle true (CopyText (Strings.displaySessionTitle title))
      ]
      group Strings.menuExport [
          for format in SessionExport.formats do
              let name, _ = SessionExport.description format
              action (Strings.exportAs name) true (ExportSession(id, format))
          Separator.create [] |> iview
          action Strings.exportCustom true (CustomizeExport id)
      ]
      action Strings.openWorkspace hasWorkspace (OpenSessionWorkspace id) ]
