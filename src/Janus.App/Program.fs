namespace Janus.App

open System
open System.IO
open Avalonia
open Avalonia.Controls.ApplicationLifetimes
open Avalonia.FuncUI.Hosts
open Avalonia.Themes.Fluent
open Elmish
open Avalonia.FuncUI.Elmish
open Janus.Host
open Janus.Runtime

type MainWindow(client: IAhpClient, workspace: string) as this =
    inherit HostWindow()

    do
        base.Title <- "Janus 0.1"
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
        let dataDir =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Janus")
        let fake, workspace = ProgramArgs.parse args
        let host = new JanusHost(dataDir, ChatClientFactory.CreateEngine(fake))
        if host.Snapshot.Threads.IsEmpty then
            host.CreateThread("Thread", workspace) |> ignore
        AppBuilder
            .Configure<App>(fun () -> App(host, workspace))
            .UsePlatformDetect()
            .WithInterFont()
            .StartWithClassicDesktopLifetime(args)
