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

type MainWindow(client: IAhpClient, workspace: string, ?dataDirectory: string) as this =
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
        Program.mkProgram
            (fun () -> Shell.initWithSettings client workspace initialRail (Some railStatePath) preferences (Some settingsPath))
            Shell.update (Shell.createView ())
        |> Program.withHost this
        |> Program.withSubscription (fun model ->
            // Elmish keeps the handler for a stable subscription ID across model changes.
            latestModel <- Some model
            ([ "window-events" ], windowEvents) :: Shell.subscriptions model)
        |> Program.runWithAvaloniaSyncDispatch ()

type App(client: IAhpClient, workspace: string) =
    inherit Application()

    override this.Initialize() =
        this.Styles.Add(FluentTheme())
        Theme.applyToApplication Theme.Dark
        DesignStyles.register this.Styles

    override this.OnFrameworkInitializationCompleted() =
        match this.ApplicationLifetime with
        | :? IClassicDesktopStyleApplicationLifetime as desktop ->
            desktop.MainWindow <- MainWindow(client, workspace)
        | _ -> ()
        base.OnFrameworkInitializationCompleted()

module Program =
    [<EntryPoint; STAThread>]
    let main args =
        let fake, workspace = ProgramArgs.parse args
        let session =
            HostEngines.ListenOrAttachAsync(fake)
                .GetAwaiter()
                .GetResult()
        try
            if session.Client.Snapshot.Sessions.IsEmpty then
                session.Client.CreateSession("Thread", workspace) |> ignore
            AppBuilder
                .Configure<App>(fun () -> App(session.Client, workspace))
                .UsePlatformDetect()
                .WithInterFont()
                .StartWithClassicDesktopLifetime(args)
        finally
            session.DisposeAsync().AsTask().GetAwaiter().GetResult()
