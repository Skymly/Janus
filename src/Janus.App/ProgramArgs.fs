module Janus.App.ProgramArgs

open System
open System.IO

let private defaultWorkspace (appData: string) =
    let path =
        Path.Combine(appData, "Janus", "workspace")
    Directory.CreateDirectory path |> ignore
    let readme = Path.Combine(path, "README.md")
    if not (File.Exists readme) then
        File.WriteAllText(readme, "Janus 0.1 workspace" + Environment.NewLine)
    path

let parseIn appData (args: string[]) =
    let flags, paths =
        args |> Array.partition (fun arg -> arg.StartsWith("--", StringComparison.Ordinal))

    let fake =
        flags |> Array.exists (fun arg -> arg = "--fake")
        || Environment.GetEnvironmentVariable("JANUS_FAKE") = "1"

    let workspace =
        match paths |> Array.tryHead with
        | Some path -> path
        | None -> defaultWorkspace appData

    fake, workspace

let parse args = parseIn (Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)) args
