module Janus.App.ProviderUsageView

open System
open System.Globalization
open System.Text.RegularExpressions
open System.Threading
open Avalonia
open Avalonia.Automation
open Avalonia.Controls
open Avalonia.Controls.Primitives
open Avalonia.Layout
open Avalonia.Media
open Janus.Runtime

type InlineTone =
    | Healthy
    | Warning
    | Danger
    | Muted

type InlineSegment =
    { Text: string
      Tone: InlineTone }

type InlineLine =
    { Segments: InlineSegment list
      ResetHint: string option }

type InlineSummary =
    { Lines: InlineLine list
      Tooltip: string
      IsError: bool }

let private clean (value: string | null) = match value with Null -> "" | NonNull value -> value.Trim()
let private nonEmpty value = if value = "" then None else Some value

let private label value =
    Design.Controls.bindTextTone (TextBlock(Text = value, FontSize = 12., TextWrapping = TextWrapping.Wrap)) "TextSecondary"

let private input name placeholder value =
    let box = TextBox(Text = value, PlaceholderText = placeholder)
    box.Classes.Add "field-input"
    AutomationProperties.SetName(box, name)
    box

let private field name (control: Control) =
    let layout = StackPanel(Spacing = 4.)
    layout.Children.Add(label name)
    layout.Children.Add control
    layout

let private endpoint options =
    match ProviderUsageQuery.TryGetEndpoint(options) with
    | true, NonNull uri -> Some uri
    | _ -> None

let private suggested baseUrl =
    ProviderUsageQuery.Suggest(baseUrl) |> Option.ofObj

let effective baseUrl (configured: ProviderUsageOptions | null) =
    match configured with
    | Null -> suggested baseUrl
    | NonNull options when options.Kind = ProviderUsageKind.Disabled -> None
    | NonNull options when options.Kind = ProviderUsageKind.Custom -> Some options
    | NonNull options ->
        suggested baseUrl |> Option.filter (fun preset -> preset.Kind = options.Kind) |> Option.map (fun _ -> options)

let withCredential (options: ProviderUsageOptions) credentialId =
    ProviderUsageOptions(options.Kind, options.Url, options.EnvName, credentialId, options.Fields)

let resolveDedicatedKey (options: ProviderUsageOptions) (draftKey: string option) : string | null =
    match draftKey, options.LocalCredentialId, endpoint options with
    | Some key, _, _ -> key
    | None, NonNull id, Some uri -> ProviderCredentialStore.ReadUsage(id, uri.AbsoluteUri)
    | _ -> null

let hasAutoQueryCredential (options: ProviderUsageOptions) (hasInferenceKey: bool) : bool =
    if options.Kind = ProviderUsageKind.Disabled then
        false
    else
        let hasDedicatedKey = not (String.IsNullOrWhiteSpace(resolveDedicatedKey options None))
        let hasEnvKey =
            match options.EnvName with
            | NonNull envName when not (String.IsNullOrWhiteSpace envName) ->
                not (String.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable envName))
            | _ -> false
        if hasDedicatedKey || hasEnvKey then true
        else
            match options.Kind with
            | ProviderUsageKind.OpenRouterCredits -> false
            | ProviderUsageKind.DeepSeekBalance
            | ProviderUsageKind.OpenCodeGoUsage -> hasInferenceKey
            | ProviderUsageKind.Custom ->
                String.IsNullOrWhiteSpace options.LocalCredentialId
                && String.IsNullOrWhiteSpace options.EnvName
            | _ -> false

let formatResetCountdown (now: DateTimeOffset) (resetsAt: DateTimeOffset) : string option =
    let delta = resetsAt - now
    if delta <= TimeSpan.Zero then
        None
    elif delta.TotalDays >= 1.0 then
        let days = int delta.TotalDays
        let hours = delta.Hours
        Some(if hours > 0 then sprintf "%d天%dh" days hours else sprintf "%d天" days)
    elif delta.TotalHours >= 1.0 then
        let hours = int delta.TotalHours
        let mins = delta.Minutes
        Some(if mins > 0 then sprintf "%dh%dm" hours mins else sprintf "%dh" hours)
    else
        let mins = max 1 (int (Math.Ceiling delta.TotalMinutes))
        Some(sprintf "%dm" mins)

let private toneForRemainingPercent remaining =
    if remaining >= 30 then Healthy
    elif remaining >= 10 then Warning
    else Danger

let private parseOpenCodeRemaining (row: ProviderUsageRow) =
    let m = Regex.Match(row.Value, @"^(\d+)\s*%")
    if m.Success then
        match Int32.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture) with
        | true, used -> Some(Math.Clamp(100 - used, 0, 100))
        | _ -> None
    elif row.Value.Contains("限额") then
        Some 0
    else
        None

let private parseLeadingDecimal (value: string) =
    let m = Regex.Match(value, @"-?\d+(?:\.\d+)?")
    if m.Success then
        match Decimal.TryParse(m.Value, NumberStyles.AllowLeadingSign ||| NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture) with
        | true, amount -> Some amount
        | _ -> None
    else
        None

let private compactReason (message: string) =
    let trimmed = (clean message).Replace('\r', ' ').Replace('\n', ' ')
    if trimmed = "" then "请检查配置或网络"
    elif trimmed.Length > 38 then trimmed.Substring(0, 37) + "…"
    else trimmed

let private buildTooltip (message: string) (rows: seq<ProviderUsageRow>) (transformValue: ProviderUsageRow -> string) =
    let lines = ResizeArray<string>()
    let msg = clean message
    if msg <> "" then lines.Add msg
    for row in rows do
        let detailPart =
            match row.Detail with
            | NonNull d when not (String.IsNullOrWhiteSpace d) -> " · " + d.Trim()
            | _ -> ""
        let resetPart =
            if row.ResetsAt.HasValue then
                " · 重置时间 " + row.ResetsAt.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            else ""
        lines.Add(sprintf "%s: %s%s%s" row.Label (transformValue row) detailPart resetPart)
    String.concat Environment.NewLine lines

let formatInlineUsage (now: DateTimeOffset) (options: ProviderUsageOptions) (result: ProviderUsageResult) : InlineSummary =
    if not result.Ok then
        let msg = clean result.Message
        { Lines =
            [ { Segments = [ { Text = "额度查询失败"; Tone = Danger } ]; ResetHint = None }
              { Segments = [ { Text = compactReason msg; Tone = Muted } ]; ResetHint = None } ]
          Tooltip = if msg = "" then "额度查询失败" else "额度查询失败" + Environment.NewLine + msg
          IsError = true }
    else
        let resetHintOf (row: ProviderUsageRow) =
            if row.ResetsAt.HasValue then
                formatResetCountdown now row.ResetsAt.Value |> Option.map (fun text -> "⏱ " + text)
            else
                None

        match options.Kind with
        | ProviderUsageKind.OpenCodeGoUsage ->
            let findRow lbl = result.Rows |> Seq.tryFind (fun r -> r.Label = lbl)
            let lines = ResizeArray<InlineLine>()

            match findRow "5 小时" with
            | Some rolling ->
                let segments =
                    match parseOpenCodeRemaining rolling with
                    | Some rem ->
                        [ { Text = "5 小时剩余 "; Tone = Muted }
                          { Text = sprintf "%d%%" rem; Tone = toneForRemainingPercent rem } ]
                    | None ->
                        [ { Text = "5 小时 "; Tone = Muted }
                          { Text = rolling.Value; Tone = if rolling.Value.Contains("限额") then Danger else Healthy } ]
                lines.Add { Segments = segments; ResetHint = resetHintOf rolling }
            | None -> ()

            match findRow "本周", findRow "本月" with
            | Some weekly, Some monthly ->
                let wSegments =
                    match parseOpenCodeRemaining weekly with
                    | Some rem ->
                        [ { Text = "每周 "; Tone = Muted }
                          { Text = sprintf "%d%%" rem; Tone = toneForRemainingPercent rem } ]
                    | None ->
                        [ { Text = "每周 "; Tone = Muted }
                          { Text = weekly.Value; Tone = Muted } ]
                let mSegments =
                    match parseOpenCodeRemaining monthly with
                    | Some rem ->
                        [ { Text = " · 每月 "; Tone = Muted }
                          { Text = sprintf "%d%%" rem; Tone = toneForRemainingPercent rem } ]
                    | None ->
                        [ { Text = " · 每月 "; Tone = Muted }
                          { Text = monthly.Value; Tone = Muted } ]
                let hint = resetHintOf monthly |> Option.orElseWith (fun () -> resetHintOf weekly)
                lines.Add { Segments = wSegments @ mSegments; ResetHint = hint }
            | Some weekly, None ->
                let segments =
                    match parseOpenCodeRemaining weekly with
                    | Some rem ->
                        [ { Text = "每周剩余 "; Tone = Muted }
                          { Text = sprintf "%d%%" rem; Tone = toneForRemainingPercent rem } ]
                    | None ->
                        [ { Text = "每周 "; Tone = Muted }
                          { Text = weekly.Value; Tone = Healthy } ]
                lines.Add { Segments = segments; ResetHint = resetHintOf weekly }
            | None, Some monthly ->
                let segments =
                    match parseOpenCodeRemaining monthly with
                    | Some rem ->
                        [ { Text = "每月剩余 "; Tone = Muted }
                          { Text = sprintf "%d%%" rem; Tone = toneForRemainingPercent rem } ]
                    | None ->
                        [ { Text = "每月 "; Tone = Muted }
                          { Text = monthly.Value; Tone = Healthy } ]
                lines.Add { Segments = segments; ResetHint = resetHintOf monthly }
            | None, None when lines.Count = 0 ->
                for row in result.Rows |> Seq.truncate 2 do
                    lines.Add
                        { Segments = [ { Text = row.Label + " "; Tone = Muted }; { Text = row.Value; Tone = Healthy } ]
                          ResetHint = resetHintOf row }
            | _ -> ()

            let tooltip =
                buildTooltip result.Message result.Rows (fun row ->
                    match parseOpenCodeRemaining row with
                    | Some rem -> sprintf "剩余 %d%%（%s）" rem row.Value
                    | None -> row.Value)
            { Lines = Seq.toList lines; Tooltip = tooltip; IsError = false }

        | ProviderUsageKind.DeepSeekBalance
        | ProviderUsageKind.OpenRouterCredits ->
            let primary =
                result.Rows
                |> Seq.tryFind (fun r -> r.Label = "可用余额" || r.Label = "剩余额度")
                |> Option.orElseWith (fun () -> result.Rows |> Seq.tryHead)
            let line =
                match primary with
                | Some row ->
                    let healthy =
                        not ((clean result.Message).Contains("余额不足"))
                        && (match parseLeadingDecimal row.Value with Some v -> v > 0m | None -> true)
                    { Segments =
                        [ { Text = "余额 "; Tone = Muted }
                          { Text = row.Value; Tone = if healthy then Healthy else Danger } ]
                      ResetHint = resetHintOf row }
                | None ->
                    { Segments = [ { Text = clean result.Message; Tone = Muted } ]; ResetHint = None }
            { Lines = [ line ]
              Tooltip = buildTooltip result.Message result.Rows (fun r -> r.Value)
              IsError = false }

        | _ ->
            let lines =
                result.Rows
                |> Seq.truncate 2
                |> Seq.map (fun row ->
                    { Segments = [ { Text = row.Label + " "; Tone = Muted }; { Text = row.Value; Tone = Healthy } ]
                      ResetHint = resetHintOf row })
                |> Seq.toList
            let finalLines =
                if lines.IsEmpty then
                    [ { Segments = [ { Text = clean result.Message; Tone = Muted } ]; ResetHint = None } ]
                else lines
            { Lines = finalLines
              Tooltip = buildTooltip result.Message result.Rows (fun r -> r.Value)
              IsError = false }

let renderInlineControl (summary: InlineSummary) : Control =
    let semanticFor tone =
        match tone with
        | Healthy -> "DiffAddText"
        | Warning -> "Warning"
        | Danger -> "Danger"
        | Muted -> "TextMuted"

    let panel = StackPanel(Spacing = 2., HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center)
    for line in summary.Lines do
        let row = StackPanel(Orientation = Orientation.Horizontal, Spacing = 0., HorizontalAlignment = HorizontalAlignment.Right)
        for seg in line.Segments do
            let tb =
                TextBlock(
                    Text = seg.Text,
                    FontSize = 11.5,
                    VerticalAlignment = VerticalAlignment.Center
                )
            Design.Controls.bindTextTone tb (semanticFor seg.Tone) |> ignore
            if seg.Tone <> Muted then tb.FontWeight <- FontWeight.Medium
            row.Children.Add tb
        match line.ResetHint with
        | Some hintText ->
            let resetTb =
                TextBlock(
                    Text = hintText,
                    FontSize = 11.,
                    Margin = Thickness(7., 0., 0., 0.),
                    VerticalAlignment = VerticalAlignment.Center
                )
            Design.Controls.bindTextTone resetTb "TextMuted" |> ignore
            row.Children.Add resetTb
        | None -> ()
        panel.Children.Add row

    if not (String.IsNullOrWhiteSpace summary.Tooltip) then
        ToolTip.SetTip(panel, summary.Tooltip)
    panel

type Draft =
    { Options: ProviderUsageOptions option
      PendingKey: (string * string) option }

type Editor =
    { Control: Control
      Read: unit -> Result<Draft, string>
      Refresh: unit -> unit }

let editorWithLayout (token: CancellationToken)
                     (getBaseUrl: unit -> string | null)
                     (connection: unit -> (string | null) * (string | null))
                     (configured: ProviderUsageOptions | null)
                     (wrapInExpander: bool) =
    let mode = ComboBox(ItemsSource = [ "自动识别"; "自定义 GET 接口"; "关闭用量查询" ], SelectedIndex = 0)
    AutomationProperties.SetName(mode, "用量查询方式")
    let hint = label ""
    let customUrl = input "用量接口地址" "https://example.com/api/usage" ""
    let mappings = input "用量字段" "剩余额度 = /data/remaining | USD" ""
    mappings.AcceptsReturn <- true
    mappings.MinHeight <- 58.
    let env = input "用量密钥环境变量" "可选" ""
    let key = input "用量 API 密钥" "可选，留空保留已保存的密钥" ""
    key.PasswordChar <- '●'
    key.IsEnabled <- ProviderCredentialStore.CanSaveLocally
    let clear = CheckBox(Content = "移除已保存的用量密钥")
    let error = label ""
    Design.Controls.bindTextTone error "Danger" |> ignore
    let custom = StackPanel(Spacing = 7.)
    let auth = StackPanel(Spacing = 7.)
    let testButton = Button(Content = "测试查询")
    testButton.Classes.Add "btn-subtle"
    AutomationProperties.SetName(testButton, "测试用量查询")
    let testStatus = label ""
    let testRows = StackPanel(Spacing = 4.)
    let previewContent = StackPanel(Spacing = 6.)
    previewContent.Children.Add testStatus
    previewContent.Children.Add testRows
    let testPreview =
        Border(
            Child = previewContent,
            Padding = Thickness(10.),
            BorderThickness = Thickness(1.),
            CornerRadius = CornerRadius Theme.cardRadius,
            IsVisible = false
        )

    Design.Controls.bindBrush testPreview Border.BackgroundProperty "SurfaceRaised" |> ignore
    Design.Controls.bindBrush testPreview Border.BorderBrushProperty "BorderSubtle" |> ignore
    custom.Children.Add(field "接口地址" customUrl)
    custom.Children.Add(field "每行一个字段，格式为名称 = JSON Pointer | 单位（可选）" mappings)
    auth.Children.Add(field "用量密钥环境变量" env)
    auth.Children.Add(field "用量 API 密钥" key)
    auth.Children.Add clear
    let initial = Option.ofObj configured
    let initialEndpoint = initial |> Option.bind endpoint

    match initial with
    | Some options when options.Kind = ProviderUsageKind.Custom ->
        mode.SelectedIndex <- 1
        customUrl.Text <- options.Url
        match options.Fields with
        | NonNull fields ->
            mappings.Text <-
                fields
                |> Seq.map (fun field ->
                    field.Label + " = " + field.Path + (match field.Unit with Null -> "" | NonNull unit -> " | " + unit))
                |> String.concat Environment.NewLine
        | Null -> ()
    | Some options when options.Kind = ProviderUsageKind.Disabled -> mode.SelectedIndex <- 2
    | _ -> ()

    let currentOptions () =
        match mode.SelectedIndex with
        | 1 -> Some(ProviderUsageOptions(ProviderUsageKind.Custom, clean customUrl.Text))
        | 2 -> Some(ProviderUsageOptions(ProviderUsageKind.Disabled))
        | _ -> suggested (getBaseUrl ())

    let mutable previousEndpoint = currentOptions () |> Option.bind endpoint
    let initialEnv =
        match initial, currentOptions () with
        | Some options, _ when initialEndpoint = previousEndpoint -> options.EnvName
        | _, Some options -> options.EnvName
        | _ -> null
    env.Text <- initialEnv

    let readMappings () =
        let entries = (clean mappings.Text).Split([| '\r'; '\n' |], StringSplitOptions.RemoveEmptyEntries ||| StringSplitOptions.TrimEntries)
        let parsed =
            entries |> Array.choose (fun line ->
                let sides = line.Split('=', 2, StringSplitOptions.TrimEntries)
                if sides.Length <> 2 || sides[0] = "" then None else
                let path = sides[1].Split('|', 2, StringSplitOptions.TrimEntries)
                if not (ProviderUsageQuery.IsValidPath path[0]) then None else
                let unitName : string | null = if path.Length = 2 then path[1] else null
                Some(ProviderUsageField(sides[0], path[0], unitName)))
        if parsed.Length <> entries.Length || parsed.Length = 0 then
            Error "请至少配置一个有效字段，例如 剩余额度 = /data/remaining。"
        else Ok(parsed :> Collections.Generic.IReadOnlyList<ProviderUsageField>)

    let read () =
        match currentOptions () with
        | None -> Ok { Options = None; PendingKey = None }
        | Some options when options.Kind = ProviderUsageKind.Disabled ->
            Ok { Options = Some options; PendingKey = None }
        | Some options ->
            match endpoint options with
            | None -> Error "用量接口须为 HTTPS 地址或本机 HTTP 地址，且不能包含查询参数。"
            | Some uri ->
                let envName = nonEmpty (clean env.Text)
                let entered = nonEmpty (clean key.Text)
                if envName |> Option.exists (fun value -> not (Regex.IsMatch(value, "^[A-Za-z_][A-Za-z0-9_]*$"))) then
                    Error "请填写有效的用量密钥环境变量名称。"
                elif entered |> Option.exists (PilotKeyStore.IsValidKey >> not) then
                    Error "用量密钥格式无效。"
                else
                    let fields =
                        if options.Kind = ProviderUsageKind.Custom then readMappings () |> Result.map Some
                        else Ok None
                    fields |> Result.map (fun rows ->
                        let storedId =
                            match initial with
                            | Some original when initialEndpoint = Some uri && clear.IsChecked <> Nullable true -> original.LocalCredentialId
                            | _ -> null
                        { Options = Some(ProviderUsageOptions(options.Kind, options.Url, Option.toObj envName, storedId, Option.toObj rows))
                          PendingKey = entered |> Option.map (fun value -> uri.AbsoluteUri, value) })

    let sync () =
        let options = currentOptions ()
        let target = options |> Option.bind endpoint
        if target <> previousEndpoint then
            previousEndpoint <- target
            key.Text <- ""
            clear.IsChecked <- Nullable false
            env.Text <-
                match initial, options with
                | Some original, _ when initialEndpoint = target -> original.EnvName
                | _, Some current -> current.EnvName
                | _ -> null
        error.Text <- ""
        custom.IsVisible <- mode.SelectedIndex = 1
        auth.IsVisible <- custom.IsVisible || target.IsSome
        testButton.IsVisible <- auth.IsVisible
        clear.IsVisible <-
            initial |> Option.exists (fun original ->
                target.IsSome && target = initialEndpoint && not (String.IsNullOrWhiteSpace original.LocalCredentialId))
        hint.Text <-
            match options, target with
            | Some options, Some uri when options.Kind = ProviderUsageKind.OpenRouterCredits ->
                "OpenRouter 积分查询使用管理密钥。接口 " + uri.AbsoluteUri
            | Some options, Some uri when options.Kind <> ProviderUsageKind.Custom ->
                "已识别供应商的用量接口，可复用连接密钥。接口 " + uri.AbsoluteUri
            | Some options, _ when options.Kind = ProviderUsageKind.Custom -> "自定义接口使用单独的用量密钥。"
            | Some _, _ -> "已关闭此提供商的用量查询。"
            | None, _ -> "当前 API 地址没有可自动识别的用量接口。可选择自定义接口。"

    let runInlineTest () =
        match read () with
        | Error message -> error.Text <- message
        | Ok draft ->
            match draft.Options with
            | None -> error.Text <- "当前没有可测试的用量接口。"
            | Some options when options.Kind = ProviderUsageKind.Disabled ->
                error.Text <- "已关闭用量查询，请先切换为自动识别或自定义接口后再测试。"
            | Some options ->
                error.Text <- ""
                testButton.IsEnabled <- false
                testButton.Content <- "查询中…"
                testPreview.IsVisible <- true
                Design.Controls.bindTextTone testStatus "TextMuted" |> ignore
                testStatus.Text <- "正在测试用量查询…"
                testRows.Children.Clear()
                let draftSecret = draft.PendingKey |> Option.map snd
                let dedicatedKey = resolveDedicatedKey options draftSecret
                let baseUrl, inferenceKey = connection ()
                task {
                    try
                        let! result = ProviderUsageQuery.QueryAsync(options, dedicatedKey, baseUrl, inferenceKey, token)
                        if not token.IsCancellationRequested then
                            Design.Controls.bindTextTone testStatus (if result.Ok then "DiffAddText" else "Danger") |> ignore
                            testStatus.Text <- result.Message
                            for item in result.Rows do
                                let resetText =
                                    if item.ResetsAt.HasValue then
                                        " · 重置 " + item.ResetsAt.Value.ToLocalTime().ToString("g", CultureInfo.InvariantCulture)
                                    else ""
                                let detailText =
                                    match item.Detail with
                                    | NonNull d when not (String.IsNullOrWhiteSpace d) -> " · " + d
                                    | _ -> ""
                                let rowLbl = label (sprintf "%s：%s%s%s" item.Label item.Value detailText resetText)
                                Design.Controls.bindTextTone rowLbl "TextPrimary" |> ignore
                                testRows.Children.Add rowLbl
                    finally
                        if not token.IsCancellationRequested then
                            testButton.IsEnabled <- true
                            testButton.Content <- "测试查询"
                } |> ignore

    mode.SelectionChanged.Add(fun _ ->
        testPreview.IsVisible <- false
        sync ())
    customUrl.TextChanged.Add(fun _ ->
        testPreview.IsVisible <- false
        sync ())
    testButton.Click.Add(fun _ -> runInlineTest ())
    token.Register(fun () -> key.Text <- "") |> ignore
    let layout = StackPanel(Spacing = 8., Margin = Thickness(0., (if wrapInExpander then 8. else 0.), 0., 0.))
    [ mode :> Control; hint; custom; auth; testButton; testPreview; error ] |> List.iter layout.Children.Add
    sync ()
    let rootControl : Control =
        if wrapInExpander then
            Expander(Header = "用量查询", Content = layout, HorizontalAlignment = HorizontalAlignment.Stretch) :> Control
        else
            layout :> Control
    { Control = rootControl
      Read = read
      Refresh = sync }

let showConfigDialog
    (owner: Window)
    (providerName: string)
    (baseUrl: string | null)
    (configured: ProviderUsageOptions | null)
    (connection: unit -> (string | null) * (string | null))
    (onSave: ProviderUsageOptions option -> Result<string, string>) =
    let window =
        Window(
            Title = "配置用量查询",
            Width = 540.,
            MinWidth = 440.,
            Height = 520.,
            MinHeight = 400.,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        )

    Design.Controls.bindBrush window Window.BackgroundProperty "CanvasBg" |> ignore
    Design.Controls.bindResource window Window.FontFamilyProperty "JanusUiFont" |> ignore
    let titleLbl = TextBlock(Text = "配置用量查询", FontSize = 19., FontWeight = FontWeight.SemiBold)
    Design.Controls.bindTextTone titleLbl "TextPrimary" |> ignore
    let subLbl = label providerName
    let header = StackPanel(Spacing = 4., Margin = Thickness(0., 0., 0., 12.))
    header.Children.Add titleLbl
    header.Children.Add subLbl

    let cancellation = new CancellationTokenSource()
    window.Closed.Add(fun _ ->
        cancellation.Cancel()
        cancellation.Dispose())
    let usageEditor = editorWithLayout cancellation.Token (fun () -> baseUrl) connection configured false

    let statusLbl = label ""
    Design.Controls.bindTextTone statusLbl "Danger" |> ignore
    statusLbl.VerticalAlignment <- VerticalAlignment.Center
    let cancelBtn = Button(Content = "取消")
    cancelBtn.Classes.Add "btn-subtle"
    let saveBtn = Button(Content = "保存")
    saveBtn.Classes.Add "btn-primary"

    let actionBtns = StackPanel(Orientation = Orientation.Horizontal, Spacing = 8., HorizontalAlignment = HorizontalAlignment.Right)
    actionBtns.Children.Add cancelBtn
    actionBtns.Children.Add saveBtn

    let footer = Grid(ColumnDefinitions = ColumnDefinitions("*,Auto"), ColumnSpacing = 12., Margin = Thickness(0., 12., 0., 0.))
    footer.Children.Add statusLbl
    Grid.SetColumn(actionBtns, 1)
    footer.Children.Add actionBtns

    let originalCredId =
        match configured with
        | NonNull opts -> opts.LocalCredentialId
        | Null -> null

    cancelBtn.Click.Add(fun _ -> window.Close())
    saveBtn.Click.Add(fun _ ->
        match usageEditor.Read() with
        | Error err ->
            Design.Controls.bindTextTone statusLbl "Danger" |> ignore
            statusLbl.Text <- err
        | Ok draft ->
            let savedNewKey =
                match draft.PendingKey with
                | None -> Ok None
                | Some (address, secret) ->
                    let cid = Guid.NewGuid().ToString("N")
                    let ok, errMsg = ProviderCredentialStore.TrySaveUsage(cid, address, secret)
                    if ok then Ok(Some cid) else Error errMsg

            match savedNewKey with
            | Error errMsg ->
                Design.Controls.bindTextTone statusLbl "Danger" |> ignore
                statusLbl.Text <- errMsg
            | Ok newCredId ->
                let nextOptions =
                    draft.Options
                    |> Option.map (fun opts ->
                        match newCredId with
                        | Some cid -> withCredential opts cid
                        | None -> opts)
                match onSave nextOptions with
                | Error saveErr ->
                    newCredId |> Option.iter (fun cid -> ProviderCredentialStore.TryForget cid |> ignore)
                    Design.Controls.bindTextTone statusLbl "Danger" |> ignore
                    statusLbl.Text <- saveErr
                | Ok _ ->
                    let keptCredId =
                        nextOptions
                        |> Option.bind (fun opts -> Option.ofObj opts.LocalCredentialId)
                    match originalCredId with
                    | NonNull oldCid when keptCredId <> Some oldCid ->
                        ProviderCredentialStore.TryForget oldCid |> ignore
                    | _ -> ()
                    window.Close())

    let root = DockPanel(Margin = Thickness(22.))
    DockPanel.SetDock(header, Dock.Top)
    DockPanel.SetDock(footer, Dock.Bottom)
    root.Children.Add header
    root.Children.Add footer
    root.Children.Add(ScrollViewer(Content = usageEditor.Control, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled))
    window.Content <- root
    window.ShowDialog(owner) |> ignore
