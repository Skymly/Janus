module Janus.App.ProgramArgs

open System
open System.IO

let parse (args: string[]) =
    let flags, paths =
        args |> Array.partition (fun arg -> arg.StartsWith("--", StringComparison.Ordinal))

    let fake =
        flags |> Array.exists (fun arg -> arg = "--fake")
        || Environment.GetEnvironmentVariable("JANUS_FAKE") = "1"

    let workspace =
        match paths |> Array.tryHead with
        | Some path -> path
        | None -> Directory.GetCurrentDirectory()

    fake, workspace
