module Janus.App.WorkspaceToolsPane

open System
open System.IO
open Avalonia
open Avalonia.Automation
open Avalonia.Controls
open Avalonia.FuncUI.Builder
open Avalonia.FuncUI.DSL
open Avalonia.Input
open Avalonia.Layout
open Avalonia.Media
open Avalonia.Platform
open Avalonia.Threading
open Iciclecreek.Terminal

let private toolbarButton glyph label =
    let button = Button(Content = Icons.native glyph, Padding = Thickness(7., 4.))
    button.Classes.Add "btn-icon"
    AutomationProperties.SetName(button, label)
    ToolTip.SetTip(button, label)
    button

let private isWebAddress (uri: Uri) =
    uri.IsAbsoluteUri && (uri.Scheme = "https" || uri.Scheme = "http")
    && uri.Host <> ""

let parseAddress (input: string | null) =
    let raw = (Option.ofObj input |> Option.defaultValue "").Trim()
    let hasScheme = raw.Contains("://")
    let address = if hasScheme then raw else "https://" + raw
    match Uri.TryCreate(address, UriKind.Absolute) with
    | true, NonNull uri when isWebAddress uri && uri.UserInfo = "" &&
                             not (raw.StartsWith "/") && not (raw.Contains '\\') ->
        if not hasScheme && uri.IsLoopback then Some (Uri("http://" + raw))
        else Some uri
    | _ -> None

type BrowserPane() as this =
    inherit Grid(RowDefinitions = RowDefinitions("Auto,Auto,*"))

    let address = TextBox(PlaceholderText = "输入网址或 localhost 地址", MinWidth = 0.)
    let back = toolbarButton Icons.back "后退"
    let forward = toolbarButton Icons.forward "前进"
    let reload = toolbarButton Icons.refresh "重新加载"
    let go = toolbarButton Icons.forward "打开网址"
    let message = TextBlock(TextWrapping = TextWrapping.Wrap, Margin = Thickness(8.), IsVisible = false)
    let web = NativeWebView()
    let report (text: string) =
        message.Text <- text
        message.IsVisible <- text <> ""
    let unavailable () =
        match web.AdapterInfo with
        | :? DetailedWebViewAdapterInfo as info when not (String.IsNullOrEmpty info.UnavailableReason) ->
            report ("浏览器不可用：" + info.UnavailableReason)
            true
        | _ -> false
    let navigate () =
        match parseAddress address.Text with
        | None -> report "请输入有效的 HTTP 或 HTTPS 网址。"
        | Some uri ->
            if not (this.Children.Contains web) then this.Children.Add web
            if not (unavailable ()) then
                report ""
                web.Source <- uri
                reload.IsEnabled <- true
    do
        let bar = DockPanel(Margin = Thickness(8., 6.))
        address.CornerRadius <- CornerRadius Theme.controlRadius
        address.Classes.Add "field-input"
        Design.Controls.bindBrush message TextBlock.BackgroundProperty "WarningSoft" |> ignore
        Design.Controls.bindTextTone message "Warning" |> ignore
        message.Padding <- Thickness(8., 5.)
        for button in [back; forward; reload] do
            DockPanel.SetDock(button, Dock.Left)
            button.IsEnabled <- false
            bar.Children.Add button
        DockPanel.SetDock(go, Dock.Right)
        bar.Children.Add go
        bar.Children.Add address
        AutomationProperties.SetName(address, "浏览器地址")
        back.Click.Add(fun _ -> web.GoBack() |> ignore)
        forward.Click.Add(fun _ -> web.GoForward() |> ignore)
        reload.Click.Add(fun _ -> web.Refresh() |> ignore)
        go.Click.Add(fun _ -> navigate ())
        address.KeyDown.Add(fun e ->
            if e.Key = Key.Enter then
                e.Handled <- true
                navigate ())
        web.EnvironmentRequested.Add(function
            | :? WindowsWebView2EnvironmentRequestedEventArgs as options ->
                options.UserDataFolder <- Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Janus", "WebView")
            | _ -> ())
        web.NavigationStarted.Add(fun e ->
            match e.Request with
            | NonNull uri when isWebAddress uri -> report ""
            | NonNull uri when uri.ToString() <> "about:blank" -> e.Cancel <- true
            | _ -> ())
        web.NavigationCompleted.Add(fun e ->
            match e.Request with
            | NonNull uri when isWebAddress uri -> address.Text <- uri.AbsoluteUri
            | _ -> ()
            back.IsEnabled <- web.CanGoBack
            forward.IsEnabled <- web.CanGoForward
            if not e.IsSuccess then report "页面加载失败，请检查地址或重新加载。")
        web.NewWindowRequested.Add(fun e ->
            e.Handled <- true
            match e.Request with
            | NonNull uri when isWebAddress uri -> web.Source <- uri
            | _ -> ())
        web.PropertyChanged.Add(fun e ->
            if e.Property = NativeWebView.AdapterInfoProperty then unavailable () |> ignore)
        Grid.SetRow(message, 1)
        Grid.SetRow(web, 2)
        this.Children.Add bar
        this.Children.Add message

type TerminalPane(root: string) as this =
    inherit Grid(RowDefinitions = RowDefinitions("Auto,*"))
    let shell =
        if OperatingSystem.IsWindows() then
            Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe")
        else
            match Environment.GetEnvironmentVariable "SHELL" with
            | NonNull shell when File.Exists shell -> shell
            | _ -> "/bin/sh"
    let terminal = new TerminalControl(StartingDirectory = root, Process = shell, FontSize = 13.)
    let label = TextBlock(Text = Path.GetFileNameWithoutExtension(shell) + " · " + root,
                          TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center)
    let restart = toolbarButton Icons.refresh "重新启动终端"
    do
        let bar = DockPanel(Margin = Thickness(8., 5.), IsVisible = false)
        terminal.Bind(TerminalControl.BackgroundProperty, Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("JanusCodeBgBrush")) |> ignore
        terminal.Bind(TerminalControl.ForegroundProperty, Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("JanusTextPrimaryBrush")) |> ignore
        terminal.Bind(TerminalControl.SelectionBrushProperty, Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("JanusSurfaceSelectedBrush")) |> ignore
        terminal.Bind(TerminalControl.CursorColorProperty, Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("JanusTextPrimaryColor")) |> ignore
        label.FontFamily <- Theme.mono
        label.FontSize <- Theme.captionSize
        Design.Controls.bindTextTone label "TextSecondary" |> ignore
        ToolTip.SetTip(label, root)
        restart.IsVisible <- false
        terminal.ProcessExited.Add(fun e -> Dispatcher.UIThread.Post(fun () ->
            label.Text <- if e.ExitCodeKnown then sprintf "终端已退出 · %d" e.ExitCode else "终端已退出"
            restart.IsVisible <- true
            bar.IsVisible <- true))
        restart.Click.Add(fun _ ->
            task {
                restart.IsVisible <- false
                try
                    do! terminal.LaunchProcess()
                    label.Text <- Path.GetFileNameWithoutExtension(shell) + " · " + root
                    bar.IsVisible <- false
                    terminal.Focus() |> ignore
                with ex ->
                    label.Text <- ex.Message
                    restart.IsVisible <- true
                    bar.IsVisible <- true
            } |> ignore)
        DockPanel.SetDock(restart, Dock.Right)
        bar.Children.Add restart
        bar.Children.Add label
        Grid.SetRow(terminal, 1)
        this.Children.Add bar
        this.Children.Add terminal
    interface IDisposable with member _.Dispose() = terminal.Dispose()

type Context =
    { Workspaces: Map<string, string>
      CurrentId: string
      FileRequest: (string * Guid) option
      Tool: Chrome.WorkspaceTab option }

// Keep native views attached while hidden. Detaching a WebView drops its navigation history.
type Host() as this =
    inherit Grid()
    static let contextProperty = AvaloniaProperty.Register<Host, Context option>("ToolContext", None)
    let mutable panes : Map<string * string * Chrome.WorkspaceTab, Control> = Map.empty
    let remove key (pane: Control) =
        match box pane with
        | :? IDisposable as disposable -> disposable.Dispose()
        | _ -> ()
        this.Children.Remove pane |> ignore
        panes <- Map.remove key panes
    let show (context: Context) =
        let current =
            context.Tool |> Option.bind (fun tool ->
                context.Workspaces.TryFind context.CurrentId |> Option.map (fun root -> context.CurrentId, root, tool))
        for KeyValue((id, root, _) as key, pane) in panes do
            if context.Workspaces.TryFind id <> Some root || (pane :? TextBlock && Some key <> current) then remove key pane
            else pane.IsVisible <- Some key = current
        match current with
        | Some ((_, root, tool) as key) when not (panes.ContainsKey key) ->
            let pane : Control =
                match tool with
                | Chrome.Browser -> BrowserPane()
                | _ when not (Directory.Exists root) ->
                    TextBlock(Text = "工作区文件夹不可用，请先选择有效的本地工作区文件夹。", Margin = Thickness(12.), TextWrapping = TextWrapping.Wrap)
                | Chrome.Files -> new WorkspaceFiles.Pane(root)
                | _ -> invalidArg "tool" "Expected a local workspace tool."
            panes <- panes.Add(key, pane)
            this.Children.Add pane
        | _ -> ()
        match current |> Option.bind (fun key -> panes.TryFind key), context.FileRequest with
        | Some (:? WorkspaceFiles.Pane as pane), Some(path, token) -> pane.Navigate(path, token)
        | _ -> ()
    static member ContextProperty = contextProperty
    override _.OnPropertyChanged change =
        base.OnPropertyChanged change
        if change.Property = contextProperty then this.GetValue(contextProperty) |> Option.iter show
    override _.OnDetachedFromVisualTree e =
        for KeyValue(key, pane) in panes do remove key pane
        base.OnDetachedFromVisualTree e
    override _.OnAttachedToVisualTree e =
        base.OnAttachedToVisualTree e
        this.GetValue(contextProperty) |> Option.iter show

let view context =
    ViewBuilder.Create<Host> [
        Grid.row 2
        Grid.isVisible context.Tool.IsSome
        AttrBuilder<Host>.CreateProperty(Host.ContextProperty, Some context, ValueNone)
    ]

type TerminalContext =
    { Workspaces: Map<string, string>
      CurrentId: string
      Active: bool }

// Keep PTY terminals attached while hidden so collapsing the bottom drawer or opening Settings preserves running shells.
type TerminalHost() as this =
    inherit Grid()
    static let contextProperty = AvaloniaProperty.Register<TerminalHost, TerminalContext option>("TerminalContext", None)
    let mutable panes : Map<string * string, Control> = Map.empty
    let remove key (pane: Control) =
        match box pane with
        | :? IDisposable as disposable -> disposable.Dispose()
        | _ -> ()
        this.Children.Remove pane |> ignore
        panes <- Map.remove key panes
    let show (context: TerminalContext) =
        let current =
            if context.Active then
                context.Workspaces.TryFind context.CurrentId
                |> Option.map (fun root -> context.CurrentId, root)
            else None
        for KeyValue((id, root) as key, pane) in panes do
            if context.Workspaces.TryFind id <> Some root || (pane :? TextBlock && Some key <> current) then remove key pane
            else pane.IsVisible <- Some key = current
        match current with
        | Some ((_, root) as key) when not (panes.ContainsKey key) ->
            let pane : Control =
                if String.IsNullOrWhiteSpace root || not (Directory.Exists root) then
                    let text = TextBlock(Text = "当前对话没有可用的本地工作区目录，请点击右上角「选择工作区」后再启动终端。", Margin = Thickness(12.), TextWrapping = TextWrapping.Wrap)
                    Design.Controls.bindTextTone text "TextMuted" |> ignore
                    text
                else
                    new TerminalPane(root)
            panes <- panes.Add(key, pane)
            this.Children.Add pane
        | _ -> ()
    static member ContextProperty = contextProperty
    override _.OnPropertyChanged change =
        base.OnPropertyChanged change
        if change.Property = contextProperty then this.GetValue(contextProperty) |> Option.iter show
    override _.OnDetachedFromVisualTree e =
        for KeyValue(key, pane) in panes do remove key pane
        base.OnDetachedFromVisualTree e
    override _.OnAttachedToVisualTree e =
        base.OnAttachedToVisualTree e
        this.GetValue(contextProperty) |> Option.iter show

let terminalView (context: TerminalContext) =
    ViewBuilder.Create<TerminalHost> [
        AttrBuilder<TerminalHost>.CreateProperty(TerminalHost.ContextProperty, Some context, ValueNone)
    ]
