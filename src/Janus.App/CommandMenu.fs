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
      { Id = "toggle-workspace"; Title = "Toggle workspace"; Keys = "Ctrl+Alt+B" }
      { Id = "open-changes"; Title = "Open changes · 变更"; Keys = "" }
      { Id = "open-terminal"; Title = "Open terminal · 终端"; Keys = "" }
      { Id = "open-files"; Title = "Open files · 文件"; Keys = "" }
      { Id = "open-browser"; Title = "Open browser · 浏览器"; Keys = "" }
      { Id = "toggle-bottom"; Title = "Toggle bottom slot"; Keys = "Ctrl+J" }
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

let matches (filter: string) (item: Item) =
    let needle = filter.Trim()
    needle = ""
    || item.Title.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0

let filtered filter = catalog |> List.filter (matches filter)

let clampSelection (index: int) (count: int) =
    if count <= 0 then 0
    elif index < 0 then 0
    elif index >= count then count - 1
    else index

let commandGesture = KeyGesture(Key.K, KeyModifiers.Control)
let paletteGesture = KeyGesture(Key.P, KeyModifiers.Control ||| KeyModifiers.Shift)
let settingsGesture = KeyGesture(Key.OemComma, KeyModifiers.Control)
let newThreadGesture = KeyGesture(Key.N, KeyModifiers.Control)
let bottomGesture = KeyGesture(Key.J, KeyModifiers.Control)
let searchThreadsGesture = KeyGesture(Key.F, KeyModifiers.Control ||| KeyModifiers.Shift)

let isCommandMenu (key: Key) (modifiers: KeyModifiers) =
    (key = Key.K && modifiers = KeyModifiers.Control)
    || (key = Key.P && modifiers = (KeyModifiers.Control ||| KeyModifiers.Shift))

let isSettings (key: Key) (modifiers: KeyModifiers) =
    key = Key.OemComma && modifiers = KeyModifiers.Control

let isNewThread (key: Key) (modifiers: KeyModifiers) =
    key = Key.N && modifiers = KeyModifiers.Control

let isSearchThreads (key: Key) (modifiers: KeyModifiers) =
    key = Key.F && modifiers = (KeyModifiers.Control ||| KeyModifiers.Shift)

let isNextThread (key: Key) (modifiers: KeyModifiers) =
    key = Key.Tab && modifiers = KeyModifiers.Control

let isPrevThread (key: Key) (modifiers: KeyModifiers) =
    key = Key.Tab && modifiers = (KeyModifiers.Control ||| KeyModifiers.Shift)

let isToggleBottom (key: Key) (modifiers: KeyModifiers) =
    key = Key.J && modifiers = KeyModifiers.Control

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
