module Janus.App.ComposerMenu

open System
open Janus.Ahp
open Janus.Runtime

type Kind = Commands | Mentions | Skills | QuickSkill
type Query = { Kind: Kind; Start: int; Finish: int; Term: string }
type FileList =
    | NotRequested
    | Loading of Guid * directory: string
    | Available of MentionFileList * directory: string
    | Unavailable
type Menu =
    { Scope: string * string
      Query: Query
      Index: int
      Files: FileList }

type Choice =
    | Run of string
    | PickSkill
    | UseSkill of string
    | File of string
    | Conversation of string

type Row = { Label: string; Detail: string; Choice: Choice }

let quickSkill = { Kind = QuickSkill; Start = 0; Finish = 0; Term = "" }

let private commands =
    [ "new", "new-thread"; "rename", "rename-thread"; "search", "filter-threads"
      "files", "open-files"; "changes", "open-changes"; "plan", "open-plan"
      "terminal", "toggle-bottom"; "trace", "open-trace"; "browser", "open-browser"
      "compact", "compact"; "fork", "fork-last"; "settings", "open-settings"; "theme", "toggle-theme" ]
    |> List.map (fun (name, id) ->
        let item = CommandMenu.catalog |> List.find (fun item -> item.Id = id)
        { Label = "/" + name; Detail = snd (CommandMenu.display item); Choice = Run id })
    |> List.insertAt 1 { Label = "/skill"; Detail = "选择 Skill"; Choice = PickSkill }

let private isCjk ch = ch >= '\u3400' && ch <= '\u9fff'
let private boundary ch = Char.IsWhiteSpace ch || isCjk ch || "，。；：（、！？".Contains(ch)

// Filter on the prefix up to the caret, but replace the entire token.
let parse (text: string) caret =
    let pos = Math.Clamp(caret, 0, text.Length)
    let query kind start finish term = Some { Kind = kind; Start = start; Finish = finish; Term = term }
    let scanFrom index accepts =
        let mutable finish = index
        while finish < text.Length && accepts text[finish] do finish <- finish + 1
        finish
    let tokenEnd () =
        let cjk = pos > 0 && isCjk text[pos - 1]
        scanFrom pos (fun ch ->
            not (Char.IsWhiteSpace ch || ",;:!?()[]{}\"，。；：！？、（）".Contains(ch) || (isCjk ch && not cjk)))
    let quoted = text.AsSpan(0, pos).LastIndexOf("@\"".AsSpan())
    let isQuoteEnd ch = ch = '"' || ch = '\n' || ch = '\r'
    let mutable start = pos
    while start > 0 && not (Char.IsWhiteSpace text[start - 1])
          && not (start < pos && (text[start] = '@' || text[start] = '$') && boundary text[start - 1]) do
        start <- start - 1
    match (if text.StartsWith("/skill", StringComparison.Ordinal) then ComposerBar.skillQuery text[..pos - 1] else None) with
    | Some term ->
        let finish =
            if pos = 6 && text.StartsWith("/skill ", StringComparison.Ordinal) then
                scanFrom 7 (Char.IsWhiteSpace >> not)
            else tokenEnd ()
        query Skills 0 finish term
    | None when quoted >= 0 && (quoted = 0 || boundary text[quoted - 1])
                && not (text[quoted + 2 .. pos - 1] |> Seq.exists isQuoteEnd) ->
        let stop = scanFrom pos (isQuoteEnd >> not)
        let finish = if stop < text.Length && text[stop] = '"' then stop + 1 else stop
        query Mentions quoted finish text[quoted + 2 .. pos - 1]
    | None when start = pos -> None
    | None ->
        let term = text[start + 1 .. pos - 1]
        match text[start] with
        | '/' when start = 0 && not (term.Contains('/') || term.Contains('\\')) ->
            let stop = scanFrom pos Char.IsAsciiLetter
            let word = text[..stop - 1]
            let isCommand = commands |> List.exists (fun row -> row.Label.StartsWith(word, StringComparison.OrdinalIgnoreCase))
            query Commands start (if isCommand then stop else pos) term
        | '@' -> query Mentions start (tokenEnd ()) term
        | '$' when term = "" || not (Char.IsDigit term[0]) -> query Skills start (tokenEnd ()) term
        | _ -> None

// Text that was already after a newly inserted trigger belongs to the draft,
// even when there is no whitespace between the trigger and the next word.
let parseEdit (before: string) (previous: Query option) (text: string) caret =
    let caret = Math.Clamp(caret, 0, text.Length)
    parse text caret
    |> Option.map (fun query ->
        let originalEnd =
            match previous with
            | Some prior when prior.Start = query.Start -> prior.Finish
            | _ -> query.Start
        let limit = originalEnd + text.Length - before.Length
        if limit >= caret && limit < query.Finish && originalEnd <= before.Length
           && text.AsSpan(limit).SequenceEqual(before.AsSpan(originalEnd)) then
            { query with Finish = limit }
        else query)

let rows (menu: Menu) (sessions: Session list) (knowledge: KnowledgeDiscovery option) =
    let term = menu.Query.Term
    let matches (value: string) = value.Contains(term, StringComparison.OrdinalIgnoreCase)
    match menu.Query.Kind with
    | Commands ->
        commands |> List.filter (fun row -> matches row.Label || matches row.Detail)
    | Skills | QuickSkill ->
        ComposerBar.skillSuggestions ("/skill " + term) knowledge
        |> List.map (fun skill -> { Label = "$" + skill.Id; Detail = skill.Description; Choice = UseSkill skill.Id })
    | Mentions ->
        let current, workspace = menu.Scope
        let conversations =
            sessions
            |> List.filter (fun s -> s.Id <> current && not s.Archived && s.Parent.IsNone && (matches s.Title || matches s.Id))
            |> List.sortByDescending (fun s -> s.Workspace = workspace, s.UpdatedAtUtc)
            |> List.truncate 4
            |> List.map (fun s ->
                { Label = s.Title; Detail = "对话 · " + SessionRail.workspaceName s.Workspace s.Mode + " · " + s.Id
                  Choice = Conversation s.Id })
        let files =
            match menu.Files with
            | Available (files, _) ->
                files.Paths |> Seq.filter matches |> Seq.truncate (10 - conversations.Length)
                |> Seq.map (fun path -> { Label = path; Detail = "文件"; Choice = File path }) |> Seq.toList
            | _ -> []
        files @ conversations

let replace (text: string) query (value: string) =
    let suffix = text[query.Finish..]
    let space =
        if value.EndsWith('\n') || (suffix.Length > 0 && (Char.IsWhiteSpace suffix[0] || Char.IsPunctuation suffix[0]))
        then "" else " "
    let left = text[..query.Start - 1] + value + space
    left + suffix, left.Length

let selectSkill (text: string) query id =
    match query.Kind with
    | Skills when text[query.Start] = '$' ->
        ComposerBar.selectSkill id (text.Remove(query.Start, query.Finish - query.Start))
    | Skills ->
        let suffix = text[query.Finish..]
        let separator =
            if suffix.StartsWith("\r\n", StringComparison.Ordinal) then 2
            elif suffix.Length > 0 && Char.IsWhiteSpace suffix[0] then 1
            else 0
        "/skill " + id + "\n" + suffix[separator..]
    | _ -> ComposerBar.selectSkill id text
