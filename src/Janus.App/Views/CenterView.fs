module Janus.App.CenterView

open Avalonia.Controls
open Avalonia.FuncUI.DSL
open Janus.App.Design.Controls
open Janus.Ahp
open Janus.App.ShellModel

// Mount each projection on first use. Keep its visual tree only for the selected Session.
// The controls own selection and scroll state, the Host owns both projections' data.
let private projection () =
    let mutable previous = None
    fun visible source dispatch key draw ->
        match previous with
        | Some (snapshot, send, oldKey, view) when obj.ReferenceEquals(snapshot,source)
                                                 && obj.ReferenceEquals(send,dispatch) && oldKey = key -> Some view
        | None when not visible -> None
        | _ ->
            let view = draw ()
            previous <- Some (source, dispatch, key, view)
            Some view

let create () =
    let mutable current = None
    let mutable dialog = projection ()
    let mutable trace = projection ()
    fun (model: Model) palette dispatch (selected: Session option) ->
        if model.SelectedSessionId <> current then
            current <- model.SelectedSessionId
            dialog <- projection ()
            trace <- projection ()
        let showDialog = model.Chrome.CenterView = Chrome.Dialog
        let tick =
            selected |> Option.bind _.ActiveTurn |> Option.map (fun _ -> model.RailUi.NowUtcMs)
        let key =
            model.Timeline.ExpandedBeats, model.Timeline.ExpandedItems, model.Workspace,
            model.Preferences.Mode, model.Preferences.ThemeMode, model.Preferences.EnterToSend, tick
        let body =
            dialog showDialog model.Client.Snapshot dispatch key (fun () ->
                ConversationView.conversation model palette dispatch selected)
        let details =
            let source = selected |> Option.map box |> Option.defaultValue null
            trace (not showDialog) source dispatch (model.Timeline.TraceFilter, model.Preferences.ThemeMode) (fun () ->
                TraceView.view model palette dispatch selected)
        Grid.create [
            Grid.children [
                Border.create [
                    Border.isVisible showDialog
                    match body with Some v -> Border.child v | _ -> ()
                ]
                Border.create [
                    Border.isVisible (not showDialog)
                    match details with Some v -> Border.child v | _ -> ()
                ]
            ]
        ] |> iview
