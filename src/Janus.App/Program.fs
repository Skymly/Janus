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

type MainWindow(host: JanusHost, workspace: string) as this =
    inherit HostWindow()

    do
        base.Title <- "Janus 0.1"
        base.Width <- 1100.
        base.Height <- 720.
        Program.mkProgram (fun () -> Shell.init host workspace) Shell.update Shell.view
        |> Program.withHost this
        |> Program.withSubscription Shell.subscriptions
        |> Program.runWithAvaloniaSyncDispatch ()

type App(host: JanusHost, workspace: string) =
    inherit Application()

    override this.Initialize() =
        this.Styles.Add(FluentTheme())
        this.RequestedThemeVariant <- Avalonia.Styling.ThemeVariant.Dark

    override this.OnFrameworkInitializationCompleted() =
        match this.ApplicationLifetime with
        | :? IClassicDesktopStyleApplicationLifetime as desktop ->
            desktop.MainWindow <- MainWindow(host, workspace)
        | _ -> ()
        base.OnFrameworkInitializationCompleted()

module Program =
    [<EntryPoint>]
    let main args =
        let dataDir =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Janus")
        let workspace =
            match Array.tryHead args with
            | Some path -> path
            | None -> Directory.GetCurrentDirectory()
        let fake =
            args |> Array.exists (fun arg -> arg = "--fake")
            || Environment.GetEnvironmentVariable("JANUS_FAKE") = "1"
        let host = new JanusHost(dataDir, ChatClientFactory.CreateEngine(fake))
        AppBuilder
            .Configure<App>(fun () -> App(host, workspace))
            .UsePlatformDetect()
            .WithInterFont()
            .StartWithClassicDesktopLifetime(args)
