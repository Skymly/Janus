namespace Janus.App

open System
open Avalonia
open Avalonia.Controls.ApplicationLifetimes
open Avalonia.FuncUI.Hosts
open Avalonia.Themes.Fluent
open Avalonia.Controls
open Avalonia.Media
open Avalonia.Styling
open Elmish
open Avalonia.FuncUI.Elmish
open Janus.Host
open Janus.Runtime
open Janus.Protocols.Acp

module UiStyles =
    let addButtonStyles (styles: Styles) =
        let baseButton = Style(fun x -> x.OfType<Button>())
        baseButton.Setters.Add(Setter(Button.BackgroundProperty, Brushes.Transparent))
        baseButton.Setters.Add(Setter(Button.ForegroundProperty, Theme.text))
        baseButton.Setters.Add(Setter(Button.BorderBrushProperty, Brushes.Transparent))
        baseButton.Setters.Add(Setter(Button.BorderThicknessProperty, Thickness 1.))
        baseButton.Setters.Add(Setter(Button.CornerRadiusProperty, CornerRadius 7.))
        baseButton.Setters.Add(Setter(Button.PaddingProperty, Thickness(10., 6.)))
        baseButton.Setters.Add(Setter(Button.FontSizeProperty, 13.))
        styles.Add(baseButton)

        let hover = Style(fun x -> x.OfType<Button>().Class(":pointerover"))
        hover.Setters.Add(Setter(Button.BackgroundProperty, Theme.selected))
        styles.Add(hover)

        let focused = Style(fun x -> x.OfType<Button>().Class(":focus"))
        focused.Setters.Add(Setter(Button.BorderBrushProperty, Theme.accent))
        styles.Add(focused)

        let disabled = Style(fun x -> x.OfType<Button>().Class(":disabled"))
        disabled.Setters.Add(Setter(Button.BackgroundProperty, Theme.panel))
        disabled.Setters.Add(Setter(Button.ForegroundProperty, Theme.muted))
        styles.Add(disabled)

        let textFocused = Style(fun x -> x.OfType<TextBox>().Class(":focus"))
        textFocused.Setters.Add(Setter(TextBox.BorderBrushProperty, Theme.accent))
        styles.Add(textFocused)

        let composerInput = Style(fun x -> x.OfType<TextBox>().Class("composerInput"))
        composerInput.Setters.Add(Setter(TextBox.PlaceholderForegroundProperty, Theme.muted))
        styles.Add(composerInput)

        for state in [ ":disabled"; ":pointerover"; ":focus" ] do
            let templateBorder =
                Style(fun x ->
                    x.OfType<TextBox>()
                        .Class("composerInput")
                        .Class(state)
                        .Template()
                        .OfType<Border>()
                        .Name("PART_BorderElement"))
            templateBorder.Setters.Add(Setter(Border.BackgroundProperty, Brushes.Transparent))
            templateBorder.Setters.Add(Setter(Border.BorderBrushProperty, Brushes.Transparent))
            styles.Add(templateBorder)

        let composerFrame = Style(fun x -> x.OfType<Border>().Class("composerFrame"))
        composerFrame.Setters.Add(Setter(Border.BorderBrushProperty, Theme.line))
        styles.Add(composerFrame)

        let composerFrameFocused = Style(fun x -> x.OfType<Border>().Class("composerFrame").Class(":focus-within"))
        composerFrameFocused.Setters.Add(Setter(Border.BorderBrushProperty, Theme.accent))
        styles.Add(composerFrameFocused)

        let accent = Style(fun x -> x.OfType<Button>().Class("evergreen"))
        accent.Setters.Add(Setter(Button.BackgroundProperty, Theme.accent))
        accent.Setters.Add(Setter(Button.ForegroundProperty, Brushes.White))
        styles.Add(accent)

        let accentHover = Style(fun x -> x.OfType<Button>().Class("evergreen").Class(":pointerover"))
        accentHover.Setters.Add(Setter(Button.BackgroundProperty, Theme.accentStrong))
        accentHover.Setters.Add(Setter(Button.ForegroundProperty, Brushes.White))
        styles.Add(accentHover)

        let accentDisabled = Style(fun x -> x.OfType<Button>().Class("evergreen").Class(":disabled"))
        accentDisabled.Setters.Add(Setter(Button.BackgroundProperty, Theme.panel))
        accentDisabled.Setters.Add(Setter(Button.ForegroundProperty, Theme.muted))
        styles.Add(accentDisabled)

        let danger = Style(fun x -> x.OfType<Button>().Class("danger"))
        danger.Setters.Add(Setter(Button.ForegroundProperty, Theme.danger))
        styles.Add(danger)

type MainWindow(client: IAhpClient, workspace: string) as this =
    inherit HostWindow()

    let refreshCatalog dispatch =
        let handler = EventHandler(fun _ _ -> dispatch Shell.RefreshModelCatalog)
        this.Activated.AddHandler handler
        { new IDisposable with
            member _.Dispose() = this.Activated.RemoveHandler handler }

    do
        base.Title <- Shell.windowTitle
        base.Width <- 1280.
        base.Height <- 800.
        base.FontFamily <- Theme.ui
        Program.mkProgram (fun () -> Shell.init client workspace) Shell.update Shell.view
        |> Program.withHost this
        |> Program.withSubscription (fun model -> ([ "model-catalog" ], refreshCatalog) :: Shell.subscriptions model)
        |> Program.runWithAvaloniaSyncDispatch ()

type App(client: IAhpClient, workspace: string) =
    inherit Application()

    override this.Initialize() =
        this.Styles.Add(FluentTheme())
        this.RequestedThemeVariant <- Avalonia.Styling.ThemeVariant.Light
        UiStyles.addButtonStyles this.Styles

    override this.OnFrameworkInitializationCompleted() =
        match this.ApplicationLifetime with
        | :? IClassicDesktopStyleApplicationLifetime as desktop ->
            desktop.MainWindow <- MainWindow(client, workspace)
        | _ -> ()
        base.OnFrameworkInitializationCompleted()

module Program =
    [<EntryPoint>]
    let main args =
        let fake, workspace = ProgramArgs.parse args
        let session =
            HostEngines.ListenOrAttachAsync(fake)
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
