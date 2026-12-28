module Janus.App.McpCredentialEditor

open System
open Avalonia
open Avalonia.Automation
open Avalonia.Controls
open Avalonia.Layout
open Avalonia.Media
open Janus.Host

// The secret stays in this dialog's password input and a point-to-point Host request.
// It never becomes Shell model state, settings data, or an AHP notification.
let createForm (client: IAhpClient) (sessionId: string) (definition: McpDefinitionInfo) (variable: string)
    (onSaved: unit -> unit) (onClose: unit -> unit) =
    let input = TextBox(Name = "McpCredentialInput", PasswordChar = '*', IsUndoEnabled = false, PlaceholderText = "输入新凭据")
    input.Classes.Add "field-input"
    AutomationProperties.SetName(input, "MCP 凭据")
    let error = TextBlock(TextWrapping = TextWrapping.Wrap)
    Design.Controls.bindTextTone error "Danger" |> ignore
    let save = Button(Content = "保存凭据", IsDefault = true)
    save.Classes.Add "btn-primary"
    let cancel = Button(Content = "取消", IsCancel = true)
    cancel.Classes.Add "btn-subtle"
    AutomationProperties.SetName(save, "保存 MCP 凭据")
    AutomationProperties.SetName(cancel, "取消 MCP 凭据")
    let buttons = StackPanel(Orientation = Orientation.Horizontal, Spacing = 8., HorizontalAlignment = HorizontalAlignment.Right)
    buttons.Children.Add cancel
    buttons.Children.Add save
    let content = StackPanel(Margin = Thickness 24., Spacing = 14.)
    let title = TextBlock(Text = definition.Name + " · " + variable, FontSize = 17., FontWeight = FontWeight.SemiBold)
    Design.Controls.bindTextTone title "TextPrimary" |> ignore
    let location = TextBlock(Text = definition.Location, TextWrapping = TextWrapping.Wrap)
    Design.Controls.bindTextTone location "TextSecondary" |> ignore
    let explanation = TextBlock(Text = "凭据将保存在本机，并作为 " + variable + " 传给此 MCP Server。保存后从下一轮生效。",
                                TextWrapping = TextWrapping.Wrap)
    Design.Controls.bindTextTone explanation "TextSecondary" |> ignore
    content.Children.Add title
    content.Children.Add location
    content.Children.Add explanation
    content.Children.Add input
    content.Children.Add error
    content.Children.Add buttons
    save.Click.Add(fun _ ->
        let secret = input.Text |> Option.ofObj |> Option.defaultValue ""
        input.Text <- ""
        let store () =
            let mutable failure = null
            try
                if client.SaveMcpCredential(sessionId, definition.DefinitionId, definition.ConfigHash, variable, secret, &failure) then None
                else Some (if isNull failure then "无法保存 MCP 凭据。" else string failure)
            with _ -> Some "无法连接 Gateway，保存结果未确认。"
        let finish result =
            save.IsEnabled <- true
            match result with
            | None ->
                onSaved ()
                onClose ()
            | Some reason -> error.Text <- reason
        if client.UsesTransport then
            save.IsEnabled <- false
            task {
                let! result = Threading.Tasks.Task.Run(fun () -> store ())
                finish result
            } |> ignore
        else finish (store ()))
    cancel.Click.Add(fun _ -> input.Text <- ""; onClose ())
    content, (fun () -> input.Text <- "")

let create client sessionId definition variable onSaved =
    let dialog = Window(Title = "保存 MCP 凭据", Width = 500., CanResize = false,
                        SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner)
    Design.Controls.bindBrush dialog Window.BackgroundProperty "CanvasBg" |> ignore
    Design.Controls.bindResource dialog Window.FontFamilyProperty "JanusUiFont" |> ignore
    let content, clear = createForm client sessionId definition variable onSaved (fun () -> dialog.Close())
    dialog.Content <- content
    dialog.Closing.Add(fun _ -> clear ())
    dialog
