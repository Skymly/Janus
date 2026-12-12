module Janus.App.WorkbenchView

open Avalonia.Controls
open Avalonia.FuncUI.DSL
open Janus.Ahp
open Janus.App.Design.Controls
open Janus.App.ShellModel
open Janus.App.ThreadInspectorView

let view (model: Model) (p: Theme.Palette) dispatch (session: Session) (selected: Thread option) changeCount =
    let inspector =
        let active = model.Chrome.WorkspaceOpen && not model.Overlay.SettingsOpen
        let tab = model.Chrome.WorkspaceTab
        let tool =
            match tab with
            | Chrome.Files | Chrome.Terminal | Chrome.Browser when active && not model.Overlay.CommandMenuOpen -> Some tab
            | _ -> None
        let context : WorkspaceToolsPane.Context =
            { Workspaces =
                session.Threads
                |> Seq.map (fun t -> t.Id, t.Workspace)
                |> Map.ofSeq
                |> Map.add "" model.Workspace
              CurrentId = selected |> Option.map (fun t -> t.Id) |> Option.defaultValue ""
              Tool = tool }
        WorkspacePanel.view p tab context active changeCount (SelectWorkspaceTab >> dispatch) (fun () -> dispatch ToggleWorkspace) (fun () ->
            match selected with
            | Some thread -> inspectorChildren model p dispatch thread
            | None -> [ TextBlock.create [ TextBlock.text "选择或创建对话以查看详情。"; TextBlock.foreground p.Muted ] |> iview ])

    inspector
