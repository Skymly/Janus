namespace Janus.App.Design

open Avalonia
open Avalonia.Automation
open Avalonia.Controls
open Avalonia.FuncUI.Builder
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Input
open Avalonia.Interactivity
open Avalonia.Markup.Xaml.MarkupExtensions

module Controls =
    let inline automationName<'T when 'T :> Control> (name: string) =
        AttrBuilder<'T>.CreateProperty(AutomationProperties.NameProperty, name, ValueNone)

    let inline iview (value: IView) = value

    let windowDragRegion : IAttr<Border> =
        Border.onPointerPressed (fun args ->
            // FuncUI subscribes to both phases. Moving during tunneling steals the button's release.
            if args.Route = RoutingStrategies.Bubble && not args.Handled && args.GetCurrentPoint(null).Properties.IsLeftButtonPressed then
                match args.Source with
                | :? Control as control ->
                    match TopLevel.GetTopLevel control with
                    | :? Window as window ->
                        args.Handled <- true
                        window.BeginMoveDrag(args)
                    | _ -> ()
                | _ -> ())

    let bindResource (control: Control) (property: AvaloniaProperty<'T>) (key: string) =
        control.ClearValue(property)
        control.Bind(property, DynamicResourceExtension(key)) |> ignore
        control

    let brushKey semanticName = "Janus" + semanticName + "Brush"

    let bindBrush (control: Control) (property: AvaloniaProperty<'T>) semanticName =
        bindResource control property (brushKey semanticName)

    let bindTextTone (control: TextBlock) semanticName =
        bindResource control TextBlock.ForegroundProperty (brushKey semanticName) |> ignore
        control

    let namedButton (classes: string list) (name: string) (attrs: IAttr<Button> list) =
        Button.create ([ Button.classes classes; automationName<Button> name ] @ attrs)

    let primaryButton name attrs = namedButton [ "btn-primary" ] name attrs
    let subtleButton name attrs = namedButton [ "btn-subtle" ] name attrs
    let iconButton name attrs = namedButton [ "btn-icon" ] name attrs
    let dangerButton name attrs = namedButton [ "btn-danger" ] name attrs
    let navRowButton active name attrs = namedButton [ if active then "nav-row-active" else "nav-row" ] name attrs
