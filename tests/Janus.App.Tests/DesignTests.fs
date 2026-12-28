module Janus.App.Tests.DesignTests

open Avalonia
open Avalonia.Controls
open Avalonia.Controls.Documents
open Avalonia.Controls.Presenters
open Avalonia.Markup.Xaml.MarkupExtensions
open Avalonia.Media
open Avalonia.Themes.Fluent
open Avalonia.Threading
open Janus.App
open Xunit

let private resource<'T> (app: Application) key =
    Assert.True(app.Resources.ContainsKey(key), "Missing resource " + key)
    Assert.IsType<'T>(app.Resources[key])


let private expectedBrush (p: Theme.Palette) name =
    match name with
    | "CanvasBg" -> p.CanvasBg
    | "SidebarBg" -> p.SidebarBg
    | "SurfaceRaised" -> p.SurfaceRaised
    | "SurfaceHover" -> p.SurfaceHover
    | "SurfacePressed" -> p.SurfacePressed
    | "SurfaceSelected" -> p.SurfaceSelected
    | "SurfaceOverlay" -> p.SurfaceOverlay
    | "CodeBg" -> p.CodeBg
    | "InlineCodeBg" -> p.InlineCodeBg
    | "BorderHairline" -> p.BorderHairline
    | "BorderSubtle" -> p.BorderSubtle
    | "BorderStrong" -> p.BorderStrong
    | "TextPrimary" -> p.TextPrimary
    | "TextSecondary" -> p.TextSecondary
    | "TextMuted" -> p.TextMuted
    | "TextDisabled" -> p.TextDisabled
    | "TextOnAccent" -> p.TextOnAccent
    | "Accent" -> p.Accent
    | "AccentHover" -> p.AccentHover
    | "AccentSoft" -> p.AccentSoft
    | "UserBubbleBg" -> p.UserBubbleBg
    | "Success" -> p.Success
    | "SuccessSoft" -> p.SuccessSoft
    | "Running" -> p.Running
    | "RunningSoft" -> p.RunningSoft
    | "Warning" -> p.Warning
    | "WarningSoft" -> p.WarningSoft
    | "ApprovalBg" -> p.ApprovalBg
    | "ApprovalBorder" -> p.ApprovalBorder
    | "Danger" -> p.Danger
    | "DangerSoft" -> p.DangerSoft
    | "DiffAddBg" -> p.DiffAddBg
    | "DiffAddText" -> p.DiffAddText
    | "DiffDelBg" -> p.DiffDelBg
    | "DiffDelText" -> p.DiffDelText
    | "Scrim" -> p.Scrim
    | _ -> failwith ("Unknown semantic token " + name)

let private solid (brush: IBrush | null) =
    match brush with
    | :? ISolidColorBrush as value -> value
    | _ -> failwith "Expected a solid color brush."

let private assertShadow offsetY blur (color: string) (shadows: BoxShadows) =
    Assert.Equal(1, shadows.Count)
    Assert.Equal(offsetY, shadows[0].OffsetY)
    Assert.Equal(blur, shadows[0].Blur)
    Assert.Equal(Color.Parse color, shadows[0].Color)

[<Fact>]
let canonicalPalettesUseTheSpecifiedNeutralAndBlueTokens () =
    Dispatcher.UIThread.Invoke(fun () ->
        let dark = Theme.palette Theme.Dark
        Assert.Equal(Color.Parse "#151619", dark.CanvasBg.Color)
        Assert.Equal(Color.Parse "#111214", dark.SidebarBg.Color)
        Assert.Equal(Color.Parse "#262A34", dark.SurfaceSelected.Color)
        Assert.Equal(Color.Parse "#3B82F6", dark.Accent.Color)
        Assert.Equal(Color.Parse "#262932", dark.UserBubbleBg.Color)
        assertShadow 10. 28. "#66000000" dark.ShadowOverlay
        assertShadow 4. 16. "#38000000" dark.ShadowComposer
        Assert.Equal(2., dark.FocusRing[0].Spread)
        Assert.Equal(56uy, dark.FocusRing[0].Color.A)

        let light = Theme.palette Theme.Light
        Assert.Equal(Color.Parse "#FFFFFF", light.CanvasBg.Color)
        Assert.Equal(Color.Parse "#F7F7F9", light.SidebarBg.Color)
        Assert.Equal(Color.Parse "#EAECEF", light.SurfaceSelected.Color)
        Assert.Equal(Color.Parse "#2563EB", light.Accent.Color)
        Assert.Equal(Color.Parse "#F0F2F6", light.UserBubbleBg.Color)
        assertShadow 8. 24. "#22101828" light.ShadowOverlay
        assertShadow 2. 12. "#14101828" light.ShadowComposer
        Assert.Equal(2., light.FocusRing[0].Spread)
        Assert.Equal(56uy, light.FocusRing[0].Color.A)

        Assert.Equal(24., Theme.typeScaleDisplay.Size)
        Assert.Equal(FontWeight.SemiBold, Theme.typeScaleDisplay.Weight)
        Assert.Equal(32., Theme.typeScaleDisplay.LineHeight)
        Assert.Equal(14., Theme.typeScaleBody.Size)
        Assert.Equal(22., Theme.typeScaleBody.LineHeight)
        Assert.Equal(12., Theme.typeScaleMono.Size)
        Assert.Equal(4., Theme.Space1)
        Assert.Equal(24., Theme.Space6)
        Assert.Equal(18., Theme.RadiusComposer)
        Assert.Equal("Segoe UI Variable Text, Inter, Segoe UI, Microsoft YaHei UI, sans-serif", string Theme.ui.FamilyNames))

[<Fact>]
let applyResourcesPublishesEveryCanonicalBrushFontAndShadowInBothModes () =
    Dispatcher.UIThread.Invoke(fun () ->
        let app = Application()
        let semanticNames =
            [ "CanvasBg"; "SidebarBg"; "SurfaceRaised"; "SurfaceHover"; "SurfacePressed"; "SurfaceSelected"; "SurfaceOverlay"
              "CodeBg"; "InlineCodeBg"; "BorderHairline"; "BorderSubtle"; "BorderStrong"
              "TextPrimary"; "TextSecondary"; "TextMuted"; "TextDisabled"; "TextOnAccent"
              "Accent"; "AccentHover"; "AccentSoft"; "UserBubbleBg"
              "Success"; "SuccessSoft"; "Running"; "RunningSoft"; "Warning"; "WarningSoft"
              "ApprovalBg"; "ApprovalBorder"; "Danger"; "DangerSoft"
              "DiffAddBg"; "DiffAddText"; "DiffDelBg"; "DiffDelText"; "Scrim" ]
        for mode in [ Theme.Dark; Theme.Light ] do
            Theme.applyResources app mode
            let p = Theme.palette mode
            for name in semanticNames do
                let brush = resource<Immutable.ImmutableSolidColorBrush> app ("Janus" + name + "Brush")
                Assert.Equal((expectedBrush p name).Color, brush.Color)
            Assert.Equal(p.ShadowOverlay, resource<BoxShadows> app "JanusShadowOverlay")
            Assert.Equal(p.ShadowComposer, resource<BoxShadows> app "JanusShadowComposer")
            Assert.Equal(p.FocusRing, resource<BoxShadows> app "JanusFocusRing")
            Assert.Equal(Theme.ui, resource<FontFamily> app "JanusUiFont")
            Assert.Equal(p.TextPrimary.Color, resource<Color> app "JanusTextPrimaryColor")
            Assert.Equal(p.Elevation, p.ShadowOverlay[0]))

[<Fact>]
let dynamicComposerShadowAndBrushChangeOnTheSameResourceOwnerAcrossDarkLightDark () =
    Dispatcher.UIThread.Invoke(fun () ->
        let resources = ResourceDictionary()
        Theme.applyResourceValues resources Theme.Dark
        let border = Border()
        border.Resources <- resources
        border.Bind(Border.BoxShadowProperty, DynamicResourceExtension("JanusShadowComposer")) |> ignore
        border.Bind(Border.BackgroundProperty, DynamicResourceExtension("JanusSurfaceRaisedBrush")) |> ignore

        Assert.Equal(Color.Parse "#1E2025", (solid border.Background).Color)
        assertShadow 4. 16. "#38000000" border.BoxShadow

        Theme.applyResourceValues resources Theme.Light
        Assert.Equal(Color.Parse "#FFFFFF", (solid border.Background).Color)
        assertShadow 2. 12. "#14101828" border.BoxShadow

        Theme.applyResourceValues resources Theme.Dark
        Assert.Equal(Color.Parse "#1E2025", (solid border.Background).Color)
        assertShadow 4. 16. "#38000000" border.BoxShadow)

[<Fact>]
let inheritedIconForegroundTracksTheHostInsteadOfSnapshottingABrush () =
    Dispatcher.UIThread.Invoke(fun () ->
        let host = Panel()
        host.SetValue(TextElement.ForegroundProperty, SolidColorBrush(Color.Parse "#FF0000")) |> ignore
        let icon = Icons.native Icons.search
        host.Children.Add(icon)
        let stroke () = (solid icon.Stroke).Color
        Assert.Equal(Color.Parse "#FF0000", stroke())
        host.SetValue(TextElement.ForegroundProperty, SolidColorBrush(Color.Parse "#0000FF")) |> ignore
        Assert.Equal(Color.Parse "#0000FF", stroke()))

let private styledHost () =
    let host = Panel()
    host.Styles.Add(FluentTheme())
    Theme.applyResourceValues host.Resources Theme.Dark
    DesignStyles.register host.Styles
    host

let private brushColor (brush: IBrush | null) =
    Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color

let private checkDisabledStates className check =
    Dispatcher.UIThread.Invoke(fun () ->
        let host = styledHost ()
        let button = Button(IsEnabled = false)
        button.Classes.Add className
        host.Children.Add button
        button.ApplyStyling() |> ignore
        button.ApplyTemplate()
        let presenter = Assert.IsType<ContentPresenter>(button.Presenter)
        presenter.ApplyStyling() |> ignore
        let pseudo = button.Classes :> IPseudoClasses
        for mode in [ Theme.Dark; Theme.Light ] do
            Theme.applyResourceValues host.Resources mode
            for over, pressed in [ false, false; true, false; true, true; false, true ] do
                pseudo.Set(":pointerover", over)
                pseudo.Set(":pressed", pressed)
                check (Theme.palette mode) button presenter)

[<Theory>]
[<InlineData("btn-icon", true)>]
[<InlineData("btn-ghost", true)>]
[<InlineData("icon-toggle", true)>]
[<InlineData("icon-toggle-active", true)>]
[<InlineData("tab-underline", true)>]
[<InlineData("tab-underline-active", true)>]
[<InlineData("nav-row", true)>]
[<InlineData("nav-row-active", false)>]
[<InlineData("btn-primary", false)>]
[<InlineData("btn-cta-circle", false)>]
[<InlineData("btn-subtle", false)>]
[<InlineData("btn-danger", false)>]
let disabledActionsMuteTextAndRespectTransparentSurfaces className transparent =
    checkDisabledStates className (fun p button presenter ->
        let background = if transparent then Colors.Transparent else p.SurfaceHover.Color
        Assert.Equal(background, brushColor button.Background)
        Assert.Equal(background, brushColor presenter.Background)
        Assert.Equal(p.TextDisabled.Color, brushColor button.Foreground)
        Assert.Equal(p.TextDisabled.Color, brushColor presenter.Foreground))

[<Theory>]
[<InlineData("switch-on", "Accent", "Accent")>]
[<InlineData("switch-off", "SurfaceHover", "BorderStrong")>]
let disabledSwitchesDimWithoutLosingTrackOrBorderColors className track border =
    checkDisabledStates className (fun p button presenter ->
        let background = (expectedBrush p track).Color
        let outline = (expectedBrush p border).Color
        Assert.Equal(background, brushColor button.Background)
        Assert.Equal(background, brushColor presenter.Background)
        Assert.Equal(outline, brushColor button.BorderBrush)
        Assert.Equal(outline, brushColor presenter.BorderBrush)
        Assert.True(button.Opacity > 0. && button.Opacity < 1.))

[<Fact>]
let semanticBrushesAreReadableAcrossTheProjectionAndDispatcherSessions () =
    let source = Theme.brush "#112233"
    let expected = Color.Parse "#112233"
    let onWorker =
        System.Threading.Tasks.Task.Run(fun () ->
            let created = Theme.brush "#112233"
            let paletteColors = [ for mode in [Theme.Light;Theme.Dark] -> (Theme.palette mode).TextPrimary.Color ]
            created, paletteColors)
    let workerBrush, colors = onWorker.GetAwaiter().GetResult()
    Dispatcher.UIThread.Invoke(fun () ->
        Assert.Equal(expected,source.Color)
        Assert.Equal(expected,workerBrush.Color)
        Assert.Equal<Color list>(colors, [Theme.lightPalette.TextPrimary.Color; Theme.darkPalette.TextPrimary.Color]))
