module Janus.App.ProviderSetup

open System
open System.Collections.Generic
open System.Diagnostics
open System.IO
open System.Text.Json
open System.Threading
open System.Threading.Tasks
open Avalonia
open Avalonia.Automation
open Avalonia.Controls
open Avalonia.Controls.Primitives
open Avalonia.Layout
open Avalonia.Media
open Avalonia.Threading
open Janus.Runtime

type private ViewMode =
    | ListView
    | PresetPickerView
    | FormView of ProviderEditor.FormTarget * openedFromGallery: bool

let private tryLoadResolution () =
    try
        Some(ProviderResolution.FromProcess())
    with
    | :? IOException
    | :? UnauthorizedAccessException
    | :? JsonException
    | :? InvalidOperationException -> None

let private summarizeModels (models: seq<string>) =
    let items = models |> Seq.toArray
    if items.Length = 0 then "未配置模型"
    else
        let preview = items |> Array.truncate 5 |> String.concat " · "
        if items.Length > 5 then sprintf "%d 个模型：%s …" items.Length preview
        else sprintf "%d 个模型：%s" items.Length preview

let private presetBadgeForProvider (providerId: string | null) (baseUrl: string | null) (fallbackName: string) =
    let url = match baseUrl with Null -> "" | NonNull s -> s
    let pid = match providerId with Null -> "" | NonNull s -> s.Trim()
    let matched =
        ProviderPresets.all
        |> List.tryFind (fun p ->
            (pid <> ""
             && (String.Equals(p.Id, pid, StringComparison.OrdinalIgnoreCase)
                 || p.Variants |> List.exists (fun v -> String.Equals(v.SuggestedId, pid, StringComparison.OrdinalIgnoreCase))))
            || (not (String.IsNullOrWhiteSpace url)
                && p.Variants
                   |> List.exists (fun v ->
                       not (String.IsNullOrWhiteSpace v.BaseUrl)
                       && not (v.BaseUrl.Contains('<'))
                       && url.StartsWith(v.BaseUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))))
    match matched with
    | Some p -> p.BadgeText
    | None ->
        let cleaned = fallbackName.Trim()
        let letters =
            if cleaned.Length >= 2 then cleaned.Substring(0, 2).ToUpperInvariant()
            elif cleaned.Length = 1 then cleaned.ToUpperInvariant()
            else "AI"
        letters

let private pilotUsageOf (loaded: ProviderResolution) (pilotId: string) : ProviderUsageOptions | null =
    match loaded.Catalog.PilotCatalogs.TryGetValue pilotId with
    | true, catalog -> catalog.Usage
    | _ -> null

let private withUsage (provider: ProviderDefinition) (usage: ProviderUsageOptions | null) =
    ProviderDefinition(
        provider.Id,
        provider.Name,
        provider.BaseUrl,
        provider.ApiKey,
        provider.EnvNames,
        provider.DefaultModel,
        provider.Models,
        Website = provider.Website,
        Notes = provider.Notes,
        LocalCredentialId = provider.LocalCredentialId,
        Usage = usage,
        Headers = provider.Headers,
        TimeoutMs = provider.TimeoutMs
    )

type private CardConfig =
    { BadgeText: string
      Name: string
      Detail: string
      Subtitle: string
      ActionLabel: string
      Enabled: bool
      UsageBaseUrl: string | null
      ConfiguredUsage: ProviderUsageOptions | null
      HasInferenceKey: bool
      Connection: unit -> (string | null) * (string | null)
      OnAction: unit -> unit
      OnCheck: CancellationToken -> Task<bool * string>
      OnSaveUsage: ProviderUsageOptions option -> Result<string, string> }

/// refreshAndCheck: called with the qualified model id after a save; refreshes the
/// model catalog and checks the Host configuration source and requested model.
let private mount (host: Border) (owner: Window) (refreshAndCheck: string option -> bool) =
    let path = ProviderCatalog.ResolvePath()

    let mutable mode = ListView
    let mutable resolution = tryLoadResolution ()
    let mutable listStatusText = ""
    let mutable listStatusError = false
    let mutable selectedCategory: string option = None
    let mutable searchQuery = ""
    let mutable activeCleanup: (unit -> unit) option = None

    let clearCleanup () =
        match activeCleanup with
        | Some cleanup ->
            activeCleanup <- None
            cleanup ()
        | None -> ()

    let nextProviderId (suggested: string) =
        let occupied = HashSet<string>(StringComparer.OrdinalIgnoreCase)
        resolution |> Option.iter (fun loaded -> occupied.UnionWith loaded.Catalog.Providers.Keys)
        occupied.UnionWith(ProviderPilots.All |> Seq.map (fun pilot -> pilot.Id))
        if not (occupied.Contains suggested) then suggested
        else ProviderPresets.suggestProviderId suggested occupied

    let rec setMode next =
        clearCleanup ()
        mode <- next
        render ()

    and renderListView () =
        let listCts = new CancellationTokenSource()
        let listToken = listCts.Token
        activeCleanup <-
            Some(fun () ->
                listCts.Cancel()
                listCts.Dispose())

        let usageRefreshers = ResizeArray<unit -> unit>()
        let title = ProviderEditor.text 25. "提供商"
        title.FontFamily <- Theme.display
        title.FontWeight <- FontWeight.SemiBold
        let summary = ProviderEditor.hint "配置模型连接、查询用量并检测连通性。"
        let refreshAllBtn =
            ProviderEditor.button "刷新余额" (fun () ->
                for refresh in usageRefreshers do refresh ())
        refreshAllBtn.VerticalAlignment <- VerticalAlignment.Center
        refreshAllBtn.IsVisible <- false
        let addBtn = Button(Content = "添加提供商", Padding = Thickness(14., 8.))
        addBtn.Classes.Add "btn-primary"
        addBtn.VerticalAlignment <- VerticalAlignment.Center
        addBtn.IsEnabled <- resolution.IsSome
        addBtn.Click.Add(fun _ ->
            listStatusText <- ""
            setMode PresetPickerView)

        let heading = StackPanel(Spacing = 4.)
        heading.Children.Add title
        heading.Children.Add summary
        let headerActions = ProviderEditor.horizontal ()
        headerActions.VerticalAlignment <- VerticalAlignment.Center
        headerActions.Children.Add refreshAllBtn
        headerActions.Children.Add addBtn
        let header = Grid(ColumnDefinitions = ColumnDefinitions("*,Auto"), ColumnSpacing = 16.)
        header.Children.Add heading
        Grid.SetColumn(headerActions, 1)
        header.Children.Add headerActions

        let rows = StackPanel(Spacing = Theme.gap)
        let statusLbl = ProviderEditor.hint listStatusText
        if listStatusError then Design.Controls.bindTextTone statusLbl "Danger" |> ignore
        statusLbl.VerticalAlignment <- VerticalAlignment.Center

        let reportList (isErr: bool) (msg: string) =
            listStatusError <- isErr
            listStatusText <- msg
            Design.Controls.bindTextTone statusLbl (if isErr then "Danger" else "TextMuted") |> ignore
            statusLbl.Text <- msg

        let renderCard (card: CardConfig) =
            let row = Grid(ColumnDefinitions = ColumnDefinitions("Auto,*,Auto,Auto"), RowDefinitions = RowDefinitions("Auto,Auto"), ColumnSpacing = 12.)
            let icon = ProviderEditor.badge card.BadgeText
            icon.VerticalAlignment <- VerticalAlignment.Center
            row.Children.Add icon

            let info = StackPanel(Spacing = 3., VerticalAlignment = VerticalAlignment.Center)
            let titleText = ProviderEditor.text 14.5 card.Name
            titleText.FontWeight <- FontWeight.SemiBold
            info.Children.Add titleText
            if not (String.IsNullOrWhiteSpace card.Detail) then info.Children.Add(ProviderEditor.hint card.Detail)
            if not (String.IsNullOrWhiteSpace card.Subtitle) then info.Children.Add(ProviderEditor.hint card.Subtitle)
            let connLabel = ProviderEditor.hint ""
            connLabel.IsVisible <- false
            info.Children.Add connLabel
            Grid.SetColumn(info, 1)
            row.Children.Add info

            let openUsageConfig () =
                ProviderUsageView.showConfigDialog owner card.Name card.UsageBaseUrl card.ConfiguredUsage card.Connection (fun nextUsage ->
                    match card.OnSaveUsage nextUsage with
                    | Ok msg ->
                        reportList false msg
                        Dispatcher.UIThread.Post(fun () ->
                            match mode with
                            | ListView when not listToken.IsCancellationRequested -> setMode ListView
                            | _ -> ())
                        Ok msg
                    | Error err -> Error err)

            let quotaBtn =
                Button(
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    Padding = Thickness(6., 4.)
                )
            AutomationProperties.SetName(quotaBtn, "刷新额度 " + card.Name)

            let effectiveUsage =
                if card.Enabled then ProviderUsageView.effective card.UsageBaseUrl card.ConfiguredUsage
                else None

            match effectiveUsage with
            | Some opts when ProviderUsageView.hasAutoQueryCredential opts card.HasInferenceKey ->
                let mutable loadingQuota = false
                let refreshQuota () =
                    if not loadingQuota && not listToken.IsCancellationRequested then
                        loadingQuota <- true
                        quotaBtn.IsEnabled <- false
                        let loading = TextBlock(Text = "查询额度中…", FontSize = 11.5)
                        Design.Controls.bindTextTone loading "TextMuted" |> ignore
                        quotaBtn.Content <- loading
                        ToolTip.SetTip(quotaBtn, "正在查询额度…")
                        let baseUrl, inferenceKey = card.Connection ()
                        let dedicatedKey = ProviderUsageView.resolveDedicatedKey opts None
                        task {
                            try
                                let! result = ProviderUsageQuery.QueryAsync(opts, dedicatedKey, baseUrl, inferenceKey, listToken)
                                if not listToken.IsCancellationRequested then
                                    let inlineSummary = ProviderUsageView.formatInlineUsage DateTimeOffset.Now opts result
                                    quotaBtn.Content <- ProviderUsageView.renderInlineControl inlineSummary
                                    let clickHint =
                                        if String.IsNullOrWhiteSpace inlineSummary.Tooltip then "点击刷新额度"
                                        else inlineSummary.Tooltip + Environment.NewLine + "点击刷新额度"
                                    ToolTip.SetTip(quotaBtn, clickHint)
                            finally
                                loadingQuota <- false
                                if not listToken.IsCancellationRequested then
                                    quotaBtn.IsEnabled <- true
                        } |> ignore
                quotaBtn.Click.Add(fun _ -> refreshQuota ())
                usageRefreshers.Add refreshQuota
                refreshAllBtn.IsVisible <- true
                refreshQuota ()
            | Some opts when opts.Kind = ProviderUsageKind.OpenRouterCredits && card.HasInferenceKey ->
                let missingKey = TextBlock(Text = "需配置管理密钥", FontSize = 11.5)
                Design.Controls.bindTextTone missingKey "TextMuted" |> ignore
                quotaBtn.Content <- missingKey
                ToolTip.SetTip(quotaBtn, "点击配置 OpenRouter 管理密钥以显示账户余额")
                quotaBtn.Click.Add(fun _ -> openUsageConfig ())
            | _ ->
                quotaBtn.IsVisible <- false

            Grid.SetColumn(quotaBtn, 2)
            row.Children.Add quotaBtn

            let actions = ProviderEditor.horizontal ()
            actions.VerticalAlignment <- VerticalAlignment.Center

            let testBtn = ProviderEditor.button "检测连通性" ignore
            testBtn.IsEnabled <- card.Enabled
            AutomationProperties.SetName(testBtn, "检测连通性 " + card.Name)
            testBtn.Click.Add(fun _ ->
                if not listToken.IsCancellationRequested then
                    testBtn.IsEnabled <- false
                    testBtn.Content <- "检测中…"
                    connLabel.IsVisible <- true
                    Design.Controls.bindTextTone connLabel "TextMuted" |> ignore
                    connLabel.Text <- "正在检测连通性…"
                    task {
                        try
                            let! ok, msg = card.OnCheck listToken
                            if not listToken.IsCancellationRequested then
                                Design.Controls.bindTextTone connLabel (if ok then "DiffAddText" else "Danger") |> ignore
                                connLabel.Text <- msg
                                reportList (not ok) (sprintf "%s：%s" card.Name msg)
                        finally
                            if not listToken.IsCancellationRequested then
                                testBtn.Content <- "检测连通性"
                                testBtn.IsEnabled <- card.Enabled
                    } |> ignore)
            actions.Children.Add testBtn

            let usageCfgBtn = ProviderEditor.button "配置用量查询" openUsageConfig
            usageCfgBtn.IsEnabled <- card.Enabled
            AutomationProperties.SetName(usageCfgBtn, "配置用量查询 " + card.Name)
            actions.Children.Add usageCfgBtn

            let actBtn = ProviderEditor.button card.ActionLabel card.OnAction
            actBtn.IsEnabled <- card.Enabled
            AutomationProperties.SetName(actBtn, card.ActionLabel + " " + card.Name)
            actions.Children.Add actBtn

            Grid.SetColumn(actions, 3)
            row.Children.Add actions
            row.SizeChanged.Add(fun args ->
                let compact = args.NewSize.Width < 800.
                Grid.SetRow(actions, if compact then 1 else 0)
                Grid.SetColumn(actions, if compact then 1 else 3)
                Grid.SetColumnSpan(actions, if compact then 3 else 1)
                Grid.SetColumnSpan(quotaBtn, if compact then 2 else 1)
                row.RowSpacing <- if compact then 6. else 0.)

            rows.Children.Add(ProviderEditor.panel 14. row)

        match resolution with
        | None ->
            reportList true "无法读取 providers.json。请修正文件后重新打开设置。"
        | Some loaded ->
            rows.Children.Add(ProviderEditor.section "内置直连")
            for item in ProviderPilots.Describe loaded do
                let badgeText =
                    match ProviderPresets.findByPilotId item.Pilot.Id with
                    | Some (preset, _) -> preset.BadgeText
                    | None -> presetBadgeForProvider item.Pilot.Id item.Pilot.BaseUrl item.Pilot.Name
                let state =
                    if item.ShadowedByCustomProvider then "由同 ID 的自定义连接接管"
                    elif item.HasSavedKey then "已保存本机密钥"
                    elif item.HasEnvironmentKey then sprintf "环境变量 %s" item.Pilot.EnvName
                    else "待配置密钥"
                let models =
                    ProviderPilots.ConfiguredModels(loaded, item.Pilot)
                    |> Seq.map (fun m -> m.Id)
                let pilotUsage = pilotUsageOf loaded item.Pilot.Id
                let pilotConn () : (string | null) * (string | null) =
                    let key : string | null =
                        match ProviderPilots.TryResolve(loaded, item.Pilot.Id) with
                        | true, NonNull settings, _ -> settings.ApiKey
                        | _ -> null
                    item.Pilot.BaseUrl, key
                renderCard
                    { BadgeText = badgeText
                      Name = item.Pilot.Name
                      Detail = item.Pilot.BaseUrl + "  ·  " + state
                      Subtitle = summarizeModels models
                      ActionLabel = "配置"
                      Enabled = not item.ShadowedByCustomProvider
                      UsageBaseUrl = item.Pilot.BaseUrl
                      ConfiguredUsage = pilotUsage
                      HasInferenceKey = item.HasCredential
                      Connection = pilotConn
                      OnAction = fun () ->
                          let presetMatch = ProviderPresets.findByPilotId item.Pilot.Id
                          setMode (FormView(ProviderEditor.BuiltInPilot(item.Pilot.Id, presetMatch |> Option.map fst, presetMatch |> Option.map (fun (_, v) -> v.Key)), false))
                      OnCheck = fun token ->
                          task {
                              let sw = Stopwatch.StartNew()
                              let! res = ProviderPilots.CheckAsync(item.Pilot.Id, null, token)
                              sw.Stop()
                              if res.Ok then return true, sprintf "已连通 · %dms" sw.ElapsedMilliseconds
                              else return false, "✗ " + res.Message
                          }
                      OnSaveUsage = fun nextUsage ->
                          try
                              ProviderCatalog.SavePilotUsage(item.Pilot.Id, Option.toObj nextUsage, path)
                              resolution <- tryLoadResolution ()
                              Ok(sprintf "已保存 %s 用量查询配置。" item.Pilot.Name)
                          with
                          | :? IOException
                          | :? UnauthorizedAccessException
                          | :? JsonException
                          | :? InvalidOperationException as ex -> Error ex.Message }

            rows.Children.Add(ProviderEditor.section "自定义连接")
            let configured = loaded.Catalog.Providers.Values |> Seq.sortBy (fun provider -> provider.Id) |> Seq.toArray
            if configured.Length = 0 then
                rows.Children.Add(ProviderEditor.hint "还没有自定义连接。点击右上角「+ 添加提供商」可从预设或兼容端点快速配置。")
            for provider in configured do
                let name =
                    match provider.Name with
                    | NonNull value when not (String.IsNullOrWhiteSpace value) -> value
                    | _ -> provider.Id
                let address =
                    match provider.BaseUrl with
                    | NonNull value when not (String.IsNullOrWhiteSpace value) -> provider.Id + "  ·  " + value
                    | _ -> provider.Id
                let credential = ChatClientFactory.ResolveProviderCredential(loaded, provider, provider.BaseUrl)
                let hasCredOrLoopback = not (String.IsNullOrWhiteSpace credential) || ProviderCatalog.IsLoopback provider.BaseUrl
                let connection =
                    if not (String.IsNullOrWhiteSpace credential) then "已配置凭证"
                    elif ProviderCatalog.IsLoopback provider.BaseUrl then "本机服务"
                    else "未检测到凭证"
                let modelSummary = summarizeModels provider.Models.Keys
                let subtitle =
                    match provider.Notes with
                    | NonNull notes when not (String.IsNullOrWhiteSpace notes) ->
                        sprintf "%s  ·  %s  ·  %s" connection modelSummary notes
                    | _ -> sprintf "%s  ·  %s" connection modelSummary
                let badgeText = presetBadgeForProvider provider.Id provider.BaseUrl name
                let providerConn () : (string | null) * (string | null) =
                    provider.BaseUrl, ChatClientFactory.ResolveProviderCredential(loaded, provider, provider.BaseUrl)
                let providerHeaders = ProviderCatalog.ExpandHeaders(provider.Headers, loaded.Env)
                renderCard
                    { BadgeText = badgeText
                      Name = name
                      Detail = address
                      Subtitle = subtitle
                      ActionLabel = "编辑"
                      Enabled = true
                      UsageBaseUrl = provider.BaseUrl
                      ConfiguredUsage = provider.Usage
                      HasInferenceKey = hasCredOrLoopback
                      Connection = providerConn
                      OnAction = fun () ->
                          setMode (FormView(ProviderEditor.CustomProvider(provider.Id, None, None, Some provider), false))
                      OnCheck = fun token ->
                          task {
                              let sw = Stopwatch.StartNew()
                              let _, key = providerConn ()
                              let model = Option.ofObj provider.DefaultModel |> Option.orElseWith (fun () -> Seq.tryHead provider.Models.Keys)
                              let! res = ProviderModelDiscovery.CheckConnectionAsync(provider.BaseUrl, key, providerHeaders, Option.toObj model, token)
                              sw.Stop()
                              if res.Ok then return true, sprintf "%s · %d ms" res.Message sw.ElapsedMilliseconds
                              else return false, "✗ " + res.Message
                          }
                      OnSaveUsage = fun nextUsage ->
                          try
                              ProviderCatalog.SaveProvider(withUsage provider (Option.toObj nextUsage), provider, path)
                              resolution <- tryLoadResolution ()
                              Ok(sprintf "已保存 %s 用量查询配置。" name)
                          with
                          | :? IOException
                          | :? UnauthorizedAccessException
                          | :? JsonException
                          | :? InvalidOperationException as ex -> Error ex.Message }

        let root = DockPanel()
        header.Margin <- Thickness(0., 0., 0., 14.)
        DockPanel.SetDock(header, Dock.Top)
        DockPanel.SetDock(statusLbl, Dock.Bottom)
        root.Children.Add header
        root.Children.Add statusLbl
        root.Children.Add(ScrollViewer(Content = rows, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled))
        host.Child <- root

    and renderPresetPickerView () =
        let backBtn = ProviderEditor.button "返回列表" (fun () -> setMode ListView)
        let title = ProviderEditor.text 21. "添加供应商"
        title.FontWeight <- FontWeight.SemiBold
        title.VerticalAlignment <- VerticalAlignment.Center
        let topHeader = Grid(ColumnDefinitions = ColumnDefinitions("Auto,*"), ColumnSpacing = 12.)
        topHeader.Children.Add backBtn
        Grid.SetColumn(title, 1)
        topHeader.Children.Add title

        let searchBox = TextBox(Text = searchQuery, PlaceholderText = "搜索供应商预设，例如 anthropic、gemini、mistral、openrouter、cerebras、azure、ollama…", MinHeight = 36.)
        AutomationProperties.SetName(searchBox, "搜索供应商预设")

        let leftRail = StackPanel(Spacing = 4.)
        let rightContent = StackPanel(Spacing = 12.)

        let openPreset (preset: ProviderPresets.Preset) =
            match preset.Variants with
            | first :: _ ->
                let target =
                    match first.PilotId, resolution with
                    | Some pid, Some loaded ->
                        match ProviderPilots.TryGet(pid) with
                        | true, NonNull pilot when not (ProviderPilots.IsShadowed(loaded, pilot)) ->
                            ProviderEditor.BuiltInPilot(pid, Some preset, Some first.Key)
                        | _ ->
                            ProviderEditor.CustomProvider(nextProviderId first.SuggestedId, Some preset, Some first.Key, None)
                    | _ ->
                        ProviderEditor.CustomProvider(nextProviderId first.SuggestedId, Some preset, Some first.Key, None)
                setMode (FormView(target, true))
            | [] ->
                setMode (FormView(ProviderEditor.CustomProvider(nextProviderId preset.Id, Some preset, None, None), true))

        let openCustom () =
            setMode (FormView(ProviderEditor.CustomProvider(nextProviderId "custom", None, None, None), true))

        let rec renderGallery () =
            leftRail.Children.Clear()
            rightContent.Children.Clear()

            let counts = ProviderPresets.countByCategory searchBox.Text
            let totalMatching = counts |> List.sumBy snd

            let addCategoryBtn (label: string) (count: int) (catValue: string option) =
                let active = selectedCategory = catValue
                let btn = Button(
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = Thickness(10., 8.)
                )
                btn.Classes.Add(if active then "nav-row-active" else "nav-row")
                let g = Grid(ColumnDefinitions = ColumnDefinitions("*,Auto"))
                let nameLbl = TextBlock(Text = label, FontSize = 13.)
                let cntLbl = TextBlock(Text = string count, FontSize = 12.)
                Design.Controls.bindTextTone nameLbl "TextPrimary" |> ignore
                Design.Controls.bindTextTone cntLbl "TextMuted" |> ignore
                g.Children.Add nameLbl
                Grid.SetColumn(cntLbl, 1)
                g.Children.Add cntLbl
                btn.Content <- g
                btn.Click.Add(fun _ ->
                    selectedCategory <- catValue
                    renderGallery ())
                leftRail.Children.Add btn

            addCategoryBtn "全部" totalMatching None
            for catName, cnt in counts do
                addCategoryBtn catName cnt (Some catName)

            // Pinned custom configuration card at top
            let customGrid = Grid(ColumnDefinitions = ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12.)
            customGrid.Children.Add(ProviderEditor.badge "CU")
            let customInfo = StackPanel(Spacing = 2., VerticalAlignment = VerticalAlignment.Center)
            let customTitle = ProviderEditor.text 14. "自定义配置"
            customTitle.FontWeight <- FontWeight.SemiBold
            customInfo.Children.Add customTitle
            customInfo.Children.Add(ProviderEditor.hint "手动填写 OpenAI 兼容 API 请求地址、密钥与模型列表")
            Grid.SetColumn(customInfo, 1)
            customGrid.Children.Add customInfo
            let customChevron = ProviderEditor.hint "进入配置"
            customChevron.VerticalAlignment <- VerticalAlignment.Center
            Grid.SetColumn(customChevron, 2)
            customGrid.Children.Add customChevron
            let customCardBtn = Button(
                Content = ProviderEditor.panel 12. customGrid,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = Thickness(0.)
            )
            AutomationProperties.SetName(customCardBtn, "自定义配置")
            customCardBtn.Click.Add(fun _ -> openCustom ())
            rightContent.Children.Add customCardBtn

            let matching = ProviderPresets.search searchBox.Text selectedCategory
            let buildPresetCard (preset: ProviderPresets.Preset) =
                let cardGrid = Grid(ColumnDefinitions = ColumnDefinitions("Auto,*"), ColumnSpacing = 11.)
                let badgeCtrl = ProviderEditor.badge preset.BadgeText
                badgeCtrl.VerticalAlignment <- VerticalAlignment.Center
                cardGrid.Children.Add badgeCtrl
                let info = StackPanel(Spacing = 2., VerticalAlignment = VerticalAlignment.Center)
                let titleRow = ProviderEditor.horizontal ()
                let nameLbl = ProviderEditor.text 13.5 preset.Name
                nameLbl.FontWeight <- FontWeight.SemiBold
                titleRow.Children.Add nameLbl
                let hasPilot = preset.Variants |> List.exists (fun v -> v.PilotId.IsSome)
                if hasPilot then
                    let tagText = TextBlock(Text = "内置直连", FontSize = 10.5)
                    Design.Controls.bindTextTone tagText "Running" |> ignore
                    let tagBorder = Border(
                        CornerRadius = CornerRadius(4.),
                        Padding = Thickness(5., 1.),
                        Child = tagText
                    )
                    Design.Controls.bindBrush tagBorder Border.BackgroundProperty "AccentSoft" |> ignore
                    titleRow.Children.Add tagBorder
                info.Children.Add titleRow
                let sub =
                    if preset.Variants.Length > 1 then sprintf "%s · %d 个版本" preset.Domain preset.Variants.Length
                    elif preset.Domain <> "" then preset.Domain
                    else preset.Category
                info.Children.Add(ProviderEditor.hint sub)
                Grid.SetColumn(info, 1)
                cardGrid.Children.Add info

                let btn = Button(
                    Content = ProviderEditor.panel 12. cardGrid,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = Thickness(0.)
                )
                AutomationProperties.SetName(btn, preset.Name)
                btn.Click.Add(fun _ -> openPreset preset)
                btn

            if matching.IsEmpty then
                rightContent.Children.Add(ProviderEditor.hint "没有匹配的供应商预设，可点击上方「自定义配置」手动添加。")
            else
                let grouped =
                    if selectedCategory.IsSome then [ (selectedCategory.Value, matching) ]
                    else
                        ProviderPresets.categories
                        |> List.choose (fun cat ->
                            let items = matching |> List.filter (fun pr -> pr.Category = cat)
                            if items.IsEmpty then None else Some(cat, items))
                for catName, items in grouped do
                    rightContent.Children.Add(ProviderEditor.section catName)
                    let grid = UniformGrid(Columns = 2)
                    grid.SizeChanged.Add(fun args -> grid.Columns <- if args.NewSize.Width < 520. then 1 else 2)
                    for item in items do
                        let card = buildPresetCard item
                        card.Margin <- Thickness(0., 0., 10., 10.)
                        grid.Children.Add card
                    rightContent.Children.Add grid

        searchBox.TextChanged.Add(fun _ ->
            searchQuery <- match searchBox.Text with Null -> "" | NonNull s -> s
            renderGallery ())

        let bodySplit = Grid(ColumnDefinitions = ColumnDefinitions("184,*"), ColumnSpacing = 18., Margin = Thickness(0., 14., 0., 0.))
        bodySplit.Children.Add leftRail
        let rightScroll = ScrollViewer(Content = rightContent, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled)
        Grid.SetColumn(rightScroll, 1)
        bodySplit.Children.Add rightScroll

        let topBar = StackPanel(Spacing = 12.)
        topBar.Children.Add topHeader
        topBar.Children.Add searchBox

        let root = DockPanel()
        DockPanel.SetDock(topBar, Dock.Top)
        root.Children.Add topBar
        root.Children.Add bodySplit
        host.Child <- root
        renderGallery ()
        Dispatcher.UIThread.Post(fun () -> searchBox.Focus() |> ignore)

    and renderFormView (target: ProviderEditor.FormTarget) (openedFromGallery: bool) =
        match resolution with
        | None ->
            setMode ListView
        | Some loaded ->
            let callbacks : ProviderEditor.FormCallbacks =
                { OnBack = fun () -> setMode (if openedFromGallery then PresetPickerView else ListView)
                  OnSaved = fun change ->
                      let listed = refreshAndCheck change.ModelId
                      resolution <- tryLoadResolution ()
                      listStatusError <- not listed
                      listStatusText <-
                          if listed then change.Message
                          else change.Message + "（仅确认本机保存。请核对运行中 Host 的 JANUS_PROVIDERS_PATH、模型列表和演示模式。）"
                      setMode ListView
                  OnSwitchPreset = fun () -> setMode PresetPickerView
                  OnSelectTarget = fun nextTarget -> setMode (FormView(nextTarget, openedFromGallery)) }
            let form =
                ProviderEditor.buildFormView owner path loaded target openedFromGallery callbacks (fun cleanup ->
                    activeCleanup <- Some cleanup)
            host.Child <- form

    and render () =
        match mode with
        | ListView -> renderListView ()
        | PresetPickerView -> renderPresetPickerView ()
        | FormView(target, openedFromGallery) -> renderFormView target openedFromGallery

    render ()
    clearCleanup

let attach refreshAndCheck (host: Border) =
    let mutable cleanup = ignore
    host.AttachedToVisualTree.Add(fun _ ->
        match TopLevel.GetTopLevel host with
        | :? Window as owner -> cleanup <- mount host owner refreshAndCheck
        | _ -> ())
    host.DetachedFromVisualTree.Add(fun _ ->
        cleanup ()
        cleanup <- ignore
        host.Child <- null)
