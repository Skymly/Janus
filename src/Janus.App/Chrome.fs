module Janus.App.Chrome

open Avalonia.Input
open Janus.Ahp

let minRailWidth = 200.
let minWorkspaceWidth = 300.
let defaultRailWidth = 248.
let defaultWorkspaceWidth = 400.
let minConversationWidth = 520.

type WorkspaceTab =
    | Changes
    | Files
    | Plan
    | Browser

type CenterView =
    | Dialog
    | Trace

let tools = [ Changes; Files; Plan; Browser ]

let modeShell = "模式"

let tabLabel tab =
    match tab with
    | Changes -> "变更"
    | Files -> "文件"
    | Plan -> "计划"
    | Browser -> "浏览器"

type State =
    { RailOpen: bool
      WorkspaceOpen: bool
      BottomOpen: bool
      RailWidth: float
      WorkspaceWidth: float
      WorkspaceTab: WorkspaceTab
      WorkspaceTabExplicit: bool
      CenterView: CenterView
      WindowWidth: float
      WindowHeight: float
      CompactRailOpen: bool
      ConsoleHeight: float }

let defaults =
    { RailOpen = true
      WorkspaceOpen = false
      BottomOpen = false
      RailWidth = defaultRailWidth
      WorkspaceWidth = defaultWorkspaceWidth
      WorkspaceTab = Files
      WorkspaceTabExplicit = false
      CenterView = Dialog
      WindowWidth = 1360.
      WindowHeight = 840.
      CompactRailOpen = false
      ConsoleHeight = 220. }

let effectiveConsoleHeight (state: State) =
    if state.BottomOpen then min state.ConsoleHeight (max 120. (state.WindowHeight - 436.))
    else 0.

let shortCanvas state = state.WindowHeight - effectiveConsoleHeight state < 720.

let toggleRail (state: State) =
    { state with RailOpen = not state.RailOpen }

let compactRail width = width < minRailWidth + minConversationWidth + 6.
let compactWorkspace width = width < minWorkspaceWidth + minConversationWidth + 3.

let visibleWidths windowWidth (state: State) =
    let panel =
        if state.WorkspaceOpen then
            min state.WorkspaceWidth (max minWorkspaceWidth (windowWidth - minConversationWidth - 3.))
        else 0.
    let available = windowWidth - panel - minConversationWidth - 6.
    let rail = if state.RailOpen && available >= minRailWidth then min state.RailWidth available else 0.
    rail, panel

let toggleWorkspace (state: State) =
    { state with WorkspaceOpen = not state.WorkspaceOpen }

let toggleBottom (state: State) =
    { state with BottomOpen = not state.BottomOpen }

let private clamp width minimum =
    if width < minimum then minimum else width

let setRailWidth width (state: State) =
    { state with RailWidth = clamp width minRailWidth }

let setWorkspaceWidth width (state: State) =
    { state with WorkspaceWidth = clamp width minWorkspaceWidth }

type Header =
    { Title: string
      Mode: string
      Workspace: string
      Empty: bool }

let header (session: Session option) =
    match session with
    | None -> { Title = ""; Mode = ""; Workspace = ""; Empty = true }
    | Some t -> { Title = t.Title; Mode = t.Mode; Workspace = t.Workspace; Empty = false }

let headerLine (shown: Header) modeLabel =
    if shown.Empty then ""
    else modeShell + " · " + modeLabel + " · " + shown.Workspace


let private has (flag: KeyModifiers) (modifiers: KeyModifiers) =
    modifiers &&& flag = flag

let isToggleRail (key: Key) (modifiers: KeyModifiers) =
    key = Key.B
    && has KeyModifiers.Control modifiers
    && not (has KeyModifiers.Alt modifiers)
    && not (has KeyModifiers.Shift modifiers)

let isToggleWorkspace (key: Key) (modifiers: KeyModifiers) =
    key = Key.B
    && has KeyModifiers.Control modifiers
    && has KeyModifiers.Alt modifiers
    && not (has KeyModifiers.Shift modifiers)

let consoleHeight windowHeight requested =
    let maximum = max 120. (min 420. (windowHeight * 0.45))
    System.Math.Clamp(requested, 120., maximum)
