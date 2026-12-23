namespace Hydaelyn_Clothiers.ViewModels

open System
open System.IO
open ConfigService

open System.Windows.Input
open Hydaelyn_Clothiers.Services
open Hydaelyn_Clothiers.ViewModels.Navigation

// ==== TODO ==== //    
//      INVALID GAME PATH DIALOG
//      -----------------------------------------
//      A simplified setup dialog for when the config's game path is invalid, but the config itself is otherwise fine
//      Useful especially for situations in which the user has moved their game install location
//      Purely for updating the game path, no other tabs/settings available for change here
//
//      UPDATE CRAFTER PROFILE DIALOG
//      -----------------------------------------
//      If/when a "Last Updated" field is added to the Crafter Profile, periodically ask the user if they'd like to update their Crafter Profile
//      This dialog should be silenced if the user is at the current level cap and has all currently available master recipe books
//      The user should also have the option to silence this reminder, as well as adjust how frequently it checks in
//
//      MAIN PAGE
//      -----------------------------------------
//      On launch, render a turntable (toggleable camera motion) of a random preset glamour/character (Integrate this as the "spotlight" feature Patreon reward) in main area with "Load this Glam" button
//      Decide on logo SVG or generic "Welcome to Hydaelyn Clothiers" banner portion for menu/navigation area
//      Consider adding small side menu for recent glam/glamc files, especially if embedded thumbnails becomes a thing
//
//      GLAMOUR SPOTLIGHT
//      -----------------------------------------
//      Should hit an API endpoint on the Hydaelyn Clothiers site to grab a random glamour from the pool available
//      Patreon members can submit a number of glamours based on their membership tier
//      Add a reload button to get a different spotlighted glamour
//      Add metadata to the returned glamour data to spotlight the member and their tier (as well as additional information like glamour name, notes, etc)
//      Have a few default presets to display if the API call times or errors out (especially useful for when a user's Internet is down and they're just playing around waiting for it to return)
//      Default presets should show off features unique to Hydaelyn Clothiers
//      Maybe include a few Easter egg glamours as defaults, with low chance of loading (eg, NPC copies, pop culture characters, my own character, etc) with additional fun metadata

type CharacterSlotViewModel(number: int, document: CharacterDocument.CharacterDocument option, activate: int -> unit) =
    inherit ViewModelBase()
    
    member _.Label = $"Plate {number}"
    member _.IsFilled = document.IsSome
    member _.IsActive = (CharacterDocument.activeSlot () = number)
    member _.Name =
        match document with
        | Some d -> CharacterDocument.describe d
        | None -> "Empty"
    
    member _.Detail =
        match document with
        | Some _ -> "Saved Default"
        | None -> ""
    
    member _.SelectCommand : ICommand =
        SimpleCommand(fun _ -> if document.IsSome then activate number)
        
        
        
        
type RecentFileViewModel(path: string, activate: string -> unit) =
    inherit ViewModelBase()
    
    member _.Path = path
    member _.Name = Path.GetFileNameWithoutExtension path
    member _.Detail : string | null =
        if RecentFiles.exists path then
            match Path.GetDirectoryName path with
            | null
            | "" -> path
            | folder -> Path.GetFileName folder
        else "Missing"
        
    member _.IsMissing = not (RecentFiles.exists path)
    member _.OpenCommand : ICommand =
        SimpleCommand(fun _ -> activate path)
    

type HomeViewModel(initState: InitializationState, navigator: INavigator, icons: IIconService) as this =
    inherit ViewModelBase()
    
    let crafterLevels =
        match initState with
        | ValidConfig cfg ->
            cfg.CrafterProfile
            |> Option.map (fun p -> p.CrafterLevels)
            |> Option.defaultValue Map.empty
        | _ -> Map.empty
        
    let openCharacter (document: CharacterDocument.CharacterDocument) =
        async {
            do! CharacterDocument.apply document
            AppWindows.onUi (fun () -> navigator.Navigate (CharacterViewModel()))
        } |> Async.StartImmediate
        
    let openGlamourFile (path: string) =
        async {
            match! GlamourFile.openFile path with
            | Ok result ->
                if not result.Missing.IsEmpty then
                    do! AppWindows.inform
                            "Open Glamour"
                            ("Some equipped items are no longer in the game data and have been removed: "
                             + String.Join(", ", result.Missing) + ".")
                AppWindows.onUi (fun () -> navigator.Navigate (GlamourViewModel(icons, crafterLevels)))
            | Error message ->
                do! AppWindows.inform "Open Glamour" $"The file could not be opened. {message}"
                AppWindows.onUi (fun () ->
                    RecentFiles.forget path
                    this.RefreshRecent()
                )
        } |> Async.StartImmediate
        
    let mutable recent : RecentFileViewModel list = List.empty
    
    let selectSlot (number: int) =
        match CharacterDocument.plate number with
        | Some document ->
            CharacterDocument.setActiveSlot number
            this.RaisePropertyChanged(nameof this.CharacterSlots)
            async {
                do! CharacterDocument.apply document
                AppWindows.onUi (fun () ->
                    GlamourFile.forget ()
                    navigator.Navigate (GlamourViewModel(icons, crafterLevels))
                )
            }
            |> Async.StartImmediate
        | None -> ()
        
    do
        recent <- RecentFiles.list () |> List.truncate 6 |> List.map (fun path -> RecentFileViewModel(path, openGlamourFile))
        
    member val ShowFirstTimeSetup =
        match initState with
        | ValidConfig _ | InvalidGamePath -> false
        | NoConfig | InvalidConfig _ -> true

    member val ShowGamePathSetup =
        match initState with
        | InvalidGamePath -> true
        | _ -> false

    member val InitializationStateMessage =
        match initState with
        | ValidConfig _ -> "Configuration file is present and valid, game path is valid, ready to go!"
        | InvalidGamePath -> "Configuration is present and valid, but the game path is invalid. Will show the game path dialog."
        | InvalidConfig msg -> $"Configuration is present but invalid. {msg} Showing first time setup."
        | NoConfig -> "Configuration not found. Showing first time setup."
        
        
    member this.CharacterSlots : CharacterSlotViewModel list =
        [
            for index in 1 .. CharacterDocument.PlateCount ->
                CharacterSlotViewModel(index, CharacterDocument.plate index, selectSlot)
        ]
        
    member _.RecentFiles : RecentFileViewModel list = recent
    member _.HasRecentFiles = not (List.isEmpty recent)
    
    member this.RefreshRecent() =
        recent <- RecentFiles.list () |> List.truncate 6 |> List.map (fun path -> RecentFileViewModel(path, openGlamourFile))
        this.RaisePropertyChanged(nameof this.RecentFiles)
        this.RaisePropertyChanged(nameof this.HasRecentFiles)
        
    member _.FeaturedPlaceholders = [1 .. 4]
    

    member _.NewCharacterCommand : ICommand =
        SimpleCommand(fun _ ->
            async {
                let! started = GlamourFile.newInteractive (CharacterDocument.defaultDocument ())
                if started then AppWindows.onUi (fun () -> navigator.Navigate (CharacterViewModel()))
            } |> Async.StartImmediate
        )
        
    member _.NewGlamourCommand : ICommand =
        SimpleCommand(fun _ ->
            async {
                let! started = GlamourFile.newInteractive (CharacterDocument.defaultDocument ())
                if started then AppWindows.onUi (fun () -> navigator.Navigate (GlamourViewModel(icons, crafterLevels)))
            }
            |> Async.StartImmediate
        )

    member _.OpenGlamourCommand : ICommand =
        SimpleCommand(fun _ ->
            async {
                let! opened = GlamourFile.openInteractive ()
                if opened then AppWindows.onUi (fun () -> navigator.Navigate (GlamourViewModel(icons, crafterLevels)))
            } |> Async.StartImmediate
        )