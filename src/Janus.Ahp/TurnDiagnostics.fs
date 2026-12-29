module Janus.Ahp.TurnDiagnostics

open System.Text.RegularExpressions
open System.Text.Json

// A missing measurement is distinct from a provider reporting zero. Preserve
// that distinction even when the directory projection discards all Items.
let usageCoverage (turn: Turn) =
    let mutable any = false
    let mutable finished = false
    let mutable input, output, cached = true, true, true
    for item in turn.Items do
        match item with
        | ModelAttempt(_,phase,data,_,_) ->
            any <- true
            if phase = "Completed" || phase = "Recovered" then
                finished <- true
                let json = try JsonElement.Parse data with :? JsonException -> JsonElement()
                let known (field:string) =
                    let mutable value = JsonElement()
                    let mutable n = 0L
                    json.ValueKind = JsonValueKind.Object && json.TryGetProperty(field,&value) &&
                    value.ValueKind = JsonValueKind.Number && value.TryGetInt64(&n) && n >= 0L
                input <- input && known "Input"
                output <- output && known "Output"
                cached <- cached && known "Cached"
        | _ -> ()
    if any && not finished then false,false,false else input,output,cached

let emptyUsage : UsageTotals =
    { Input=0L; Output=0L; Cached=0L; Reported=false; Complete=true; CacheComplete=true }

let addUsage (a:UsageTotals) (b:UsageTotals) =
    { Input=a.Input + b.Input; Output=a.Output + b.Output; Cached=a.Cached + b.Cached
      Reported=a.Reported || b.Reported; Complete=a.Complete && b.Complete
      CacheComplete=a.CacheComplete && b.CacheComplete }

let sumUsage (turns: Turn list) =
    turns |> List.fold (fun total turn ->
        match turn.Usage with
        | None -> { total with Complete=false; CacheComplete=false }
        | Some u ->
            let input,output,cached = usageCoverage turn
            addUsage total { Input=u.InputTokens; Output=u.OutputTokens; Cached=u.CachedInputTokens
                             Reported=true; Complete=input && output; CacheComplete=input && cached }) emptyUsage

let sessionUsage (snapshot:HostState) (session:Session) =
    match snapshot.UsageOutsidePage.TryFind session.Id with
    | Some page when page.DirectoryOnly -> page.Totals
    | Some page -> addUsage page.Totals (sumUsage session.Turns)
    | None -> sumUsage session.Turns

let redact (text: string) =
    let scrub pattern (replacement: string) input =
        Regex.Replace(input, pattern, replacement, RegexOptions.IgnoreCase, System.TimeSpan.FromMilliseconds 100.)
    try
        text.Substring(0, min text.Length 4096)
        |> scrub @"(?:https?|wss?)://\S+" "[链接已隐藏]"
        |> scrub @"(?:authorization|api[_-]?key|password|token|secret|bearer|cookie)\b.*" "[凭据已隐藏]"
        |> scrub @"(?:[A-Z]:[\\/]|/(?:home|Users|tmp)/)[^\r\n]*" "[路径已隐藏]"
        |> scrub @"\b(?:sk-|ghp_)[\w-]+" "[凭据已隐藏]"
    with :? RegexMatchTimeoutException -> "技术详情已隐藏"
