namespace Hydaelyn_Clothiers.ViewModels

open Cyotek.Drawing.BitmapFont
open Hydaelyn_Clothiers.Services

open Serilog

open System
open System.IO
open System.Windows.Input

open xivModdingFramework.Cache

open ConfigService


// Settings Window
type SettingsViewModel(icons: IIconService) as this =
    inherit ViewModelBase()
    
    //Available options for the theme. This might expand later.
    static let themeChoices = [ "System"; ThemeService.Light; ThemeService.Dark ]
    
    //Necessary data
    let closeRequested = Event<unit>()
    let original = Current()
    
    let game = GameSettingsViewModel(original)
    let crafter = CrafterProfileViewModel((fun () -> Current() |> Option.bind _.CrafterProfile), icons)
    let defaults = DefaultsViewModel(original |> Option.bind _.DefaultIdentity)
    
    let patreon =
        PatreonViewModel(fun memberId ->
            match Update(fun c -> { c with PatreonId = Some memberId }) with
            | Ok () -> ()
            | Error message -> Log.Error("Could not save your Patreon member id: {Message}", message)
        )
        
    let mutable theme : string | null =
        match ThemeService.preference () with
        | Some t -> t
        | None -> "System"
        
    let mutable wheelZoom = float (CameraState.wheelZoomSensitivity ())
    let mutable dragZoom = float (CameraState.dragZoomSensitivity ())
    
    let mutable cacheBusy = false
    let mutable cacheMessage = String.Empty
    
    let mutable section : string | null = "Game"
    
    let mutable pendingDefaultChar : string option option = None
    
    let savedCharacter () =
        match pendingDefaultChar with
        | Some pending -> pending
        | None -> Current() |> Option.bind (fun c -> Map.tryFind (CharacterDocument.activeSlot ()) c.Plates)
        |> Option.bind CharacterDocument.parse
        
    let setCacheState (busy: bool) (message: string) =
        AppWindows.onUi (fun () ->
            cacheBusy <- busy
            cacheMessage <- message
            this.RaisePropertyChanged(nameof this.IsCacheBusy)
            this.RaisePropertyChanged(nameof this.IsCacheIdle)
            this.RaisePropertyChanged(nameof this.CacheMessage)
            this.RaisePropertyChanged(nameof this.HasCacheMessage)
        )
        
    let raiseSavedCharacter () =
        defaults.IsLocked <- (savedCharacter ()).IsSome
        this.RaisePropertyChanged(nameof this.HasSavedCharacter)
        this.RaisePropertyChanged(nameof this.SavedCharacterSummary)
        
    do
        defaults.IsLocked <- (savedCharacter ()).IsSome
        (game :> System.ComponentModel.INotifyPropertyChanged).PropertyChanged.Add(fun e ->
            if e.PropertyName = nameof game.IsValid then this.RaisePropertyChanged(nameof this.CanSave)
        )
            
            
    member _.Game = game
    member _.Crafter = crafter
    member _.Patreon = patreon
    member _.Defaults = defaults
    member _.CanSave = game.IsValid
    
                
    //Left Side Rail
    member _.Sections =
        [
            "Game"; "Appearance"; "Camera";  "Character Defaults"; "Crafter Profile"; "Connections"
        ]
        
    member this.SelectedSection
        with get() = section
        and set (v: string | null) =
            if not (isNull v) && v <> section then
                section <- v
                for name in
                    [
                        nameof this.SelectedSection; nameof this.IsCameraSection
                        nameof this.IsGameSection; nameof this.IsAppearanceSection
                        nameof this.IsDefaultsSection; nameof this.IsCrafterSection
                        nameof this.IsConnectionsSection
                    ] do
                    this.RaisePropertyChanged(name)
                    
    member _.IsGameSection = section = "Game"
    member _.IsAppearanceSection = section = "Appearance"
    member _.IsDefaultsSection = section = "Character Defaults"
    member _.IsCrafterSection  = section = "Crafter Profile"
    member _.IsConnectionsSection = section = "Connections"
    member _.IsCameraSection = section = "Camera"
    
    //App Appearance
    member _.ThemeOptions = themeChoices
    
    member this.SelectedTheme
        with get() = theme
        and set (v: string | null) =
            if not (isNull v) && v <> theme then
                theme <- v
                this.RaisePropertyChanged(nameof this.SelectedTheme)
                
                
    // Camera
    member _.ZoomSensitivityMin = float CameraState.zoomSensitivityMin
    member _.ZoomSensitivityMax = float CameraState.zoomSensitivityMax
    member this.WheelZoom
        with get() = wheelZoom
        and set (v: float) =
            if abs (v - wheelZoom) > 0.0001 then
                wheelZoom <- v
                this.RaisePropertyChanged(nameof this.WheelZoom)
                this.RaisePropertyChanged(nameof this.WheelZoomText)
    member this.DragZoom
        with get() = dragZoom
        and set (v: float) =
            if abs (v - dragZoom) > 0.0001 then
                dragZoom <- v
                this.RaisePropertyChanged(nameof this.DragZoom)
                this.RaisePropertyChanged(nameof this.DragZoomText)
    member _.WheelZoomText = $"%.2f{wheelZoom}x"
    member _.DragZoomText = $"%.2f{dragZoom}x"
                
    
    //Default Character
    member _.HasSavedCharacter = (savedCharacter ()).IsSome
    
    member _.SavedCharacterSummary =
        match savedCharacter () with
        | Some document -> CharacterDocument.describe document
        | None -> "No default character has been set."
        
    member _.UseCurrentCharacterCommand : ICommand =
        SimpleCommand(fun _ ->
            let document = CharacterDocument.capture ()
            pendingDefaultChar <- Some (Some (CharacterDocument.serialize document))
            defaults.Reset (Some (CharacterDocument.identityOf document))
            raiseSavedCharacter ()
        )
        
    member _.ClearSavedDefaultCharCommand : ICommand =
        SimpleCommand(fun _ ->
            pendingDefaultChar <- Some None
            raiseSavedCharacter ()
        )
        
        
    //Cache
    member _.IsCacheBusy = cacheBusy
    member _.IsCacheIdle = not cacheBusy
    member _.CacheMessage = cacheMessage
    member _.HasCacheMessage = not (String.IsNullOrEmpty cacheMessage)
    
    member _.RebuildCacheCommand : ICommand =
        SimpleCommand(fun _ ->
            async {
                let! confirmed =
                    AppWindows.confirm
                        "Rebuild Data Cache"
                        "This rebuilds the item and model data cache from your game files. It can take some time, and Hydaelyn Clothiers should be restarted afterwards."
                        "Rebuild"
                        "Cancel"
                if confirmed then
                    setCacheState true "Rebuilding the cache. This might take some time."
                    do! Async.SwitchToThreadPool()
                    let! outcome =
                        async {
                            try
                                do! XivCache.RebuildCache(XivCache.CacheVersion, XivCache.CacheRebuildReason.ManualRequest) |> Async.AwaitTask
                                return Ok ()
                            with ex -> return Error ex.Message
                        }
                    match outcome with
                    | Ok () ->
                        setCacheState false "The cache was successfully rebuilt."
                        AppWindows.onUi (fun () ->
                            async {
                                let! restart =
                                    AppWindows.confirm
                                        "Restart Hydaelyn Clothiers"
                                        "The item and model data cache was rebuilt. To see any changes, Hydaelyn Clothiers must restart. Restart now?"
                                        "Restart"
                                        "Later"
                                if restart then AppWindows.restart()
                            } |> Async.StartImmediate
                        )
                    | Error message ->
                        Log.Error("Cache rebuild failed: {Message}", message)
                        setCacheState false $"The cache could not be rebuilt: {message}"
            } |>Async.StartImmediate
        )
        
    member _.ClearTempCommand : ICommand =
        SimpleCommand(fun _ ->
            let folder = XivCache.FrameworkSettings.TempDirectory
            if String.IsNullOrWhiteSpace folder || not (Directory.Exists folder) then
                setCacheState false "There are no temporary files to clear."
            else
                let mutable deleted = 0
                let mutable skipped = 0
                for file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories) |> Array.ofSeq do
                    try
                        File.Delete file
                        deleted <- deleted + 1
                    with _ -> skipped <- skipped + 1
                for dir in Directory.EnumerateDirectories(folder) |> Array.ofSeq do
                    try Directory.Delete(dir, true) with _ -> ()
                let files = if deleted = 1 then "file" else "files"
                let sFiles, were = if skipped = 1 then "file", "was" else "files", "were"
                if skipped > 0 then
                    setCacheState false $"Deleted {deleted} temporary {files}. {skipped} {sFiles} still in use {were} skipped."
                else
                    setCacheState false $"Deleted {deleted} temporary {files}"
        )
        
        
    //Save, Cancel, and Reset
    member _.SaveCommand : ICommand =
        SimpleCommand(fun _ ->
            match game.ResolvedPath with
            | None -> ()
            | Some path ->
                let current = Current()
                let needsRestart = game.DiffersFrom current
                let baseConfig =
                    current
                    |> Option.defaultValue
                        { GamePath = path; GameLanguage = None; CrafterProfile = None; PatreonId = None; DefaultIdentity = None; Plates = Map.empty }
                let savedIdentity =
                    match pendingDefaultChar with
                    | Some (Some json) -> CharacterDocument.parse json |> Option.map CharacterDocument.identityOf
                    | _ -> None
                let updated =
                    { baseConfig with
                        GamePath = path
                        GameLanguage = Some game.SelectedLanguage
                        CrafterProfile = crafter.ToProfile()
                        Plates =
                            let slot = CharacterDocument.activeSlot ()
                            match pendingDefaultChar with
                            | Some (Some json) -> Map.add slot json baseConfig.Plates
                            | Some None -> Map.remove slot baseConfig.Plates
                            | None -> baseConfig.Plates
                        DefaultIdentity =
                            match savedIdentity with
                            | Some identity -> Some identity
                            | None when defaults.IsModified -> Some (defaults.ToIdentity())
                            | None -> baseConfig.DefaultIdentity
                    }
                match Save updated with
                | Error message -> Log.Error("Settings could not be saved: {Message}", message)
                | Ok () ->
                    ThemeService.setPreference (if theme = "System" then None else Some theme)
                    CameraState.setZoomSensitivity (float32 wheelZoom) (float32 dragZoom)
                    closeRequested.Trigger()
                    if needsRestart then
                        async {
                            let! restart =
                                AppWindows.confirm
                                    "Requires Restart"
                                    "The game folder or language has changed. Restart to apply changes."
                                    "Restart"
                                    "Later"
                            if restart then AppWindows.restart ()
                        } |> Async.StartImmediate
        )
        
    member _.CancelCommand : ICommand =
        SimpleCommand(fun _ -> closeRequested.Trigger())
        
    member this.ResetAllCommand : ICommand =
        SimpleCommand(fun _ ->
            async {
                let! confirmed =
                    AppWindows.confirm
                        "Reset to Defaults"
                        "This resets the theme, zoom sensitivity, and default character to defaults. Game folder, language, crafter profile, and Patreon ID are kept."
                        "Reset"
                        "Cancel"
                if confirmed then
                    ThemeService.setPreference None
                    match Update(fun c -> { c with DefaultIdentity = None; Plates = Map.empty }) with
                    | Error message -> Log.Error("Could not reset the default character: {Message}", message)
                    | Ok () -> ()
                    pendingDefaultChar <- None
                    defaults.Reset None
                    raiseSavedCharacter ()
                    theme <- "System"
                    this.RaisePropertyChanged(nameof this.SelectedTheme)
                    CameraState.setZoomSensitivity 1.0f 1.0f
                    this.WheelZoom <- 1.0
                    this.DragZoom <- 1.0
            } |> Async.StartImmediate
        )
        
    
    interface AppWindows.IDialogContent with
        member _.Title = "Settings"
        member _.CloseRequested = closeRequested.Publish