namespace Janus.App

open System
open Avalonia
open Avalonia.Controls
open Avalonia.Controls.Chrome
open Avalonia.Controls.Presenters
open Avalonia.Data
open Avalonia.Input
open Avalonia.Layout
open Avalonia.Markup.Xaml.MarkupExtensions
open Avalonia.Media
open Avalonia.Styling

module DesignStyles =
    let integratedTitleBar (window: Window) =
        // Keep the native window title for the taskbar, but let the sidebar draw the brand.
        match window.FindResource(typeof<WindowDrawnDecorations>) with
        | :? ControlTheme as fluent ->
            let theme = ControlTheme(typeof<WindowDrawnDecorations>, BasedOn = fluent)
            let title = Style(fun x -> x.Nesting().Class(":has-titlebar").Template().OfType<Panel>().Name("PART_TitleTextPanel"))
            title.Setters.Add(Setter(Visual.IsVisibleProperty, false))
            theme.Children.Add(title)
            let fullscreen = Style(fun x -> x.Nesting().Class(":has-fullscreen").Template().OfType<Button>().Name("PART_FullScreenButton"))
            fullscreen.Setters.Add(Setter(Visual.IsVisibleProperty, false))
            theme.Children.Add(fullscreen)
            window.WindowDecorationsTheme <- theme
        | _ -> ()

    let private dyn (key: string) = DynamicResourceExtension(key) :> obj

    let private add (styles: Styles) (style: Style) = styles.Add(style)

    let private buttonStyle (styles: Styles) classes state (setters: (AvaloniaProperty * obj) list) =
        let style = Style(fun x ->
            let mutable selector = x.OfType<Button>()
            for className in classes do
                selector <- selector.Class(className)
            match state with
            | Some pseudo -> selector <- selector.Class(pseudo)
            | None -> ()
            selector)
        for property, value in setters do
            style.Setters.Add(Setter(property, value))
        add styles style

    let private presenterStyle classes state =
        Style(fun x ->
            let mutable selector = x.OfType<Button>()
            for className in classes do
                selector <- selector.Class(className)
            selector <- selector.Class(state)
            selector.Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"))

    let private presenterState (styles: Styles) classes state background foreground =
        let style = presenterStyle classes state
        style.Setters.Add(Setter(ContentPresenter.BackgroundProperty, dyn background))
        style.Setters.Add(Setter(ContentPresenter.ForegroundProperty, foreground))
        add styles style

    let private disabledButton styles className setters =
        for classes, state in
            [ [ className ], ":disabled"
              [ className; ":disabled" ], ":pointerover"
              [ className; ":disabled" ], ":pressed" ] do
            buttonStyle styles classes (Some state) setters
            // Fluent paints these states on the presenter. Keep its brushes in sync with the button.
            let presenter = presenterStyle classes state
            presenter.Setters.Add(Setter(ContentPresenter.BackgroundProperty, TemplateBinding(Button.BackgroundProperty)))
            presenter.Setters.Add(Setter(ContentPresenter.ForegroundProperty, TemplateBinding(Button.ForegroundProperty)))
            presenter.Setters.Add(Setter(ContentPresenter.BorderBrushProperty, TemplateBinding(Button.BorderBrushProperty)))
            add styles presenter

    let register (styles: Styles) =
        let baseButton = Style(fun x -> x.OfType<Button>())
        baseButton.Setters.Add(Setter(Button.BackgroundProperty, Brushes.Transparent))
        baseButton.Setters.Add(Setter(Button.ForegroundProperty, dyn "JanusTextPrimaryBrush"))
        baseButton.Setters.Add(Setter(Button.BorderBrushProperty, Brushes.Transparent))
        baseButton.Setters.Add(Setter(Button.BorderThicknessProperty, Thickness 1.))
        baseButton.Setters.Add(Setter(Button.CornerRadiusProperty, CornerRadius Theme.RadiusMd))
        baseButton.Setters.Add(Setter(Button.PaddingProperty, Thickness(10., 6.)))
        baseButton.Setters.Add(Setter(Button.HorizontalContentAlignmentProperty, HorizontalAlignment.Center))
        baseButton.Setters.Add(Setter(Button.VerticalContentAlignmentProperty, VerticalAlignment.Center))
        baseButton.Setters.Add(Setter(Button.FontSizeProperty, Theme.typeScaleControl.Size))
        baseButton.Setters.Add(Setter(InputElement.CursorProperty, new Cursor(StandardCursorType.Hand)))
        let transition = Animation.BrushTransition(Property = Button.BackgroundProperty, Duration = TimeSpan.FromMilliseconds(100.))
        let transitions = Animation.Transitions()
        transitions.Add transition
        baseButton.Setters.Add(Setter(Button.TransitionsProperty, transitions))
        add styles baseButton

        buttonStyle styles [] (Some ":pointerover") [ Button.BackgroundProperty, dyn "JanusSurfaceHoverBrush" ]
        buttonStyle styles [] (Some ":pressed") [ Button.BackgroundProperty, dyn "JanusSurfacePressedBrush" ]
        buttonStyle styles [] (Some ":disabled") [
            Button.BackgroundProperty, dyn "JanusSurfaceHoverBrush"
            Button.ForegroundProperty, dyn "JanusTextDisabledBrush" ]
        buttonStyle styles [] (Some ":focus-visible") [ Button.BorderBrushProperty, dyn "JanusAccentBrush" ]
        presenterState styles [] ":pointerover" "JanusSurfaceHoverBrush" (dyn "JanusTextPrimaryBrush")
        presenterState styles [] ":pressed" "JanusSurfacePressedBrush" (dyn "JanusTextPrimaryBrush")
        presenterState styles [] ":disabled" "JanusSurfaceHoverBrush" (dyn "JanusTextDisabledBrush")

        buttonStyle styles [ "btn-primary" ] None [
            Button.BackgroundProperty, dyn "JanusAccentBrush"
            Button.ForegroundProperty, dyn "JanusTextOnAccentBrush" ]
        for state in [ ":pointerover"; ":pressed" ] do
            buttonStyle styles [ "btn-primary" ] (Some state) [
                Button.BackgroundProperty, dyn "JanusAccentHoverBrush"
                Button.ForegroundProperty, dyn "JanusTextOnAccentBrush" ]
            presenterState styles [ "btn-primary" ] state "JanusAccentHoverBrush" (dyn "JanusTextOnAccentBrush")
        buttonStyle styles [ "btn-cta-circle" ] None [
            Button.BackgroundProperty, dyn "JanusAccentBrush"
            Button.ForegroundProperty, dyn "JanusTextOnAccentBrush"
            Button.WidthProperty, 32.
            Button.HeightProperty, 32.
            Button.MinWidthProperty, 32.
            Button.PaddingProperty, Thickness 0.
            Button.CornerRadiusProperty, CornerRadius Theme.RadiusFull ]
        for state in [ ":pointerover"; ":pressed" ] do
            buttonStyle styles [ "btn-cta-circle" ] (Some state) [
                Button.BackgroundProperty, dyn "JanusAccentHoverBrush"
                Button.ForegroundProperty, dyn "JanusTextOnAccentBrush" ]
            presenterState styles [ "btn-cta-circle" ] state "JanusAccentHoverBrush" (dyn "JanusTextOnAccentBrush")

        buttonStyle styles [ "btn-ghost" ] None [
            Button.BackgroundProperty, Brushes.Transparent
            Button.ForegroundProperty, dyn "JanusTextSecondaryBrush"
            Button.BorderBrushProperty, Brushes.Transparent ]
        for state in [ ":pointerover"; ":pressed" ] do
            presenterState styles [ "btn-ghost" ] state (if state = ":pressed" then "JanusSurfacePressedBrush" else "JanusSurfaceHoverBrush") (dyn "JanusTextPrimaryBrush")

        buttonStyle styles [ "btn-subtle" ] None [
            Button.BackgroundProperty, dyn "JanusSurfaceHoverBrush"
            Button.ForegroundProperty, dyn "JanusTextPrimaryBrush"
            Button.BorderBrushProperty, Brushes.Transparent ]
        buttonStyle styles [ "btn-subtle" ] (Some ":pointerover") [ Button.BackgroundProperty, dyn "JanusSurfacePressedBrush" ]
        presenterState styles [ "btn-subtle" ] ":pointerover" "JanusSurfacePressedBrush" (dyn "JanusTextPrimaryBrush")
        presenterState styles [ "btn-subtle" ] ":pressed" "JanusSurfacePressedBrush" (dyn "JanusTextPrimaryBrush")

        buttonStyle styles [ "composer-capsule" ] None [
            Button.HeightProperty, 28.
            Button.CornerRadiusProperty, CornerRadius Theme.RadiusSm
            Button.FontSizeProperty, Theme.typeScaleCaption.Size
            Button.PaddingProperty, Thickness(9., 0.) ]

        buttonStyle styles [ "approval-elevated" ] None [
            Button.ForegroundProperty, dyn "JanusDangerBrush" ]
        for state in [ ":pointerover"; ":pressed" ] do
            presenterState styles [ "approval-elevated" ] state (if state = ":pressed" then "JanusSurfacePressedBrush" else "JanusSurfaceHoverBrush") (dyn "JanusDangerBrush")

        buttonStyle styles [ "btn-icon" ] None [
            Button.BackgroundProperty, Brushes.Transparent
            Button.ForegroundProperty, dyn "JanusTextSecondaryBrush"
            Button.BorderBrushProperty, Brushes.Transparent
            Button.BorderThicknessProperty, Thickness 0.
            Button.CornerRadiusProperty, CornerRadius Theme.RadiusSm
            Button.HeightProperty, 30.
            Button.MinWidthProperty, 30.
            Button.PaddingProperty, Thickness(6., 0.) ]
        for state in [ ":pointerover"; ":pressed" ] do
            presenterState styles [ "btn-icon" ] state (if state = ":pressed" then "JanusSurfacePressedBrush" else "JanusSurfaceHoverBrush") (dyn "JanusTextPrimaryBrush")

        for className, active in [ "icon-toggle", false; "icon-toggle-active", true ] do
            buttonStyle styles [ className ] None [
                Button.BackgroundProperty, (if active then dyn "JanusSurfaceSelectedBrush" else Brushes.Transparent)
                Button.ForegroundProperty, (if active then dyn "JanusTextPrimaryBrush" else dyn "JanusTextSecondaryBrush")
                Button.BorderBrushProperty, Brushes.Transparent
                Button.BorderThicknessProperty, Thickness 0.
                Button.CornerRadiusProperty, CornerRadius Theme.RadiusSm
                Button.HeightProperty, 30.
                Button.MinWidthProperty, 30.
                Button.PaddingProperty, Thickness(6., 0.) ]
            for state in [ ":pointerover"; ":pressed" ] do
                presenterState styles [ className ] state (if active then "JanusSurfaceSelectedBrush" elif state = ":pressed" then "JanusSurfacePressedBrush" else "JanusSurfaceHoverBrush") (dyn "JanusTextPrimaryBrush")

        buttonStyle styles [ "btn-danger" ] None [
            Button.BackgroundProperty, Brushes.Transparent
            Button.ForegroundProperty, dyn "JanusDangerBrush" ]
        for state in [ ":pointerover"; ":pressed" ] do
            buttonStyle styles [ "btn-danger" ] (Some state) [
                Button.BackgroundProperty, dyn "JanusDangerSoftBrush"
                Button.ForegroundProperty, dyn "JanusDangerBrush" ]
            presenterState styles [ "btn-danger" ] state "JanusDangerSoftBrush" (dyn "JanusDangerBrush")

        for className, selected in [ "nav-row", false; "nav-row-active", true ] do
            buttonStyle styles [ className ] None [
                Button.BackgroundProperty, (if selected then dyn "JanusSurfaceSelectedBrush" else Brushes.Transparent)
                Button.ForegroundProperty, dyn "JanusTextPrimaryBrush"
                Button.BorderBrushProperty, Brushes.Transparent
                Button.BorderThicknessProperty, Thickness 0.
                Button.CornerRadiusProperty, CornerRadius Theme.RadiusMd ]
            buttonStyle styles [ className ] (Some ":pointerover") [
                Button.BackgroundProperty, (if selected then dyn "JanusSurfaceSelectedBrush" else dyn "JanusSurfaceHoverBrush") ]
            presenterState styles [ className ] ":pointerover" (if selected then "JanusSurfaceSelectedBrush" else "JanusSurfaceHoverBrush") (dyn "JanusTextPrimaryBrush")
            presenterState styles [ className ] ":pressed" "JanusSurfacePressedBrush" (dyn "JanusTextPrimaryBrush")

        for name, opacity in [ "reply-action", 0.; "reply-last", 0.62 ] do
            let resting = Style(fun x -> x.OfType<Button>().Class(name))
            resting.Setters.Add(Setter(Button.OpacityProperty, opacity))
            add styles resting
            for state in [ ":pointerover"; ":focus-within" ] do
                let reveal = Style(fun x -> x.Class("turn-section").Class(state).Descendant().OfType<Button>().Class(name))
                reveal.Setters.Add(Setter(Button.OpacityProperty, 1.))
                add styles reveal

        let userAction = Style(fun x -> x.OfType<Button>().Class("btn-icon").Class("user-message-action"))
        userAction.Setters.Add(Setter(Button.HeightProperty, 26.))
        userAction.Setters.Add(Setter(Button.MinWidthProperty, 26.))
        userAction.Setters.Add(Setter(Button.PaddingProperty, Thickness 5.))
        userAction.Setters.Add(Setter(Button.OpacityProperty, 0.52))
        add styles userAction
        for state in [ ":pointerover"; ":focus-within" ] do
            let reveal = Style(fun x -> x.Class("user-message").Class(state).Descendant().OfType<Button>().Class("user-message-action"))
            reveal.Setters.Add(Setter(Button.OpacityProperty, 1.))
            add styles reveal

        let selectableText = Style(fun x -> x.OfType<SelectableTextBlock>())
        selectableText.Setters.Add(Setter(TextBlock.BackgroundProperty, Brushes.Transparent))
        selectableText.Setters.Add(Setter(SelectableTextBlock.SelectionBrushProperty, dyn "JanusSelectionBgBrush"))
        selectableText.Setters.Add(Setter(SelectableTextBlock.SelectionForegroundBrushProperty, dyn "JanusTextPrimaryBrush"))
        add styles selectableText
        let selectableEnabled = Style(fun x -> x.OfType<SelectableTextBlock>().PropertyEquals(InputElement.IsEnabledProperty, true))
        let shortcutMod = if OperatingSystem.IsMacOS() then KeyModifiers.Meta else KeyModifiers.Control
        let copyItem = MenuItem(Header = "复制", InputGesture = KeyGesture(Key.C, shortcutMod))
        let selectAllItem = MenuItem(Header = "全选", InputGesture = KeyGesture(Key.A, shortcutMod))
        let selectableFlyout = MenuFlyout(Placement = PlacementMode.Bottom)
        selectableFlyout.Items.Add(copyItem) |> ignore
        selectableFlyout.Items.Add(selectAllItem) |> ignore
        let mutable activeSelectable : WeakReference<SelectableTextBlock> option = None
        let tryActive () =
            activeSelectable
            |> Option.bind (fun wr ->
                match wr.TryGetTarget() with
                | true, tb -> Some tb
                | _ -> None)
        selectableFlyout.Opening.Add(fun _ ->
            let target =
                match selectableFlyout.Target with
                | :? SelectableTextBlock as tb -> Some tb
                | _ -> None
            activeSelectable <- target |> Option.map WeakReference<SelectableTextBlock>
            copyItem.IsEnabled <- target |> Option.exists (fun tb -> tb.CanCopy))
        copyItem.Click.Add(fun _ ->
            tryActive () |> Option.iter (fun tb -> tb.Copy()))
        selectAllItem.Click.Add(fun _ ->
            tryActive () |> Option.iter (fun tb ->
                tb.Focus() |> ignore
                tb.SelectAll()))
        selectableEnabled.Setters.Add(Setter(InputElement.CursorProperty, new Cursor(StandardCursorType.Ibeam)))
        selectableEnabled.Setters.Add(Setter(Control.ContextFlyoutProperty, selectableFlyout))
        add styles selectableEnabled

        let accessory = Style(fun x -> x.OfType<Button>().Class("hover-accessory"))
        accessory.Setters.Add(Setter(Button.OpacityProperty, 0.))
        accessory.Setters.Add(Setter(InputElement.IsHitTestVisibleProperty, false))
        add styles accessory
        for state in [ ":pointerover"; ":focus-within" ] do
            for container, overlayBg in
                [ "nav-row", "JanusSurfaceHoverBrush"
                  "nav-row-active", "JanusSurfaceSelectedBrush"
                  "workspace-row", "JanusSurfaceHoverBrush" ] do
                let reveal = Style(fun x -> x.Class(container).Class(state).Descendant().OfType<Button>().Class("hover-accessory"))
                reveal.Setters.Add(Setter(Button.OpacityProperty, 1.))
                reveal.Setters.Add(Setter(InputElement.IsHitTestVisibleProperty, true))
                reveal.Setters.Add(Setter(Button.BackgroundProperty, dyn overlayBg))
                add styles reveal
                let hide = Style(fun x -> x.Class(container).Class(state).Descendant().Class("hide-on-hover"))
                hide.Setters.Add(Setter(Visual.OpacityProperty, 0.))
                add styles hide
        presenterState styles [ "hover-accessory" ] ":pointerover" "JanusSurfacePressedBrush" (dyn "JanusTextPrimaryBrush")

        for className, active in [ "tab-underline", false; "tab-underline-active", true ] do
            buttonStyle styles [ className ] None [
                Button.BackgroundProperty, Brushes.Transparent
                Button.ForegroundProperty, (if active then dyn "JanusTextPrimaryBrush" else dyn "JanusTextMutedBrush")
                Button.BorderBrushProperty, (if active then dyn "JanusAccentBrush" else Brushes.Transparent)
                Button.BorderThicknessProperty, Thickness(0., 0., 0., 2.)
                Button.CornerRadiusProperty, CornerRadius 0. ]
            let hoverPresenter = presenterStyle [ className ] ":pointerover"
            hoverPresenter.Setters.Add(Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent))
            hoverPresenter.Setters.Add(Setter(ContentPresenter.ForegroundProperty, dyn "JanusTextPrimaryBrush"))
            add styles hoverPresenter

        for className, on in [ "switch-on", true; "switch-off", false ] do
            let tone = if on then "JanusTextOnAccentBrush" else "JanusTextPrimaryBrush"
            let track: (AvaloniaProperty * obj) list =
                [ Button.BackgroundProperty, dyn (if on then "JanusAccentBrush" else "JanusSurfaceHoverBrush")
                  Button.BorderBrushProperty, dyn (if on then "JanusAccentBrush" else "JanusBorderStrongBrush")
                  Button.ForegroundProperty, dyn tone ]
            buttonStyle styles [ className ] None (track @ [
                Button.BorderThicknessProperty, Thickness 1.
                Button.CornerRadiusProperty, CornerRadius Theme.RadiusFull ])
            for state in [ ":pointerover"; ":pressed" ] do
                let background = if on then "JanusAccentHoverBrush" elif state = ":pressed" then "JanusSurfacePressedBrush" else "JanusSurfaceSelectedBrush"
                presenterState styles [ className ] state background (dyn tone)
            disabledButton styles className ((Button.OpacityProperty, 0.45) :: track)

            let thumb = Style(fun x -> x.OfType<Button>().Class(className).Descendant().OfType<Border>().Class("switch-thumb"))
            thumb.Setters.Add(Setter(Border.BackgroundProperty, dyn tone))
            add styles thumb

        let composerFrame = Style(fun x -> x.OfType<Border>().Class("composer-frame"))
        composerFrame.Setters.Add(Setter(Border.BackgroundProperty, dyn "JanusSurfaceRaisedBrush"))
        composerFrame.Setters.Add(Setter(Border.BorderBrushProperty, dyn "JanusBorderSubtleBrush"))
        composerFrame.Setters.Add(Setter(Border.BoxShadowProperty, dyn "JanusShadowComposer"))
        add styles composerFrame
        let composerFrameHover = Style(fun x -> x.OfType<Border>().Class("composer-frame").Class(":pointerover"))
        composerFrameHover.Setters.Add(Setter(Border.BorderBrushProperty, dyn "JanusBorderStrongBrush"))
        add styles composerFrameHover
        let composerFrameFocused = Style(fun x -> x.OfType<Border>().Class("composer-frame").Class(":focus-within"))
        composerFrameFocused.Setters.Add(Setter(Border.BorderBrushProperty, dyn "JanusAccentBrush"))
        composerFrameFocused.Setters.Add(Setter(Border.BoxShadowProperty, dyn "JanusFocusRing"))
        add styles composerFrameFocused

        let starterCard = Style(fun x -> x.OfType<Border>().Class("starter-card"))
        starterCard.Setters.Add(Setter(Border.BackgroundProperty, dyn "JanusSurfaceRaisedBrush"))
        starterCard.Setters.Add(Setter(Border.BorderBrushProperty, dyn "JanusBorderHairlineBrush"))
        starterCard.Setters.Add(Setter(Border.BorderThicknessProperty, Thickness 1.))
        starterCard.Setters.Add(Setter(Border.CornerRadiusProperty, CornerRadius Theme.RadiusLg))
        add styles starterCard
        let starterCardHover = Style(fun x -> x.OfType<Border>().Class("starter-card").Class(":pointerover"))
        starterCardHover.Setters.Add(Setter(Border.BorderBrushProperty, dyn "JanusBorderStrongBrush"))
        add styles starterCardHover

        let fieldInput = Style(fun x -> x.OfType<TextBox>().Class("field-input"))
        fieldInput.Setters.Add(Setter(TextBox.BackgroundProperty, dyn "JanusSurfaceRaisedBrush"))
        fieldInput.Setters.Add(Setter(TextBox.ForegroundProperty, dyn "JanusTextPrimaryBrush"))
        fieldInput.Setters.Add(Setter(TextBox.BorderBrushProperty, dyn "JanusBorderSubtleBrush"))
        fieldInput.Setters.Add(Setter(TextBox.PlaceholderForegroundProperty, dyn "JanusTextMutedBrush"))
        add styles fieldInput
        let fieldFocus = Style(fun x -> x.OfType<TextBox>().Class("field-input").Class(":focus"))
        fieldFocus.Setters.Add(Setter(TextBox.BorderBrushProperty, dyn "JanusAccentBrush"))
        add styles fieldFocus
        let fieldFocusBorder = Style(fun x -> x.OfType<TextBox>().Class("field-input").Class(":focus").Template().OfType<Border>().Name("PART_BorderElement"))
        fieldFocusBorder.Setters.Add(Setter(Border.BorderBrushProperty, dyn "JanusAccentBrush"))
        add styles fieldFocusBorder

        let composerInput = Style(fun x -> x.OfType<TextBox>().Class("composer-input"))
        composerInput.Setters.Add(Setter(TextBox.BackgroundProperty, Brushes.Transparent))
        composerInput.Setters.Add(Setter(TextBox.ForegroundProperty, dyn "JanusTextPrimaryBrush"))
        composerInput.Setters.Add(Setter(TextBox.PlaceholderForegroundProperty, dyn "JanusTextMutedBrush"))
        composerInput.Setters.Add(Setter(TextBox.BorderThicknessProperty, Thickness 0.))
        add styles composerInput
        let placeholder = Style(fun x -> x.OfType<TextBox>().Class("composer-input").Template().OfType<TextBlock>().Name("PART_Placeholder"))
        placeholder.Setters.Add(Setter(Visual.OpacityProperty, 1.))
        add styles placeholder
        for state in [ ":disabled"; ":pointerover"; ":focus" ] do
            let templateBorder = Style(fun x -> x.OfType<TextBox>().Class("composer-input").Class(state).Template().OfType<Border>().Name("PART_BorderElement"))
            templateBorder.Setters.Add(Setter(Border.BackgroundProperty, Brushes.Transparent))
            templateBorder.Setters.Add(Setter(Border.BorderBrushProperty, Brushes.Transparent))
            add styles templateBorder

        let splitterV = Style(fun x -> x.OfType<Border>().Class("splitter-v"))
        splitterV.Setters.Add(Setter(InputElement.CursorProperty, new Cursor(StandardCursorType.SizeWestEast)))
        splitterV.Setters.Add(Setter(Border.BackgroundProperty, Brushes.Transparent))
        splitterV.Setters.Add(Setter(Border.BorderBrushProperty, dyn "JanusBorderHairlineBrush"))
        splitterV.Setters.Add(Setter(Border.BorderThicknessProperty, Thickness(1., 0., 0., 0.)))
        add styles splitterV
        let splitterVHover = Style(fun x -> x.OfType<Border>().Class("splitter-v").Class(":pointerover"))
        splitterVHover.Setters.Add(Setter(Border.BorderBrushProperty, dyn "JanusAccentBrush"))
        splitterVHover.Setters.Add(Setter(Border.BorderThicknessProperty, Thickness(2., 0., 0., 0.)))
        add styles splitterVHover

        let splitterH = Style(fun x -> x.OfType<Primitives.Thumb>().Class("splitter-h"))
        splitterH.Setters.Add(Setter(InputElement.CursorProperty, new Cursor(StandardCursorType.SizeNorthSouth)))
        splitterH.Setters.Add(Setter(Primitives.Thumb.BackgroundProperty, dyn "JanusBorderHairlineBrush"))
        add styles splitterH
        let splitterHHover = Style(fun x -> x.OfType<Primitives.Thumb>().Class("splitter-h").Class(":pointerover"))
        splitterHHover.Setters.Add(Setter(Primitives.Thumb.BackgroundProperty, dyn "JanusAccentBrush"))
        add styles splitterHHover

        let surface (style: Style) backgroundProperty foregroundProperty =
            style.Setters.Add(Setter(backgroundProperty, dyn "JanusSurfaceOverlayBrush"))
            style.Setters.Add(Setter(foregroundProperty, dyn "JanusTextPrimaryBrush"))
            add styles style
        let floatingMenu (style: Style) bgProp fgProp borderProp thickProp radiusProp padProp =
            style.Setters.Add(Setter(bgProp, dyn "JanusSurfaceOverlayBrush"))
            style.Setters.Add(Setter(fgProp, dyn "JanusTextPrimaryBrush"))
            style.Setters.Add(Setter(borderProp, dyn "JanusBorderSubtleBrush"))
            style.Setters.Add(Setter(thickProp, Thickness 1.))
            style.Setters.Add(Setter(radiusProp, CornerRadius Theme.RadiusMd))
            style.Setters.Add(Setter(padProp, Thickness 4.))
            add styles style
        floatingMenu (Style(fun x -> x.OfType<ContextMenu>())) ContextMenu.BackgroundProperty ContextMenu.ForegroundProperty ContextMenu.BorderBrushProperty ContextMenu.BorderThicknessProperty ContextMenu.CornerRadiusProperty ContextMenu.PaddingProperty
        floatingMenu (Style(fun x -> x.OfType<MenuFlyoutPresenter>())) MenuFlyoutPresenter.BackgroundProperty MenuFlyoutPresenter.ForegroundProperty MenuFlyoutPresenter.BorderBrushProperty MenuFlyoutPresenter.BorderThicknessProperty MenuFlyoutPresenter.CornerRadiusProperty MenuFlyoutPresenter.PaddingProperty
        surface (Style(fun x -> x.OfType<ToolTip>())) ToolTip.BackgroundProperty ToolTip.ForegroundProperty
        surface (Style(fun x -> x.OfType<ComboBox>())) ComboBox.BackgroundProperty ComboBox.ForegroundProperty
        surface (Style(fun x -> x.OfType<ListBox>())) ListBox.BackgroundProperty ListBox.ForegroundProperty

        let fileListItem = Style(fun x -> x.OfType<ListBox>().Class("file-list").Descendant().OfType<ListBoxItem>())
        fileListItem.Setters.Add(Setter(ListBoxItem.PaddingProperty, Thickness 0.))
        fileListItem.Setters.Add(Setter(ListBoxItem.MarginProperty, Thickness 0.))
        fileListItem.Setters.Add(Setter(ListBoxItem.BackgroundProperty, Brushes.Transparent))
        add styles fileListItem
        for state in [ ":pointerover"; ":selected"; ":pressed" ] do
            let itemState = Style(fun x -> x.OfType<ListBox>().Class("file-list").Descendant().OfType<ListBoxItem>().Class(state).Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"))
            itemState.Setters.Add(Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent))
            add styles itemState

        let menuRow = Style(fun x -> x.OfType<MenuItem>())
        menuRow.Setters.Add(Setter(MenuItem.PaddingProperty, Thickness(9., 5.)))
        add styles menuRow
        for state, dimension in [ ":vertical", Primitives.ScrollBar.WidthProperty; ":horizontal", Primitives.ScrollBar.HeightProperty ] do
            let bar = Style(fun x -> x.OfType<Primitives.ScrollBar>().Class(state))
            bar.Setters.Add(Setter(dimension, 7.))
            add styles bar
        let scrollThumb = Style(fun x -> x.OfType<Primitives.ScrollBar>().Template().OfType<Primitives.Thumb>())
        scrollThumb.Setters.Add(Setter(Primitives.Thumb.BackgroundProperty, dyn "JanusBorderStrongBrush"))
        scrollThumb.Setters.Add(Setter(Primitives.Thumb.CornerRadiusProperty, CornerRadius 4.))
        add styles scrollThumb
        let overlayShadow = Style(fun x -> x.OfType<Border>().Class("shadow-overlay"))
        overlayShadow.Setters.Add(Setter(Border.BoxShadowProperty, dyn "JanusShadowOverlay"))
        add styles overlayShadow

        let keyboardFocus = Style(fun x -> x.OfType<Button>().Class(":focus-visible").Template().OfType<ContentPresenter>())
        keyboardFocus.Setters.Add(Setter(ContentPresenter.BorderBrushProperty, dyn "JanusAccentBrush"))
        keyboardFocus.Setters.Add(Setter(ContentPresenter.BorderThicknessProperty, Thickness 1.))
        add styles keyboardFocus

        let disabledAction className background =
            disabledButton styles className [
                Button.BackgroundProperty, background
                Button.ForegroundProperty, dyn "JanusTextDisabledBrush" ]
        for className in [
            "btn-ghost"; "btn-icon"; "icon-toggle"; "icon-toggle-active"
            "tab-underline"; "tab-underline-active"; "nav-row" ] do
            disabledAction className Brushes.Transparent
        for className in [ "btn-primary"; "btn-cta-circle"; "btn-subtle"; "btn-danger"; "nav-row-active" ] do
            disabledAction className (dyn "JanusSurfaceHoverBrush")
