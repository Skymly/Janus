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

let parentLocation (location: string) =
    match Path.GetDirectoryName location with
    | parent when String.IsNullOrEmpty parent -> "."
    | parent -> nonNull parent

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

let private raster root relative =
    try Some (ArtifactPreview.Render(root,relative))
    with _ -> None

let private setBitmap (image: Image) (preview: PreviewImage option) =
    match image.Source with
    | :? IDisposable as old -> old.Dispose()
    | _ -> ()
    image.Source <- null
    image.IsVisible <- false
    match preview with
    | None -> ()
    | Some value ->
        try
            use stream = new MemoryStream(value.Png)
            image.Source <- new Imaging.Bitmap(stream)
            image.IsVisible <- true
        with _ -> ()

/// Mounted only for the most recent completed result. Each attachment owns one bitmap.
type Thumbnail() as this =
    inherit Image(Stretch = Stretch.Uniform, MaxHeight = 320., IsVisible = false)
    static let sourceFile = AvaloniaProperty.Register<Thumbnail,(string * string * string) option>("SourceFile", None)
    let mutable mounted = false
    let mutable request = 0
    let reload () =
        request <- request + 1
        let version = request
        setBitmap this None
        match this.GetValue sourceFile with
        | Some(root,path,_) when mounted ->
            task {
                let! image = Task.Run(fun () -> raster root path)
                Dispatcher.UIThread.Post(fun () -> if version = request then setBitmap this image)
            } |> ignore
        | _ -> ()
    do this.PropertyChanged.Add(fun change -> if change.Property = sourceFile then reload ())
    static member SourceFileProperty = sourceFile
    override _.OnAttachedToVisualTree e =
        base.OnAttachedToVisualTree e
        mounted <- true
        reload ()
    override _.OnDetachedFromVisualTree e =
        mounted <- false
        reload ()
        base.OnDetachedFromVisualTree e

type Pane(root: string) as this =
    inherit Grid(RowDefinitions = RowDefinitions("Auto,*,Auto"))

    let up = Button(Content = Icons.native Icons.up)
    let refresh = Button(Content = Icons.native Icons.refresh)
    let pathLabel = TextBlock(VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis)
    let rows = ListBox()
    let previewBox = TextBox(IsReadOnly = true, AcceptsReturn = true, FontFamily = Theme.mono,
                             FontSize = 12., TextWrapping = TextWrapping.NoWrap)
    let status = TextBlock(TextWrapping = TextWrapping.Wrap, Margin = Thickness(8.))
    let image = Image(Stretch = Stretch.Uniform, IsVisible = false)
    let toggle = Button(Content = "源码", IsVisible = false)
    let mutable lastToken = Guid.Empty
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
        setBitmap image None
        toggle.IsVisible <- false
        rows.IsVisible <- false
        previewBox.IsVisible <- false
        status.Text <- "正在读取…"
        status.IsVisible <- true
        task {
            let! result, graphic = Task.Run(fun () ->
                let contents = read root relative
                let bitmap =
                    match contents with
                    | Ok (Text _ | Binary) when ArtifactPreview.Supports relative -> raster root relative
                    | _ -> None
                contents, bitmap)
            Dispatcher.UIThread.Post(fun () ->
                if request = generation then
                    setBitmap image graphic
                    match result with
                    | Ok (Directory entries) ->
                        rows.ItemsSource <- entries
                        rows.IsVisible <- true
                        status.Text <- "文件夹为空"
                        status.IsVisible <- entries.Length = 0
                    | Ok (Text (content, truncated)) ->
                        previewBox.Text <- content
                        previewBox.CaretIndex <- 0
                        previewBox.IsVisible <- not image.IsVisible
                        toggle.Content <- "源码"
                        toggle.IsVisible <- image.IsVisible
                        status.Text <-
                            if truncated then "源码只显示前 64 KiB"
                            elif ArtifactPreview.Supports relative && graphic.IsNone then "无法安全预览，已显示源码。"
                            else ""
                        status.IsVisible <- status.Text <> ""
                    | Ok Binary ->
                        status.Text <- "此文件没有可用的安全预览。"
                        status.IsVisible <- not image.IsVisible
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
        rows.Classes.Add "file-list"
        Design.Controls.bindTextTone status "TextMuted" |> ignore
        let bar = DockPanel(Margin = Thickness(0.))
        let barFrame = Border(Padding = Thickness(8., 5.), BorderThickness = Thickness(0., 0., 0., 1.), Child = bar)
        Design.Controls.bindBrush barFrame Border.BorderBrushProperty "BorderHairline" |> ignore
        for button, hint, dock in [up, "上一级", Dock.Left; refresh, "刷新", Dock.Right] do
            button.Classes.Add "btn-icon"
            ToolTip.SetTip(button, hint)
            Automation.AutomationProperties.SetName(button, hint)
            DockPanel.SetDock(button, dock)
            bar.Children.Add button
        toggle.Classes.Add "btn-ghost"
        Automation.AutomationProperties.SetName(toggle, "切换源码和预览")
        toggle.Click.Add(fun _ ->
            image.IsVisible <- not image.IsVisible
            previewBox.IsVisible <- not image.IsVisible
            toggle.Content <- if image.IsVisible then "源码" else "预览")
        DockPanel.SetDock(toggle, Dock.Right)
        bar.Children.Add toggle
        bar.Children.Add pathLabel
        up.Click.Add(fun _ -> load (parentLocation location))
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
                                    Padding = Thickness(8., 5.),
                                    HorizontalAlignment = HorizontalAlignment.Stretch,
                                    HorizontalContentAlignment = HorizontalAlignment.Left)
                button.Classes.Add "nav-row"
                Automation.AutomationProperties.SetName(button, entry.Name)
                button.Click.Add(fun _ -> load entry.RelativePath)
                button :> (Control | null)
            | _ -> null)
        ScrollViewer.SetHorizontalScrollBarVisibility(previewBox, Primitives.ScrollBarVisibility.Auto)
        Grid.SetRow(rows, 1)
        Grid.SetRow(previewBox, 1)
        Grid.SetRow(image, 1)
        Grid.SetRow(status, 2)
        for child in [barFrame :> Control; rows; previewBox; image; status] do this.Children.Add child
        load "."

    member _.Navigate(relative, token) =
        if token <> lastToken && MarkdownView.validWorkspacePath relative then
            lastToken <- token
            load relative

    interface IDisposable with
        member _.Dispose() =
            generation <- generation + 1
            setBitmap image None
