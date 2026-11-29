module Janus.App.ProviderSetup

open System
open System.IO
open System.Text.Json
open System.Threading
open Avalonia
open Avalonia.Controls
open Avalonia.Controls.ApplicationLifetimes
open Avalonia.Layout
open Avalonia.Media
open Janus.Runtime

let private keyPageUrl (pilotId: string) =
    match pilotId with
    | "openai" -> "https://platform.openai.com/api-keys"
    | "deepseek" -> "https://platform.deepseek.com/api_keys"
    | _ -> "https://opencode.ai/console"

let private textBlock text size foreground wrapping =
    let block = TextBlock()
    block.Text <- text
    block.FontSize <- size
    block.Foreground <- foreground
    block.TextWrapping <- wrapping
    block

let private tryLoadResolution () =
    try
        Some(ProviderResolution.FromProcess())
    with
    | :? IOException
    | :? UnauthorizedAccessException
    | :? JsonException
    | :? InvalidOperationException -> None

/// refreshAndCheck: called with the qualified model id after a save; refreshes the
/// model catalog and returns whether the Host currently lists that model.
let show (owner: Window) (refreshAndCheck: string -> bool) =
    let cts = new CancellationTokenSource()
    let window = Window()
    window.Title <- "模型提供商"
    window.Width <- 470.
    window.SizeToContent <- SizeToContent.Height
    window.CanResize <- false
    window.Background <- Theme.background
    window.WindowStartupLocation <- WindowStartupLocation.CenterOwner

    let picker = ComboBox()
    picker.ItemsSource <- (ProviderPilots.All |> Seq.map (fun p -> p.Name) |> Seq.toArray)
    picker.SelectedIndex <- 0
    picker.HorizontalAlignment <- HorizontalAlignment.Stretch

    let details = textBlock "" 12. Theme.muted TextWrapping.Wrap
    let status = textBlock "" 12. Theme.muted TextWrapping.Wrap

    let keyLink = SelectableTextBlock()
    keyLink.FontSize <- 11.5
    keyLink.Foreground <- Theme.muted

    let entry = TextBox()
    entry.PasswordChar <- '●'
    entry.PlaceholderText <- "粘贴 API 密钥；留空则验证已配置的凭证"
    entry.MinHeight <- 32.

    let message = textBlock "" 12.5 Theme.muted TextWrapping.Wrap

    let verifyButton = Button()
    verifyButton.Content <- "验证并保存"
    verifyButton.Classes.Add "evergreen"
    verifyButton.Padding <- Thickness(14., 7.)

    let forgetButton = Button()
    forgetButton.Content <- "移除本机密钥"
    forgetButton.Padding <- Thickness(10., 7.)

    let closeButton = Button()
    closeButton.Content <- "关闭"
    closeButton.Padding <- Thickness(10., 7.)
    closeButton.Click.Add(fun _ -> window.Close())

    let storageHint = textBlock "" 11.5 Theme.muted TextWrapping.Wrap

    window.Closed.Add(fun _ ->
        cts.Cancel()
        entry.Text <- "")

    let selectedPilot () = ProviderPilots.All[max picker.SelectedIndex 0]

    let mutable configValid = true

    let refreshStatus () =
        let pilot = selectedPilot ()
        details.Text <- sprintf "默认模型 %s · 环境变量 %s" pilot.Model pilot.EnvName
        keyLink.Text <- "获取密钥: " + keyPageUrl pilot.Id
        match tryLoadResolution () with
        | None ->
            configValid <- false
            status.Text <- "无法读取 providers.json；请修正后重新打开。"
            verifyButton.IsEnabled <- false
            entry.IsEnabled <- false
        | Some resolution ->
            configValid <- true
            verifyButton.IsEnabled <- true
            entry.IsEnabled <- true
            let shadowed = ProviderPilots.IsShadowed(resolution, pilot)
            let saved = PilotKeyStore.HasSavedKey pilot.Id
            let envKey = not (String.IsNullOrWhiteSpace (Environment.GetEnvironmentVariable pilot.EnvName))
            status.Text <-
                if shadowed then
                    "注意：providers.json 存在同名自定义配置并优先；此处密钥不会发送给自定义端点。"
                else
                    match saved, envKey with
                    | true, _ -> "状态：本机已保存密钥。"
                    | false, true -> sprintf "状态：检测到环境变量 %s。" pilot.EnvName
                    | false, false -> sprintf "状态：未配置。可验证并保存，或设置 %s（新环境变量需重启 Host 生效）。" pilot.EnvName
        storageHint.Text <-
            if PilotKeyStore.CanSaveLocally then
                "密钥经 Windows DPAPI 加密后仅保存在当前用户本机，不写入 providers.json。"
            else
                sprintf "当前系统不支持本机加密保管，请使用环境变量 %s。" pilot.EnvName
        forgetButton.IsEnabled <- PilotKeyStore.CanSaveLocally && PilotKeyStore.HasSavedKey pilot.Id

    picker.SelectionChanged.Add(fun _ ->
        entry.Text <- ""
        message.Text <- ""
        refreshStatus ())

    let setBusy busy =
        picker.IsEnabled <- not busy
        entry.IsEnabled <- (not busy) && configValid
        verifyButton.IsEnabled <- (not busy) && configValid
        forgetButton.IsEnabled <-
            (not busy) && PilotKeyStore.CanSaveLocally && PilotKeyStore.HasSavedKey (selectedPilot ()).Id

    let mutable verifyRunning = false
    verifyButton.Click.Add(fun _ ->
        if verifyRunning then () else
        verifyRunning <- true
        setBusy true
        message.Foreground <- Theme.muted
        message.Text <- "正在验证权限（不会发起对话）…"
        let pilot = selectedPilot ()
        let entered = match entry.Text with null -> "" | text -> text.Trim()
        let task = task {
            try
                let! result = ProviderPilots.CheckAsync(pilot.Id, (if entered = "" then null else entered), cts.Token)
                if cts.IsCancellationRequested then () else
                if result.Ok then
                    if entered = "" then
                        message.Foreground <- Theme.accent
                        message.Text <- result.Message + "（验证的是已配置的凭证，未修改保存内容。）"
                    elif not PilotKeyStore.CanSaveLocally then
                        message.Foreground <- Theme.accent
                        message.Text <- sprintf "验证通过，但当前系统无法本机保存。请设置环境变量 %s 并重启 Host。" pilot.EnvName
                    else
                        let saved, saveError = PilotKeyStore.TrySave(pilot.Id, entered)
                        if saved then
                            entry.Text <- ""
                            let qualifiedId = pilot.Id + "/" + pilot.Model
                            let listed = refreshAndCheck qualifiedId
                            message.Foreground <- Theme.accent
                            message.Text <-
                                if listed then
                                    sprintf "已验证并保存。在输入区的模型菜单选择 %s；已进行的 Turn 不变。" qualifiedId
                                else
                                    "已保存/已验证，但当前 Host 未提供该模型；检查是否以 --fake 启动或使用不同配置。"
                            refreshStatus ()
                        else
                            message.Foreground <- Theme.danger
                            message.Text <- saveError
                else
                    message.Foreground <- Theme.danger
                    message.Text <- result.Message
            with _ ->
                if not cts.IsCancellationRequested then
                    message.Foreground <- Theme.danger
                    message.Text <- "验证中断，请检查网络后重试。"
            verifyRunning <- false
            if not cts.IsCancellationRequested then
                setBusy false
        }
        task |> ignore)

    forgetButton.Click.Add(fun _ ->
        let pilot = selectedPilot ()
        let removed, removeError = PilotKeyStore.TryForget pilot.Id
        if removed then
            message.Foreground <- Theme.accent
            message.Text <- "已移除本机密钥（环境变量不受影响）。"
            refreshAndCheck (pilot.Id + "/" + pilot.Model) |> ignore
            refreshStatus ()
        else
            message.Foreground <- Theme.danger
            message.Text <- removeError)

    let note = textBlock "验证仅检查凭证权限，不保证推理额度；保存密钥不会切换当前 Thread 的模型。" 11.5 Theme.muted TextWrapping.Wrap

    let buttons = StackPanel()
    buttons.Orientation <- Orientation.Horizontal
    buttons.Spacing <- 8.
    buttons.HorizontalAlignment <- HorizontalAlignment.Right
    buttons.Children.Add verifyButton
    buttons.Children.Add forgetButton
    buttons.Children.Add closeButton

    let layout = StackPanel()
    layout.Margin <- Thickness 22.
    layout.Spacing <- 10.
    layout.Children.Add(textBlock "模型提供商" 20. Theme.text TextWrapping.NoWrap)
    layout.Children.Add(textBlock "为内置提供商配置 API 密钥；OpenCode Go 另可选用 hy3。" 12.5 Theme.muted TextWrapping.Wrap)
    layout.Children.Add picker
    layout.Children.Add details
    layout.Children.Add keyLink
    layout.Children.Add status
    layout.Children.Add entry
    layout.Children.Add storageHint
    layout.Children.Add message
    layout.Children.Add buttons
    layout.Children.Add note
    window.Content <- layout

    refreshStatus ()
    window.ShowDialog(owner) |> ignore

let tryShow (refreshAndCheck: string -> bool) =
    match Application.Current with
    | null -> ()
    | app ->
        match app.ApplicationLifetime with
        | :? IClassicDesktopStyleApplicationLifetime as desktop ->
            match desktop.MainWindow with
            | null -> ()
            | owner -> show owner refreshAndCheck
        | _ -> ()
