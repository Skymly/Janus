module Janus.App.ExportDialog

open System
open System.IO
open Avalonia
open Avalonia.Automation
open Avalonia.Controls
open Avalonia.Layout
open Avalonia.Media
open Janus.App.Design.Controls
open Janus.App.ExportOptions

let create title (initial: Options) =
    let window =
        Window(Title = Strings.exportTitle, Width = 500., Height = 610., MinWidth = 390., MinHeight = 340.,
               WindowStartupLocation = WindowStartupLocation.CenterOwner)
    bindBrush window Window.BackgroundProperty "CanvasBg" |> ignore
    bindResource window Window.FontFamilyProperty "JanusUiFont" |> ignore
    let body = StackPanel(Spacing = Theme.Space3)
    let text label tone (scale: Theme.TypeScaleStep) =
        let t = TextBlock(Text = label, FontSize = scale.Size, FontWeight = scale.Weight, TextWrapping = TextWrapping.Wrap)
        bindTextTone t tone
    let heading label = text label "TextPrimary" Theme.typeScaleSection
    let addLabel label = body.Children.Add(heading label)
    let subtitle = text (Strings.displaySessionTitle title) "TextSecondary" Theme.typeScaleBody
    subtitle.MaxLines <- 2
    subtitle.TextTrimming <- TextTrimming.CharacterEllipsis
    body.Children.Add subtitle

    let picks = Grid(ColumnDefinitions = ColumnDefinitions("*,*"), ColumnSpacing = Theme.Space4)
    let choice column label (values: string array) index =
        let stack = StackPanel(Spacing = Theme.Space1)
        let box = ComboBox(ItemsSource = values, SelectedIndex = index, HorizontalAlignment = HorizontalAlignment.Stretch)
        AutomationProperties.SetName(box,label)
        stack.Children.Add(heading label)
        stack.Children.Add box
        Grid.SetColumn(stack,column)
        picks.Children.Add stack
        box
    let format = choice 0 Strings.exportFormat (formats |> List.map (description >> fst) |> List.toArray) (int initial.Format)
    let scope = choice 1 Strings.exportScope Strings.exportScopes (int initial.Scope)
    body.Children.Add picks
    addLabel Strings.exportContent
    let columns = Grid(ColumnDefinitions = ColumnDefinitions("*,*"), ColumnSpacing = Theme.Space3)
    let left, right = StackPanel(), StackPanel()
    Grid.SetColumn(right,1)
    columns.Children.Add left
    columns.Children.Add right
    body.Children.Add columns
    let check (panel: StackPanel) label =
        let box = CheckBox(Content = label, FontSize = Theme.typeScaleControl.Size)
        AutomationProperties.SetName(box,label)
        panel.Children.Add box
        box
    let info = check left Strings.exportInfo
    let plan = check left Strings.exportPlan
    let summary = check left Strings.exportSummary
    let verification = check left Strings.exportVerification
    let usage = check left Strings.exportUsage
    let reasoning = check right Strings.exportReasoning
    let tools = check right Strings.exportTools
    let patches = check right Strings.exportPatches
    let telemetry = check right Strings.exportTelemetry
    let share = check body Strings.exportShare
    let hint = text Strings.exportNotice "TextSecondary" Theme.typeScaleCaption
    body.Children.Add hint
    let value (box: CheckBox) = box.IsChecked.GetValueOrDefault()
    let selected () =
        { Format = formats[format.SelectedIndex]; Scope = enum<Scope> scope.SelectedIndex
          Information = value info; Plan = value plan; Summary = value summary
          Verification = value verification; Usage = value usage
          Reasoning = value reasoning; Tools = value tools; Patches = value patches
          Telemetry = value telemetry; Share = value share }
    let updatePrivacy () =
        right.IsEnabled <- not (value share)
        hint.Text <- if value share then Strings.exportPrivacy else Strings.exportNotice
    let apply (o: Options) =
        for box,flag in
            [ info,o.Information; plan,o.Plan; summary,o.Summary; verification,o.Verification; usage,o.Usage
              reasoning,o.Reasoning; tools,o.Tools; patches,o.Patches; telemetry,o.Telemetry; share,o.Share ] do
            box.IsChecked <- Nullable flag
        updatePrivacy ()
    apply initial
    share.IsCheckedChanged.Add(fun _ -> updatePrivacy ())
    scope.SelectionChanged.Add(fun _ ->
        if scope.SelectedIndex >= 0 then
            apply { preset formats[format.SelectedIndex] (enum<Scope> scope.SelectedIndex) with Share = value share })
    let footer =
        StackPanel(Orientation = Orientation.Horizontal, Spacing = Theme.Space2,
                   Margin = Thickness(0.,Theme.Space4,0.,0.), HorizontalAlignment = HorizontalAlignment.Right)
    let action label style cancel onClick =
        let button = Button(Content = label, IsCancel = cancel, IsDefault = not cancel)
        AutomationProperties.SetName(button,label)
        button.Classes.Add style
        button.Click.Add(fun _ -> onClick ())
        footer.Children.Add button
    action Strings.exportCancel "btn-ghost" true (fun () -> window.Close())
    action Strings.menuExport "btn-primary" false (fun () -> window.Close(Some (selected ())))
    let layout = DockPanel(Margin = Thickness(Theme.Space5))
    DockPanel.SetDock(footer,Dock.Bottom)
    layout.Children.Add footer
    layout.Children.Add(ScrollViewer(Content = body))
    window.Content <- layout
    window

let choose (session: Janus.Ahp.Session) settingsPath =
    task {
        let owner = ShellServices.activeMainWindow () |> Option.defaultWith (fun () -> invalidOp Strings.saveUnavailable)
        let config = Option.defaultWith UserPreferences.defaultPath settingsPath
        let path = Path.Combine(Path.GetFullPath(config) |> Path.GetDirectoryName |> string, "ui-export.json")
        let dialog = create session.Title (load path)
        let! result = dialog.ShowDialog<Options option>(owner)
        result |> Option.iter (remember path)
        return result
    }
