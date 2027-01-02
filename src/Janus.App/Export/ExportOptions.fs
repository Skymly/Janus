module Janus.App.ExportOptions

open System
open System.IO
open System.Text.Json
open System.Text.Json.Serialization
open System.Text.RegularExpressions
open Janus.Ahp

type Format = Markdown = 0 | Json = 1 | Html = 2
type Scope = Messages = 0 | Conversation = 1 | Trace = 2

[<CLIMutable>]
type Options =
    { Format: Format
      Scope: Scope
      Information: bool
      Plan: bool
      Summary: bool
      Verification: bool
      Usage: bool
      Reasoning: bool
      Tools: bool
      Patches: bool
      Telemetry: bool
      Share: bool }

let formats = [ Format.Markdown; Format.Json; Format.Html ]
let description = function
    | Format.Markdown -> "Markdown", "md"
    | Format.Json -> "JSON", "json"
    | Format.Html -> "HTML", "html"
    | _ -> invalidArg "format" "Unknown export format."

let preset format scope =
    let trace = scope = Scope.Trace
    let details = scope <> Scope.Messages
    { Format = format; Scope = scope; Information = true; Plan = details; Summary = details
      Verification = true; Usage = details; Reasoning = trace; Tools = trace
      Patches = trace; Telemetry = trace; Share = false }

let defaults format = preset format (if format = Format.Json then Scope.Trace else Scope.Conversation)

// Enforce privacy at the rendering boundary, independently of the dialog.
let effective options =
    if options.Share then
        { options with Reasoning = false; Tools = false; Telemetry = false; Patches = false }
    else options

let private preferences =
    let settings = JsonSerializerOptions()
    settings.Converters.Add(JsonStringEnumConverter(allowIntegerValues = false))
    settings

let load path =
    try
        let options = JsonSerializer.Deserialize<Options>(File.ReadAllText path, preferences)
        match options with
        | NonNull value when Enum.IsDefined value.Format && Enum.IsDefined value.Scope -> value
        | _ -> defaults Format.Markdown
    with _ -> defaults Format.Markdown

let remember path options =
    try File.WriteAllText(path, JsonSerializer.Serialize<Options>(options, preferences))
    with _ -> () // Best effort, never block an export on preferences.

let private mask (session: Session) (text: string) =
    let replace pattern replacement input =
        Regex.Replace(input, pattern, (replacement: string), RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds 200.)
    let hide (value: string) (source: string) =
        if String.IsNullOrWhiteSpace value then source
        else source.Replace(value, "[已隐藏]", StringComparison.OrdinalIgnoreCase)
    try
        text
        |> replace @"janus://[^\s)]+|(?:https?|wss?|file)://[^\s)]+" "[链接已隐藏]"
        |> hide session.Id
        |> hide session.Workspace
        |> replace @"(?<![\w.-])[\w.+-]+@[\w.-]+\.[a-z]{2,}\b" "[邮箱已隐藏]"
        |> replace @"(?:[a-z]:[\\/]|\\\\[^\\\s]+\\|/(?:home|Users|tmp|var|private|mnt)/)[^\r\n]*" "[路径已隐藏]"
        |> replace @"(?:authorization|api[_-]?key|password|access[_-]?token|secret|cookie|token)\b[""']?\s*[:=][^\r\n]*|\bbearer\s+\S+|\b(?:sk-|gh[pousr]_|github_pat_|AKIA)[\w-]+" "[凭据已隐藏]"
        |> replace @"-----BEGIN [^\r\n]*PRIVATE KEY-----[\s\S]*?(?:-----END [^\r\n]*PRIVATE KEY-----|\z)" "[私钥已隐藏]"
    with :? RegexMatchTimeoutException -> "[内容已隐藏]"

let clean options session = if options.Share then mask session else id

let fileName options (date: DateTimeOffset) title =
    let _, ext = description options.Format
    let safe =
        if options.Share then "共享对话"
        else
            Strings.displaySessionTitle title
            |> String.map (fun ch -> if Char.IsControl ch || "<>:\"/\\|?*".Contains ch then '_' else ch)
            |> fun s -> Regex.Replace(s.Trim(), @"\s+", " ")
    let indices = Globalization.StringInfo.ParseCombiningCharacters safe
    let shortened =
        if indices.Length <= 46 then safe
        else
            let prefix = safe[..indices[46]-1]
            let sentence = prefix.IndexOfAny("。！？，；,;".ToCharArray())
            let stop = prefix.LastIndexOfAny(" 。！？，、；,;".ToCharArray())
            if sentence >= 14 then prefix[..sentence-1]
            elif stop >= 24 then prefix[..stop-1]
            else prefix
    let stem = shortened.TrimEnd(" .。!！?？、，,；;_-…".ToCharArray())
    let label = if String.IsNullOrEmpty stem then Strings.defaultSessionTitle else stem
    "Janus - " + date.ToString("yyyy-MM-dd") + " - " + label + "." + ext
