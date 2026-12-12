module Janus.App.Chrome

open Avalonia.Input
open Janus.Ahp

let minRailWidth = 180.
let minWorkspaceWidth = 260.
let defaultRailWidth = 280.
let defaultWorkspaceWidth = 360.
let minConversationWidth = 540.

type WorkspaceTab =
    | Home
    | Changes
    | Terminal
    | Files
    | Browser
    | Plan
    | Thread

let tools = [ Changes; Terminal; Files; Browser ]

let modeShell = "模式"

let tabLabel tab =
    match tab with
    | Home -> "工作面板"
    | Changes -> "变更"
    | Terminal -> "终端"
    | Files -> "文件"
    | Browser -> "浏览器"
    | Plan -> "计划"
    | Thread -> "对话"

type State =
    { RailOpen: bool
      WorkspaceOpen: bool
      BottomOpen: bool
      RailWidth: float
      WorkspaceWidth: float
      WorkspaceTab: WorkspaceTab
      WindowWidth: float
      CompactRailOpen: bool
      ConsoleHeight: float }

let defaults =
    { RailOpen = true
      WorkspaceOpen = false
      BottomOpen = false
      RailWidth = defaultRailWidth
      WorkspaceWidth = defaultWorkspaceWidth
      WorkspaceTab = Home
      WindowWidth = 1280.
      CompactRailOpen = false
      ConsoleHeight = 210. }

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

let header (thread: Thread option) =
    match thread with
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
    let maximum = max 100. (min 400. (windowHeight * 0.45))
    System.Math.Clamp(requested, 100., maximum)
