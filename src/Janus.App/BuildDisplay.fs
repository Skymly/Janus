module Janus.App.BuildDisplay

open System
open Janus.Ahp

let summary (build: JanusBuild) =
    [ "Janus " + build.Version
      if not (String.IsNullOrWhiteSpace build.Configuration) then build.Configuration
      match build.TargetFramework with
      | null | "" -> ()
      | framework -> framework
      if not (String.IsNullOrWhiteSpace build.Branch) then "分支 " + build.Branch ]
    |> String.concat " · "

let details (build: JanusBuild) =
    if String.IsNullOrWhiteSpace build.Commit then summary build
    else summary build + "\n提交 " + build.Commit

let differs (client: JanusBuild) (host: JanusBuild) =
    // The same commit can be built from different branches or a detached HEAD.
    let different (a: string | null) (b: string | null) =
        not (String.IsNullOrWhiteSpace a || String.IsNullOrWhiteSpace b)
        && not (String.Equals(a, b, StringComparison.OrdinalIgnoreCase))
    different client.Commit host.Commit
    || different client.Version host.Version
    || different client.Configuration host.Configuration
    || different client.TargetFramework host.TargetFramework
