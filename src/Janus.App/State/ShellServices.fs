module Janus.App.ShellServices

open System
open System.Collections.Generic
open System.Runtime.CompilerServices
open Avalonia
open Avalonia.Controls
open Avalonia.Controls.ApplicationLifetimes
open Avalonia.Input
open Avalonia.Input.Platform
open Avalonia.FuncUI.DSL
open Avalonia.Platform.Storage
open Avalonia.Threading
open Avalonia.VisualTree

type FocusTarget =
    | Composer
    | RailSearch

let private inputs = ConditionalWeakTable<TopLevel, Dictionary<FocusTarget, WeakReference<TextBox>>>()

let registerFocusTarget target (box: TextBox) =
    match TopLevel.GetTopLevel box with
    | null -> ()
    | owner ->
        let registrations =
            match inputs.TryGetValue owner with
            | true, existing -> existing
            | _ ->
                let created = Dictionary<FocusTarget, WeakReference<TextBox>>()
                inputs.Add(owner, created)
                created
        registrations[target] <- WeakReference<TextBox>(box)

let registerFocusTargetOnAttach target (box: TextBox) =
    box.AttachedToVisualTree.Add(fun _ -> registerFocusTarget target box)

let activeMainWindow () : Window option =
    match Application.Current with
    | null -> None
    | app ->
        match app.ApplicationLifetime with
        | :? IClassicDesktopStyleApplicationLifetime as desktop ->
            let active =
                desktop.Windows
                |> Seq.tryFind (fun window -> window.IsActive)
            match active with
            | Some window -> Some window
            | None ->
                match desktop.MainWindow with
                | null -> None
                | window -> Some window
        | _ -> None

let private withTarget target action =
    Dispatcher.UIThread.Post((fun () ->
        activeMainWindow ()
        |> Option.iter (fun window ->
            match TopLevel.GetTopLevel window with
            | null -> ()
            | owner ->
                match inputs.TryGetValue owner with
                | true, registrations ->
                    match registrations.TryGetValue target with
                    | true, reference ->
                        match reference.TryGetTarget() with
                        | true, box when box.IsEffectivelyVisible && obj.ReferenceEquals(TopLevel.GetTopLevel box, owner) ->
                            action box
                        | _ -> ()
                    | _ -> ()
                | _ -> ())), DispatcherPriority.Input)

let focus target =
    withTarget target (fun box -> box.Focus() |> ignore)

let focusComposerAt index =
    withTarget Composer (fun box ->
        box.Focus() |> ignore
        box.CaretIndex <- min index (string box.Text).Length
        box.SelectionStart <- box.CaretIndex
        box.SelectionEnd <- box.CaretIndex)

let focusComposerEnd () = focusComposerAt Int32.MaxValue

let focusOnLoad selectText =
    TextBox.onLoaded (fun args ->
        match args.Source with
        | :? TextBox as box ->
            Dispatcher.UIThread.Post((fun () ->
                if box.IsEffectivelyVisible then
                    box.Focus() |> ignore
                    if selectText then box.SelectAll()), DispatcherPriority.Input)
        | _ -> ())

let copyToClipboard (text: string) =
    task {
        match activeMainWindow () |> Option.bind (fun win -> Option.ofObj win.Clipboard) with
        | Some clipboard -> do! ClipboardExtensions.SetTextAsync(clipboard, text)
        | _ -> invalidOp Strings.clipboardUnavailable
    }

let pickFolder title (onPicked: string -> unit) =
    match activeMainWindow () with
    | None -> ()
    | Some win ->
        try
            match TopLevel.GetTopLevel(win) with
            | null -> ()
            | top ->
                let sp = top.StorageProvider
                if sp.CanPickFolder then
                    let opts = FolderPickerOpenOptions(Title = title, AllowMultiple = false)
                    task {
                        try
                            let! folders = sp.OpenFolderPickerAsync(opts)
                            if folders.Count > 0 then
                                match StorageProviderExtensions.TryGetLocalPath(folders[0]) with
                                | null -> ()
                                | path when not (String.IsNullOrWhiteSpace path) ->
                                    Dispatcher.UIThread.Post(fun () -> onPicked path)
                                | _ -> ()
                        with _ -> ()
                    }
                    |> ignore
        with _ -> ()

let pickWorkspaceFolder onPicked = pickFolder Strings.workspaceFolderPickerTitle onPicked

let saveSession (client: Janus.Host.IAhpClient) (session: Janus.Ahp.Session) (options: ExportOptions.Options) =
    task {
        let window = activeMainWindow () |> Option.defaultWith (fun () -> invalidOp Strings.saveUnavailable)
        let storage = window.StorageProvider
        if not storage.CanSave then invalidOp Strings.saveUnavailable
        let name, extension = SessionExport.description options.Format
        let fileType = FilePickerFileType(name, Patterns = [| "*." + extension |])
        let picker =
            FilePickerSaveOptions(
                Title = Strings.exportAs name,
                SuggestedFileName = ExportOptions.fileName options DateTimeOffset.Now session.Title,
                DefaultExtension = extension,
                FileTypeChoices = [| fileType |],
                ShowOverwritePrompt = true)
        let! result = storage.SaveFilePickerAsync picker
        match result with
        | null -> return false
        | file ->
            use file = file
            // Fetch every page before opening (and potentially truncating) the destination.
            let! content =
                Threading.Tasks.Task.Run(fun () ->
                    let full = { session with Turns = client.ReadTurns session.Id }
                    SessionExport.renderAt DateTimeOffset.Now options full |> Text.Encoding.UTF8.GetBytes)
            use! stream = file.OpenWriteAsync()
            if stream.CanSeek then stream.SetLength 0L
            do! stream.WriteAsync(content, 0, content.Length)
            return true
    }

let openDirectory (path: string) =
    task {
        match activeMainWindow () with
        | Some win when not (String.IsNullOrWhiteSpace path) ->
            let folder = IO.DirectoryInfo path
            if folder.Exists then
                return! LauncherExtensions.LaunchDirectoryInfoAsync(win.Launcher, folder)
            else return false
        | _ -> return false
    }
