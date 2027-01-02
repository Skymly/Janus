module Janus.App.ComposerActions

open System
open System.Threading
open System.Threading.Tasks
open Elmish
open Janus.App.ComposerMenu
open Janus.App.ShellModel
open Janus.App.ShellQueries
open Janus.App.ShellServices

let private scope model =
    model.SelectedSessionId |> Option.bind model.Client.Snapshot.TrySession |> Option.map (fun s -> s.Id, s.Workspace)

let current model = model.Composer.Menu |> Option.filter (fun menu -> Some menu.Scope = scope model)

let suggestions model menu = rows menu model.Client.Snapshot.Sessions model.Catalog.Knowledge

// Elmish disposes the subscription when its menu, directory or session changes.
let fileSubscriptions model : Sub<Msg> =
    match current model with
    | Some { Files = Loading (request, directory); Scope = (id, _) } ->
        let subscribe dispatch =
            let source = new CancellationTokenSource()
            let token = source.Token
            Task.Run(fun () ->
                let result =
                    try Available (model.Client.MentionFiles(id, directory, token), directory)
                    with _ -> Unavailable
                if not token.IsCancellationRequested then dispatch (MentionFilesLoaded(request, result)))
            |> ignore
            { new IDisposable with
                member _.Dispose() = source.Cancel(); source.Dispose() }
        [ [ "mention-files"; string request ], subscribe ]
    | _ -> []

let private filesFor (query: Query) files =
    let slash = query.Term.LastIndexOf('/')
    let directory = if slash > 0 then query.Term[..slash - 1] else ""
    match files with
    | Available (result, "") when not result.Truncated -> files
    | Available (_, path) | Loading (_, path) when path = directory -> files
    | _ -> Loading (Guid.NewGuid(), directory)

let show (query: Query option) model =
    match query, scope model with
    | Some query, Some owner ->
        let previous = current model
        let sameKind = previous |> Option.filter (fun m -> m.Query.Kind = query.Kind)
        let openMenu files =
            let menu = { Scope = owner; Query = query; Index = 0; Files = files }
            { model with Composer.Menu = Some menu }
        match query.Kind, sameKind with
        | _, Some m when m.Query = query -> model, Cmd.none
        | Mentions, previous ->
            let files = previous |> Option.map (fun m -> m.Files) |> Option.defaultValue NotRequested
            openMenu (filesFor query files), Cmd.none
        | _, Some m -> openMenu m.Files, Cmd.none
        | (Skills | QuickSkill), None -> refreshKnowledge (openMenu NotRequested), Cmd.none
        | Commands, None -> openMenu NotRequested, Cmd.none
    | _ -> { model with Composer.Menu = None }, Cmd.none

let edit text caret model =
    if model.Composer.Text = text && (model.Composer.Menu |> Option.forall (fun m -> m.Query.Kind = QuickSkill)) then
        model, Cmd.none
    else
        let previous = current model |> Option.map (fun menu -> menu.Query)
        let query = parseEdit model.Composer.Text previous text caret
        show query { model with Composer.Text = text }

let loaded token files model =
    match current model with
    | Some ({ Files = Loading (pending, _) } as menu) when token = pending ->
        { model with Composer.Menu = Some { menu with Files = files } }, Cmd.none
    | _ -> model, Cmd.none

let move delta model =
    match current model with
    | None -> model, Cmd.none
    | Some menu ->
        let index = CommandMenu.clampSelection (menu.Index + delta) (suggestions model menu).Length
        { model with Composer.Menu = Some { menu with Index = index } }, Cmd.none

let accept choice model =
    match current model with
    | Some menu when suggestions model menu |> List.exists (fun row -> row.Choice = choice) ->
        let text = model.Composer.Text
        let query = menu.Query
        let closed = { model with Composer.Menu = None }
        let insert (draft, caret) =
            { closed with Composer.Text = draft }, Cmd.ofEffect (fun _ -> focusComposerAt caret)
        match choice with
        | Run id ->
            { closed with Composer.Text = text[query.Finish..] }, Cmd.ofMsg (RunCommand id)
        | PickSkill ->
            // Leave the first line exclusively for the skill ID, even when filtering it later.
            let suffix = text[query.Finish..]
            let next = { closed with Composer.Text = "/skill " + (if suffix = "" then "" else "\n" + suffix) }
            let opened, cmd = show (parse next.Composer.Text 7) next
            opened, Cmd.batch [ cmd; Cmd.ofEffect (fun _ -> focusComposerAt 7) ]
        | UseSkill id ->
            let draft = selectSkill text query id
            insert (draft, draft.Length)
        | File path ->
            let value = if path |> Seq.exists Char.IsWhiteSpace then "@\"" + path + "\"" else "@" + path
            insert (replace text query value)
        | Conversation id ->
            match model.Client.FindSession id, model.Client.MentionExcerpt id with
            | null, _ | _, null -> notifyFailure "对话已不可用，未插入引用。" model, Cmd.none
            | session, excerpt ->
                let reference = "@[对话: " + session.Title + "](" + id + ")"
                let value = if excerpt = "" then reference else reference + "\n" + excerpt + "\n"
                insert (replace text query value)
    | _ -> model, Cmd.none
