module Janus.App.UserPreferences

open System
open System.IO
open System.Text.Json
open Janus.Host

type Persisted =
    { Theme: Theme.Mode
      DefaultMode: string
      EnterToSend: bool }

let defaults =
    { Theme = Theme.Dark
      DefaultMode = "coding"
      EnterToSend = true }

[<CLIMutable>]
type PersistedDto =
    { Theme: string | null
      DefaultMode: string | null
      EnterToSend: Nullable<bool> }

let private jsonOptions =
    JsonSerializerOptions(PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, WriteIndented = true)

let defaultPath () =
    Path.Combine(LocalAhp.DefaultDataDirectory, "ui-settings.json")

let private themeFromString (value: string | null) =
    if String.Equals(value, "light", StringComparison.OrdinalIgnoreCase) then Theme.Light
    else Theme.Dark

let private modeFromString (value: string | null) =
    match value with
    | null -> defaults.DefaultMode
    | raw ->
        if String.IsNullOrWhiteSpace raw then defaults.DefaultMode
        else
            let mode = raw.Trim().ToLowerInvariant()
            if List.contains mode SessionRail.modeIds then mode else defaults.DefaultMode

let load (path: string) : Persisted =
    try
        if String.IsNullOrWhiteSpace path || not (File.Exists path) then defaults
        else
            match JsonSerializer.Deserialize<PersistedDto>(File.ReadAllText path, jsonOptions) with
            | null -> defaults
            | dto ->
                { Theme = themeFromString dto.Theme
                  DefaultMode = modeFromString dto.DefaultMode
                  EnterToSend = dto.EnterToSend.GetValueOrDefault(defaults.EnterToSend) }
    with _ ->
        defaults

let save (path: string) (preferences: Persisted) : bool =
    try
        if String.IsNullOrWhiteSpace path then false
        else
            match Path.GetDirectoryName path with
            | null | "" -> ()
            | dir -> Directory.CreateDirectory dir |> ignore
            let dto =
                { Theme = if preferences.Theme = Theme.Dark then "dark" else "light"
                  DefaultMode = preferences.DefaultMode
                  EnterToSend = Nullable preferences.EnterToSend }
            let tempPath = path + ".tmp"
            File.WriteAllText(tempPath, JsonSerializer.Serialize(dto, jsonOptions))
            File.Move(tempPath, path, true)
            true
    with _ ->
        false
