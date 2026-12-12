module Janus.App.ShellLayout

open Avalonia
open Avalonia.Controls
open Avalonia.FuncUI.DSL
open Avalonia.Input

let gridOf (control: Control) =
    let rec walk (current: Control) =
        match current.Parent with
        | :? Grid as grid -> Some grid
        | :? Control as parent -> walk parent
        | _ -> None
    walk control

let paneSplitter column readColumn minimum onWidth =
    let applyWidth (grid: Grid) width =
        if readColumn >= 0 && readColumn < grid.ColumnDefinitions.Count && width > 0. then
            let otherColumn = if readColumn = 0 then 4 else 0
            let otherWidth = grid.ColumnDefinitions[otherColumn].ActualWidth
            let maximum = grid.Bounds.Width - Chrome.minConversationWidth - otherWidth - 6.
            let clamped = max minimum (min width maximum)
            grid.ColumnDefinitions[readColumn].Width <- GridLength(clamped)
            clamped
        else
            0.
    Border.create [
        Grid.column column
        Border.classes [ "splitter-v" ]
        Border.width 3.
        Border.minWidth 3.
        Border.onPointerPressed (fun args ->
            match args.Source with
            | :? IInputElement as source ->
                args.Pointer.Capture(source)
                args.Handled <- true
            | _ -> ())
        Border.onPointerMoved (fun args ->
            if isNull args.Pointer.Captured then
                ()
            else
                match args.Source with
                | :? Control as source ->
                    match gridOf source with
                    | Some grid ->
                        let x = args.GetPosition(grid).X
                        let width =
                            if readColumn = 0 then x
                            else grid.Bounds.Width - x
                        applyWidth grid width |> ignore
                    | None -> ()
                | _ -> ())
        Border.onPointerReleased (fun args ->
            match args.Source with
            | :? Control as source ->
                match gridOf source with
                | Some grid when readColumn >= 0 && readColumn < grid.ColumnDefinitions.Count ->
                    let width = grid.ColumnDefinitions[readColumn].ActualWidth
                    if width > 0. then onWidth width
                | _ -> ()
            | _ -> ()
            args.Pointer.Capture(null)
            args.Handled <- true)
    ]

