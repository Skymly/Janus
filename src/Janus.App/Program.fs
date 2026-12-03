namespace Janus.App

open System
open Avalonia
open Avalonia.Controls.ApplicationLifetimes
open Avalonia.FuncUI.Hosts
open Avalonia.Themes.Fluent
open Avalonia.Controls
open Avalonia.Input
open Avalonia.Layout
open Avalonia.Markup.Xaml.MarkupExtensions
open Avalonia.Media
open Avalonia.Styling
open Elmish
open Avalonia.FuncUI.Elmish
open Janus.Host
open Janus.Runtime
open Janus.Protocols.Acp

module UiStyles =
    let private dyn (key: string) = DynamicResourceExtension(key)

    let addButtonStyles (styles: Styles) =
        let baseButton = Style(fun x -> x.OfType<Button>())
        baseButton.Setters.Add(Setter(Button.BackgroundProperty, Brushes.Transparent))
        baseButton.Setters.Add(Setter(Button.ForegroundProperty, dyn "JanusTextBrush"))
        baseButton.Setters.Add(Setter(Button.BorderBrushProperty, Brushes.Transparent))
        baseButton.Setters.Add(Setter(Button.BorderThicknessProperty, Thickness 1.))
        baseButton.Setters.Add(Setter(Button.CornerRadiusProperty, CornerRadius Theme.controlRadius))
        baseButton.Setters.Add(Setter(Button.PaddingProperty, Thickness(10., 6.)))
        baseButton.Setters.Add(Setter(Button.HorizontalContentAlignmentProperty, HorizontalAlignment.Center))
        baseButton.Setters.Add(Setter(Button.VerticalContentAlignmentProperty, VerticalAlignment.Center))
        baseButton.Setters.Add(Setter(Button.FontSizeProperty, 13.))
        baseButton.Setters.Add(Setter(InputElement.CursorProperty, new Cursor(StandardCursorType.Hand)))
        styles.Add(baseButton)

        let hover = Style(fun x -> x.OfType<Button>().Class(":pointerover"))
        hover.Setters.Add(Setter(Button.BackgroundProperty, dyn "JanusHoverBrush"))
        styles.Add(hover)

        let focused = Style(fun x -> x.OfType<Button>().Class(":focus-visible"))
        focused.Setters.Add(Setter(Button.BorderBrushProperty, dyn "JanusAccentBrush"))
        styles.Add(focused)

        let disabled = Style(fun x -> x.OfType<Button>().Class(":disabled"))
        disabled.Setters.Add(Setter(Button.BackgroundProperty, dyn "JanusSurfaceAltBrush"))
        disabled.Setters.Add(Setter(Button.ForegroundProperty, dyn "JanusMutedBrush"))
        styles.Add(disabled)

        let subtle = Style(fun x -> x.OfType<Button>().Class("subtle"))
        subtle.Setters.Add(Setter(Button.BackgroundProperty, dyn "JanusSurfaceAltBrush"))
        subtle.Setters.Add(Setter(Button.BorderBrushProperty, dyn "JanusLineBrush"))
        subtle.Setters.Add(Setter(Button.ForegroundProperty, dyn "JanusTextBrush"))
        styles.Add(subtle)

        let capsule = Style(fun x -> x.OfType<Button>().Class("composerCapsule"))
        capsule.Setters.Add(Setter(Button.HeightProperty, 28.))
        capsule.Setters.Add(Setter(Button.CornerRadiusProperty, CornerRadius 7.))
        capsule.Setters.Add(Setter(Button.FontSizeProperty, 12.))
        capsule.Setters.Add(Setter(Button.PaddingProperty, Thickness(9., 0.)))
        styles.Add capsule

        let headerIcon = Style(fun x -> x.OfType<Button>().Class("headerIcon"))
        headerIcon.Setters.Add(Setter(Button.HeightProperty, 30.))
        headerIcon.Setters.Add(Setter(Button.MinWidthProperty, 30.))
        headerIcon.Setters.Add(Setter(Button.CornerRadiusProperty, CornerRadius 7.))
        headerIcon.Setters.Add(Setter(Button.PaddingProperty, Thickness(6., 0.)))
        styles.Add headerIcon

        let subtleHover = Style(fun x -> x.OfType<Button>().Class("subtle").Class(":pointerover"))
        subtleHover.Setters.Add(Setter(Button.BackgroundProperty, dyn "JanusHoverBrush"))
        subtleHover.Setters.Add(Setter(Button.BorderBrushProperty, dyn "JanusLineStrongBrush"))
        styles.Add(subtleHover)

        let textBase = Style(fun x -> x.OfType<TextBox>())
        textBase.Setters.Add(Setter(TextBox.BorderBrushProperty, dyn "JanusLineBrush"))
        styles.Add(textBase)

        let fieldBorder = Style(fun x -> x.OfType<TextBox>().Class(":focus").Template().OfType<Border>().Name("PART_BorderElement"))
        fieldBorder.Setters.Add(Setter(Border.BorderBrushProperty, dyn "JanusAccentBrush"))
        styles.Add fieldBorder
        let textFocused = Style(fun x -> x.OfType<TextBox>().Class(":focus"))
        textFocused.Setters.Add(Setter(TextBox.BorderBrushProperty, dyn "JanusAccentBrush"))
        styles.Add(textFocused)

        let composerInput = Style(fun x -> x.OfType<TextBox>().Class("composerInput"))
        composerInput.Setters.Add(Setter(TextBox.PlaceholderForegroundProperty, dyn "JanusMutedBrush"))
        styles.Add(composerInput)
        let placeholder = Style(fun x ->
            x.OfType<TextBox>().Class("composerInput").Template().OfType<TextBlock>().Name("PART_Placeholder"))
        placeholder.Setters.Add(Setter(Visual.OpacityProperty, 1.))
        styles.Add placeholder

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
        composerFrame.Setters.Add(Setter(Border.BorderBrushProperty, dyn "JanusLineStrongBrush"))
        styles.Add(composerFrame)

        let composerFrameFocused = Style(fun x -> x.OfType<Border>().Class("composerFrame").Class(":focus-within"))
        composerFrameFocused.Setters.Add(Setter(Border.BorderBrushProperty, dyn "JanusAccentBrush"))
        composerFrameFocused.Setters.Add(Setter(Border.BoxShadowProperty, dyn "JanusFocusShadow"))
        styles.Add(composerFrameFocused)

        let splitter = Style(fun x -> x.OfType<Border>().Class("paneSplitter"))
        splitter.Setters.Add(Setter(InputElement.CursorProperty, new Cursor(StandardCursorType.SizeWestEast)))
        splitter.Setters.Add(Setter(Border.BackgroundProperty, dyn "JanusLineBrush"))
        styles.Add(splitter)

        let splitterHover = Style(fun x -> x.OfType<Border>().Class("paneSplitter").Class(":pointerover"))
        splitterHover.Setters.Add(Setter(Border.BackgroundProperty, dyn "JanusAccentBrush"))
        styles.Add(splitterHover)

        let accent = Style(fun x -> x.OfType<Button>().Class("evergreen"))
        accent.Setters.Add(Setter(Button.BackgroundProperty, dyn "JanusAccentBrush"))
        accent.Setters.Add(Setter(Button.ForegroundProperty, Brushes.White))
        styles.Add(accent)

        let accentHover = Style(fun x -> x.OfType<Button>().Class("evergreen").Class(":pointerover"))
        accentHover.Setters.Add(Setter(Button.BackgroundProperty, dyn "JanusAccentStrongBrush"))
        accentHover.Setters.Add(Setter(Button.ForegroundProperty, Brushes.White))
        styles.Add(accentHover)

        let accentDisabled = Style(fun x -> x.OfType<Button>().Class("evergreen").Class(":disabled"))
        accentDisabled.Setters.Add(Setter(Button.BackgroundProperty, dyn "JanusSurfaceAltBrush"))
        accentDisabled.Setters.Add(Setter(Button.ForegroundProperty, dyn "JanusMutedBrush"))
        styles.Add(accentDisabled)

        let danger = Style(fun x -> x.OfType<Button>().Class("danger"))
        danger.Setters.Add(Setter(Button.ForegroundProperty, dyn "JanusDangerBrush"))
        styles.Add(danger)

        let dangerHover = Style(fun x -> x.OfType<Button>().Class("danger").Class(":pointerover"))
        dangerHover.Setters.Add(Setter(Button.BackgroundProperty, dyn "JanusDangerSoftBrush"))
        dangerHover.Setters.Add(Setter(Button.ForegroundProperty, dyn "JanusDangerBrush"))
        styles.Add(dangerHover)

        let railRow = Style(fun x -> x.OfType<Button>().Class("railRow"))
        railRow.Setters.Add(Setter(Button.BackgroundProperty, Brushes.Transparent))
        railRow.Setters.Add(Setter(Button.BorderBrushProperty, Brushes.Transparent))
        railRow.Setters.Add(Setter(Button.BorderThicknessProperty, Thickness 1.))
        railRow.Setters.Add(Setter(Button.CornerRadiusProperty, CornerRadius Theme.controlRadius))
        styles.Add(railRow)

        let railRowHover = Style(fun x -> x.OfType<Button>().Class("railRow").Class(":pointerover"))
        railRowHover.Setters.Add(Setter(Button.BackgroundProperty, dyn "JanusHoverBrush"))
        styles.Add(railRowHover)

        let railRowSelected = Style(fun x -> x.OfType<Button>().Class("railRowSelected"))
        railRowSelected.Setters.Add(Setter(Button.BackgroundProperty, dyn "JanusSelectedBrush"))
        railRowSelected.Setters.Add(Setter(Button.BorderBrushProperty, dyn "JanusLineStrongBrush"))
        railRowSelected.Setters.Add(Setter(Button.BorderThicknessProperty, Thickness 1.))
        railRowSelected.Setters.Add(Setter(Button.CornerRadiusProperty, CornerRadius Theme.controlRadius))
        styles.Add(railRowSelected)

        let railRowSelectedHover = Style(fun x -> x.OfType<Button>().Class("railRowSelected").Class(":pointerover"))
        railRowSelectedHover.Setters.Add(Setter(Button.BackgroundProperty, dyn "JanusSelectedBrush"))
        styles.Add(railRowSelectedHover)

        let railGroupHeader = Style(fun x -> x.OfType<Button>().Class("railGroupHeader"))
        railGroupHeader.Setters.Add(Setter(Button.BackgroundProperty, Brushes.Transparent))
        railGroupHeader.Setters.Add(Setter(Button.BorderBrushProperty, Brushes.Transparent))
        railGroupHeader.Setters.Add(Setter(Button.BorderThicknessProperty, Thickness 0.))
        railGroupHeader.Setters.Add(Setter(Button.CornerRadiusProperty, CornerRadius 6.))
        styles.Add(railGroupHeader)

        let railGroupHeaderHover = Style(fun x -> x.OfType<Button>().Class("railGroupHeader").Class(":pointerover"))
        railGroupHeaderHover.Setters.Add(Setter(Button.BackgroundProperty, dyn "JanusHoverBrush"))
        styles.Add(railGroupHeaderHover)

        let railIconBtn = Style(fun x -> x.OfType<Button>().Class("railIconBtn"))
        railIconBtn.Setters.Add(Setter(Button.BackgroundProperty, Brushes.Transparent))
        railIconBtn.Setters.Add(Setter(Button.BorderBrushProperty, Brushes.Transparent))
        railIconBtn.Setters.Add(Setter(Button.BorderThicknessProperty, Thickness 0.))
        railIconBtn.Setters.Add(Setter(Button.CornerRadiusProperty, CornerRadius 6.))
        styles.Add(railIconBtn)

        let railIconBtnHover = Style(fun x -> x.OfType<Button>().Class("railIconBtn").Class(":pointerover"))
        railIconBtnHover.Setters.Add(Setter(Button.BackgroundProperty, dyn "JanusHoverBrush"))
        styles.Add(railIconBtnHover)

        let railRowAction = Style(fun x -> x.OfType<Button>().Class("railRowAction"))
        railRowAction.Setters.Add(Setter(Button.BackgroundProperty, Brushes.Transparent))
        railRowAction.Setters.Add(Setter(Button.ForegroundProperty, dyn "JanusMutedBrush"))
        railRowAction.Setters.Add(Setter(Button.BorderBrushProperty, Brushes.Transparent))
        railRowAction.Setters.Add(Setter(Button.BorderThicknessProperty, Thickness 0.))
        railRowAction.Setters.Add(Setter(Button.CornerRadiusProperty, CornerRadius 5.))
        styles.Add(railRowAction)

        let railRowActionHover = Style(fun x -> x.OfType<Button>().Class("railRowAction").Class(":pointerover"))
        railRowActionHover.Setters.Add(Setter(Button.BackgroundProperty, dyn "JanusHoverBrush"))
        railRowActionHover.Setters.Add(Setter(Button.ForegroundProperty, dyn "JanusTextBrush"))
        styles.Add(railRowActionHover)

        let accessory = Style(fun x -> x.OfType<Button>().Class("railAccessory"))
        accessory.Setters.Add(Setter(Button.OpacityProperty, 0.))
        styles.Add(accessory)
        for state in [ ":pointerover"; ":focus-within" ] do
            for container in [ "railRow"; "railRowSelected"; "railWorkspace" ] do
                let reveal = Style(fun x -> x.Class(container).Class(state).Descendant().OfType<Button>().Class("railAccessory"))
                reveal.Setters.Add(Setter(Button.OpacityProperty, 1.))
                styles.Add(reveal)

        let railNewBtn = Style(fun x -> x.OfType<Button>().Class("railNewBtn"))
        railNewBtn.Setters.Add(Setter(Button.BackgroundProperty, dyn "JanusSurfaceAltBrush"))
        railNewBtn.Setters.Add(Setter(Button.BorderBrushProperty, dyn "JanusLineBrush"))
        railNewBtn.Setters.Add(Setter(Button.ForegroundProperty, dyn "JanusTextBrush"))
        railNewBtn.Setters.Add(Setter(Button.BorderThicknessProperty, Thickness 1.))
        railNewBtn.Setters.Add(Setter(Button.CornerRadiusProperty, CornerRadius 8.))
        styles.Add(railNewBtn)

        let railNewBtnHover = Style(fun x -> x.OfType<Button>().Class("railNewBtn").Class(":pointerover"))
        railNewBtnHover.Setters.Add(Setter(Button.BackgroundProperty, dyn "JanusHoverBrush"))
        railNewBtnHover.Setters.Add(Setter(Button.BorderBrushProperty, dyn "JanusLineStrongBrush"))
        styles.Add(railNewBtnHover)

        // Fluent renders state backgrounds on the presenter inside each button template.
        let presenterState buttonClass state background (foreground: obj) =
            let style = Style(fun x ->
                let selector = x.OfType<Button>()
                let selector = if buttonClass = "" then selector else selector.Class(buttonClass)
                selector.Class(state).Template().OfType<Presenters.ContentPresenter>().Name("PART_ContentPresenter"))
            style.Setters.Add(Setter(Presenters.ContentPresenter.BackgroundProperty, dyn background))
            style.Setters.Add(Setter(Presenters.ContentPresenter.ForegroundProperty, foreground))
            styles.Add style
        for name in [ ""; "subtle"; "ghost"; "railIconBtn"; "tabButton" ] do
            presenterState name ":pointerover" "JanusHoverBrush" (dyn "JanusTextBrush")
            presenterState name ":pressed" "JanusPressedBrush" (dyn "JanusTextBrush")
        for state in [ ":pointerover"; ":pressed" ] do
            presenterState "evergreen" state "JanusAccentStrongBrush" Brushes.White
            presenterState "danger" state "JanusDangerSoftBrush" (dyn "JanusDangerBrush")
        presenterState "railRowSelected" ":pointerover" "JanusSelectedBrush" (dyn "JanusTextBrush")
        presenterState "" ":disabled" "JanusSurfaceAltBrush" (dyn "JanusMutedBrush")

        let transition = Animation.BrushTransition(Property = Button.BackgroundProperty, Duration = TimeSpan.FromMilliseconds(100.))
        let transitions = Animation.Transitions()
        transitions.Add transition
        baseButton.Setters.Add(Setter(Button.TransitionsProperty, transitions))
        let surface (style: Style) backgroundProperty foregroundProperty =
            style.Setters.Add(Setter(backgroundProperty, dyn "JanusSurfaceElevatedBrush"))
            style.Setters.Add(Setter(foregroundProperty, dyn "JanusTextBrush"))
            styles.Add style
        surface (Style(fun x -> x.OfType<ContextMenu>())) ContextMenu.BackgroundProperty ContextMenu.ForegroundProperty
        surface (Style(fun x -> x.OfType<MenuFlyoutPresenter>())) MenuFlyoutPresenter.BackgroundProperty MenuFlyoutPresenter.ForegroundProperty
        surface (Style(fun x -> x.OfType<ToolTip>())) ToolTip.BackgroundProperty ToolTip.ForegroundProperty
        surface (Style(fun x -> x.OfType<ComboBox>())) ComboBox.BackgroundProperty ComboBox.ForegroundProperty
        surface (Style(fun x -> x.OfType<ListBox>())) ListBox.BackgroundProperty ListBox.ForegroundProperty
        surface (Style(fun x -> x.OfType<TextBox>())) TextBox.BackgroundProperty TextBox.ForegroundProperty
        let menuRow = Style(fun x -> x.OfType<MenuItem>())
        menuRow.Setters.Add(Setter(MenuItem.PaddingProperty, Thickness(9., 5.)))
        styles.Add menuRow
        let consoleSplitter = Style(fun x -> x.OfType<Primitives.Thumb>().Class("consoleSplitter"))
        consoleSplitter.Setters.Add(Setter(InputElement.CursorProperty, new Cursor(StandardCursorType.SizeNorthSouth)))
        styles.Add consoleSplitter
        for state, dimension in [ ":vertical", Primitives.ScrollBar.WidthProperty; ":horizontal", Primitives.ScrollBar.HeightProperty ] do
            let bar = Style(fun x -> x.OfType<Primitives.ScrollBar>().Class(state))
            bar.Setters.Add(Setter(dimension, 9.))
            styles.Add bar
        let scrollThumb = Style(fun x -> x.OfType<Primitives.ScrollBar>().Template().OfType<Primitives.Thumb>())
        scrollThumb.Setters.Add(Setter(Primitives.Thumb.BackgroundProperty, dyn "JanusLineStrongBrush"))
        styles.Add scrollThumb
        let keyboardFocus = Style(fun x -> x.OfType<Button>().Class(":focus-visible").Template().OfType<Presenters.ContentPresenter>())
        keyboardFocus.Setters.Add(Setter(Presenters.ContentPresenter.BorderBrushProperty, dyn "JanusAccentBrush"))
        keyboardFocus.Setters.Add(Setter(Presenters.ContentPresenter.BorderThicknessProperty, Thickness 1.))
        styles.Add keyboardFocus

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
        base.MinWidth <- Chrome.minConversationWidth
        base.MinHeight <- 560.
        base.FontFamily <- Theme.ui
        let railStatePath = RailState.defaultPath ()
        let initialRail = RailState.load railStatePath
        let settingsPath = UserPreferences.defaultPath ()
        let preferences = UserPreferences.load settingsPath
        Theme.applyToApplication preferences.Theme
        Program.mkProgram
            (fun () -> Shell.initWithSettings client workspace initialRail (Some railStatePath) preferences (Some settingsPath))
            Shell.update Shell.view
        |> Program.withHost this
        |> Program.withSubscription (fun model -> ([ "model-catalog" ], refreshCatalog) :: Shell.subscriptions model)
        |> Program.runWithAvaloniaSyncDispatch ()

type App(client: IAhpClient, workspace: string) =
    inherit Application()

    override this.Initialize() =
        this.Styles.Add(FluentTheme())
        Theme.applyToApplication Theme.Dark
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
