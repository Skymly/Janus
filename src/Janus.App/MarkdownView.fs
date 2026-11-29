module Janus.App.MarkdownView

open System
open System.Text
open Avalonia
open Avalonia.Controls
open Avalonia.Controls.Documents
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Layout
open Avalonia.Media

let private iview (value: IView) = value

type InlineSpan =
    | Text of string
    | Bold of string
    | Italic of string
    | Code of string
    | Link of label: string * url: string

type Block =
    | Heading of level: int * inlines: InlineSpan list
    | Paragraph of inlines: InlineSpan list
    | CodeBlock of lang: string * code: string
    | BulletList of items: InlineSpan list list
    | OrderedList of items: (int * InlineSpan list) list
    | BlockQuote of inlines: InlineSpan list
    | Rule

let parseInlines (input: string) : InlineSpan list =
    if String.IsNullOrEmpty input then
        []
    else
        let len = input.Length
        let spans = ResizeArray<InlineSpan>()
        let buf = StringBuilder()

        let flushText () =
            if buf.Length > 0 then
                spans.Add(Text(buf.ToString()))
                buf.Clear() |> ignore

        let mutable i = 0
        while i < len do
            let ch = input[i]
            if ch = '`' then
                let closeIdx = input.IndexOf('`', i + 1)
                if closeIdx > i + 1 then
                    flushText ()
                    spans.Add(Code(input.Substring(i + 1, closeIdx - i - 1)))
                    i <- closeIdx + 1
                else
                    buf.Append(ch) |> ignore
                    i <- i + 1
            elif ch = '*' && i + 1 < len && input[i + 1] = '*' then
                let closeIdx = input.IndexOf("**", i + 2, StringComparison.Ordinal)
                if closeIdx > i + 2 then
                    flushText ()
                    spans.Add(Bold(input.Substring(i + 2, closeIdx - i - 2)))
                    i <- closeIdx + 2
                else
                    buf.Append("**") |> ignore
                    i <- i + 2
            elif ch = '*' then
                let closeIdx = input.IndexOf('*', i + 1)
                if closeIdx > i + 1 && input[closeIdx - 1] <> ' ' && input[i + 1] <> ' ' then
                    flushText ()
                    spans.Add(Italic(input.Substring(i + 1, closeIdx - i - 1)))
                    i <- closeIdx + 1
                else
                    buf.Append(ch) |> ignore
                    i <- i + 1
            elif ch = '[' then
                let midIdx = input.IndexOf("](", i + 1, StringComparison.Ordinal)
                let endIdx = if midIdx > i then input.IndexOf(')', midIdx + 2) else -1
                if midIdx > i + 1 && endIdx > midIdx + 2 then
                    let label = input.Substring(i + 1, midIdx - i - 1)
                    let url = input.Substring(midIdx + 2, endIdx - midIdx - 2)
                    flushText ()
                    spans.Add(Link(label, url))
                    i <- endIdx + 1
                else
                    buf.Append(ch) |> ignore
                    i <- i + 1
            else
                buf.Append(ch) |> ignore
                i <- i + 1

        flushText ()
        List.ofSeq spans

let private tryParseHeading (line: string) =
    let trimmed = line.TrimStart()
    let mutable hashes = 0
    while hashes < trimmed.Length && hashes < 6 && trimmed[hashes] = '#' do
        hashes <- hashes + 1
    if hashes >= 1 && hashes <= 4 && hashes < trimmed.Length && trimmed[hashes] = ' ' then
        Some(hashes, trimmed.Substring(hashes + 1).Trim())
    else
        None

let private tryParseBullet (line: string) =
    let trimmed = line.TrimStart()
    if trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal) then
        Some(trimmed.Substring(2).Trim())
    else
        None

let private tryParseOrdered (line: string) =
    let trimmed = line.TrimStart()
    let mutable i = 0
    while i < trimmed.Length && Char.IsDigit trimmed[i] do
        i <- i + 1
    if i > 0 && i + 1 < trimmed.Length && (trimmed[i] = '.' || trimmed[i] = ')') && trimmed[i + 1] = ' ' then
        match Int32.TryParse(trimmed.Substring(0, i)) with
        | true, n -> Some(n, trimmed.Substring(i + 2).Trim())
        | _ -> None
    else
        None

let private isRule (line: string) =
    let t = line.Trim()
    t.Length >= 3
    && (t |> Seq.forall ((=) '-') || t |> Seq.forall ((=) '*') || t |> Seq.forall ((=) '_'))

let parseBlocks (markdown: string) : Block list =
    if String.IsNullOrWhiteSpace markdown then
        []
    else
        let normalized = markdown.Replace("\r\n", "\n").Replace("\r", "\n")
        let lines = normalized.Split('\n')
        let blocks = ResizeArray<Block>()
        let mutable i = 0

        let paraBuf = ResizeArray<string>()
        let flushPara () =
            if paraBuf.Count > 0 then
                let joined = String.Join("\n", paraBuf).Trim()
                if joined <> "" then
                    blocks.Add(Paragraph(parseInlines joined))
                paraBuf.Clear()

        while i < lines.Length do
            let line = lines[i]
            let trimmed = line.TrimStart()
            if trimmed.StartsWith("```", StringComparison.Ordinal) then
                flushPara ()
                let lang = trimmed.Substring(3).Trim()
                let codeLines = ResizeArray<string>()
                i <- i + 1
                let mutable closed = false
                while i < lines.Length && not closed do
                    if lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal) then
                        closed <- true
                    else
                        codeLines.Add(lines[i])
                    i <- i + 1
                blocks.Add(CodeBlock(lang, String.Join("\n", codeLines)))
            elif String.IsNullOrWhiteSpace line then
                flushPara ()
                i <- i + 1
            elif isRule line then
                flushPara ()
                blocks.Add(Rule)
                i <- i + 1
            else
                match tryParseHeading line with
                | Some(level, text) ->
                    flushPara ()
                    blocks.Add(Heading(level, parseInlines text))
                    i <- i + 1
                | None when trimmed.StartsWith("> ", StringComparison.Ordinal) ->
                    flushPara ()
                    let quoteLines = ResizeArray<string>()
                    while i < lines.Length && lines[i].TrimStart().StartsWith("> ", StringComparison.Ordinal) do
                        quoteLines.Add(lines[i].TrimStart().Substring(2))
                        i <- i + 1
                    blocks.Add(BlockQuote(parseInlines (String.Join("\n", quoteLines))))
                | None ->
                    match tryParseBullet line with
                    | Some firstItem ->
                        flushPara ()
                        let items = ResizeArray<InlineSpan list>()
                        items.Add(parseInlines firstItem)
                        i <- i + 1
                        let mutable cont = true
                        while i < lines.Length && cont do
                            match tryParseBullet lines[i] with
                            | Some item ->
                                items.Add(parseInlines item)
                                i <- i + 1
                            | None -> cont <- false
                        blocks.Add(BulletList(List.ofSeq items))
                    | None ->
                        match tryParseOrdered line with
                        | Some(num, firstItem) ->
                            flushPara ()
                            let items = ResizeArray<int * InlineSpan list>()
                            items.Add(num, parseInlines firstItem)
                            i <- i + 1
                            let mutable cont = true
                            while i < lines.Length && cont do
                                match tryParseOrdered lines[i] with
                                | Some(n, item) ->
                                    items.Add(n, parseInlines item)
                                    i <- i + 1
                                | None -> cont <- false
                            blocks.Add(OrderedList(List.ofSeq items))
                        | None ->
                            paraBuf.Add(line)
                            i <- i + 1

        flushPara ()
        List.ofSeq blocks

let private renderInline (p: Theme.Palette) (span: InlineSpan) : IView =
    match span with
    | Text t ->
        Run.create [
            Run.text t
        ]
        |> iview
    | Bold t ->
        Run.create [
            Run.text t
            TextElement.fontWeight FontWeight.SemiBold
        ]
        |> iview
    | Italic t ->
        Run.create [
            Run.text t
            TextElement.fontStyle FontStyle.Italic
        ]
        |> iview
    | Code t ->
        Run.create [
            Run.text (" " + t + " ")
            TextElement.fontFamily Theme.mono
            TextElement.background p.InlineCodeBg
            TextElement.foreground p.Text
        ]
        |> iview
    | Link(label, _url) ->
        Run.create [
            Run.text label
            TextElement.foreground p.Accent
            Inline.textDecorations TextDecorations.Underline
        ]
        |> iview

let private inlineTextBlock (p: Theme.Palette) (size: float) (weight: FontWeight) (fg: IBrush) (spans: InlineSpan list) =
    SelectableTextBlock.create [
        SelectableTextBlock.fontSize size
        SelectableTextBlock.fontWeight weight
        SelectableTextBlock.foreground fg
        SelectableTextBlock.textWrapping TextWrapping.Wrap
        SelectableTextBlock.lineHeight (size * 1.48)
        TextBlock.inlines (spans |> List.map (renderInline p))
    ]
    |> iview

let private renderBlock (p: Theme.Palette) (onCopy: string -> unit) (block: Block) : IView =
    match block with
    | Heading(level, spans) ->
        let size =
            match level with
            | 1 -> 19.
            | 2 -> 17.
            | 3 -> 15.5
            | _ -> 14.5
        Border.create [
            Border.margin (Thickness(0., 6., 0., 2.))
            Border.child (inlineTextBlock p size FontWeight.SemiBold p.Text spans)
        ]
        |> iview
    | Paragraph spans ->
        inlineTextBlock p 14.5 FontWeight.Normal p.Text spans
    | CodeBlock(lang, code) ->
        let langLabel = if String.IsNullOrWhiteSpace lang then "code" else lang
        Border.create [
            Border.background p.CodeBg
            Border.borderBrush p.Line
            Border.borderThickness (Thickness 1.)
            Border.cornerRadius 8.
            Border.margin (Thickness(0., 2., 0., 2.))
            Border.child (
                StackPanel.create [
                    StackPanel.children [
                        Border.create [
                            Border.background p.SurfaceAlt
                            Border.borderBrush p.Line
                            Border.borderThickness (Thickness(0., 0., 0., 1.))
                            Border.cornerRadius (CornerRadius(8., 8., 0., 0.))
                            Border.padding (Thickness(10., 5.))
                            Border.child (
                                DockPanel.create [
                                    DockPanel.children [
                                        Button.create [
                                            DockPanel.dock Dock.Right
                                            Button.content "Copy"
                                            Button.fontSize 11.
                                            Button.padding (Thickness(7., 2.))
                                            Button.onClick (fun _ -> onCopy code)
                                        ]
                                        TextBlock.create [
                                            TextBlock.text langLabel
                                            TextBlock.foreground p.Muted
                                            TextBlock.fontFamily Theme.mono
                                            TextBlock.fontSize 11.
                                            TextBlock.verticalAlignment VerticalAlignment.Center
                                        ]
                                    ]
                                ]
                            )
                        ]
                        ScrollViewer.create [
                            ScrollViewer.horizontalScrollBarVisibility Primitives.ScrollBarVisibility.Auto
                            ScrollViewer.verticalScrollBarVisibility Primitives.ScrollBarVisibility.Disabled
                            ScrollViewer.padding (Thickness(12., 10.))
                            ScrollViewer.content (
                                SelectableTextBlock.create [
                                    SelectableTextBlock.text code
                                    SelectableTextBlock.fontFamily Theme.mono
                                    SelectableTextBlock.fontSize 12.5
                                    SelectableTextBlock.foreground p.Text
                                    SelectableTextBlock.lineHeight 19.
                                ]
                            )
                        ]
                    ]
                ]
            )
        ]
        |> iview
    | BulletList items ->
        StackPanel.create [
            StackPanel.spacing 4.
            StackPanel.margin (Thickness(4., 0., 0., 0.))
            StackPanel.children (
                items
                |> List.map (fun spans ->
                    Grid.create [
                        Grid.columnDefinitions "16,*"
                        Grid.children [
                            TextBlock.create [
                                Grid.column 0
                                TextBlock.text "•"
                                TextBlock.foreground p.Accent
                                TextBlock.fontSize 14.
                                TextBlock.verticalAlignment VerticalAlignment.Top
                            ]
                            Border.create [
                                Grid.column 1
                                Border.child (inlineTextBlock p 14.5 FontWeight.Normal p.Text spans)
                            ]
                        ]
                    ]
                    |> iview)
            )
        ]
        |> iview
    | OrderedList items ->
        StackPanel.create [
            StackPanel.spacing 4.
            StackPanel.margin (Thickness(4., 0., 0., 0.))
            StackPanel.children (
                items
                |> List.map (fun (num, spans) ->
                    Grid.create [
                        Grid.columnDefinitions "24,*"
                        Grid.children [
                            TextBlock.create [
                                Grid.column 0
                                TextBlock.text (sprintf "%d." num)
                                TextBlock.foreground p.Accent
                                TextBlock.fontSize 13.5
                                TextBlock.fontWeight FontWeight.Medium
                                TextBlock.verticalAlignment VerticalAlignment.Top
                            ]
                            Border.create [
                                Grid.column 1
                                Border.child (inlineTextBlock p 14.5 FontWeight.Normal p.Text spans)
                            ]
                        ]
                    ]
                    |> iview)
            )
        ]
        |> iview
    | BlockQuote spans ->
        Border.create [
            Border.borderBrush p.Accent
            Border.borderThickness (Thickness(3., 0., 0., 0.))
            Border.background p.SurfaceAlt
            Border.cornerRadius (CornerRadius(0., 6., 6., 0.))
            Border.padding (Thickness(10., 6.))
            Border.child (inlineTextBlock p 14. FontWeight.Normal p.TextSecondary spans)
        ]
        |> iview
    | Rule ->
        Border.create [
            Border.height 1.
            Border.background p.Line
            Border.margin (Thickness(0., 4., 0., 4.))
        ]
        |> iview

let render (p: Theme.Palette) (onCopy: string -> unit) (markdown: string) : IView =
    let blocks = parseBlocks markdown
    if blocks.IsEmpty then
        SelectableTextBlock.create [
            SelectableTextBlock.text markdown
            SelectableTextBlock.foreground p.Text
            SelectableTextBlock.fontSize 14.5
            SelectableTextBlock.textWrapping TextWrapping.Wrap
        ]
        |> iview
    else
        StackPanel.create [
            StackPanel.spacing 7.
            StackPanel.children (blocks |> List.map (renderBlock p onCopy))
        ]
        |> iview
