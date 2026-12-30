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
open Janus.App.Design.Controls


type InlineSpan =
    | Text of string
    | Bold of string
    | Strike of string
    | Italic of string
    | Code of string
    | Link of label: string * url: string

type ListMarker = Bullet | Number of int | Task of bool

type ListEntry = { Indent: int; Marker: ListMarker; Content: InlineSpan list }

type Block =
    | Heading of level: int * inlines: InlineSpan list
    | Paragraph of inlines: InlineSpan list
    | CodeBlock of lang: string * code: string
    | BulletList of items: InlineSpan list list
    | OrderedList of items: (int * InlineSpan list) list
    | BlockQuote of inlines: InlineSpan list
    | Table of headers: InlineSpan list list * rows: InlineSpan list list list
    | ListItems of ListEntry list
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
            elif ch = '~' && i + 1 < len && input[i + 1] = '~' then
                let closing = input.IndexOf("~~", i + 2, StringComparison.Ordinal)
                if closing > i + 2 then
                    flushText ()
                    spans.Add(Strike(input.Substring(i + 2, closing - i - 2)))
                    i <- closing + 2
                else
                    buf.Append("~~") |> ignore
                    i <- i + 2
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

let private listEntry (line: string) =
    let entry marker content =
        { Indent = min 12 (line.Length - line.TrimStart().Length)
          Marker = marker
          Content = parseInlines content }
    match tryParseBullet line with
    | Some text when text.StartsWith("[ ] ") -> Some(entry (Task false) (text.Substring 4))
    | Some text when text.StartsWith("[x] ", StringComparison.OrdinalIgnoreCase) -> Some(entry (Task true) (text.Substring 4))
    | Some text -> Some(entry Bullet text)
    | None -> tryParseOrdered line |> Option.map (fun (n, text) -> entry (Number n) text)

let private cells (line: string) =
    let body = line.Trim().Trim('|')
    System.Text.RegularExpressions.Regex.Split(body, @"(?<!\\)\|")
    |> Array.map (fun cell -> cell.Trim().Replace(@"\|", "|"))
    |> Array.toList

let private tableHeader (header: string) (separator: string) =
    if not (header.Contains('|') && separator.Contains('|')) then false
    else
        let dividers = cells separator
        (cells header).Length = dividers.Length
        && dividers |> List.forall (fun cell -> System.Text.RegularExpressions.Regex.IsMatch(cell, "^:?-{3,}:?$"))

let safeLink (url: string) =
    match Uri.TryCreate(url, UriKind.Absolute) with
    | true, NonNull uri when (uri.Scheme = "http" || uri.Scheme = "https") && uri.Host <> "" -> Some uri
    | _ -> None

/// This is only lexical validation. File access must still resolve symlinks under the owning workspace.
let validWorkspacePath (path: string) =
    not (String.IsNullOrWhiteSpace path) && path.Length <= 2048
    && path.IndexOfAny([| ':'; '?'; '#'; '*'; '"'; '<'; '>'; '|'; '\\' |]) = -1
    && not (path |> Seq.exists Char.IsControl)
    && path.Split('/') |> Array.forall (fun part ->
        part <> "" && part <> "." && part <> ".." && not (part.EndsWith "." || part.EndsWith " ")
        && not (OperatingSystem.IsWindows() && System.Text.RegularExpressions.Regex.IsMatch(part, @"(?i)^(con|prn|aux|nul|com[1-9]|lpt[1-9])(\.|$)")))

let tryWorkspaceLink (url: string) =
    if String.IsNullOrWhiteSpace url || url.Length > 4096 then None
    else
        let path = (Uri.UnescapeDataString url).Replace('\\','/')
        let relative = if path.StartsWith("./",StringComparison.Ordinal) then path.Substring 2 else path
        if validWorkspacePath relative then Some relative else None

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
            elif i + 1 < lines.Length && tableHeader line lines[i + 1] then
                flushPara ()
                let headers = cells line |> List.map parseInlines
                i <- i + 2
                let rows = ResizeArray<_>()
                while i < lines.Length && lines[i].Contains('|') do
                    rows.Add(cells lines[i] |> List.truncate headers.Length |> List.map parseInlines)
                    i <- i + 1
                blocks.Add(Table(headers, List.ofSeq rows))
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
                    match listEntry line with
                    | None ->
                        paraBuf.Add line
                        i <- i + 1
                    | Some first ->
                        flushPara ()
                        let items = ResizeArray<ListEntry>()
                        let mutable next = Some first
                        while next.IsSome do
                            items.Add next.Value
                            i <- i + 1
                            next <- if i < lines.Length then listEntry lines[i] else None
                        let entries = List.ofSeq items
                        if entries |> List.forall (fun e -> e.Indent = 0 && e.Marker = Bullet) then
                            blocks.Add(BulletList(entries |> List.map _.Content))
                        elif entries |> List.forall (fun e -> e.Indent = 0 && (match e.Marker with Number _ -> true | _ -> false)) then
                            blocks.Add(OrderedList(entries |> List.choose (fun e -> match e.Marker with Number n -> Some(n, e.Content) | _ -> None)))
                        else blocks.Add(ListItems entries)

        flushPara ()
        List.ofSeq blocks

let private renderInline (onFile: (string -> unit) option) (p: Theme.Palette) (baseSize: float) (span: InlineSpan) : IView =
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
    | Strike t ->
        Run.create [ Run.text t; Inline.textDecorations TextDecorations.Strikethrough ] |> iview
    | Code t ->
        Run.create [
            Run.text t
            TextElement.background p.InlineCodeBg
            TextElement.fontFamily Theme.mono
            TextElement.fontSize (max 11.5 (baseSize - 1.5))
            TextElement.foreground p.Text
        ]
        |> iview
    | Link(label, url) ->
        match safeLink url with
        | None ->
            match onFile, tryWorkspaceLink url with
            | Some navigate, Some path ->
                InlineUIContainer.create [
                    Inline.baselineAlignment BaselineAlignment.TextBottom
                    InlineUIContainer.child (HyperlinkButton.create [
                        HyperlinkButton.content label
                        HyperlinkButton.fontSize baseSize
                        HyperlinkButton.padding 0.
                        HyperlinkButton.minHeight 0.
                        HyperlinkButton.foreground p.Info
                        Control.tip ("在工作区打开 " + path)
                        automationName<HyperlinkButton> ("打开工作区文件 " + path)
                        HyperlinkButton.onClick ((fun _ -> navigate path), SubPatchOptions.OnChangeOf (path, box navigate))
                    ])
                ] |> iview
            | _ -> Run.create [ Run.text label ] |> iview
        | Some uri ->
            InlineUIContainer.create [
                Inline.baselineAlignment BaselineAlignment.TextBottom
                InlineUIContainer.child (HyperlinkButton.create [
                    HyperlinkButton.content label
                    HyperlinkButton.navigateUri uri
                    HyperlinkButton.fontSize baseSize
                    HyperlinkButton.padding 0.
                    HyperlinkButton.minHeight 0.
                    HyperlinkButton.verticalAlignment VerticalAlignment.Center
                    HyperlinkButton.foreground p.Info
                    Control.tip uri.AbsoluteUri
                ])
            ] |> iview

let private inlineTextBlock onFile (p: Theme.Palette) (size: float) (weight: FontWeight) (fg: IBrush) (spans: InlineSpan list) =
    SelectableTextBlock.create [
        SelectableTextBlock.fontSize size
        SelectableTextBlock.fontWeight weight
        SelectableTextBlock.foreground fg
        SelectableTextBlock.textWrapping TextWrapping.Wrap
        if not (spans |> List.exists (function Link _ -> true | _ -> false)) then
            SelectableTextBlock.lineHeight (size * 1.56)
        TextBlock.inlines (spans |> List.map (renderInline onFile p size))
    ]
    |> iview

let private renderBlock onFile (p: Theme.Palette) (onCopy: string -> unit) (block: Block) : IView =
    match block with
    | Heading(level, spans) ->
        let size =
            match level with
            | 1 -> 19.
            | 2 -> 17.
            | 3 -> 15.5
            | _ -> 14.5
        Border.create [
            Border.margin (Thickness(0., (if level <= 2 then 10. else 8.), 0., 3.))
            Border.child (inlineTextBlock onFile p size FontWeight.SemiBold p.Text spans)
        ]
        |> iview
    | Paragraph spans ->
        inlineTextBlock onFile p 14.5 FontWeight.Normal p.Text spans
    | CodeBlock(lang, code) ->
        let langLabel = if String.IsNullOrWhiteSpace lang then "代码" else lang
        Border.create [
            Border.background p.CodeBg
            Border.borderBrush p.BorderHairline
            Border.borderThickness (Thickness 1.)
            Border.cornerRadius 8.
            Border.margin (Thickness(0., 2., 0., 2.))
            Border.child (
                StackPanel.create [
                    StackPanel.children [
                        Border.create [
                            Border.background p.SurfaceAlt
                            Border.borderBrush p.BorderHairline
                            Border.borderThickness (Thickness(0., 0., 0., 1.))
                            Border.cornerRadius (CornerRadius(8., 8., 0., 0.))
                            Border.padding (Thickness(10., 5.))
                            Border.child (
                                DockPanel.create [
                                    DockPanel.children [
                                        Button.create [
                                            DockPanel.dock Dock.Right
                                            Button.classes [ "btn-ghost" ]
                                            Button.content (Icons.labelSized 12. Icons.copyGlyph "复制代码")
                                            Button.fontSize 11.
                                            Button.padding (Thickness(7., 2.))
                                            Button.onClick ((fun _ -> onCopy code), SubPatchOptions.OnChangeOf code)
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
                                Border.child (inlineTextBlock onFile p 14.5 FontWeight.Normal p.Text spans)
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
                                Border.child (inlineTextBlock onFile p 14.5 FontWeight.Normal p.Text spans)
                            ]
                        ]
                    ]
                    |> iview)
            )
        ]
        |> iview
    | ListItems entries ->
        StackPanel.create [
            StackPanel.spacing 4.
            StackPanel.children [
                for entry in entries do
                    Grid.create [
                        Grid.margin (Thickness(4. + float entry.Indent * 7., 0., 0., 0.))
                        Grid.columnDefinitions "Auto,*"
                        Grid.children [
                            match entry.Marker with
                            | Task value ->
                                CheckBox.create [
                                    CheckBox.isChecked value
                                    CheckBox.isHitTestVisible false
                                    CheckBox.focusable false
                                    CheckBox.minHeight 0.
                                    CheckBox.margin (Thickness(0., 0., 6., 0.))
                                ] |> iview
                            | marker ->
                                TextBlock.create [
                                    TextBlock.text (match marker with Number n -> string n + "." | _ -> "•")
                                    TextBlock.foreground p.Muted
                                    TextBlock.margin (Thickness(0., 0., 7., 0.))
                                ] |> iview
                            Border.create [ Grid.column 1; Border.child (inlineTextBlock onFile p 14.5 FontWeight.Normal p.Text entry.Content) ] |> iview
                        ]
                    ] |> iview
            ]
        ] |> iview
    | Table(headers, rows) ->
        let totalRows = 1 + rows.Length
        ScrollViewer.create [
            ScrollViewer.horizontalScrollBarVisibility Primitives.ScrollBarVisibility.Auto
            ScrollViewer.verticalScrollBarVisibility Primitives.ScrollBarVisibility.Disabled
            ScrollViewer.content (
                Border.create [
                    Border.borderBrush p.BorderHairline
                    Border.borderThickness (Thickness 1.)
                    Border.cornerRadius Theme.RadiusMd
                    Border.clipToBounds true
                    Border.child (Grid.create [
                        Grid.columnDefinitions (List.replicate headers.Length "Auto" |> String.concat ",")
                        Grid.rowDefinitions (List.replicate totalRows "Auto" |> String.concat ",")
                        Grid.children [
                            for row, values in List.indexed (headers :: rows) do
                                let isLastRow = row = totalRows - 1
                                for col, value in List.indexed values do
                                    let isLastCol = col = headers.Length - 1
                                    Border.create [
                                        Grid.row row
                                        Grid.column col
                                        Border.background (if row = 0 then p.SurfaceAlt else p.Card)
                                        Border.borderBrush p.BorderHairline
                                        Border.borderThickness (Thickness(0., 0., (if isLastCol then 0. else 1.), (if isLastRow then 0. else 1.)))
                                        Border.maxWidth 320.
                                        Border.padding (Thickness(10., 6.))
                                        Border.child (inlineTextBlock onFile p 13. (if row = 0 then FontWeight.SemiBold else FontWeight.Normal) p.Text value)
                                    ] |> iview
                        ]
                    ])
                ])
        ] |> iview
    | BlockQuote spans ->
        Border.create [
            Border.borderBrush p.Info
            Border.borderThickness (Thickness(2., 0., 0., 0.))
            Border.background p.SurfaceAlt
            Border.cornerRadius (CornerRadius(0., 6., 6., 0.))
            Border.padding (Thickness(10., 6.))
            Border.child (inlineTextBlock onFile p 14. FontWeight.Normal p.TextSecondary spans)
        ]
        |> iview
    | Rule ->
        Border.create [
            Border.height 1.
            Border.background p.Line
            Border.margin (Thickness(0., 4., 0., 4.))
        ]
        |> iview

let renderWithFiles onFile (p: Theme.Palette) (onCopy: string -> unit) (markdown: string) : IView =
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
            StackPanel.children (blocks |> List.map (renderBlock onFile p onCopy))
        ]
        |> iview

let render p onCopy markdown = renderWithFiles None p onCopy markdown
