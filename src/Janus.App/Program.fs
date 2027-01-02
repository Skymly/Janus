namespace Janus.App

open System
open Avalonia
open Avalonia.Controls.ApplicationLifetimes
open Avalonia.FuncUI.Hosts
open Avalonia.Themes.Fluent
open Avalonia.Controls
open Avalonia.Input
open Avalonia.Interactivity
open Avalonia.Layout
open Avalonia.Markup.Xaml.MarkupExtensions
open Avalonia.Media
open Avalonia.Platform
open Avalonia.Styling
open Elmish
open Avalonia.FuncUI.Elmish
open Janus.Host
open Janus.Runtime
open Janus.Protocols.Acp
open Janus.App.ShellModel

type MainWindow(client: IAhpClient, workspace: string, ?dataDirectory: string, ?target: string) as this =
    inherit HostWindow()

    let mutable latestModel = None

    let windowEvents dispatch =
        let activated = EventHandler(fun _ _ -> dispatch RefreshModelCatalog)
        let keyDown = EventHandler<KeyEventArgs>(fun _ args ->
            latestModel |> Option.iter (fun model -> ShellKeyboard.handleKeyDown model dispatch args))
        this.Activated.AddHandler activated
        this.AddHandler(InputElement.KeyDownEvent, keyDown, RoutingStrategies.Bubble)
        { new IDisposable with
            member _.Dispose() =
                this.Activated.RemoveHandler activated
                this.RemoveHandler(InputElement.KeyDownEvent, keyDown) }

    do
        base.Title <- Shell.windowTitle
        base.Width <- 1360.
        base.Height <- 840.
        base.MinWidth <- 640.
        base.MinHeight <- 560.
        base.ExtendClientAreaToDecorationsHint <- true
        base.ExtendClientAreaTitleBarHeightHint <- Theme.headerHeight
        DesignStyles.integratedTitleBar this
        Design.Controls.bindResource this Window.FontFamilyProperty "JanusUiFont" |> ignore
        let railStatePath =
            match dataDirectory with
            | Some root -> System.IO.Path.Combine(root, "ui-rail.json")
            | None -> RailState.defaultPath ()
        let initialRail = RailState.load railStatePath
        let settingsPath =
            match dataDirectory with
            | Some root -> System.IO.Path.Combine(root, "ui-settings.json")
            | None -> UserPreferences.defaultPath ()
        let preferences = UserPreferences.load settingsPath
        Theme.applyToApplication preferences.Theme
        let init () = ShellInit.initWithTarget target client workspace initialRail (Some railStatePath) preferences (Some settingsPath)
        let view = Shell.createView ()
        let subscriptions model =
            latestModel <- Some model
            [ yield [ "window-events" ], windowEvents
              yield! ComposerActions.fileSubscriptions model
              if model.Overlay.SettingsOpen && model.Overlay.SettingsSection = SettingsContract.Monitor then
                  yield [ "monitor-pulse" ], fun dispatch ->
                      Avalonia.Threading.DispatcherTimer.Run((fun () -> dispatch (SupportAction Support.Refresh); true), TimeSpan.FromSeconds 2.)
              yield! Shell.subscriptions model ]
        if client.UsesTransport then
            let lifetime = new Threading.CancellationTokenSource()
            this.Closed.Add(fun _ -> lifetime.Cancel(); lifetime.Dispose())
            let initial, commands = init ()
            let mutable worker = None
            let dispatch publish =
                match worker with
                | Some post -> post
                | None ->
                    let post = GatewayUpdates.start initial publish lifetime.Token
                    worker <- Some post
                    post
            let execute (cmd: Cmd<Msg>) = Cmd.ofEffect (fun publish -> for effect in cmd do effect (dispatch publish))
            let render model publish =
                view model (dispatch publish)
            Program.mkProgram (fun () -> initial, execute commands)
                (fun (next, effects) _ -> next, execute effects) render
            |> Program.withHost this
            |> Program.withSubscription (fun model ->
                subscriptions model |> List.map (fun (key, subscribe) -> key, fun publish -> subscribe (dispatch publish)))
            |> Program.runWithAvaloniaSyncDispatch ()
        else
            Program.mkProgram init Shell.update view
            |> Program.withHost this
            |> Program.withSubscription subscriptions
            |> Program.runWithAvaloniaSyncDispatch ()

type App(client: IAhpClient, workspace: string, ?target: string) =
    inherit Application()

    override this.Initialize() =
        this.Styles.Add(FluentTheme())
        Theme.applyToApplication Theme.Dark
        DesignStyles.register this.Styles

    override this.OnFrameworkInitializationCompleted() =
        match this.ApplicationLifetime with
        | :? IClassicDesktopStyleApplicationLifetime as desktop ->
            desktop.MainWindow <- MainWindow(client, workspace, ?target = target)
        | _ -> ()
        base.OnFrameworkInitializationCompleted()

module Program =
    let private run args target =
        let fake, workspace = ProgramArgs.parse args
        let session =
            LocalGateway.ConnectAsync(LocalAhp.DefaultDataDirectory, LocalAhp.ResolvePort(), fake, paged = true)
                .GetAwaiter()
                .GetResult()
        try
            if Option.isNone target && session.Client.Snapshot.Sessions.IsEmpty then
                session.Client.CreateSession("Thread", workspace) |> ignore
            AppBuilder
                .Configure<App>(fun () -> App(session.Client, workspace, ?target = target))
                .UsePlatformDetect()
                .WithInterFont()
                .StartWithClassicDesktopLifetime(args)
        finally
            session.DisposeAsync().AsTask().GetAwaiter().GetResult()

    [<EntryPoint; STAThread>]
    let main args =
        match ProgramArgs.sessionTarget args with
        | ProgramArgs.InvalidLink -> 1
        | ProgramArgs.LinkedSession id -> run args (Some id)
        | ProgramArgs.Default -> run args None
