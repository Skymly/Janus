module Janus.App.JsonExport

open System
open System.Text.Json
open System.Text.Encodings.Web
open System.Text.Unicode
open Janus.Ahp
open Janus.App.ExportProjection

let private settings =
    JsonSerializerOptions(WriteIndented = true, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
                          PropertyNamingPolicy = JsonNamingPolicy.CamelCase, NewLine = "\n")

let private fields (pairs: (string * obj) list) =
    pairs |> List.filter (function _, (:? string as s) -> s <> "" | _ -> true) |> dict

let private structured (text: string) : obj =
    let trimmed = text.TrimStart()
    if not (trimmed.StartsWith("{") || trimmed.StartsWith("[")) then text
    else
        try JsonElement.Parse text
        with :? JsonException -> text

let private key value = JsonNamingPolicy.SnakeCaseLower.ConvertName(string value)

let private step (d: Export) (step: PlanStep) =
    fields [
        "label", d.Clean step.Label
        "status", key step.Status
        if not d.Options.Share then
            "id", step.Id
            if not step.BlockedBy.IsEmpty then "blockedBy", step.BlockedBy
            match step.Owner with Some v -> "owner", v | _ -> ()
            match step.Note with Some v -> "note", v | _ -> () ]

let private item (d: Export) entry =
    let o = d.Options
    fields [
        if not o.Share then "id", Item.id entry
        match entry with
        | UserMessage(_,text) -> "type", "user_message"; "text", d.Clean text
        | AgentMessage(_,text) -> "type", "agent_message"; "text", d.Clean text
        | Reasoning(_,text) -> "type", "reasoning"; "text", text
        | Plan(_,title,steps) ->
            "type", "plan"
            "title", d.Clean title
            "steps", List.map (step d) steps
        | ModelAttempt(_,phase,data,state,detail) ->
            "type", "model_attempt"
            "phase", phase
            "status", key state
            "metadata", structured data
            "summary", detail
        | CommandExecution(_,cmd,state,output) ->
            "type", "command_execution"
            "status", key state
            if o.Tools then
                "command", cmd
                "output", output
            else "summary", summary d entry
        | FileChange(_,path,patch,state) ->
            "type", "file_change"
            "status", key state
            if not o.Share then "path", path
            if o.Patches then "patch", patch
            else "summary", summary d entry
        | ToolCall(_,server,name,args,state,output) ->
            "type", "tool_call"
            "status", key state
            if not o.Share then
                "server", server
                "name", name
            if o.Tools then
                "arguments", structured args
                "output", structured output
            else "summary", summary d entry
        | Approval(_,aid,kind,detail,state) ->
            "type", "approval"
            "status", key state
            if o.Tools then
                "approvalId", aid
                "kind", kind
                "summary", detail
            else "summary", summary d entry
        | Compaction(_,detail,through) ->
            "type", "compaction"
            if o.Tools then
                "throughTurnId", through
                "summary", detail ]

let private turn (d: Export) (t: Turn) =
    let o = d.Options
    fields [
        if not o.Share then "id", t.Id
        "status", key t.Status
        match t.Error with Some error -> "error", d.Clean error | _ -> ()
        if o.Plan then
            match planProgress t with
            | Some(doneCount,total) -> "planProgress", {| completed = doneCount; total = total |}
            | None -> ()
        if o.Verification then
            match verification t with Some label -> "verification", label | _ -> ()
        if o.Information && not o.Share then
            match t.JanusBuild with Some b -> "build", b.Version | _ -> ()
            match t.Origin with
            | Some origin ->
                "intent", origin.Intent
                match origin.PreviousWorkspace with Some ws -> "previousWorkspace", ws | _ -> ()
            | None -> ()
        match t.Usage with
        | Some u when o.Usage ->
            "usage", fields [
                "inputTokens", u.InputTokens
                "outputTokens", u.OutputTokens
                "cachedInputTokens", u.CachedInputTokens
                "contextTokens", u.ContextTokens
                "elapsedMs", u.ElapsedMs
                "iterations", u.Iterations
                match u.Metrics with
                | Some m when o.Information && not o.Share -> "metrics", m
                | _ -> () ]
        | _ -> ()
        "items", List.map (item d) (List.filter (includeItem o) t.Items) ]

let render (d: Export) =
    let o, s = d.Options, d.Session
    let data = fields [
        "schemaVersion", "1.0"
        "exportedAt", d.Now
        "generator", {| name = "Janus"; version = version |}
        "scope", key o.Scope
        "sharing", o.Share
        "session", fields [
            "title", d.Title
            if o.Information then
                "mode", s.Mode
                match s.WorkMode with Some m -> "workMode", m | _ -> ()
                match s.CreatedAtUtc with Some t -> "createdAt", timestamp t | _ -> ()
                match s.UpdatedAtUtc with Some t -> "updatedAt", timestamp t | _ -> ()
                if not o.Share then
                    "id", s.Id
                    "deepLink", SessionLink.create s.Id
                    "workspace", s.Workspace
                    match s.ForkedFrom with Some id -> "forkedFrom", id | _ -> ()
                    match s.Model with Some model -> "selectedModel", model | _ -> ()
                    match models s with [] -> () | values -> "models", values ]
        if o.Usage then
            "statistics", statistics s
            let u = TurnDiagnostics.sumUsage s.Turns
            if u.Reported then
                "usage", {| inputTokens = u.Input; outputTokens = u.Output; cachedInputTokens = u.Cached
                            complete = u.Complete; cacheComplete = u.CacheComplete
                            elapsedMs = s.Turns |> List.sumBy (fun t -> t.Usage |> Option.map _.ElapsedMs |> Option.defaultValue 0L) |}
        "turns", List.map (turn d) s.Turns ]
    JsonSerializer.Serialize(data, settings) + "\n"
