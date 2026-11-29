namespace Hydaelyn_Clothiers.ViewModels

open System.Windows.Input

open Hydaelyn_Clothiers.Services

type AppCommandsViewModel(icons: IIconService, showOpened: unit -> unit, resetGlamour: unit -> unit) as this =
    inherit ViewModelBase()
    
    do
        GlamourFile.FileChanged.Add(fun () -> this.SaveIncrementalCommand.RaiseCanExecuteChanged())
    
    //Basic file op stuff
    member _.NewCommand : ICommand =
        SimpleCommand(fun _ ->
            async {
                let! go =
                    if DocumentState.isDirty () then
                        AppWindows.confirm
                            "New Glamour"
                            "This glamour has unsaved changed. Discard?"
                            "Discard Changes"
                            "Cancel"
                    else async.Return true
                if go then
                    do! CharacterDocument.apply (CharacterDocument.defaultDocument ())
                    AppWindows.onUi (fun () ->
                        resetGlamour ()
                        GlamourFile.forget ()
                    )
            } |> Async.StartImmediate
        )
        
        
    member _.OpenCommand : ICommand =
        SimpleCommand(fun _ ->
            async {
                let! opened = GlamourFile.openInteractive ()
                if opened then AppWindows.onUi showOpened
            } |> Async.StartImmediate
        )
        

    member _.SaveCommand : ICommand =
        SimpleCommand(fun _ ->
            GlamourFile.saveInteractive () |> Async.StartImmediate
        )
        
        
    member _.SaveAsCommand : ICommand =
        SimpleCommand(fun _ ->
            GlamourFile.saveInteractive () |> Async.StartImmediate    
        )
        
        
    member val SaveIncrementalCommand : SimpleCommand =
        SimpleCommand(
            (fun _ -> GlamourFile.saveIncremental () |> Async.StartImmediate),
            (fun _ -> GlamourFile.canSaveIncremental ())
        )
        
        
    //Save a character as the default
    member _.DefaultCharacterCommand : ICommand =
        SimpleCommand(fun _ ->
            async {
                let! res =
                    match CharacterDocument.savedDefault () with
                    | Some saved ->
                        AppWindows.confirm
                            "Save As Default Character"
                            $"Replace the saved default character {CharacterDocument.describe saved} with this one?"
                            "Replace"
                            "Cancel"
                    | None -> async.Return true
                if res then
                    match CharacterDocument.saveCurrentAsDefault () with
                    | Ok () ->
                        do! AppWindows.inform "Default Character" "New default character saved!"
                    | Error message ->
                        do! AppWindows.inform "Default Character" $"The default character could not be saved: {message}"
            } |> Async.StartImmediate
        )
        
        
    member _.TeamCraftExportCommand : ICommand =
        SimpleCommand(fun _ ->
            AppWindows.showDialog (TeamCraftExportViewModel()) 0.6 0.75 |> Async.StartImmediate
        )
        
        
    member _.OpenSettingsCommand : ICommand =
        SimpleCommand(fun _ ->
            AppWindows.showDialog (SettingsViewModel(icons)) 0.7 0.85 |> Async.StartImmediate
        )
        
    member _.ExitCommand : ICommand =
        SimpleCommand(fun _ -> AppWindows.exit ())