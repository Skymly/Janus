module Janus.App.WorkspaceFiles

open System
open System.IO
open System.Text
open System.Threading.Tasks
open Avalonia
open Avalonia.Controls
open Avalonia.Controls.Templates
open Avalonia.Layout
open Avalonia.Media
open Avalonia.Threading
open Janus.Runtime

type Entry = { Name: string; RelativePath: string; IsDirectory: bool }

type Contents =
    | Directory of Entry array
    | Text of string * truncated: bool
    | Binary

let previewLimit = 64 * 1024

let private preview path =
    use stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite ||| FileShare.Delete)
    let bytes = Array.zeroCreate<byte> (previewLimit + 1)
    let count = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream = false)
    let length = min count previewLimit
    // BOMs must be checked longest first (UTF-32 LE shares the UTF-16 LE prefix).
    let encodings : Encoding list =
        [ UTF32Encoding(false, true, true); UTF32Encoding(true, true, true)
          UnicodeEncoding(false, true, true); UnicodeEncoding(true, true, true); UTF8Encoding(true, true) ]
    let encoding, skip =
        encodings
        |> List.tryPick (fun encoding ->
            let bom = encoding.GetPreamble()
            if bytes.AsSpan(0, length).StartsWith(bom) then Some(encoding, bom.Length) else None)
        |> Option.defaultValue (UTF8Encoding(false, true), 0)
    try
        let chars = Array.zeroCreate<char> (encoding.GetMaxCharCount(length - skip))
        let decoded = encoding.GetDecoder().GetChars(bytes, skip, length - skip, chars, 0, count <= previewLimit)
        let text = String(chars, 0, decoded)
        if text |> Seq.exists (fun ch -> Char.IsControl ch && not (Char.IsWhiteSpace ch)) then Binary
        else Text(text, count > previewLimit)
    with :? DecoderFallbackException -> Binary

let read root relative =
    try
        let path = WorkspacePath.Resolve(root, relative)
        if Directory.Exists(path) then
            DirectoryInfo(path).EnumerateFileSystemInfos()
            |> Seq.map (fun entry ->
                { Name = entry.Name
                  RelativePath = Path.Combine(relative, entry.Name)
                  IsDirectory = entry.Attributes.HasFlag FileAttributes.Directory })
            |> Seq.sortWith (fun a b ->
                let kind = compare b.IsDirectory a.IsDirectory
                if kind = 0 then StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name) else kind)
            |> Seq.toArray |> Directory |> Ok
        else preview path |> Ok
    with ex -> Error ex.Message

type Pane(root: string) as this =
    inherit Grid(RowDefinitions = RowDefinitions("Auto,*,Auto"))

    let up = Button(Content = Icons.native Icons.up)
    let refresh = Button(Content = Icons.native Icons.refresh)
    let pathLabel = TextBlock(VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis)
    let rows = ListBox()
    let previewBox = TextBox(IsReadOnly = true, AcceptsReturn = true, FontFamily = Theme.mono,
                             FontSize = 12., TextWrapping = TextWrapping.NoWrap)
    let status = TextBlock(TextWrapping = TextWrapping.Wrap, Margin = Thickness(8.))
    let mutable location = "."
    let mutable generation = 0

    let load relative =
        generation <- generation + 1
        let request = generation
        location <- relative
        let label = Path.GetRelativePath(root, Path.Combine(root, relative))
        pathLabel.Text <- if label = "." then DirectoryInfo(root).Name else label
        ToolTip.SetTip(pathLabel, Path.Combine(root, label))
        up.IsEnabled <- label <> "."
        rows.IsVisible <- false
        previewBox.IsVisible <- false
        status.Text <- "正在读取…"
        status.IsVisible <- true
        task {
            let! result = Task.Run(fun () -> read root relative)
            Dispatcher.UIThread.Post(fun () ->
                if request = generation then
                    match result with
                    | Ok (Directory entries) ->
                        rows.ItemsSource <- entries
                        rows.IsVisible <- true
                        status.Text <- "文件夹为空"
                        status.IsVisible <- entries.Length = 0
                    | Ok (Text (content, truncated)) ->
                        previewBox.Text <- content
                        previewBox.CaretIndex <- 0
                        previewBox.IsVisible <- true
                        status.Text <- "已显示前 64 KiB"
                        status.IsVisible <- truncated
                    | Ok Binary -> status.Text <- "此文件没有文本预览。"
                    | Error error -> status.Text <- "无法读取：" + error)
        } |> ignore

    do
        pathLabel.FontFamily <- Theme.mono
        pathLabel.FontSize <- Theme.captionSize
        Design.Controls.bindTextTone pathLabel "TextSecondary" |> ignore
        previewBox.Classes.Add "field-input"
        Design.Controls.bindBrush previewBox TextBox.BackgroundProperty "CodeBg" |> ignore
        previewBox.Padding <- Thickness(10.)
        Design.Controls.bindBrush rows ListBox.BackgroundProperty "SurfaceRaised" |> ignore
        Design.Controls.bindBrush rows ListBox.ForegroundProperty "TextPrimary" |> ignore
        Design.Controls.bindTextTone status "TextMuted" |> ignore
        let bar = DockPanel(Margin = Thickness(8., 6.))
        for button, hint, dock in [up, "上一级", Dock.Left; refresh, "刷新", Dock.Right] do
            button.Classes.Add "btn-icon"
            ToolTip.SetTip(button, hint)
            Automation.AutomationProperties.SetName(button, hint)
            DockPanel.SetDock(button, dock)
            bar.Children.Add button
        bar.Children.Add pathLabel
        up.Click.Add(fun _ -> load (Path.GetDirectoryName(location) |> Option.ofObj |> Option.defaultValue "."))
        refresh.Click.Add(fun _ -> load location)
        rows.ItemTemplate <- FuncDataTemplate<obj>(fun data _ ->
            match data with
            | :? Entry as entry ->
                let content = StackPanel(Orientation = Orientation.Horizontal, Spacing = Theme.gap)
                content.Children.Add(Icons.native (if entry.IsDirectory then Icons.folderGlyph else Icons.file))
                let name = TextBlock(Text = entry.Name)
                Design.Controls.bindTextTone name "TextPrimary" |> ignore
                content.Children.Add name
                let button = Button(Content = content,
                                    HorizontalAlignment = HorizontalAlignment.Stretch,
                                    HorizontalContentAlignment = HorizontalAlignment.Left)
                Automation.AutomationProperties.SetName(button, entry.Name)
                button.Click.Add(fun _ -> load entry.RelativePath)
                button :> (Control | null)
            | _ -> null)
        ScrollViewer.SetHorizontalScrollBarVisibility(previewBox, Primitives.ScrollBarVisibility.Auto)
        Grid.SetRow(rows, 1)
        Grid.SetRow(previewBox, 1)
        Grid.SetRow(status, 2)
        for child in [bar :> Control; rows; previewBox; status] do this.Children.Add child
        load "."
