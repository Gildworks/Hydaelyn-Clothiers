module AppWindows

open Avalonia
open Avalonia.Controls
open Avalonia.Controls.ApplicationLifetimes
open Avalonia.Controls.Primitives
open Avalonia.Layout
open Avalonia.Media
open Avalonia.Platform.Storage
open Avalonia.Styling
open Avalonia.Threading

open Serilog

open System
open System.Diagnostics
open SkiaSharp

type IDialogContent =
    abstract Title : string
    abstract CloseRequested : IEvent<unit>
    
let mainWindow () : Window option =
    match Application.Current with
    | null -> None
    | app ->
        match app.ApplicationLifetime with
        | :? IClassicDesktopStyleApplicationLifetime as desktop ->
            match desktop.MainWindow with
            | null -> None
            | window -> Some window
        | _ -> None
        

//Adding the fancy window chrome to the dialogs as well.
[<Literal>]
let private ChromeKey = "windowChrome"

let private useSystemChrome () =
    match UiPreferences.get ChromeKey with
    | Some value -> value.Equals("system", StringComparison.OrdinalIgnoreCase)
    | None -> false
    
let private applyChrome (window: Window) =
    if not (useSystemChrome ()) then
        match Application.Current with
        | null -> ()
        | app ->
            match app.TryFindResource "HcDialogChrome" with
            | true, (:? ControlTheme as theme) ->
                window.WindowDecorations <- WindowDecorations.Full
                window.WindowDecorationsTheme <- theme
                window.ExtendClientAreaToDecorationsHint <- true
                window.Bind(
                    TemplatedControl.PaddingProperty,
                    window.GetObservable(Window.WindowDecorationMarginProperty)
                ) |> ignore
            | _ ->
                Log.Error("Could not find the dialog chrome resource, janked out dialog window incoming.")
        
let onUi (action: unit -> unit) =
    if Dispatcher.UIThread.CheckAccess() then action ()
    else Dispatcher.UIThread.Post(fun () -> action ())
    
let onUiAsync (action: unit -> unit) =
    if Dispatcher.UIThread.CheckAccess() then async { action () }
    else Dispatcher.UIThread.InvokeAsync(action).GetTask() |> Async.AwaitTask
    
let showDialog (content: obj) (widthRatio: float) (heightRatio: float) : Async<unit> =
    async {
        let window =
            Window(
                Content = content,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false,
                MinWidth = 640.0,
                MinHeight = 480.0
            )
        applyChrome window
        match content with
        | :? IDialogContent as dialog ->
            window.Title <- dialog.Title
            dialog.CloseRequested.Add(fun () -> onUi (fun () -> window.Close()))
        | _ -> ()
        match mainWindow () with
        | Some owner ->
            window.Icon <- owner.Icon
            window.Width <- max window.MinWidth (owner.Bounds.Width * widthRatio)
            window.Height <- max window.MinHeight (owner.Bounds.Height * heightRatio)
            do! window.ShowDialog(owner) |> Async.AwaitTask
        | None -> window.Show()
    }
    
//Confirmation dialog, where the user can either confirm or cancel
let confirm (title: string) (message: string) (confirmText: string) (cancelText: string) : Async<bool> =
    async {
        match mainWindow () with
        | None -> return false
        | Some owner ->
            let result = ref false
            let window =
                Window(
                    Title = title,
                    SizeToContent = SizeToContent.WidthAndHeight,
                    CanResize = false,
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Icon = owner.Icon
                )
            
            applyChrome window
            let text = TextBlock(Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 440.0)
            let confirmButton = Button(Content = confirmText, IsDefault = true)
            confirmButton.Classes.Add "hc-cmd"
            confirmButton.Classes.Add "accent"
            let cancelButton = Button(Content = cancelText, IsCancel = true)
            cancelButton.Classes.Add "hc-cmd"
            confirmButton.Click.Add(fun _ ->
                result.Value <- true
                window.Close()
            )
            cancelButton.Click.Add(fun _ -> window.Close())
            
            let buttons = StackPanel(Orientation = Orientation.Horizontal, Spacing = 8.0, HorizontalAlignment = HorizontalAlignment.Right)
            buttons.Children.Add confirmButton
            buttons.Children.Add cancelButton
            let panel = StackPanel(Margin = Thickness 22.0, Spacing = 20.0)
            panel.Children.Add text
            panel.Children.Add buttons
            window.Content <- panel
            
            do! window.ShowDialog(owner) |> Async.AwaitTask
            return result.Value
    }
    

//Multiple Choice
//Useful for things like update where it's not as simple as yes/no or just okay
//eg, "Next Restart" needs to mean something different than "Cancel"

//Starting with a type to show which was selected.
type Choice =
    | OptionA
    | OptionB
    | OptionC //Usually Cancel, but I don't want to bake that in.
    
//And now the actual dialog
let choose (title: string) (message: string) (optCIsCancel: bool option)
            (optionAText: string) (optionBText: string) (optionCText: string) : Async<Choice> =
    async {
        match mainWindow () with
        | None -> return OptionC
        | Some owner ->
            let result = ref OptionC
            let window =
                Window(
                    Title = title,
                    SizeToContent = SizeToContent.WidthAndHeight,
                    CanResize = false,
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    MinWidth = 420.0,
                    Icon = owner.Icon
                )
            applyChrome window
            
            let text = TextBlock(Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 460.0)
            let button (label: string) (answer: Choice) (accent: bool) =
                let butt = Button(Content = label)
                butt.Classes.Add "hc-cmd"
                if accent then butt.Classes.Add "accent"
                butt.Click.Add(fun _ ->
                    result.Value <- answer
                    window.Close()
                )
                butt
            
            let optA = button optionAText OptionA true
            let optB = button optionBText OptionB false
            let optC = button optionCText OptionC false
            match optCIsCancel with
            | Some v -> optC.IsCancel <- v
            | None -> optC.IsCancel <- true
            
            let butts = StackPanel(Orientation = Orientation.Horizontal, Spacing = 8.0, HorizontalAlignment = HorizontalAlignment.Right)
            butts.Children.Add optA
            butts.Children.Add optB
            butts.Children.Add optC
            let panel = StackPanel(Margin = Thickness 22.0, Spacing = 20.0)
            panel.Children.Add text
            panel.Children.Add butts
            window.Content <- panel
            
            do! window.ShowDialog(owner) |> Async.AwaitTask
            return result.Value
    }
    
//Informational window with only one button to acknowledge
let inform (title: string) (message: string) : Async<unit> =
    async {
        match mainWindow () with
        | None -> ()
        | Some owner ->
            let window =
                Window(
                    Title = title,
                    SizeToContent = SizeToContent.WidthAndHeight,
                    CanResize = false,
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    MinWidth = 380.0,
                    Icon = owner.Icon
                )
            applyChrome window
            let text = TextBlock(Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 440.0)
            let ok = Button(Content = "Okay", IsDefault = true, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right)
            ok.Classes.Add "hc-cmd"
            ok.Classes.Add "accent"
            ok.Click.Add(fun _ -> window.Close())
            let panel = StackPanel(Margin = Thickness 20.0, Spacing = 18.0)
            panel.Children.Add text
            panel.Children.Add ok
            window.Content <- panel
            do! window.ShowDialog(owner) |> Async.AwaitTask
    }
    

//Dialog window with a progress bar
let withProgress (title: string) (message: string) (work: (int -> unit) -> Async<unit>) : Async<unit> =
    async {
        match mainWindow() with
        | None -> return! work ignore
        | Some owner ->
            let window = Window(
                Title = title,
                SizeToContent = SizeToContent.WidthAndHeight,
                CanResize = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Icon = owner.Icon
            )
            applyChrome window
            let text = TextBlock(Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 440.0)
            let bar = ProgressBar(Minimum = 0.0, Maximum = 100.0, Value = 0.0, Width = 380.0, ShowProgressText = true)
            let panel = StackPanel(Margin = Thickness 20.0, Spacing = 18.0)
            panel.Children.Add text
            panel.Children.Add bar
            window.Content <- panel
            
            let finished = ref false
            let outcome = ref (Ok ())
            window.Closing.Add(fun e -> if not finished.Value then e.Cancel <- true)
            
            window.Opened.Add(fun _ ->
                let report (percent: int) = onUi (fun () -> bar.Value <- float percent)
                let close () =
                    onUi (fun () ->
                        finished.Value <- true
                        window.Close()
                    )
                Async.StartWithContinuations(
                    work report,
                    (fun () -> close ()),
                    (fun ex ->
                        outcome.Value <- Error ex
                        close ()
                    ),
                    (fun _ -> close ())
                )
            )
            do! window.ShowDialog(owner) |> Async.AwaitTask
            match outcome.Value with
            | Ok () -> ()
            | Error ex -> raise ex
    }
    

let private startLocation (owner: Window) (folder: string option) =
    match folder with
    | Some path when IO.Directory.Exists path ->
        owner.StorageProvider.TryGetFolderFromPathAsync(path) |> Async.AwaitTask
    | _ -> async.Return null
    
let private fileType (typeName: string) (extension: string) =
    FilePickerFileType(typeName, Patterns = [| $"*.{extension}" |])
    

//A file picker provided with a default starting location and a filetype to look for.
let openFile (title: string) (typeName: string) (extension: string) (startIn: string option) : Async<string option> =
    async {
        match mainWindow () with
        | None -> return None
        | Some owner ->
            let! start = startLocation owner startIn
            let options = FilePickerOpenOptions(Title = title, AllowMultiple = false, FileTypeFilter = [| fileType typeName extension |])
            if not (isNull start) then options.SuggestedStartLocation <- start
            let! files = owner.StorageProvider.OpenFilePickerAsync(options) |> Async.AwaitTask
            return files |> Seq.tryHead |> Option.bind (fun file -> Option.ofObj (file.TryGetLocalPath()))
    }
    
let saveFile (title: string) (typeName: string) (extension: string) (suggestedName: string) (startIn: string option) : Async<string option> =
    async {
        match mainWindow () with
        | None -> return None
        | Some owner ->
            let! start = startLocation owner startIn
            let options =
                FilePickerSaveOptions(
                    Title = title,
                    SuggestedFileName = suggestedName,
                    DefaultExtension = extension,
                    ShowOverwritePrompt = true,
                    FileTypeChoices = [| fileType typeName extension |]
                )
            if not (isNull start) then options.SuggestedStartLocation <- start
            let! file = owner.StorageProvider.SaveFilePickerAsync(options) |> Async.AwaitTask
            return file |> Option.ofObj |> Option.bind (fun f -> Option.ofObj (f.TryGetLocalPath()))
    }
    
//Folder picker, starting wherever it's fed
let pickFolder (title: string) (startIn: string option) : Async<string option> =
    async {
        match mainWindow () with
        | None -> return None
        | Some owner ->
            let! start =
                match startIn with
                | Some path when IO.Directory.Exists path ->
                    owner.StorageProvider.TryGetFolderFromPathAsync(path) |> Async.AwaitTask
                | _ -> async.Return null
            let options = FolderPickerOpenOptions(Title = title, AllowMultiple = false)
            if not (isNull start) then options.SuggestedStartLocation <- start
            let! folders = owner.StorageProvider.OpenFolderPickerAsync(options) |> Async.AwaitTask
            return
                folders
                |> Seq.tryHead
                |> Option.bind (fun folder -> Option.ofObj (folder.TryGetLocalPath()))
    }
    
//Link opener, both for web addresses and for app addresses
let openUri (uri: Uri) : Async<bool> =
    async {
        match mainWindow () with
        | Some owner -> return! owner.Launcher.LaunchUriAsync(uri) |> Async.AwaitTask
        | None -> return false
    }
    
//Restart. Restarts the application.
let restart () =
    try
        match Environment.ProcessPath with
        | null -> Log.Warning("Cannot restart, the process path is unknown")
        | exe ->
            let args = Environment.GetCommandLineArgs()
            let isDotnetHost =
                IO.Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            let info = ProcessStartInfo(exe, UseShellExecute = false)
            for arg in (if isDotnetHost then args else Array.skip 1 args) do
                info.ArgumentList.Add arg
            Process.Start info |> ignore
            match Application.Current with
            | null -> ()
            | app ->
                match app.ApplicationLifetime with
                | :? IClassicDesktopStyleApplicationLifetime as desktop -> desktop.Shutdown()
                | _ -> ()
    with ex ->
        Log.Error("Could not restart: {Exception}", ex)
        
//Exit the application
let exit () =
    match Application.Current with
    | null -> ()
    | app ->
        match app.ApplicationLifetime with
        | :? IClassicDesktopStyleApplicationLifetime as desktop -> desktop.TryShutdown() |> ignore
        | _ -> ()