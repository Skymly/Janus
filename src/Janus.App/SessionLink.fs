module Janus.App.SessionLink

open System
open System.IO
open Microsoft.Win32

let private prefix = "janus://session/"

let create id = prefix + Uri.EscapeDataString(id: string)

let tryParse (text: string) =
    if not (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) then None
    else
        let segment = text.Substring(prefix.Length)
        let id = Uri.UnescapeDataString segment
        if String.IsNullOrWhiteSpace id || id = "." || id = ".." || Seq.exists Char.IsControl id
           || not (segment.Equals(Uri.EscapeDataString id, StringComparison.OrdinalIgnoreCase)) then None
        else Some id

// Register only when copying a link, and leave another application's scheme alone.
let registerForCurrentUser () =
    if not (OperatingSystem.IsWindows()) then false
    else
        try
            let exe = Environment.ProcessPath
            let name = "URL:Janus Session"
            use existing = Registry.ClassesRoot.OpenSubKey("janus")
            let occupied =
                match existing with
                | null -> false
                | other -> string (other.GetValue("")) <> name
            if occupied || not (String.Equals(Path.GetFileName exe, "Janus.App.exe", StringComparison.OrdinalIgnoreCase)) then false
            else
                use key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\janus")
                key.SetValue("", name)
                key.SetValue("URL Protocol", "")
                use command = key.CreateSubKey(@"shell\open\command")
                let scripted = Environment.GetEnvironmentVariable("JANUS_FAKE") = "1" || Array.contains "--fake" (Environment.GetCommandLineArgs())
                let fake = if scripted then " --fake" else ""
                command.SetValue("", "\"" + exe + "\"" + fake + " --open-session \"%1\"")
                true
        with _ -> false
