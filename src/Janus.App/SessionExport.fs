module Janus.App.SessionExport

open System

type Format = ExportOptions.Format
let Markdown = Format.Markdown
let Json = Format.Json
let Html = Format.Html
let formats = ExportOptions.formats
let description = ExportOptions.description

let renderAt now options session =
    let document = ExportProjection.create options now session
    match document.Options.Format with
    | Format.Markdown -> MarkdownExport.render document
    | Format.Html -> HtmlExport.render document
    | Format.Json -> JsonExport.render document
    | _ -> invalidArg "options" "Unknown format."

let render format session = renderAt DateTimeOffset.Now (ExportOptions.defaults format) session
