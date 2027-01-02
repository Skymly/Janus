module Janus.App.ComposerMenuView

open Avalonia
open Avalonia.Controls
open Avalonia.FuncUI.Builder
open Avalonia.FuncUI.DSL
open Avalonia.Input
open Avalonia.Layout
open Avalonia.Media
open Avalonia.Threading
open Janus.App.ComposerMenu
open Janus.App.Design.Controls
open Janus.App.ShellModel

type Selection = Closed | LoadingFiles | NoMatch | Selected of Choice

let private presentation row =
    match row.Choice with
    | Run _ | PickSkill -> Icons.keyboard, "执行命令 · " + row.Label
    | File path -> Icons.file, "引用文件 · " + path
    | Conversation id -> Icons.turnsGlyph, "引用对话 · " + row.Label + " · " + id
    | UseSkill id -> Icons.customizationsGlyph, "选择 Skill · " + id

let private button (p: Theme.Palette) dispatch index i row =
    let icon, name = presentation row
    let active = i = index
    Button.create [
        Button.classes [ if active then "nav-row-active" else "nav-row" ]
        Button.horizontalAlignment HorizontalAlignment.Stretch
        Button.horizontalContentAlignment HorizontalAlignment.Stretch
        Button.padding (Thickness(8., 5.))
        Button.focusable false
        automationName<Button> name
        Control.tip (row.Label + " · " + row.Detail)
        Button.onClick ((fun _ -> dispatch (AcceptCompletion row.Choice)), SubPatchOptions.OnChangeOf row.Choice)
        if active then
            Button.onLoaded (fun e ->
                match e.Source with
                | :? Button as b -> Dispatcher.UIThread.Post(fun () -> b.BringIntoView())
                | _ -> ())
        Button.content (Grid.create [
            Grid.columnDefinitions "Auto,*,Auto"
            Grid.columnSpacing 8.
            Grid.children [
                Icons.viewSemanticSized 14. icon p.Muted |> iview
                TextBlock.create [
                    Grid.column 1
                    TextBlock.text row.Label
                    TextBlock.fontSize Theme.typeScaleControl.Size
                    TextBlock.foreground p.Text
                    TextBlock.textTrimming TextTrimming.CharacterEllipsis
                ] |> iview
                TextBlock.create [
                    Grid.column 2
                    TextBlock.maxWidth 230.
                    TextBlock.text row.Detail
                    TextBlock.verticalAlignment VerticalAlignment.Center
                    TextBlock.fontSize Theme.typeScaleCaption.Size
                    TextBlock.foreground p.Muted
                    TextBlock.textTrimming TextTrimming.CharacterEllipsis
                ] |> iview
            ]
        ])
    ] |> View.withKey (sprintf "%s:%b" name active) |> iview

let view model (p: Theme.Palette) dispatch =
    match ComposerActions.current model with
    | None -> [], Closed
    | Some menu ->
        let rows = ComposerActions.suggestions model menu
        let index = CommandMenu.clampSelection menu.Index rows.Length
        let selected =
            match menu.Files, rows |> List.tryItem index with
            | Loading _, _ -> LoadingFiles
            | _, Some row -> Selected row.Choice
            | _, None -> NoMatch
        let title, empty, close =
            match menu.Query.Kind with
            | Commands -> "内置命令", "没有匹配的命令", "关闭命令列表"
            | Mentions -> "工作区文件和其他对话", "没有匹配的文件或对话", "关闭引用列表"
            | Skills | QuickSkill ->
                "可用 Skill", defaultArg model.Catalog.KnowledgeError "没有匹配的 Skill，可在 Customizations 中添加或重载。", "取消选择 Skill"
        let status =
            match menu.Files with
            | Loading _ -> Some "正在查找工作区文件…"
            | Unavailable -> Some "无法读取工作区文件"
            | Available (result, _) when result.Truncated ->
                Some "仅搜索了部分文件，请输入工作区相对目录缩小范围，例如 @src/"
            | _ when rows.IsEmpty -> Some empty
            | _ -> None
        let hint =
            match selected with
            | Selected _ -> "    ↑ ↓ 选择 · Enter / Tab 确认 · Esc 关闭"
            | _ -> "    Enter / Tab / Esc 关闭"
        let panel =
            Border.create [
                Border.horizontalAlignment HorizontalAlignment.Stretch
                Border.maxWidth 760.
                Border.margin (Thickness(24., 2.))
                Border.background p.SurfaceOverlay
                Border.borderBrush p.BorderSubtle
                Border.borderThickness (Thickness 1.)
                Border.cornerRadius Theme.RadiusLg
                Border.padding 8.
                Border.classes [ "shadow-overlay" ]
                Border.child (StackPanel.create [
                    StackPanel.spacing 2.
                    StackPanel.children [
                        DockPanel.create [
                            DockPanel.children [
                                Button.create [
                                    DockPanel.dock Dock.Right
                                    Button.classes [ "btn-icon" ]
                                    Button.height 24.
                                    Button.minWidth 24.
                                    Button.padding (Thickness 2.)
                                    Button.content (Icons.viewSized 12. Icons.close)
                                    Button.focusable false
                                    Control.tip close
                                    automationName<Button> close
                                    Button.onClick (fun _ -> dispatch CloseComposerMenu)
                                ]
                                TextBlock.create [
                                    TextBlock.text (title + hint)
                                    TextBlock.foreground p.Muted
                                    TextBlock.fontSize Theme.typeScaleMicro.Size
                                    TextBlock.margin (Thickness(8., 0.))
                                    TextBlock.verticalAlignment VerticalAlignment.Center
                                    TextBlock.textTrimming TextTrimming.CharacterEllipsis
                                ]
                            ]
                        ] |> iview
                        if not rows.IsEmpty then
                            ScrollViewer.create [
                                ScrollViewer.maxHeight (if Chrome.shortCanvas model.Chrome then 112. else 220.)
                                ScrollViewer.content (StackPanel.create [
                                    StackPanel.children (rows |> List.mapi (button p dispatch (if selected = LoadingFiles then -1 else index)))
                                ])
                            ] |> iview
                        match status with
                        | Some message ->
                            TextBlock.create [
                                TextBlock.text message
                                TextBlock.foreground p.Muted
                                TextBlock.fontSize Theme.typeScaleCaption.Size
                                TextBlock.margin (Thickness(8., 4.))
                                TextBlock.textWrapping TextWrapping.Wrap
                            ] |> iview
                        | None -> ()
                    ]
                ])
            ] |> iview
        [ panel ], selected

let keyAction menu key modifiers =
    match menu, key, modifiers with
    | Closed, _, _ -> None
    | _, Key.Escape, _ -> Some CloseComposerMenu
    | Selected _, Key.Up, KeyModifiers.None -> Some (MoveComposerSelection -1)
    | Selected _, Key.Down, KeyModifiers.None -> Some (MoveComposerSelection 1)
    | Selected choice, (Key.Tab | Key.Enter), KeyModifiers.None -> Some (AcceptCompletion choice)
    | (LoadingFiles | NoMatch), (Key.Tab | Key.Enter), KeyModifiers.None -> Some CloseComposerMenu
    | _ -> None
