module Janus.App.ExportDocument

open System
open Markdig
open Markdig.Syntax
open Markdig.Syntax.Inlines
open Janus.Ahp
open Janus.App.ExportOptions
open Janus.App.ExportProjection

type Activity = { Label: string; Failed: bool; Details: (string * string) list }
type Part =
    | Message of user: bool * text: string
    | Tasks of string * PlanStep list
    | Activities of Activity list
    | Failure of string

let private activity d item =
    let o = d.Options
    let details =
        [ match item with
          | Reasoning(_,text) -> "text", text
          | ModelAttempt(_,_,data,_,detail) -> "json", data; "text", detail
          | FileChange(_,_,patch,_) when o.Patches && o.Scope = Scope.Trace -> "diff", patch
          | CommandExecution(_,cmd,_,output) when o.Tools -> commandLanguage cmd, cmd; "text", output
          | ToolCall(_,_,_,args,_,output) when o.Tools ->
              if args.TrimStart().StartsWith("{") then "json", args else "text", args
              "text", output
          | Approval(_,_,_,text,_) | Compaction(_,text,_) when o.Tools -> "text", text
          | _ -> () ]
        |> List.filter (snd >> String.IsNullOrWhiteSpace >> not)
    let failed =
        match item with
        | CommandExecution(_,_,CommandStatus.Failed,_) | ModelAttempt(_,_,_,CommandStatus.Failed,_)
        | ToolCall(_,_,_,_,CommandStatus.Failed,_) | FileChange(_,_,_,FileChangeStatus.Declined)
        | Approval(_,_,_,_,ApprovalStatus.Declined) -> true
        | _ -> false
    { Label = summary d item; Failed = failed; Details = details }

// Coalesce only adjacent activities, leaving every narrative anchor in its original position.
let parts d (turn: Turn) =
    seq {
        let pending = ResizeArray<Activity>()
        let flush () = seq {
            if pending.Count > 0 then
                let segment = Activities (List.ofSeq pending)
                pending.Clear()
                yield segment
        }
        for item in turn.Items do
            if includeItem d.Options item then
                match item with
                | UserMessage(_,text) ->
                    yield! flush ()
                    yield Message(true, d.Clean text)
                | AgentMessage(_,text) ->
                    yield! flush ()
                    yield Message(false, d.Clean text)
                | Plan(_,title,steps) ->
                    yield! flush ()
                    yield Tasks(d.Clean title, steps |> List.map (fun s -> { s with Label = d.Clean s.Label }))
                | ToolCall(_,"janus.checks",name,_,CommandStatus.Completed,_) when not d.Options.Tools && name <> "Verification" -> ()
                | _ -> pending.Add(activity d item)
        yield! flush ()
        match turn.Error with Some error -> yield Failure (d.Clean error) | _ -> ()
    }

let groups (activities: Activity list) =
    let rec collect acc = function
        | [] -> List.rev acc
        | first :: rest ->
            let duplicates = rest |> List.takeWhile (fun a -> a.Details.IsEmpty && a = first)
            let label = if duplicates.IsEmpty then first.Label else $"{first.Label} × {duplicates.Length + 1}"
            collect ({ first with Label = label } :: acc) (List.skip duplicates.Length rest)
    collect [] activities

let private pipeline =
    MarkdownPipelineBuilder().DisableHtml().UsePipeTables().UseTaskLists().UseEmphasisExtras().Build()

let private headings (doc: MarkdownDocument) =
    let blocks = doc.Descendants<HeadingBlock>() |> Seq.toArray
    let first = blocks |> Array.fold (fun n block -> min n block.Level) 6
    blocks |> Array.map (fun block -> block, min 6 (4 + block.Level - first))
let private safeUrl (url: string | null) =
    match Uri.TryCreate(url, UriKind.Absolute) with
    | true, NonNull uri when uri.Scheme = "https" || uri.Scheme = "http" -> uri.AbsoluteUri
    | _ -> "#"

let htmlMessage text =
    let doc = Markdown.Parse(text, pipeline)
    for heading,level in headings doc do heading.Level <- level
    for link in (doc :> MarkdownObject).Descendants<LinkInline>() do
        link.Url <- if link.IsImage then "#" else safeUrl link.Url
        link.IsImage <- false
    for link in (doc :> MarkdownObject).Descendants<AutolinkInline>() do link.Url <- safeUrl link.Url
    Markdown.ToHtml(doc, pipeline)

// Only modify parsed headings. In particular, a shell comment in a code fence is not a heading.
let markdownMessage (text: string) =
    let source = text.ReplaceLineEndings("\n")
    let lines = source.Split('\n')
    for block,level in headings (Markdown.Parse(source,pipeline)) do
        let n = block.Line
        let line = lines[n]
        let prefix = String('#', level) + " "
        let offset = min block.Column line.Length
        if block.IsSetext then
            lines[n] <- line.Insert(offset,prefix)
            let last = source[..block.Span.End] |> Seq.filter ((=) '\n') |> Seq.length
            if last > n && last < lines.Length then lines[last] <- ""
        else
            let marker = line.IndexOf('#')
            if marker >= 0 && marker + block.Level <= line.Length then
                lines[n] <- line[..marker-1] + prefix + line.Substring(marker + block.Level).TrimStart()
    String.concat "\n" lines

let role user = if user then "用户" else "Janus"

let taskLabel (step: PlanStep) =
    let suffix =
        match step.Status with
        | PlanStepStatus.Completed | PlanStepStatus.Pending -> ""
        | other -> "（" + status (string other) + "）"
    step.Label.ReplaceLineEndings(" ") + suffix
