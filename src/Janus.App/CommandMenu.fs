module Janus.App.CommandMenu

open System
open Avalonia.Input

type Item =
    { Id: string
      Title: string
      Keys: string }

let catalog =
    [ { Id = "new-thread"; Title = "New thread"; Keys = "Ctrl+N" }
      { Id = "rename-thread"; Title = "Rename thread"; Keys = "Ctrl+Alt+R" }
      { Id = "filter-threads"; Title = "Filter threads"; Keys = "Ctrl+Shift+F" }
      { Id = "toggle-rail"; Title = "Toggle rail"; Keys = "Ctrl+B" }
      { Id = "toggle-workspace"; Title = "Toggle workbench"; Keys = "Ctrl+Alt+B" }
      { Id = "open-changes"; Title = "Open changes · 变更"; Keys = "" }
      { Id = "open-files"; Title = "Open files · 文件"; Keys = "" }
      { Id = "open-plan"; Title = "Open plan · 计划"; Keys = "" }
      { Id = "open-browser"; Title = "Open browser · 浏览器"; Keys = "" }
      { Id = "toggle-bottom"; Title = "Toggle terminal · 终端"; Keys = "Ctrl+J" }
      { Id = "open-trace"; Title = "Open trace · 轨迹"; Keys = "" }
      { Id = "fork-last"; Title = "Fork last completed"; Keys = "" }
      { Id = "rollback-last"; Title = "Rollback last"; Keys = "" }
      { Id = "compact"; Title = "Compact"; Keys = "" }
      { Id = "focus-composer"; Title = "Focus composer"; Keys = "" }
      { Id = "open-settings"; Title = "Open settings"; Keys = "Ctrl+," }
      { Id = "toggle-theme"; Title = "Toggle dark / light theme"; Keys = "" }
      { Id = "toggle-group-workspace"; Title = "Group threads by workspace"; Keys = "" }
      { Id = "toggle-compact-rail"; Title = "Toggle compact thread list"; Keys = "" }
      { Id = "toggle-recent-section"; Title = "Toggle recent threads section"; Keys = "" }
      { Id = "add-workspace"; Title = "Add workspace folder"; Keys = "" }
      { Id = "toggle-archived"; Title = "Toggle archived threads"; Keys = "" } ]

let display item =
    match item.Id with
    | "new-thread" -> "对话", "新建对话"
    | "rename-thread" -> "对话", "重命名对话"
    | "filter-threads" -> "侧栏", "搜索对话"
    | "toggle-rail" -> "工作区", "切换侧栏"
    | "toggle-workspace" -> "工作区", "切换工作台"
    | "open-changes" -> "工作区", "查看变更"
    | "open-files" -> "工作区", "浏览文件"
    | "open-plan" -> "工作区", "查看计划"
    | "open-browser" -> "工作区", "打开浏览器"
    | "toggle-bottom" -> "工作区", "切换终端"
    | "open-trace" -> "对话", "切换到轨迹视图"
    | "fork-last" -> "对话", "从最近一轮 Fork"
    | "rollback-last" -> "对话", "回退最近一轮"
    | "compact" -> "对话", "压缩上下文"
    | "focus-composer" -> "对话", "聚焦输入框"
    | "open-settings" -> "偏好设置", "打开设置"
    | "toggle-theme" -> "偏好设置", "切换主题"
    | "toggle-group-workspace" -> "侧栏", "按工作区分组"
    | "toggle-compact-rail" -> "侧栏", "切换紧凑视图"
    | "toggle-recent-section" -> "侧栏", "显示最近对话"
    | "add-workspace" -> "侧栏", "添加工作区文件夹"
    | "toggle-archived" -> "侧栏", "查看归档对话"
    | _ -> "对话", item.Title

let matches (filter: string) (item: Item) =
    let needle = filter.Trim()
    needle = ""
    || (snd (display item)).Contains(needle, StringComparison.OrdinalIgnoreCase)
    || item.Keys.Contains(needle, StringComparison.OrdinalIgnoreCase)
    || item.Title.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0

let filtered filter =
    catalog |> List.filter (matches filter) |> List.groupBy (display >> fst) |> List.collect snd

let clampSelection (index: int) (count: int) =
    if count <= 0 then 0
    elif index < 0 then 0
    elif index >= count then count - 1
    else index


let isCommandMenu (key: Key) (modifiers: KeyModifiers) =
    (key = Key.K && modifiers = KeyModifiers.Control)
    || (key = Key.P && modifiers = (KeyModifiers.Control ||| KeyModifiers.Shift))

let isSettings (key: Key) (modifiers: KeyModifiers) =
    key = Key.OemComma && modifiers = KeyModifiers.Control

let isNewSession (key: Key) (modifiers: KeyModifiers) =
    key = Key.N && modifiers = KeyModifiers.Control

let isSearchSessions (key: Key) (modifiers: KeyModifiers) =
    key = Key.F && modifiers = (KeyModifiers.Control ||| KeyModifiers.Shift)

let isNextSession (key: Key) (modifiers: KeyModifiers) =
    key = Key.Tab && modifiers = KeyModifiers.Control

let isPrevSession (key: Key) (modifiers: KeyModifiers) =
    key = Key.Tab && modifiers = (KeyModifiers.Control ||| KeyModifiers.Shift)

let isToggleBottom (key: Key) (modifiers: KeyModifiers) =
    (key = Key.J || key = Key.OemTilde) && modifiers = KeyModifiers.Control

let isEscape (key: Key) = key = Key.Escape

let isTogglePin (key: Key) (modifiers: KeyModifiers) =
    key = Key.P && modifiers = (KeyModifiers.Control ||| KeyModifiers.Alt)

let isRename (key: Key) (modifiers: KeyModifiers) =
    key = Key.R && modifiers = (KeyModifiers.Control ||| KeyModifiers.Alt)

let jumpIndex (key: Key) (modifiers: KeyModifiers) =
    if modifiers <> KeyModifiers.Control then None
    else
        match key with
        | Key.D1 -> Some 0
        | Key.D2 -> Some 1
        | Key.D3 -> Some 2
        | Key.D4 -> Some 3
        | Key.D5 -> Some 4
        | Key.D6 -> Some 5
        | Key.D7 -> Some 6
        | Key.D8 -> Some 7
        | Key.D9 -> Some 8
        | _ -> None
