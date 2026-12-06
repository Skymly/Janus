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
let createForm (client: IAhpClient) (threadId: string) (definition: McpDefinitionInfo) (variable: string)
    (onSaved: unit -> unit) (onClose: unit -> unit) =
    let input = TextBox(Name = "McpCredentialInput", PasswordChar = '*', IsUndoEnabled = false, PlaceholderText = "输入新凭据")
    AutomationProperties.SetName(input, "MCP 凭据")
    let error = TextBlock(Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap)
    let save = Button(Content = "保存凭据", IsDefault = true)
    let cancel = Button(Content = "取消", IsCancel = true)
    AutomationProperties.SetName(save, "保存 MCP 凭据")
    let buttons = StackPanel(Orientation = Orientation.Horizontal, Spacing = 8., HorizontalAlignment = HorizontalAlignment.Right)
    buttons.Children.Add cancel
    buttons.Children.Add save
    let content = StackPanel(Margin = Thickness 24., Spacing = 14.)
    content.Children.Add(TextBlock(Text = definition.Name + " · " + variable, FontSize = 17., FontWeight = FontWeight.SemiBold))
    content.Children.Add(TextBlock(Text = definition.Location, TextWrapping = TextWrapping.Wrap))
    content.Children.Add(TextBlock(Text = "凭据将保存在本机，并作为 " + variable + " 传给此 MCP Server。保存后从下一轮生效。",
                                  TextWrapping = TextWrapping.Wrap))
    content.Children.Add input
    content.Children.Add error
    content.Children.Add buttons
    save.Click.Add(fun _ ->
        let secret = input.Text |> Option.ofObj |> Option.defaultValue ""
        input.Text <- ""
        let mutable failure = null
        try
            if client.SaveMcpCredential(threadId, definition.DefinitionId, definition.ConfigHash, variable, secret, &failure) then
                onSaved ()
                onClose ()
            else error.Text <- if isNull failure then "无法保存 MCP 凭据。" else string failure
        with _ -> error.Text <- "无法连接 Host，凭据未保存。")
    cancel.Click.Add(fun _ -> input.Text <- ""; onClose ())
    content, (fun () -> input.Text <- "")

let create client threadId definition variable onSaved =
    let dialog = Window(Title = "保存 MCP 凭据", Width = 500., CanResize = false,
                        SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner)
    let content, clear = createForm client threadId definition variable onSaved (fun () -> dialog.Close())
    dialog.Content <- content
    dialog.Closing.Add(fun _ -> clear ())
    dialog
