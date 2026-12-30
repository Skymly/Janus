module Janus.App.ProviderEditor

open System
open System.Collections.Generic
open System.Globalization
open System.IO
open System.Text.Json
open System.Text.RegularExpressions
open System.Threading
open Avalonia
open Avalonia.Automation
open Avalonia.Controls
open Avalonia.Controls.Primitives
open Avalonia.Layout
open Avalonia.Media
open Avalonia.Threading
open Janus.Runtime

let canonicalThinkingLevels = [| "none"; "minimal"; "low"; "medium"; "high"; "xhigh"; "max" |]

let text size value =
    Design.Controls.bindTextTone (TextBlock(Text = value, FontSize = size, TextWrapping = TextWrapping.Wrap)) "TextPrimary"

let hint value =
    Design.Controls.bindTextTone (TextBlock(Text = value, FontSize = 12., TextWrapping = TextWrapping.Wrap)) "TextMuted"

let button label action =
    let control = Button(Content = label, Padding = Thickness(12., 7.))
    control.Classes.Add "btn-subtle"
    control.Click.Add(fun _ -> action ())
    control

let section label =
    let heading = text 15. label
    heading.FontWeight <- FontWeight.SemiBold
    heading.Margin <- Thickness(0., 8., 0., 0.)
    heading

let panel padding (child: Control) =
    let border =
        Border(
            Child = child,
            Padding = Thickness(padding),
            BorderThickness = Thickness(1.),
            CornerRadius = CornerRadius Theme.cardRadius
        )
    Design.Controls.bindBrush border Border.BackgroundProperty "SurfaceRaised" |> ignore
    Design.Controls.bindBrush border Border.BorderBrushProperty "BorderSubtle" |> ignore
    border

let horizontal () =
    StackPanel(Orientation = Orientation.Horizontal, Spacing = 8.)

let window title width height =
    let window =
        Window(
            Title = title,
            Width = width,
            Height = height,
            MinWidth = 680.,
            MinHeight = 480.,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        )
    Design.Controls.bindBrush window Window.BackgroundProperty "CanvasBg" |> ignore
    Design.Controls.bindResource window Window.FontFamilyProperty "JanusUiFont" |> ignore
    window

let badge (badgeText: string) =
    let label =
        TextBlock(
            Text = badgeText,
            FontSize = 11.5,
            FontWeight = FontWeight.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        )
    Design.Controls.bindTextTone label "Accent" |> ignore
    let border =
        Border(
            Width = 34.,
            Height = 34.,
            CornerRadius = CornerRadius(8.),
            BorderThickness = Thickness(1.),
            Child = label
        )
    Design.Controls.bindBrush border Border.BackgroundProperty "AccentSoft" |> ignore
    Design.Controls.bindBrush border Border.BorderBrushProperty "Accent" |> ignore
    border

let private entry label placeholder (value: string | null) =
    let box = TextBox(Text = value, PlaceholderText = placeholder, MinHeight = 32.)
    box.Classes.Add "field-input"
    AutomationProperties.SetName(box, label)
    box

let private field label (control: Control) =
    let stack = StackPanel(Spacing = 5.)
    stack.Children.Add(text 12. label)
    stack.Children.Add control
    stack

let private scroll (control: Control) =
    ScrollViewer(Content = control, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled)

let clean (value: string | null) =
    match value with
    | Null -> ""
    | NonNull value -> value.Trim()

let private optional (value: string) : string | null =
    if String.IsNullOrWhiteSpace value then null else value

let private originalValue (original: ProviderDefinition option) read : string | null =
    match original with
    | Some provider -> read provider
    | None -> null

let private endpoint value =
    match ProviderModelDiscovery.TryGetEndpoint(value) with
    | true, NonNull uri -> Some uri
    | _ -> None

let private sameEndpoint (first: string | null) (second: string | null) =
    if String.Equals(clean first, clean second, StringComparison.Ordinal) then
        true
    else
        match endpoint first, endpoint second with
        | Some a, Some b -> a = b
        | _ -> false

let private openLink (owner: Window) (value: string) =
    match Uri.TryCreate(value, UriKind.Absolute) with
    | true, NonNull uri when uri.Scheme = Uri.UriSchemeHttps || uri.Scheme = Uri.UriSchemeHttp ->
        owner.Launcher.LaunchUriAsync(uri) |> ignore
    | _ -> ()

let private splitList (value: string | null) =
    (clean value).Split([| ','; ';'; ' '; '\t'; '\r'; '\n' |], StringSplitOptions.RemoveEmptyEntries)

let private positiveInt (value: string) =
    match Int32.TryParse value with
    | true, tokens when tokens > 0 -> Some tokens
    | _ -> None

let hasUrlPlaceholder (value: string | null) =
    Regex.IsMatch(clean value, "<[^>]+>")

let formatHeadersText (headers: IReadOnlyDictionary<string, string> | null) =
    match headers with
    | Null -> ""
    | NonNull map when map.Count = 0 -> ""
    | NonNull map ->
        map
        |> Seq.map (fun kv -> sprintf "%s: %s" kv.Key kv.Value)
        |> String.concat Environment.NewLine

let parseHeadersText (raw: string | null) : Result<IReadOnlyDictionary<string, string> option, string> =
    let text = clean raw
    if text = "" then
        Ok None
    else
        let lines = text.Split([| '\r'; '\n' |], StringSplitOptions.RemoveEmptyEntries)
        let result = Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        let mutable err : string option = None
        for line in lines do
            if err.IsNone then
                let trimmed = line.Trim()
                if trimmed <> "" then
                    let colon = trimmed.IndexOf(':')
                    if colon <= 0 then
                        err <- Some "自定义请求头格式无效：请每行填写「Header-Name: Value」。"
                    else
                        let name = trimmed.Substring(0, colon).Trim()
                        let value = trimmed.Substring(colon + 1).Trim()
                        if not (ProviderCatalog.IsValidHeaderName name) then
                            err <- Some(sprintf "自定义请求头名称「%s」无效或受限。" name)
                        elif not (ProviderCatalog.IsValidHeaderValue value) then
                            err <- Some(sprintf "自定义请求头「%s」的值不能为空或包含控制字符。" name)
                        else
                            result[name] <- value
        match err with
        | Some message -> Error message
        | None when result.Count = 0 -> Ok None
        | None -> Ok(Some(result :> IReadOnlyDictionary<string, string>))

let formatTimeoutSeconds (timeoutMs: Nullable<int>) =
    if timeoutMs.HasValue && timeoutMs.Value > 0 then
        let seconds = float timeoutMs.Value / 1000.0
        seconds.ToString("0.###", CultureInfo.InvariantCulture)
    else
        ""

let parseTimeoutSeconds (raw: string | null) : Result<Nullable<int>, string> =
    let text = clean raw
    if text = "" then
        Ok(Nullable())
    else
        match Double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture) with
        | true, seconds when Double.IsFinite seconds && seconds >= 1.0 && seconds <= 3600.0 ->
            Ok(Nullable(int (Math.Round(seconds * 1000.0))))
        | _ ->
            Error "请求超时须为 1 至 3600 之间的正数（秒），留空使用默认值。"

let private configuredContext (caps: ModelCapabilityOverrides | null) =
    match caps with
    | NonNull value when value.DefaultContextWindowTokens.HasValue -> string value.DefaultContextWindowTokens.Value
    | NonNull value ->
        match value.ContextWindows with
        | NonNull windows when windows.Length > 0 -> string windows[0].Tokens
        | _ -> ""
    | Null -> ""

let private configuredThinking (caps: ModelCapabilityOverrides | null) =
    match caps with
    | Null -> [||]
    | NonNull value ->
        match value.ThinkingLevels with
        | NonNull levels -> levels
        | Null -> [||]

let private configuredDefault (caps: ModelCapabilityOverrides | null) : string | null =
    match caps with
    | Null -> null
    | NonNull value -> value.DefaultThinkingLevel

let thinkingSelection (combo: ComboBox) =
    match combo.SelectedItem with
    | :? string as level when combo.SelectedIndex > 0 -> Some level
    | _ -> None

let setThinkingChoices (combo: ComboBox) (levels: string array) (effectiveDefault: string | null) selected =
    let auto =
        match effectiveDefault with
        | Null -> "自动"
        | NonNull level -> "自动 · " + level
    combo.ItemsSource <- Array.append [| auto |] levels
    combo.SelectedIndex <-
        selected
        |> Option.bind (fun level -> Array.tryFindIndex (fun choice -> String.Equals(choice, level, StringComparison.OrdinalIgnoreCase)) levels)
        |> Option.map ((+) 1)
        |> Option.defaultValue 0
    combo.IsEnabled <- levels.Length > 0

let formatReasoningLevelsLabel (levels: string array) (defaultLevel: string option) (requiresReplay: bool) =
    if requiresReplay then
        "不可配置"
    elif levels.Length = 0 then
        "未设置"
    else
        let joined = String.concat ", " levels
        match defaultLevel with
        | Some def when not (String.IsNullOrWhiteSpace def) -> sprintf "%s · 默认 %s" joined def
        | _ -> joined

let private findIgnoreCase (models: Map<string, ProviderModel>) (modelId: string) =
    models
    |> Map.tryPick (fun key value ->
        if String.Equals(key, modelId, StringComparison.OrdinalIgnoreCase) then Some value else None)

let resolveRowMetadata
    (providerId: string)
    (baseUrl: string | null)
    (discovered: Map<string, ProviderModel>)
    (presetModels: ProviderPresets.PresetModel list)
    (modelId: string)
    : ProviderModel =
    let found = findIgnoreCase discovered modelId
    let preset =
        presetModels
        |> List.tryFind (fun item -> String.Equals(item.Id, modelId, StringComparison.OrdinalIgnoreCase))
        |> Option.map ProviderPresets.toProviderModel
    let baseline = ModelCapabilityRegistry.Resolve(providerId, modelId, null, baseUrl)

    let name =
        found
        |> Option.bind (fun item -> clean item.Name |> optional |> Option.ofObj)
        |> Option.orElseWith (fun () -> preset |> Option.bind (fun item -> clean item.Name |> optional |> Option.ofObj))
        |> Option.toObj

    let foundCaps = found |> Option.bind (fun item -> Option.ofObj item.Capabilities)
    let presetCaps = preset |> Option.bind (fun item -> Option.ofObj item.Capabilities)

    let thinkingLevels =
        if baseline.RequiresReasoningReplay then
            null
        else
            foundCaps
            |> Option.bind (fun caps -> Option.ofObj caps.ThinkingLevels)
            |> Option.filter (fun arr -> arr.Length > 0)
            |> Option.orElseWith (fun () ->
                presetCaps
                |> Option.bind (fun caps -> Option.ofObj caps.ThinkingLevels)
                |> Option.filter (fun arr -> arr.Length > 0))
            |> Option.orElseWith (fun () ->
                if baseline.ThinkingLevels.Length > 0 then Some baseline.ThinkingLevels else None)
            |> Option.toObj

    let defaultThinking =
        if baseline.RequiresReasoningReplay then
            null
        else
            foundCaps
            |> Option.bind (fun caps -> Option.ofObj caps.DefaultThinkingLevel)
            |> Option.orElseWith (fun () -> presetCaps |> Option.bind (fun caps -> Option.ofObj caps.DefaultThinkingLevel))
            |> Option.orElseWith (fun () -> Option.ofObj baseline.DefaultThinkingLevel)
            |> Option.toObj

    let contextTokens =
        foundCaps
        |> Option.bind (fun caps -> Option.ofNullable caps.DefaultContextWindowTokens)
        |> Option.orElseWith (fun () -> presetCaps |> Option.bind (fun caps -> Option.ofNullable caps.DefaultContextWindowTokens))
        |> Option.orElseWith (fun () ->
            if baseline.DefaultContextWindowTokens > 0 then Some baseline.DefaultContextWindowTokens else None)

    let maxOutput =
        foundCaps
        |> Option.bind (fun caps -> Option.ofNullable caps.MaxOutputTokens)
        |> Option.orElseWith (fun () ->
            if baseline.MaxOutputTokens > 0 then Some baseline.MaxOutputTokens else None)

    let windows =
        contextTokens
        |> Option.map (fun tokens -> [| ContextWindowOption(tokens, ModelCapabilityRegistry.FormatTokens tokens) |])
        |> Option.toObj

    let caps =
        if isNull thinkingLevels && isNull defaultThinking && contextTokens.IsNone && maxOutput.IsNone then
            null
        else
            ModelCapabilityOverrides(
                ThinkingLevels = thinkingLevels,
                DefaultThinkingLevel = defaultThinking,
                DefaultContextWindowTokens = Option.toNullable contextTokens,
                MaxOutputTokens = Option.toNullable maxOutput,
                ContextWindows = windows
            )
    ProviderModel(modelId, name, caps)

let private editCapabilities (original: ModelCapabilityOverrides | null) context (levels: string array) (defaultLevel: string | null) imageInput =
    let old =
        match original with
        | NonNull caps -> caps
        | Null -> ModelCapabilityOverrides()
    let contextChanged = context <> configuredContext original
    let oldLevels = configuredThinking original
    let thinkingChanged = levels <> oldLevels
    let contextTokens = positiveInt context
    let imageChanged = imageInput <> old.ImageInput.GetValueOrDefault()
    if not contextChanged && not thinkingChanged && not imageChanged && defaultLevel = old.DefaultThinkingLevel then
        original
    else
        ModelCapabilityOverrides(
            ThinkingLevels = (if not thinkingChanged then old.ThinkingLevels elif levels.Length = 0 then null else levels),
            DefaultThinkingLevel = defaultLevel,
            ThinkingWire = old.ThinkingWire,
            ImageInput = (if imageChanged then Nullable imageInput else old.ImageInput),
            RequiresReasoningReplay = old.RequiresReasoningReplay,
            DefaultContextWindowTokens = (if contextChanged then Option.toNullable contextTokens else old.DefaultContextWindowTokens),
            MaxOutputTokens = old.MaxOutputTokens,
            ContextWindows =
                (if contextChanged then
                    contextTokens |> Option.map (fun tokens -> [| ContextWindowOption(tokens, ModelCapabilityRegistry.FormatTokens tokens) |]) |> Option.toObj
                 else old.ContextWindows),
            FastSupported = old.FastSupported,
            FastWire = old.FastWire,
            FastModelId = old.FastModelId,
            FastHint = old.FastHint
        )

let private mergeBlankCapabilities (existing: ProviderModel) (incoming: ProviderModel) : ProviderModel =
    let prior = match existing.Capabilities with Null -> ModelCapabilityOverrides() | NonNull caps -> caps
    let remote = match incoming.Capabilities with Null -> ModelCapabilityOverrides() | NonNull caps -> caps
    let hasThinking =
        match prior.ThinkingLevels with
        | NonNull arr -> arr.Length > 0
        | Null -> false
    let keepContext = prior.DefaultContextWindowTokens.HasValue || not (isNull prior.ContextWindows)
    let nextName =
        if String.IsNullOrWhiteSpace(clean existing.Name) then incoming.Name else existing.Name
    let nextDefault =
        if hasThinking || not (isNull prior.DefaultThinkingLevel) then prior.DefaultThinkingLevel
        else remote.DefaultThinkingLevel
    let nextCaps =
        ModelCapabilityOverrides(
            ThinkingLevels = (if hasThinking then prior.ThinkingLevels else remote.ThinkingLevels),
            DefaultThinkingLevel = nextDefault,
            ThinkingWire = (if prior.ThinkingWire.HasValue then prior.ThinkingWire else remote.ThinkingWire),
            RequiresReasoningReplay = (if prior.RequiresReasoningReplay.HasValue then prior.RequiresReasoningReplay else remote.RequiresReasoningReplay),
            DefaultContextWindowTokens = (if keepContext then prior.DefaultContextWindowTokens else remote.DefaultContextWindowTokens),
            MaxOutputTokens = (if prior.MaxOutputTokens.HasValue then prior.MaxOutputTokens else remote.MaxOutputTokens),
            ContextWindows = (if keepContext then prior.ContextWindows else remote.ContextWindows),
            FastSupported = prior.FastSupported,
            ImageInput = prior.ImageInput,
            FastWire = prior.FastWire,
            FastModelId = prior.FastModelId,
            FastHint = prior.FastHint
        )
    ProviderModel(existing.Id, nextName, nextCaps)

let applyPickerSelection (currentRows: ProviderModel list) (fetched: ProviderModel array) (checkedIds: Set<string>) : ProviderModel list =
    let checkedSet = HashSet<string>(checkedIds, StringComparer.OrdinalIgnoreCase)
    let fetchedById = Dictionary<string, ProviderModel>(StringComparer.OrdinalIgnoreCase)
    for model in fetched do
        if not (fetchedById.ContainsKey model.Id) then
            fetchedById[model.Id] <- model

    let kept =
        currentRows
        |> List.choose (fun row ->
            let trimmed = clean row.Id
            if not (checkedSet.Contains trimmed) then
                None
            else
                match fetchedById.TryGetValue trimmed with
                | true, remote -> Some(mergeBlankCapabilities row remote)
                | false, _ -> Some row)

    let keptIds = HashSet<string>(kept |> Seq.map (fun r -> clean r.Id), StringComparer.OrdinalIgnoreCase)
    let additions =
        fetched
        |> Array.choose (fun model ->
            if checkedSet.Contains model.Id && keptIds.Add model.Id then Some model else None)
        |> Array.toList

    kept @ additions

type private ModelRow =
    { Panel: Grid
      Name: TextBox
      Id: TextBox
      Context: TextBox
      ThinkingButton: Button
      ImageInput: CheckBox
      UpButton: Button
      DownButton: Button
      Original: ProviderModel option
      mutable ThinkingLevels: string array
      mutable RequestedThinking: string option
      mutable FixedLevels: string array option
      mutable Capabilities: ModelCapabilityOverrides | null }

let private modelGrid () =
    Grid(ColumnDefinitions = ColumnDefinitions("1.35*,1.75*,92,150,56,100"), ColumnSpacing = 7.)

let private addColumn (grid: Grid) index (control: Control) =
    Grid.SetColumn(control, index)
    grid.Children.Add control

let private modelValue (row: ModelRow) =
    let id = clean row.Id.Text
    let name = optional (clean row.Name.Text)
    let defaultLevel = row.RequestedThinking |> Option.toObj
    let imageInput = row.ImageInput.IsChecked = Nullable true
    ProviderModel(id, name, editCapabilities row.Capabilities (clean row.Context.Text) row.ThinkingLevels defaultLevel imageInput)

let private fileError action (ex: exn) =
    match ex with
    | :? PilotCatalogRollbackException -> "密钥未更改。模型目录回滚失败，请重新加载并核对模型配置。"
    | :? JsonException -> "无法读取 providers.json。修正文件后重新打开编辑器。"
    | :? InvalidOperationException -> "此配置已在别处更改。关闭编辑器并重新加载后再试。"
    | _ -> action + "失败。请检查本机配置文件或目录的访问权限。"

let private isFileError (ex: exn) =
    ex :? IOException || ex :? UnauthorizedAccessException || ex :? JsonException
    || ex :? InvalidOperationException || ex :? ArgumentException

type Change =
    { Message: string
      ModelId: string option }

type FormTarget =
    | BuiltInPilot of pilotId: string * preset: ProviderPresets.Preset option * variantKey: string option
    | CustomProvider of id: string * preset: ProviderPresets.Preset option * variantKey: string option * original: ProviderDefinition option

type FormCallbacks =
    { OnBack: unit -> unit
      OnSaved: Change -> unit
      OnSwitchPreset: unit -> unit
      OnSelectTarget: FormTarget -> unit }

let private modelSummaryTags (providerId: string) (baseUrl: string | null) (presetModels: ProviderPresets.PresetModel list) (model: ProviderModel) =
    let discovered = Map.ofList [ model.Id, model ]
    let merged = resolveRowMetadata providerId baseUrl discovered presetModels model.Id
    let caps = ModelCapabilityRegistry.Resolve(providerId, model.Id, merged.Capabilities, baseUrl)
    let parts = ResizeArray<string>()
    if caps.DefaultContextWindowTokens > 0 then
        parts.Add(ModelCapabilityRegistry.FormatTokens caps.DefaultContextWindowTokens)
    if caps.ThinkingLevels.Length > 0 || caps.RequiresReasoningReplay then
        parts.Add("推理")
    String.concat " · " parts

type ModelCatalogScope =
    | Remote
    | GoPublic
    | GoWorkspace
    member this.Label =
        match this with
        | Remote -> "远端目录"
        | GoPublic -> "公开目录"
        | GoWorkspace -> "工作区目录"

let showModelPicker
    (owner: Window)
    (baseUrl: string | null)
    (catalog: ModelCatalogScope)
    (refresh: CancellationToken -> Tasks.Task<ProviderModelDiscoveryResult>)
    (initialFetched: ProviderModel array)
    (configuredIds: string list)
    (presetModels: ProviderPresets.PresetModel list)
    (providerId: string) =
    let dialog = Window(
        Title = "选择模型",
        Width = 660.,
        Height = 580.,
        MinWidth = 540.,
        MinHeight = 440.,
        WindowStartupLocation = WindowStartupLocation.CenterOwner
    )
    Design.Controls.bindBrush dialog Window.BackgroundProperty "CanvasBg" |> ignore
    Design.Controls.bindResource dialog Window.FontFamilyProperty "JanusUiFont" |> ignore
    let cts = new CancellationTokenSource()
    let token = cts.Token
    dialog.Closed.Add(fun _ ->
        cts.Cancel()
        cts.Dispose())

    let mutable fetched = initialFetched
    let checkedSet = HashSet<string>(configuredIds |> Seq.map clean |> Seq.filter (fun s -> s <> ""), StringComparer.OrdinalIgnoreCase)

    let titleText = text 19. "选择模型"
    titleText.FontWeight <- FontWeight.SemiBold
    let subtitle =
        hint (match catalog with
              | GoPublic -> "公开目录包含所有对话模型，当前工作区可能无权调用其中部分模型。"
              | GoWorkspace -> "仅列出当前密钥所属工作区返回的对话模型。可在提供商配置中查看公开目录。"
              | Remote -> "勾选要启用的模型，取消勾选会将其从配置中移除。")
    let refreshBtn = Button(Content = "刷新列表", Padding = Thickness(10., 5.))
    refreshBtn.Classes.Add "btn-subtle"
    AutomationProperties.SetName(refreshBtn, "刷新远端模型列表")

    let searchBox = entry "搜索模型" "搜索模型 ID 或显示名称…" ""
    let selectAllBtn = Button(Content = "全选", Padding = Thickness(10., 5.))
    selectAllBtn.Classes.Add "btn-subtle"
    let selectNoneBtn = Button(Content = "全不选", Padding = Thickness(10., 5.))
    selectNoneBtn.Classes.Add "btn-subtle"
    let onlySelected = CheckBox(Content = "仅看已选")
    let statusLabel = hint ""
    let countLabel = hint ""
    let listStack = StackPanel(Spacing = 0.)
    let applyBtn = Button(Content = "应用", Padding = Thickness(16., 7.))
    applyBtn.Classes.Add "btn-primary"
    let cancelBtn = button "取消" (fun () -> dialog.Close(None))

    let mutable visibleIds: string list = []

    let extraIds () =
        let fetchedIds = HashSet<string>(fetched |> Seq.map (fun m -> m.Id), StringComparer.OrdinalIgnoreCase)
        configuredIds
        |> List.map clean
        |> List.filter (fun id -> id <> "" && not (fetchedIds.Contains id))
        |> List.distinctBy (fun id -> id.ToLowerInvariant())

    let updateCounts () =
        let allConfigured = extraIds ()
        let selected =
            (allConfigured |> List.filter checkedSet.Contains |> List.length)
            + (fetched |> Array.filter (fun m -> checkedSet.Contains m.Id) |> Array.length)
        let extra = if allConfigured.IsEmpty then "" else sprintf " · 仅本地 %d" allConfigured.Length
        countLabel.Text <- sprintf "%s %d%s · 显示 %d · 已选 %d" catalog.Label fetched.Length extra visibleIds.Length selected
        applyBtn.Content <- sprintf "应用 (%d)" selected

    let rec renderList () =
        listStack.Children.Clear()
        let query = clean searchBox.Text
        let only = onlySelected.IsChecked = Nullable true
        let matches (id: string) (name: string | null) =
            (not only || checkedSet.Contains id)
            && (query = ""
                || id.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (clean name).Contains(query, StringComparison.OrdinalIgnoreCase))

        let extras = extraIds () |> List.filter (fun id -> matches id null)
        let remoteMatches = fetched |> Array.filter (fun m -> matches m.Id m.Name) |> Array.toList
        visibleIds <- extras @ (remoteMatches |> List.map (fun m -> m.Id))

        selectAllBtn.IsEnabled <- not visibleIds.IsEmpty
        selectNoneBtn.IsEnabled <- not visibleIds.IsEmpty

        let addSectionHeader labelText =
            let lbl = TextBlock(Text = labelText, FontSize = 11.5, FontWeight = FontWeight.SemiBold)
            Design.Controls.bindTextTone lbl "TextSecondary" |> ignore
            let hdr = Border(BorderThickness = Thickness(0., 0., 0., 1.), Padding = Thickness(12., 6.), Child = lbl)
            Design.Controls.bindBrush hdr Border.BackgroundProperty "SurfaceHover" |> ignore
            Design.Controls.bindBrush hdr Border.BorderBrushProperty "BorderSubtle" |> ignore
            listStack.Children.Add hdr

        let addRow (id: string) (displayName: string | null) (tags: string) (isFirst: bool) =
            let cb = CheckBox(
                IsChecked = Nullable(checkedSet.Contains id),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Margin = Thickness(0.),
                Padding = Thickness(6., 0., 0., 0.)
            )
            AutomationProperties.SetName(cb, id)
            let rowGrid = Grid(ColumnDefinitions = ColumnDefinitions("*,Auto"), ColumnSpacing = 12., HorizontalAlignment = HorizontalAlignment.Stretch)
            let left = StackPanel(Orientation = Orientation.Horizontal, Spacing = 8.)
            let idLabel = TextBlock(Text = id, FontSize = 13., VerticalAlignment = VerticalAlignment.Center)
            Design.Controls.bindTextTone idLabel "TextPrimary" |> ignore
            left.Children.Add idLabel
            let cleanedName = clean displayName
            if cleanedName <> "" && not (String.Equals(cleanedName, id, StringComparison.OrdinalIgnoreCase)) then
                let nameLabel = TextBlock(Text = cleanedName, FontSize = 12., VerticalAlignment = VerticalAlignment.Center)
                Design.Controls.bindTextTone nameLabel "TextMuted" |> ignore
                left.Children.Add nameLabel
            rowGrid.Children.Add left
            if tags <> "" then
                let tagLbl = TextBlock(Text = tags, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center)
                Design.Controls.bindTextTone tagLbl "TextMuted" |> ignore
                Grid.SetColumn(tagLbl, 1)
                rowGrid.Children.Add tagLbl
            cb.Content <- rowGrid
            cb.IsCheckedChanged.Add(fun _ ->
                if cb.IsChecked = Nullable true then checkedSet.Add id |> ignore
                else checkedSet.Remove id |> ignore
                if only then renderList () else updateCounts ())
            let rowBorder =
                Border(
                    Padding = Thickness(10., 7.),
                    BorderThickness = (if isFirst then Thickness(0.) else Thickness(0., 1., 0., 0.)),
                    Child = cb
                )
            Design.Controls.bindBrush rowBorder Border.BorderBrushProperty "BorderHairline" |> ignore
            listStack.Children.Add rowBorder

        if visibleIds.IsEmpty then
            let emptyMsg =
                if fetched.Length = 0 then "未拉取到可用对话模型，可点击右上角「刷新列表」。"
                else "没有匹配的模型。"
            let lbl = hint emptyMsg
            lbl.Margin <- Thickness(16.)
            listStack.Children.Add lbl
        else
            if not extras.IsEmpty then
                addSectionHeader "已配置，但未在此目录中列出"
                extras |> List.iteri (fun i id -> addRow id null "" (i = 0))
            if not remoteMatches.IsEmpty then
                if not extras.IsEmpty then addSectionHeader catalog.Label
                remoteMatches
                |> List.iteri (fun i m ->
                    let tags = modelSummaryTags providerId baseUrl presetModels m
                    addRow m.Id m.Name tags (i = 0))
        updateCounts ()

    searchBox.TextChanged.Add(fun _ -> renderList ())
    onlySelected.IsCheckedChanged.Add(fun _ -> renderList ())
    selectAllBtn.Click.Add(fun _ ->
        for id in visibleIds do checkedSet.Add id |> ignore
        renderList ())
    selectNoneBtn.Click.Add(fun _ ->
        for id in visibleIds do checkedSet.Remove id |> ignore
        renderList ())
    applyBtn.Click.Add(fun _ ->
        let selected = Set.ofSeq checkedSet
        dialog.Close(Some(fetched, selected)))

    refreshBtn.Click.Add(fun _ ->
        if refreshBtn.IsEnabled then
            refreshBtn.IsEnabled <- false
            statusLabel.IsVisible <- true
            Design.Controls.bindTextTone statusLabel "TextMuted" |> ignore
            statusLabel.Text <- "正在从供应商刷新模型列表…"
            task {
                try
                    let! result = refresh token
                    if not token.IsCancellationRequested then
                        if result.Ok then
                            fetched <- result.Models |> Seq.toArray
                            statusLabel.IsVisible <- true
                            Design.Controls.bindTextTone statusLabel "TextSecondary" |> ignore
                            statusLabel.Text <- result.Message
                            renderList ()
                        else
                            statusLabel.IsVisible <- true
                            Design.Controls.bindTextTone statusLabel "Danger" |> ignore
                            statusLabel.Text <- result.Message
                finally
                    if not token.IsCancellationRequested then refreshBtn.IsEnabled <- true
            } |> ignore)

    let headerRow = Grid(ColumnDefinitions = ColumnDefinitions("*,Auto"), ColumnSpacing = 12.)
    let titleStack = StackPanel(Spacing = 3.)
    titleStack.Children.Add titleText
    titleStack.Children.Add subtitle
    headerRow.Children.Add titleStack
    Grid.SetColumn(refreshBtn, 1)
    refreshBtn.VerticalAlignment <- VerticalAlignment.Top
    headerRow.Children.Add refreshBtn

    let filterRow = Grid(ColumnDefinitions = ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8.)
    filterRow.Children.Add searchBox
    Grid.SetColumn(selectAllBtn, 1)
    Grid.SetColumn(selectNoneBtn, 2)
    filterRow.Children.Add selectAllBtn
    filterRow.Children.Add selectNoneBtn

    let metaRow = Grid(ColumnDefinitions = ColumnDefinitions("*,Auto"), ColumnSpacing = 12.)
    metaRow.Children.Add countLabel
    Grid.SetColumn(onlySelected, 1)
    metaRow.Children.Add onlySelected

    let topPanel = StackPanel(Spacing = 10., Margin = Thickness(0., 0., 0., 10.))
    topPanel.Children.Add headerRow
    topPanel.Children.Add filterRow
    topPanel.Children.Add metaRow
    statusLabel.IsVisible <- false
    topPanel.Children.Add statusLabel

    let listFrame =
        Border(
            BorderThickness = Thickness(1.),
            CornerRadius = CornerRadius(8.),
            Child = ScrollViewer(Content = listStack, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled)
        )

    Design.Controls.bindBrush listFrame Border.BackgroundProperty "SurfaceRaised" |> ignore
    Design.Controls.bindBrush listFrame Border.BorderBrushProperty "BorderSubtle" |> ignore
    let footer = StackPanel(Orientation = Orientation.Horizontal, Spacing = 8., HorizontalAlignment = HorizontalAlignment.Right, Margin = Thickness(0., 12., 0., 0.))
    footer.Children.Add cancelBtn
    footer.Children.Add applyBtn

    let root = DockPanel(Margin = Thickness(20.))
    DockPanel.SetDock(topPanel, Dock.Top)
    DockPanel.SetDock(footer, Dock.Bottom)
    root.Children.Add topPanel
    root.Children.Add footer
    root.Children.Add listFrame

    dialog.Content <- root
    renderList ()
    dialog.Opened.Add(fun _ -> Dispatcher.UIThread.Post(fun () -> searchBox.Focus() |> ignore))
    dialog.ShowDialog<(ProviderModel array * Set<string>) option>(owner)

let private attachReasoningFlyout (row: ModelRow) (onChanged: unit -> unit) =
    let btn = row.ThinkingButton
    let flyout = Flyout()
    let body = StackPanel(Spacing = 8., MinWidth = 220., Margin = Thickness(4.))
    let checkPanel = StackPanel(Spacing = 4.)
    let defaultCombo = ComboBox(HorizontalAlignment = HorizontalAlignment.Stretch)
    let clearBtn = Button(Content = "清空（未设置）", Padding = Thickness(8., 4.), HorizontalAlignment = HorizontalAlignment.Left)
    clearBtn.Classes.Add "btn-subtle"

    let mutable syncing = false
    let syncFlyout () =
        syncing <- true
        checkPanel.Children.Clear()
        let active = HashSet<string>(row.ThinkingLevels, StringComparer.OrdinalIgnoreCase)
        let levels = defaultArg row.FixedLevels row.ThinkingLevels
        for level in defaultArg row.FixedLevels canonicalThinkingLevels do
            let cb = CheckBox(Content = level, IsChecked = Nullable(active.Contains level))
            if row.FixedLevels.IsSome then
                cb.IsChecked <- Nullable true
                cb.IsEnabled <- false
            cb.IsCheckedChanged.Add(fun _ ->
                if not syncing then
                    if cb.IsChecked = Nullable true then active.Add level |> ignore
                    else active.Remove level |> ignore
                    let next = canonicalThinkingLevels |> Array.filter active.Contains
                    row.ThinkingLevels <- next
                    match row.RequestedThinking with
                    | Some def when not (next |> Array.exists (fun l -> String.Equals(l, def, StringComparison.OrdinalIgnoreCase))) ->
                        row.RequestedThinking <- None
                    | _ -> ()
                    syncing <- true
                    try setThinkingChoices defaultCombo next null row.RequestedThinking
                    finally syncing <- false
                    onChanged ())
            checkPanel.Children.Add cb

        setThinkingChoices defaultCombo levels null row.RequestedThinking
        syncing <- false

    defaultCombo.SelectionChanged.Add(fun _ ->
        if not syncing && defaultCombo.SelectedIndex >= 0 then
            row.RequestedThinking <- thinkingSelection defaultCombo
            onChanged ())

    clearBtn.Click.Add(fun _ ->
        row.ThinkingLevels <- [||]
        row.RequestedThinking <- None
        syncFlyout ()
        onChanged ())

    body.Children.Add(text 12. "支持的思考等级")
    body.Children.Add checkPanel
    body.Children.Add(text 12. "默认思考等级")
    body.Children.Add defaultCombo
    body.Children.Add clearBtn
    flyout.Content <- body
    flyout.Opening.Add(fun _ -> syncFlyout ())
    btn.Flyout <- flyout

let credentialHint (credentialId: string | null) (legacyKey: string | null) =
    if not (String.IsNullOrWhiteSpace credentialId) then
        "此配置引用本机 DPAPI 加密密钥。留空保留，输入新密钥可替换。"
    elif not (String.IsNullOrWhiteSpace legacyKey) then
        if isNull (ProviderCatalog.Expand(legacyKey, fun _ -> null)) then
            "此配置引用环境变量。留空保留原引用。"
        else
            "此配置在 providers.json 中以明文保存密钥。留空将保留明文，输入新密钥可替换。"
    elif not ProviderCredentialStore.CanSaveLocally then "使用环境变量为当前系统提供密钥。"
    else "密钥使用 Windows DPAPI 加密保存于本机，本地回环服务可留空。"

let buildFormViewWithDiscovery
    (listModels: (string | null) * (string | null) * (IReadOnlyDictionary<string, string> | null) * CancellationToken -> Tasks.Task<ProviderModelDiscoveryResult>)
    (owner: Window)
    (path: string)
    (resolution: ProviderResolution)
    (target: FormTarget)
    (openedFromGallery: bool)
    (callbacks: FormCallbacks)
    (registerCleanup: (unit -> unit) -> unit) =
    let cancellation = new CancellationTokenSource()
    let token = cancellation.Token
    registerCleanup (fun () ->
        cancellation.Cancel()
        cancellation.Dispose())

    let isBuiltIn, pilotOpt, providerIdInitial, presetOpt, variantKeyOpt, originalOpt =
        match target with
        | BuiltInPilot(pilotId, preset, vKey) ->
            let resolvedPreset =
                preset
                |> Option.orElseWith (fun () -> ProviderPresets.findByPilotId pilotId |> Option.map fst)
            let resolvedPilot =
                match ProviderPilots.TryGet(pilotId) with
                | true, NonNull pilot -> Some pilot
                | _ -> None
            true, resolvedPilot, pilotId, resolvedPreset, vKey, None
        | CustomProvider(id, preset, vKey, original) ->
            false, None, id, preset, vKey, original

    let editing = isBuiltIn || originalOpt.IsSome
    let presetVariants = presetOpt |> Option.map (fun item -> item.Variants) |> Option.defaultValue []
    let mutable activeVariant =
        match variantKeyOpt with
        | Some key -> presetVariants |> List.tryFind (fun v -> v.Key = key)
        | None -> None
        |> Option.orElse (List.tryHead presetVariants)

    let initialName =
        match pilotOpt, originalOpt, activeVariant with
        | Some pilot, _, _ -> pilot.Name
        | None, Some provider, _ -> match provider.Name with NonNull s -> s | Null -> provider.Id
        | None, None, Some v when v.ProviderName <> "" -> v.ProviderName
        | None, None, _ -> presetOpt |> Option.map (fun pr -> pr.Name) |> Option.defaultValue ""

    let initialUrl =
        match pilotOpt, originalOpt, activeVariant with
        | Some pilot, _, _ -> pilot.BaseUrl
        | None, Some provider, _ -> match provider.BaseUrl with NonNull s -> s | Null -> ""
        | None, None, Some v -> v.BaseUrl
        | None, None, None -> ""

    let initialWebsite =
        match originalOpt, activeVariant with
        | Some provider, _ -> match provider.Website with NonNull s -> s | Null -> ""
        | None, Some v -> v.Website
        | None, None -> ""

    let initialNotes = originalValue originalOpt (fun pr -> pr.Notes)
    let originalEnv =
        match pilotOpt, originalOpt, activeVariant with
        | Some pilot, _, _ -> pilot.EnvName
        | None, Some provider, _ -> String.concat ", " provider.EnvNames
        | None, None, Some v -> String.concat ", " v.EnvNames
        | None, None, None -> ""

    let idBox = entry "提供商 ID" "例如 company-gateway" providerIdInitial
    idBox.IsReadOnly <- editing
    let mutable idManuallyEdited = editing || (presetOpt.IsSome && presetOpt.Value.Id <> "custom")
    idBox.TextChanged.Add(fun _ -> if idBox.IsFocused then idManuallyEdited <- true)

    let nameBox = entry "显示名称" "例如 OpenCode Go / 公司网关" initialName
    nameBox.IsReadOnly <- isBuiltIn
    let notesBox = entry "备注" "例如团队账号或订阅版本" initialNotes
    let urlBox = entry "API 请求地址" "https://example.com/v1" initialUrl
    urlBox.IsReadOnly <- isBuiltIn
    let websiteBox = entry "官网链接" "https://example.com" initialWebsite
    websiteBox.IsReadOnly <- isBuiltIn
    let apiKeyBox = entry "API Key" (if isBuiltIn then "粘贴新密钥；留空保留已配置凭证" else "输入 API Key") ""
    apiKeyBox.PasswordChar <- '●'
    apiKeyBox.IsEnabled <- if isBuiltIn then PilotKeyStore.CanSaveLocally else ProviderCredentialStore.CanSaveLocally
    let envBox = entry "密钥环境变量" "例如 COMPANY_API_KEY" originalEnv
    envBox.IsReadOnly <- isBuiltIn
    let initialHeaders =
        match originalOpt with
        | Some provider -> formatHeadersText provider.Headers
        | None -> ""
    let headersBox =
        TextBox(
            Text = initialHeaders,
            PlaceholderText = "每行一项，例如\nHTTP-Referer: https://example.com\nX-Title: Janus\nX-Custom-Auth: {env:CUSTOM_HEADER_TOKEN}",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 68.,
            MaxHeight = 140.,
            FontFamily = Theme.mono
        )
    headersBox.Classes.Add "field-input"
    AutomationProperties.SetName(headersBox, "自定义请求头")
    let initialTimeout =
        match originalOpt with
        | Some provider -> formatTimeoutSeconds provider.TimeoutMs
        | None -> ""
    let timeoutBox = entry "请求超时（秒）" "留空使用默认超时，例如 120" initialTimeout

    let keyState = hint ""
    let status = hint ""
    let report failed (value: string | null) =
        Design.Controls.bindTextTone status (if failed then "Danger" else "TextSecondary") |> ignore
        status.Text <- value

    let modelRowsPanel = StackPanel(Spacing = 7.)
    let modelHeading = section "模型列表"
    let rows = ResizeArray<ModelRow>()
    let defaultModelCombo = ComboBox(HorizontalAlignment = HorizontalAlignment.Stretch)
    AutomationProperties.SetName(defaultModelCombo, "默认使用模型")
    let mutable selectedDefaultModel: string option =
        match pilotOpt, originalOpt with
        | Some pilot, _ ->
            match resolution.Catalog.PilotCatalogs.TryGetValue pilot.Id with
            | true, custom when custom.Models.Count > 0 -> Some(ProviderPilots.DefaultModel(resolution, pilot))
            | _ -> Some pilot.Model
        | None, Some provider -> Option.ofObj provider.DefaultModel
        | None, None -> None
    let mutable loadingRows = true
    let mutable updatingDefaultCombo = false

    let refreshDefaultModelCombo () =
        updatingDefaultCombo <- true
        let modelIds =
            rows
            |> Seq.map (fun r -> clean r.Id.Text)
            |> Seq.filter (fun s -> s <> "")
            |> Seq.distinctBy (fun s -> s.ToLowerInvariant())
            |> Seq.toArray
        modelHeading.Text <- sprintf "已配置模型 (%d)" modelIds.Length
        if modelIds.Length = 0 then
            defaultModelCombo.ItemsSource <- [| "（请先添加模型）" |]
            defaultModelCombo.SelectedIndex <- 0
            defaultModelCombo.IsEnabled <- false
        else
            defaultModelCombo.ItemsSource <- modelIds
            let targetIdx =
                selectedDefaultModel
                |> Option.bind (fun d -> Array.tryFindIndex (fun id -> String.Equals(id, d, StringComparison.OrdinalIgnoreCase)) modelIds)
                |> Option.defaultValue 0
            defaultModelCombo.SelectedIndex <- targetIdx
            selectedDefaultModel <- Some modelIds[targetIdx]
            defaultModelCombo.IsEnabled <- true
        updatingDefaultCombo <- false

    defaultModelCombo.SelectionChanged.Add(fun _ ->
        if not updatingDefaultCombo && defaultModelCombo.IsEnabled then
            match defaultModelCombo.SelectedItem with
            | :? string as id -> selectedDefaultModel <- Some id
            | _ -> ())

    let mutable discovered = Map.empty<string, ProviderModel>

    let refreshRowThinking (row: ModelRow) =
        let modelId = clean row.Id.Text
        let baseUrl = optional (clean urlBox.Text)
        let wire = ModelCapabilityRegistry.Resolve(clean idBox.Text, modelId, null, baseUrl)
        let blocked = wire.RequiresReasoningReplay && not wire.SupportsThinkingReplay
        row.FixedLevels <- if wire.SupportsThinkingReplay then Some wire.ThinkingLevels else None
        row.ThinkingButton.IsEnabled <- not blocked
        let effectiveLevels =
            if blocked then [||]
            elif wire.SupportsThinkingReplay then wire.ThinkingLevels
            elif row.ThinkingLevels.Length > 0 then row.ThinkingLevels
            elif wire.ThinkingWire = ThinkingWireKind.MiniMaxThinking then wire.ThinkingLevels
            else [||]
        let effectiveDefault =
            if blocked then None
            else row.RequestedThinking |> Option.orElse (Option.ofObj wire.DefaultThinkingLevel)
        row.ThinkingButton.Content <- formatReasoningLevelsLabel effectiveLevels row.RequestedThinking blocked
        if blocked then
            ToolTip.SetTip(row.ThinkingButton, "该模型需要多轮思考回传，不支持手动配置思考等级。")
        elif wire.ThinkingWire = ThinkingWireKind.MiniMaxThinking then
            ToolTip.SetTip(row.ThinkingButton, "MiniMax 直连模型：none 表示关闭，high 表示自适应思考。")
        else
            match effectiveDefault with
            | Some d -> ToolTip.SetTip(row.ThinkingButton, sprintf "点击配置支持的思考等级与默认值（当前有效默认：%s）" d)
            | None -> ToolTip.SetTip(row.ThinkingButton, "点击配置支持的思考等级与默认值")

    let updateRowButtons () =
        for i = 0 to rows.Count - 1 do
            rows[i].UpButton.IsEnabled <- i > 0
            rows[i].DownButton.IsEnabled <- i < rows.Count - 1

    let syncRowUI () =
        modelRowsPanel.Children.Clear()
        for row in rows do
            modelRowsPanel.Children.Add row.Panel
        updateRowButtons ()
        refreshDefaultModelCombo ()

    let addRow (model: ProviderModel option) =
        let grid = modelGrid ()
        let capabilities = match model with Some item -> item.Capabilities | None -> null
        let idInput = entry "实际请求模型" "例如 glm-5.3" (model |> Option.map (fun m -> m.Id) |> Option.defaultValue "")
        let nameInput = entry "菜单显示名称" "留空使用模型 ID" (match model with Some m -> m.Name | None -> null)
        let ctxInput = entry "上下文窗口" "自动" (configuredContext capabilities)
        let thinkingBtn = Button(HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, MinHeight = 32., Padding = Thickness(10., 5.))
        thinkingBtn.Classes.Add "btn-subtle"
        AutomationProperties.SetName(thinkingBtn, "思考等级")
        let imageInput = CheckBox(HorizontalAlignment = HorizontalAlignment.Center)
        imageInput.IsChecked <-
            match capabilities with
            | NonNull caps -> Nullable (caps.ImageInput.GetValueOrDefault())
            | Null -> Nullable false
        ToolTip.SetTip(imageInput, "仅为支持图片的模型启用。发送图片前仍需单独确认。")
        let nameImageInput () = AutomationProperties.SetName(imageInput, "图像输入：" + clean idInput.Text)
        nameImageInput ()
        // Reset synchronously: TextChanged can arrive after the user saves the form.
        idInput.PropertyChanged.Add(fun e ->
            if e.Property = TextBox.TextProperty then
                imageInput.IsChecked <- Nullable false
                nameImageInput ())
        let upBtn = Button(Content = Icons.native Icons.up, Padding = Thickness(6., 5.), MinWidth = 28.)
        AutomationProperties.SetName(upBtn, "上移")
        let downBtn = Button(Content = Icons.native Icons.down, Padding = Thickness(6., 5.), MinWidth = 28.)
        AutomationProperties.SetName(downBtn, "下移")
        let removeBtn = Button(Content = Icons.native Icons.close, Padding = Thickness(7., 5.), MinWidth = 28.)
        for button, name in [ upBtn, "上移"; downBtn, "下移"; removeBtn, "移除" ] do
            button.Classes.Add "btn-icon"
            AutomationProperties.SetName(button, name)
            ToolTip.SetTip(button, name)
        AutomationProperties.SetName(removeBtn, "移除模型")

        let row =
            { Panel = grid
              Name = nameInput
              Id = idInput
              Context = ctxInput
              ThinkingButton = thinkingBtn
              ImageInput = imageInput
              UpButton = upBtn
              DownButton = downBtn
              Original = model
              ThinkingLevels = configuredThinking capabilities
              RequestedThinking = configuredDefault capabilities |> Option.ofObj
              FixedLevels = None
              Capabilities = capabilities }

        attachReasoningFlyout row (fun () -> refreshRowThinking row)

        removeBtn.Click.Add(fun _ ->
            rows.Remove row |> ignore
            syncRowUI ())
        upBtn.Click.Add(fun _ ->
            let idx = rows.IndexOf row
            if idx > 0 then
                rows.RemoveAt idx
                rows.Insert(idx - 1, row)
                syncRowUI ())
        downBtn.Click.Add(fun _ ->
            let idx = rows.IndexOf row
            if idx >= 0 && idx < rows.Count - 1 then
                rows.RemoveAt idx
                rows.Insert(idx + 1, row)
                syncRowUI ())
        idInput.TextChanged.Add(fun _ ->
            refreshRowThinking row
            refreshDefaultModelCombo ())
        idInput.LostFocus.Add(fun _ ->
            let mid = clean idInput.Text
            if mid <> "" then
                let presetModels = activeVariant |> Option.map (fun v -> v.Models) |> Option.defaultValue []
                let merged = resolveRowMetadata (clean idBox.Text) (optional (clean urlBox.Text)) discovered presetModels mid
                if clean nameInput.Text = "" && not (String.IsNullOrWhiteSpace merged.Name) then
                    nameInput.Text <- merged.Name
                if clean ctxInput.Text = "" then
                    let c = configuredContext merged.Capabilities
                    if c <> "" then ctxInput.Text <- c
                if row.ThinkingLevels.Length = 0 then
                    let lv = configuredThinking merged.Capabilities
                    if lv.Length > 0 then row.ThinkingLevels <- lv
                if row.RequestedThinking.IsNone then
                    row.RequestedThinking <- configuredDefault merged.Capabilities |> Option.ofObj
                refreshRowThinking row)

        refreshRowThinking row
        let rowActions = StackPanel(Orientation = Orientation.Horizontal, Spacing = 4.)
        rowActions.Children.Add upBtn
        rowActions.Children.Add downBtn
        rowActions.Children.Add removeBtn
        [ nameInput :> Control; idInput; ctxInput; thinkingBtn; imageInput; rowActions ] |> List.iteri (addColumn grid)
        rows.Add row
        modelRowsPanel.Children.Add grid
        if not loadingRows then
            updateRowButtons ()
            refreshDefaultModelCombo ()
        row

    // Initial rows loading
    match pilotOpt with
    | Some pilot ->
        let starter = activeVariant |> Option.map (fun v -> v.Models) |> Option.defaultValue []
        match resolution.Catalog.PilotCatalogs.TryGetValue pilot.Id with
        | true, custom when custom.Models.Count > 0 ->
            for m in custom.Models.Values do addRow (Some m) |> ignore
        | _ when openedFromGallery ->
            if not starter.IsEmpty then
                for pm in starter do addRow (Some(ProviderPresets.toProviderModel pm)) |> ignore
            else
                for m in ProviderPilots.ConfiguredModels(resolution, pilot) do
                    let item =
                        if isNull m.Name && isNull m.Capabilities then
                            resolveRowMetadata pilot.Id pilot.BaseUrl Map.empty starter m.Id
                        else m
                    addRow (Some item) |> ignore
        | _ ->
            for m in ProviderPilots.ConfiguredModels(resolution, pilot) do
                let item =
                    if isNull m.Name && isNull m.Capabilities then
                        resolveRowMetadata pilot.Id pilot.BaseUrl Map.empty starter m.Id
                    else m
                addRow (Some item) |> ignore
    | None ->
        match originalOpt with
        | Some provider ->
            for m in provider.Models.Values do addRow (Some m) |> ignore
        | None ->
            let starter = activeVariant |> Option.map (fun v -> v.Models) |> Option.defaultValue []
            for pm in starter do addRow (Some(ProviderPresets.toProviderModel pm)) |> ignore

    loadingRows <- false

    let clearKey = CheckBox(Content = "移除此配置的已保存密钥")
    let originalCredential = originalValue originalOpt (fun provider -> provider.LocalCredentialId)
    let legacyKey = originalValue originalOpt (fun provider -> provider.ApiKey)
    let hasStoredKey =
        match pilotOpt with
        | Some pilot -> PilotKeyStore.HasSavedKey pilot.Id
        | None -> not (String.IsNullOrWhiteSpace originalCredential && String.IsNullOrWhiteSpace legacyKey)

    let mutable lastUrl : string | null = initialUrl
    let mutable templatesUpdating = false

    let updateKeyState () =
        match pilotOpt with
        | Some pilot ->
            let saved = PilotKeyStore.HasSavedKey pilot.Id
            let envKey = not (String.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable pilot.EnvName))
            clearKey.IsVisible <- false
            keyState.Text <-
                if not PilotKeyStore.CanSaveLocally then
                    sprintf "当前系统不支持本机加密保存，请设置环境变量 %s。" pilot.EnvName
                elif saved then
                    "本机已保存 DPAPI 加密密钥；留空保留，输入新密钥将验证后替换。"
                elif envKey then
                    sprintf "检测到环境变量 %s；输入新密钥将验证并加密保存到本机。" pilot.EnvName
                else
                    sprintf "未配置凭证。输入 API Key 后保存（自动验证权限），或设置环境变量 %s。" pilot.EnvName
        | None ->
            let originalAddress = sameEndpoint initialUrl urlBox.Text
            clearKey.IsVisible <- originalOpt.IsSome && hasStoredKey && originalAddress
            keyState.Text <-
                if originalOpt.IsSome && not originalAddress then "API 地址已更改。请为新地址提供密钥或环境变量。"
                else credentialHint originalCredential legacyKey

    let definition (models: IReadOnlyDictionary<string, ProviderModel>) (defaultModel: string | null)
                   (credentialId: string | null) (usageOptions: ProviderUsageOptions | null)
                   (headers: IReadOnlyDictionary<string, string> | null) (timeoutMs: Nullable<int>) =
        let keepStoredKey = sameEndpoint initialUrl urlBox.Text && clearKey.IsChecked <> Nullable true
        let envNames =
            match originalOpt with
            | Some provider when clean envBox.Text = originalEnv -> provider.EnvNames
            | _ -> splitList envBox.Text :> IReadOnlyList<string>
        ProviderDefinition(
            clean idBox.Text,
            optional (clean nameBox.Text),
            optional (clean urlBox.Text),
            (if keepStoredKey && isNull credentialId then legacyKey else null),
            envNames,
            defaultModel,
            models,
            Website = optional (clean websiteBox.Text),
            Notes = optional (clean notesBox.Text),
            LocalCredentialId = (if not (isNull credentialId) then credentialId elif keepStoredKey then originalCredential else null),
            Usage = usageOptions,
            Headers = headers,
            TimeoutMs = timeoutMs
        )

    let connection () : (string | null) * (string | null) =
        match pilotOpt with
        | Some pilot ->
            let entered = clean apiKeyBox.Text
            let key : string | null =
                if entered <> "" then entered
                else
                    match ProviderPilots.TryResolve(resolution, pilot.Id) with
                    | true, NonNull settings, _ -> settings.ApiKey
                    | _ -> null
            pilot.BaseUrl, key
        | None ->
            let draft = definition (Dictionary<string, ProviderModel>()) null null null null (Nullable())
            let key : string | null =
                match optional (clean apiKeyBox.Text) with
                | NonNull entered -> entered
                | Null -> ChatClientFactory.ResolveProviderCredential(ProviderResolution.FromProcess(ProviderCatalog.Empty), draft, draft.BaseUrl)
            draft.BaseUrl, key

    let resolvedCustomHeaders () : Result<IReadOnlyDictionary<string, string> | null, string> =
        if isBuiltIn then Ok null
        else
            match parseHeadersText headersBox.Text with
            | Error err -> Error err
            | Ok None -> Ok null
            | Ok (Some map) -> Ok(ProviderCatalog.ExpandHeaders(map, Func<string, string | null>(Environment.GetEnvironmentVariable)))

    let originalUsage = match originalOpt with Some provider -> provider.Usage | None -> null
    let usageEditor = ProviderUsageView.editorWithLayout token (fun () -> optional (clean urlBox.Text)) connection originalUsage true

    let mutable fetchedModels: ProviderModel array = [||]
    let mutable scope = Remote
    let isGo = pilotOpt |> Option.exists (fun p -> p.Id = "opencode-go")
    let catalogConnection publicOnly =
        if publicOnly then (initialUrl : string | null), null, Ok null
        else
            let address, key = connection ()
            address, key, resolvedCustomHeaders ()
    let catalogBtn = Button(Content = "查看公开目录")
    catalogBtn.Classes.Add "btn-subtle"
    let fetchBtn = Button(Content = "获取模型列表", Padding = Thickness(12., 7.))
    fetchBtn.Classes.Add "btn-subtle"
    let refreshModelsBtn = Button(Content = "刷新", Padding = Thickness(10., 7.), IsVisible = false)
    refreshModelsBtn.Classes.Add "btn-subtle"
    let addManualBtn = button "+ 手动添加" (fun () -> (addRow None).Id.Focus() |> ignore)
    let loadPresetModelsBtn = Button(Content = "恢复预设模型", Padding = Thickness(10., 7.))
    loadPresetModelsBtn.Classes.Add "btn-subtle"
    loadPresetModelsBtn.IsVisible <-
        activeVariant |> Option.exists (fun v -> not v.Models.IsEmpty)

    let mutable busy = false
    let body = StackPanel(Spacing = 12., Margin = Thickness(0., 0., 12., 0.))
    let saveBtn = Button(Content = (if editing then "保存" else "添加"), Padding = Thickness(18., 7.))
    saveBtn.Classes.Add "btn-primary"
    let setBusy value =
        busy <- value
        body.IsEnabled <- not value
        saveBtn.IsEnabled <- not value

    let resetCatalog () =
        if refreshModelsBtn.IsVisible then status.Text <- ""
        fetchedModels <- [||]
        discovered <- Map.empty
        scope <- Remote
        fetchBtn.Content <- "获取模型列表"
        refreshModelsBtn.IsVisible <- false
        catalogBtn.Content <- "查看公开目录"
        catalogBtn.IsVisible <- isGo && (clean apiKeyBox.Text <> "" || ProviderPilots.HasCredential(resolution, "opencode-go"))

    resetCatalog ()
    for field in [ apiKeyBox; envBox; headersBox ] do
        field.PropertyChanged.Add(fun e ->
            if e.Property = TextBox.TextProperty then resetCatalog ())
    clearKey.IsCheckedChanged.Add(fun _ -> resetCatalog ())

    let setCatalog (latestFetched: ProviderModel array) =
        fetchedModels <- latestFetched
        discovered <- latestFetched |> Array.map (fun m -> m.Id, m) |> Map.ofArray
        fetchBtn.Content <- sprintf "%s (%d)" (if scope = Remote then "选择模型" else scope.Label) latestFetched.Length
        refreshModelsBtn.IsVisible <- true
        catalogBtn.Content <- if scope = GoPublic then "查看工作区目录" else "查看公开目录"

    let applyPickerResults (latestFetched: ProviderModel array) (checkedIds: Set<string>) =
        let currentModels = [ for row in rows -> modelValue row ]
        let nextModels = applyPickerSelection currentModels latestFetched checkedIds
        let presetModels = activeVariant |> Option.map (fun v -> v.Models) |> Option.defaultValue []
        rows.Clear()
        for item in nextModels do
            let enriched =
                if String.IsNullOrWhiteSpace(clean item.Name) || isNull item.Capabilities then
                    let resolved = resolveRowMetadata (clean idBox.Text) (optional (clean urlBox.Text)) discovered presetModels item.Id
                    mergeBlankCapabilities item resolved
                else item
            addRow (Some enriched) |> ignore
        syncRowUI ()
        report false (sprintf "已选 %d 个模型，保存后可在对话中选择。" rows.Count)

    let openPickerDialog () =
        let baseUrl, key, headers = catalogConnection (scope = GoPublic)
        let refresh ct = task {
            let! result = listModels(baseUrl, key, Result.defaultValue null headers, ct)
            if result.Ok && not ct.IsCancellationRequested && not token.IsCancellationRequested then
                setCatalog (result.Models |> Seq.toArray)
                report false result.Message
            return result
        }
        let configured = [ for row in rows -> clean row.Id.Text ] |> List.filter (fun s -> s <> "")
        let presetModels = activeVariant |> Option.map (fun v -> v.Models) |> Option.defaultValue []
        task {
            let! selection = showModelPicker owner baseUrl scope refresh fetchedModels configured presetModels (clean idBox.Text)
            match selection with
            | Some (latest, chosen) when not token.IsCancellationRequested ->
                applyPickerResults latest chosen
            | _ -> ()
        } |> ignore

    let runFetch openDialogOnSuccess publicOnly =
        if not busy then
            let baseUrl, key, headerResult = catalogConnection publicOnly
            if hasUrlPlaceholder baseUrl then
                report true "请先替换 API 地址中的占位符（如 <resource>、<account_id>、<project>）。"
            else
                match endpoint baseUrl, headerResult with
                | None, _ -> report true "请输入 HTTPS API 地址，或使用 HTTP 回环地址连接本机服务。"
                | _, Error headerErr -> report true headerErr
                | Some _, Ok headers ->
                    setBusy true
                    report false "正在获取对话模型列表…"
                    task {
                        try
                            let! result = listModels(baseUrl, key, headers, token)
                            if not token.IsCancellationRequested then
                                if not result.Ok then
                                    report true result.Message
                                else
                                    scope <- if not isGo then Remote elif String.IsNullOrWhiteSpace key then GoPublic else GoWorkspace
                                    setCatalog (result.Models |> Seq.toArray)
                                    report false result.Message
                                    if openDialogOnSuccess && fetchedModels.Length > 0 then
                                        setBusy false
                                        openPickerDialog ()
                        finally
                            if not token.IsCancellationRequested then setBusy false
                    } |> ignore

    fetchBtn.Click.Add(fun _ ->
        if fetchedModels.Length > 0 then openPickerDialog () else runFetch true (scope = GoPublic))
    refreshModelsBtn.Click.Add(fun _ -> runFetch true (scope = GoPublic))
    catalogBtn.Click.Add(fun _ -> runFetch true (scope <> GoPublic))

    loadPresetModelsBtn.Click.Add(fun _ ->
        match activeVariant with
        | Some variant when not variant.Models.IsEmpty ->
            let existing = HashSet<string>(rows |> Seq.map (fun r -> clean r.Id.Text), StringComparer.OrdinalIgnoreCase)
            let mutable added = 0
            for pm in variant.Models do
                if existing.Add pm.Id then
                    addRow (Some(ProviderPresets.toProviderModel pm)) |> ignore
                    added <- added + 1
            syncRowUI ()
            report false (if added > 0 then sprintf "已补全 %d 个预设模型。" added else "预设模型已全部在列表中。")
        | _ -> ())

    if not isBuiltIn then
        nameBox.TextChanged.Add(fun _ ->
            if not idManuallyEdited && not templatesUpdating then
                let occupied = HashSet<string>(StringComparer.OrdinalIgnoreCase)
                occupied.UnionWith resolution.Catalog.Providers.Keys
                occupied.UnionWith(ProviderPilots.All |> Seq.map (fun pilot -> pilot.Id))
                idBox.Text <- ProviderPresets.suggestProviderId nameBox.Text occupied)

    urlBox.PropertyChanged.Add(fun e ->
        if e.Property = TextBox.TextProperty then
            for row in rows do row.ImageInput.IsChecked <- Nullable false)
    urlBox.TextChanged.Add(fun _ ->
        if not templatesUpdating && not isBuiltIn && not (sameEndpoint lastUrl urlBox.Text) then
            apiKeyBox.Text <- ""
            envBox.Text <- ""
            clearKey.IsChecked <- Nullable false
            resetCatalog ()
            status.Text <- ""
        lastUrl <- urlBox.Text
        for row in rows do refreshRowThinking row
        updateKeyState ()
        usageEditor.Refresh ())

    let currentKeyUrl () =
        match activeVariant with
        | Some v when not (String.IsNullOrWhiteSpace v.KeyUrl) -> Some v.KeyUrl
        | _ ->
            match pilotOpt with
            | Some p when p.Id = "openai" -> Some "https://platform.openai.com/api-keys"
            | Some p when p.Id = "deepseek" -> Some "https://platform.deepseek.com/api_keys"
            | Some _ -> Some "https://opencode.ai/console"
            | None -> None

    let getKeyLink =
        let b = button "获取 API Key ↗" (fun () ->
            match currentKeyUrl () with
            | Some linkUrl -> openLink owner linkUrl
            | None -> ())
        b.IsVisible <- (currentKeyUrl ()).IsSome
        b

    // Helper bar at top: Preset bar + Version pills
    let presetBarHost = StackPanel(Spacing = 8.)
    let rec buildPresetBar () =
        getKeyLink.IsVisible <- (currentKeyUrl ()).IsSome
        presetBarHost.Children.Clear()
        match presetOpt with
        | Some preset ->
            let header = Grid(ColumnDefinitions = ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12.)
            let iconControl = badge preset.BadgeText
            let info = StackPanel(Spacing = 2., VerticalAlignment = VerticalAlignment.Center)
            let titleText = text 14. preset.Name
            titleText.FontWeight <- FontWeight.SemiBold
            info.Children.Add titleText
            if preset.Domain <> "" then info.Children.Add(hint preset.Domain)
            Grid.SetColumn(info, 1)
            header.Children.Add iconControl
            header.Children.Add info

            let rightBtns = horizontal ()
            if isBuiltIn then
                let cloneCustomBtn = button "另存为自定义连接" (fun () ->
                    let occupied = HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    occupied.UnionWith resolution.Catalog.Providers.Keys
                    occupied.UnionWith(ProviderPilots.All |> Seq.map (fun pilot -> pilot.Id))
                    let nextId = ProviderPresets.suggestProviderId (clean nameBox.Text + "-custom") occupied
                    callbacks.OnSelectTarget(CustomProvider(nextId, presetOpt, activeVariant |> Option.map (fun v -> v.Key), None)))
                rightBtns.Children.Add cloneCustomBtn
            if (not isBuiltIn && originalOpt.IsNone) || openedFromGallery then
                rightBtns.Children.Add(button "更换预设" callbacks.OnSwitchPreset)
            if rightBtns.Children.Count > 0 then
                Grid.SetColumn(rightBtns, 2)
                rightBtns.VerticalAlignment <- VerticalAlignment.Center
                header.Children.Add rightBtns

            let barStack = StackPanel(Spacing = 10.)
            barStack.Children.Add header
            match activeVariant with
            | Some v when v.HelperNote <> "" -> barStack.Children.Add(hint v.HelperNote)
            | _ -> ()

            if preset.Variants.Length > 1 && originalOpt.IsNone then
                let verRow = horizontal ()
                verRow.VerticalAlignment <- VerticalAlignment.Center
                let verLabel = hint "版本："
                verLabel.VerticalAlignment <- VerticalAlignment.Center
                verRow.Children.Add verLabel
                for v in preset.Variants do
                    let isSelected = activeVariant |> Option.exists (fun a -> a.Key = v.Key)
                    let pill = Button(Content = v.Label, Padding = Thickness(10., 5.))
                    pill.Classes.Add(if isSelected then "nav-row-active" else "nav-row")
                    pill.Click.Add(fun _ ->
                        if not isSelected then
                            let unshadowedPilot =
                                v.PilotId
                                |> Option.bind (fun pid ->
                                    match ProviderPilots.TryGet(pid) with
                                    | true, NonNull pl when not (ProviderPilots.IsShadowed(resolution, pl)) -> Some pid
                                    | _ -> None)
                            match unshadowedPilot with
                            | Some pid ->
                                callbacks.OnSelectTarget(BuiltInPilot(pid, Some preset, Some v.Key))
                            | None ->
                                if isBuiltIn then
                                    let occupied = HashSet<string>(StringComparer.OrdinalIgnoreCase)
                                    occupied.UnionWith resolution.Catalog.Providers.Keys
                                    occupied.UnionWith(ProviderPilots.All |> Seq.map (fun pl -> pl.Id))
                                    let nextId =
                                        if not (occupied.Contains v.SuggestedId) then v.SuggestedId
                                        else ProviderPresets.suggestProviderId v.SuggestedId occupied
                                    callbacks.OnSelectTarget(CustomProvider(nextId, Some preset, Some v.Key, None))
                                else
                                    templatesUpdating <- true
                                    activeVariant <- Some v
                                    nameBox.Text <- if v.ProviderName <> "" then v.ProviderName else preset.Name
                                    urlBox.Text <- v.BaseUrl
                                    websiteBox.Text <- v.Website
                                    envBox.Text <- String.concat ", " v.EnvNames
                                    apiKeyBox.Text <- ""
                                    if not idManuallyEdited then
                                        let occupied = HashSet<string>(StringComparer.OrdinalIgnoreCase)
                                        occupied.UnionWith resolution.Catalog.Providers.Keys
                                        occupied.UnionWith(ProviderPilots.All |> Seq.map (fun pl -> pl.Id))
                                        let nextId =
                                            if not (occupied.Contains v.SuggestedId) then v.SuggestedId
                                            else ProviderPresets.suggestProviderId v.SuggestedId occupied
                                        idBox.Text <- nextId
                                    rows.Clear()
                                    for pm in v.Models do addRow (Some(ProviderPresets.toProviderModel pm)) |> ignore
                                    syncRowUI ()
                                    loadPresetModelsBtn.IsVisible <- not v.Models.IsEmpty
                                    resetCatalog ()
                                    templatesUpdating <- false
                                    updateKeyState ()
                                    buildPresetBar ())
                    verRow.Children.Add pill
                barStack.Children.Add verRow
            presetBarHost.Children.Add(panel 12. barStack)
        | None when originalOpt.IsNone ->
            let bar = Grid(ColumnDefinitions = ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12.)
            bar.Children.Add(badge "CU")
            let info = StackPanel(Spacing = 2., VerticalAlignment = VerticalAlignment.Center)
            let lbl = text 14. "自定义配置"
            lbl.FontWeight <- FontWeight.SemiBold
            info.Children.Add lbl
            info.Children.Add(hint "手动填写 OpenAI 兼容 API 地址、密钥与模型列表。")
            Grid.SetColumn(info, 1)
            bar.Children.Add info
            let sw = button "更换预设" callbacks.OnSwitchPreset
            Grid.SetColumn(sw, 2)
            bar.Children.Add sw
            presetBarHost.Children.Add(panel 12. bar)
        | None -> ()

    buildPresetBar ()

    // Action buttons for connection & credentials
    let verifyPilotBtn = button "验证当前凭证" (fun () ->
        match pilotOpt with
        | Some pilot when not busy ->
            setBusy true
            report false "正在验证凭证权限（不会发起对话推理）…"
            let entered = clean apiKeyBox.Text
            task {
                try
                    let! result = ProviderPilots.CheckAsync(pilot.Id, (if entered = "" then null else entered), token, Option.toObj selectedDefaultModel)
                    if not token.IsCancellationRequested then
                        report (not result.Ok) result.Message
                finally
                    if not token.IsCancellationRequested then setBusy false
            } |> ignore
        | _ -> ())
    verifyPilotBtn.IsVisible <- isBuiltIn

    let forgetPilotBtn = button "移除本机密钥" (fun () ->
        match pilotOpt with
        | Some pilot ->
            let ok, err = PilotKeyStore.TryForget pilot.Id
            if ok then
                apiKeyBox.Text <- ""
                resetCatalog ()
                updateKeyState ()
                report false "已移除本机保存的密钥（环境变量不受影响）。"
            else
                report true err
        | None -> ())
    forgetPilotBtn.IsVisible <- isBuiltIn && PilotKeyStore.CanSaveLocally && (pilotOpt |> Option.exists (fun pl -> PilotKeyStore.HasSavedKey pl.Id))

    let testConnBtn = button "测试连接" (fun () ->
        let address, key = connection ()
        match ProviderModelDiscovery.TryParseBaseUri address with
        | true, NonNull uri when KiloGateway.IsEndpoint uri ->
            match resolvedCustomHeaders () with
            | Error msg -> report true msg
            | Ok headers ->
                setBusy true
                report false "正在验证 Kilo 默认模型，不会发起推理…"
                task {
                    try
                        let! result = ProviderModelDiscovery.CheckConnectionAsync(address, key, headers, Option.toObj selectedDefaultModel, token)
                        if not token.IsCancellationRequested then report (not result.Ok) result.Message
                    finally
                        if not token.IsCancellationRequested then setBusy false
                } |> ignore
        | _ -> runFetch false false)
    testConnBtn.IsVisible <- not isBuiltIn

    let removeBtn = button "移除配置" ignore
    removeBtn.IsVisible <- not isBuiltIn && originalOpt.IsSome
    let mutable confirmRemoval = false

    let forgetCredential (credentialId: string | null) =
        match credentialId with
        | Null -> true
        | NonNull cid -> fst (ProviderCredentialStore.TryForget cid)
    let usageCredential (options: ProviderUsageOptions | null) =
        match options with Null -> null | NonNull value -> value.LocalCredentialId
    let forgetReplacedCredentials current =
        [ originalCredential; usageCredential originalUsage ]
        |> List.distinct
        |> List.filter (fun cid -> not (List.contains cid current))
        |> List.map forgetCredential
        |> List.forall id
    let saveKey forUsage pending : Result<string option, string | null> =
        match pending with
        | None -> Ok None
        | Some (address, value) ->
            let credentialId = Guid.NewGuid().ToString("N")
            let ok, error =
                if forUsage then ProviderCredentialStore.TrySaveUsage(credentialId, address, value)
                else ProviderCredentialStore.TrySave(credentialId, address, value)
            if ok then Ok(Some credentialId) else Error error

    removeBtn.Click.Add(fun _ ->
        match originalOpt with
        | Some original when not busy && not confirmRemoval ->
            confirmRemoval <- true
            removeBtn.Content <- "确认移除配置"
            report true "移除此提供商及其模型后，使用这些模型的对话需要重新选择模型。"
        | Some original when not busy ->
            try
                ProviderCatalog.RemoveProvider(original, path)
                let msg =
                    if forgetReplacedCredentials [] then "已移除提供商。"
                    else "已移除提供商。系统未能清理原加密密钥。"
                callbacks.OnSaved { Message = msg; ModelId = None }
            with ex when isFileError ex -> report true (fileError "移除配置" ex)
        | _ -> ())

    saveBtn.Click.Add(fun _ ->
        if busy then () else
        confirmRemoval <- false
        removeBtn.Content <- "移除配置"

        let ids = HashSet<string>(StringComparer.OrdinalIgnoreCase)
        let invalidModels =
            rows.Count = 0
            || (rows |> Seq.exists (fun row ->
                let modelId = clean row.Id.Text
                String.IsNullOrWhiteSpace modelId || not (ids.Add modelId)
                || (clean row.Context.Text <> "" && (positiveInt (clean row.Context.Text)).IsNone)))

        let key = optional (clean apiKeyBox.Text)

        match pilotOpt with
        | Some pilot ->
            if invalidModels then
                report true "请至少保留一个模型，并填写不重复的模型 ID 与正整数上下文窗口。"
            elif not (isNull key) && not (PilotKeyStore.IsValidKey key) then
                report true "密钥格式无效，请检查空格与非 ASCII 字符。"
            else
                let modelsMap = Dictionary<string, ProviderModel>(StringComparer.OrdinalIgnoreCase)
                for row in rows do
                    let m = modelValue row
                    modelsMap.Add(m.Id, m)
                let chosenDefault =
                    selectedDefaultModel
                    |> Option.filter modelsMap.ContainsKey
                    |> Option.defaultWith (fun () -> modelsMap.Keys |> Seq.head)

                let finishPilotSave (newKey: string option) =
                    try
                        match newKey with
                        | Some value ->
                            ProviderCatalog.SavePilotWithKey(pilot.Id, chosenDefault, modelsMap, path, value)
                            apiKeyBox.Text <- ""
                        | None -> ProviderCatalog.SavePilotCatalog(pilot.Id, chosenDefault, modelsMap, path)
                        let qualified = pilot.Id + "/" + chosenDefault
                        let msg =
                            if newKey.IsSome then sprintf "已验证密钥并保存 %s（共 %d 个模型）。" pilot.Name modelsMap.Count
                            else sprintf "已保存 %s 模型目录（共 %d 个模型）。" pilot.Name modelsMap.Count
                        callbacks.OnSaved { Message = msg; ModelId = Some qualified }
                    with ex when isFileError ex ->
                        report true (fileError "保存配置" ex)

                match key with
                | NonNull enteredKey ->
                    setBusy true
                    report false "正在验证新 API 密钥并保存…"
                    task {
                        try
                            let! check = ProviderPilots.CheckAsync(pilot.Id, enteredKey, token, chosenDefault)
                            if not token.IsCancellationRequested then
                                if not check.Ok then
                                    report true check.Message
                                else
                                    finishPilotSave (Some enteredKey)
                        finally
                            if not token.IsCancellationRequested then setBusy false
                    } |> ignore
                | Null ->
                    finishPilotSave None
        | None ->
            let providerId = clean idBox.Text
            let legacyAddress = originalOpt.IsSome && sameEndpoint initialUrl urlBox.Text
            let envNames = splitList envBox.Text
            let invalidId =
                originalOpt.IsNone
                && (not (Regex.IsMatch(providerId, "^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$"))
                    || ProviderPilots.All |> Seq.exists (fun pl -> String.Equals(pl.Id, providerId, StringComparison.OrdinalIgnoreCase)))
            let issue =
                if invalidId then Some "提供商 ID 须以字母或数字开头，最多 64 个字符，且请避开内置提供商 ID。"
                elif originalOpt.IsNone && String.IsNullOrWhiteSpace nameBox.Text then Some "请输入显示名称。"
                elif hasUrlPlaceholder urlBox.Text then Some "请先替换 API 地址中的占位符（如 <resource>、<account_id>、<project>）。"
                elif not legacyAddress && (endpoint urlBox.Text).IsNone then Some "请输入 HTTPS API 地址，或使用 HTTP 回环地址连接本机服务。"
                elif clean envBox.Text <> originalEnv && (envNames |> Array.exists (fun v -> not (Regex.IsMatch(v, "^[A-Za-z_][A-Za-z0-9_]*$")))) then
                    Some "环境变量名称可使用字母、数字和下划线，多个名称用逗号分隔。"
                elif invalidModels then Some "请至少保留或添加一个模型，并填写不重复的模型 ID 与正整数上下文窗口。"
                elif not (isNull key) && not (PilotKeyStore.IsValidKey key) then Some "密钥格式无效，请检查空格和特殊字符。"
                else None
            match issue, parseHeadersText headersBox.Text, parseTimeoutSeconds timeoutBox.Text, usageEditor.Read() with
            | Some errMsg, _, _, _
            | None, Error errMsg, _, _
            | None, Ok _, Error errMsg, _
            | None, Ok _, Ok _, Error errMsg -> report true errMsg
            | None, Ok parsedHeaders, Ok parsedTimeout, Ok usageDraft ->
                let models = Dictionary<string, ProviderModel>(StringComparer.OrdinalIgnoreCase)
                for row in rows do
                    let m = modelValue row
                    models.Add(m.Id, m)
                let chosenDefault =
                    selectedDefaultModel
                    |> Option.filter models.ContainsKey
                    |> Option.defaultWith (fun () -> models.Keys |> Seq.head)
                let inferenceKey = key |> Option.ofObj |> Option.map (fun value -> clean urlBox.Text, value)
                match saveKey false inferenceKey with
                | Error error -> report true error
                | Ok credentialId ->
                    match saveKey true usageDraft.PendingKey with
                    | Error error ->
                        forgetCredential (Option.toObj credentialId) |> ignore
                        report true error
                    | Ok usageId ->
                        let usage =
                            usageDraft.Options
                            |> Option.map (fun options ->
                                match usageId with
                                | Some uid -> ProviderUsageView.withCredential options uid
                                | None -> options)
                            |> Option.toObj
                        let draft = definition models chosenDefault (Option.toObj credentialId) usage (Option.toObj parsedHeaders) parsedTimeout
                        try
                            ProviderCatalog.SaveProvider(draft, Option.toObj originalOpt, path)
                            let cleaned = forgetReplacedCredentials [ draft.LocalCredentialId; usageCredential draft.Usage ]
                            let msg =
                                if cleaned then "已保存提供商配置。"
                                else "已保存提供商配置。系统未能清理原加密密钥。"
                            callbacks.OnSaved { Message = msg; ModelId = Some(providerId + "/" + chosenDefault) }
                        with ex when isFileError ex ->
                            forgetCredential (Option.toObj credentialId) |> ignore
                            forgetCredential (Option.toObj usageId) |> ignore
                            report true (fileError "保存配置" ex))

    // Layout assembly (CC-Switch style)
    let identityGrid = Grid(ColumnDefinitions = ColumnDefinitions("*,*"), ColumnSpacing = 12.)
    addColumn identityGrid 0 (field (if isBuiltIn then "名称" else "名称 *") nameBox)
    addColumn identityGrid 1 (field (if isBuiltIn then "官网链接" else "备注（可选）") (if isBuiltIn then websiteBox else notesBox))

    let apiKeyActions = horizontal ()
    apiKeyActions.Children.Add getKeyLink
    if isBuiltIn then
        apiKeyActions.Children.Add verifyPilotBtn
        apiKeyActions.Children.Add forgetPilotBtn

    let endpointRow = Grid(ColumnDefinitions = ColumnDefinitions("*,Auto"), ColumnSpacing = 8.)
    endpointRow.Children.Add urlBox
    let endpointActions = horizontal ()
    if not isBuiltIn then
        endpointActions.Children.Add testConnBtn
    Grid.SetColumn(endpointActions, 1)
    endpointRow.Children.Add endpointActions

    let modelHeaderBar = Grid(ColumnDefinitions = ColumnDefinitions("*,Auto"), ColumnSpacing = 12.)
    modelHeading.Margin <- Thickness(0.)
    modelHeaderBar.Children.Add modelHeading
    let modelActions = horizontal ()
    modelActions.Children.Add fetchBtn
    modelActions.Children.Add catalogBtn
    modelActions.Children.Add refreshModelsBtn
    modelActions.Children.Add addManualBtn
    modelActions.Children.Add loadPresetModelsBtn
    Grid.SetColumn(modelActions, 1)
    modelHeaderBar.Children.Add modelActions

    let modelHeaders = modelGrid ()
    [ "菜单显示名"; "实际请求模型"; "上下文窗口"; "思考等级"; "图像输入"; "操作" ]
    |> List.iteri (fun idx lbl -> addColumn modelHeaders idx (hint lbl))

    let advancedLayout = StackPanel(Spacing = 10., Margin = Thickness(0., 8., 0., 0.))
    if not isBuiltIn then
        advancedLayout.Children.Add(field "官网链接（可选）" websiteBox)
        advancedLayout.Children.Add(field "提供商 ID" idBox)
        advancedLayout.Children.Add(field "密钥环境变量（可选，逗号分隔）" envBox)
        advancedLayout.Children.Add(field "自定义请求头（可选，支持 {env:VAR} 展开）" headersBox)
        advancedLayout.Children.Add(field "请求超时（可选，单位秒）" timeoutBox)
        advancedLayout.Children.Add usageEditor.Control
    let advancedExpander = Expander(Header = "高级选项", Content = advancedLayout, HorizontalAlignment = HorizontalAlignment.Stretch)
    advancedExpander.IsVisible <- not isBuiltIn

    [ presetBarHost :> Control
      section "基本信息"
      identityGrid
      section "凭证与端点"
      field "API Key" apiKeyBox
      clearKey
      keyState
      apiKeyActions
      field (if isBuiltIn then "API 请求地址（内置固定）" else "API 请求地址 *") endpointRow
      modelHeaderBar
      hint "仅为支持图片的模型勾选「图像输入」。独立视觉检查默认跟随当前模型，可在「设置 → 模型」指定其他模型或关闭。"
      modelHeaders
      modelRowsPanel
      field "默认使用模型" defaultModelCombo
      advancedExpander ]
    |> List.iter body.Children.Add

    let topBar = Grid(ColumnDefinitions = ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12., Margin = Thickness(0., 0., 0., 12.))
    let backBtn = button "返回" callbacks.OnBack
    let headingText =
        if isBuiltIn then sprintf "配置 %s" initialName
        elif originalOpt.IsSome then sprintf "编辑 %s" initialName
        else "添加模型提供商"
    let heading = text 21. headingText
    heading.FontWeight <- FontWeight.SemiBold
    heading.VerticalAlignment <- VerticalAlignment.Center
    topBar.Children.Add backBtn
    Grid.SetColumn(heading, 1)
    topBar.Children.Add heading

    let footerButtons = horizontal ()
    footerButtons.HorizontalAlignment <- HorizontalAlignment.Right
    footerButtons.Children.Add(button "取消" callbacks.OnBack)
    footerButtons.Children.Add saveBtn
    let footer = Grid(ColumnDefinitions = ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12., Margin = Thickness(0., 12., 0., 0.))
    addColumn footer 0 removeBtn
    addColumn footer 1 status
    addColumn footer 2 footerButtons
    status.VerticalAlignment <- VerticalAlignment.Center

    let root = DockPanel()
    DockPanel.SetDock(topBar, Dock.Top)
    DockPanel.SetDock(footer, Dock.Bottom)
    root.Children.Add topBar
    root.Children.Add footer
    root.Children.Add(scroll body)

    updateKeyState ()
    syncRowUI ()
    root

let buildFormView (owner: Window) = buildFormViewWithDiscovery ProviderModelDiscovery.ListAsync owner
