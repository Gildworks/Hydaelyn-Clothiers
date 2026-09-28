namespace Hydaelyn_Clothiers.ViewModels

open System.Windows.Input

open Hydaelyn_Clothiers.Services

type AppCommandsViewModel(icons: IIconService, showOpened: unit -> unit) =
    inherit ViewModelBase()
    
    //Basic file op stuff
    member _.OpenCommand : ICommand =
        SimpleCommand(fun _ ->
            async {
                let! opened = GlamourFile.openInteractive ()
                if opened then AppWindows.onUi showOpened
            } |> Async.StartImmediate
        )
        

    member _.SaveCommand : ICommand =
        SimpleCommand(fun _ ->
            GlamourFile.saveInteractive false |> Async.StartImmediate
        )
        
        
    member _.SaveAsCommand : ICommand =
        SimpleCommand(fun _ ->
            GlamourFile.saveInteractive true |> Async.StartImmediate    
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