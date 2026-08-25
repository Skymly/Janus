namespace Janus.App

open System
open Avalonia
open Avalonia.Controls.ApplicationLifetimes
open Avalonia.FuncUI.Hosts
open Avalonia.Themes.Fluent
open Elmish
open Avalonia.FuncUI.Elmish
open Janus.Host
open Janus.Runtime
open Janus.Protocols.Acp

type MainWindow(client: IAhpClient, workspace: string) as this =
    inherit HostWindow()

    do
        base.Title <- Shell.windowTitle
        base.Width <- 1100.
        base.Height <- 720.
        Program.mkProgram (fun () -> Shell.init client workspace) Shell.update Shell.view
        |> Program.withHost this
        |> Program.withSubscription Shell.subscriptions
        |> Program.runWithAvaloniaSyncDispatch ()

type App(client: IAhpClient, workspace: string) =
    inherit Application()

    override this.Initialize() =
        this.Styles.Add(FluentTheme())
        this.RequestedThemeVariant <- Avalonia.Styling.ThemeVariant.Dark

    override this.OnFrameworkInitializationCompleted() =
        match this.ApplicationLifetime with
        | :? IClassicDesktopStyleApplicationLifetime as desktop ->
            desktop.MainWindow <- MainWindow(client, workspace)
        | _ -> ()
        base.OnFrameworkInitializationCompleted()

module Program =
    [<EntryPoint>]
    let main args =
        let dataDir = LocalAhp.DefaultDataDirectory
        let fake, workspace = ProgramArgs.parse args
        let session =
            LocalAhp.ListenOrAttachAsync(dataDir, HostEngines.Create(fake), LocalAhp.ResolvePort())
                .GetAwaiter()
                .GetResult()
        try
            if session.Client.Snapshot.Threads.IsEmpty then
                session.Client.CreateThread("Thread", workspace) |> ignore
            AppBuilder
                .Configure<App>(fun () -> App(session.Client, workspace))
                .UsePlatformDetect()
                .WithInterFont()
                .StartWithClassicDesktopLifetime(args)
        finally
            session.DisposeAsync().AsTask().GetAwaiter().GetResult()
