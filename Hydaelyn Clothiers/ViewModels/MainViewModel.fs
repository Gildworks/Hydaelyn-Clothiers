namespace Hydaelyn_Clothiers.ViewModels

open ConfigService

open Hydaelyn_Clothiers.Services
open Hydaelyn_Clothiers.Services.CharacterService
open Hydaelyn_Clothiers.ViewModels.Navigation

open System
open System.ComponentModel
open System.Windows.Input

open xivModdingFramework.General.Enums


type MainViewModel(initState: InitializationState, navigator: INavigator, icons: IIconService, editors: Editors) as this =
    inherit ViewModelBase()
    let mutable current = navigator.Current
    let mutable chromeHidden = false
    let propChanged = Event<_,_>()
    let sidebar : SidebarViewModel = SidebarViewModel(editors)

    do
        navigator.CurrentViewModel.Subscribe(fun vm ->
            current <- vm
            sidebar.ShowFor vm
            propChanged.Trigger(this, PropertyChangedEventArgs("CurrentViewModel"))
            propChanged.Trigger(this, PropertyChangedEventArgs("IsCharacterActive"))
            propChanged.Trigger(this, PropertyChangedEventArgs("IsGlamourActive"))
            propChanged.Trigger(this, PropertyChangedEventArgs("IsNavigationEnabled"))
            propChanged.Trigger(this, PropertyChangedEventArgs("StatusContext"))
        ) |> ignore

        RenderPane.Changed.Add(fun () ->
            propChanged.Trigger(this, PropertyChangedEventArgs("RenderMargin"))
            propChanged.Trigger(this, PropertyChangedEventArgs("RenderVisible"))
        )
        
        let stageChrome =
            [
                "IsRenderBusy"; "StatusPillLabel"; "PreviewLabel"; "FacingLabel"; "ZoomPercentText"
                "IsOrbitTool"; "IsPanTool"; "IsZoomTool"
                "OrbitOnLeft"; "OrbitOnRight"; "PanOnLeft"; "PanOnRight"; "ZoomOnLeft"; "ZoomOnRight"
                "CameraLegendLeft"; "CameraLegendRight"; "IsTurntable"
                "IsWorldLight"; "LightModeTooltip"
            ]
        let refreshStage () =
            for name in stageChrome do
                propChanged.Trigger(this, PropertyChangedEventArgs(name))
                
        CameraState.Changed.Add(fun () -> refreshStage ())
        
        DocumentState.Changed.Add(fun () ->
            propChanged.Trigger(this, PropertyChangedEventArgs("IsDocumentDirty"))    
        )
        GlamourFile.FileChanged.Add(fun () ->
            propChanged.Trigger(this, PropertyChangedEventArgs("DocumentName"))
            propChanged.Trigger(this, PropertyChangedEventArgs("DocumentTitle"))
            this.AskedAboutCharacter <- false
        )
        ThemeService.Changed.Add(fun () ->
            propChanged.Trigger(this, PropertyChangedEventArgs("ThemeName"))
            propChanged.Trigger(this, PropertyChangedEventArgs("ThemeTooltip"))
        )
        UIEvents.Raised.Add(fun name ->
            match name with
            | "ActivityChanged" ->
                propChanged.Trigger(this, PropertyChangedEventArgs("StatusContext"))
                refreshStage ()
            | name when name = Constants.cCharacterChangedIdentity ->
                propChanged.Trigger(this, PropertyChangedEventArgs("PreviewLabel"))
                propChanged.Trigger(this, PropertyChangedEventArgs("DocumentTitle"))
            | "GlamourDensityChanged" ->
                propChanged.Trigger(this, PropertyChangedEventArgs("IsSimplifiedDensity"))
                propChanged.Trigger(this, PropertyChangedEventArgs("IsAdvancedDensity"))
            | _ -> ()
        )


    member _.CurrentViewModel = current

    member _.RenderMargin = RenderPane.margin ()
    member _.RenderVisible = RenderPane.isHosted ()

    member _.IsCharacterActive = (current :? CharacterViewModel)
    member _.IsGlamourActive = (current :? GlamourViewModel)
    member _.IsNavigationEnabled = not (current :? FirstRunViewModel)

    member _.NavigateTo(vm: obj) = navigator.Navigate vm

    member val Commands =
        AppCommandsViewModel(
            icons,
            (fun () -> this.ShowOpenedGlamour()),
            (fun () -> editors.Glamour.ResetSlots())
        )
        
    member _.Sidebar : SidebarViewModel = sidebar
    
    member private this.ShowOpenedGlamour() =
        if not (current :? CharacterViewModel || current :? GlamourViewModel) then
            this.NavigateGlamourCommand.Execute(null)
    
    member _.IsSimplifiedDensity = UiState.isSimplified ()
    member _.IsAdvancedDensity = UiState.isAdvanced ()
    
    member _.IsRenderBusy = ActivityState.isBusy ()
    member _.StatusPillLabel =
        if ActivityState.isBusy () then ActivityState.current () else "Character Built"
        
    member _.PreviewLabel =
        let character = CharacterState.character
        let gender = character.GetCharacterGender
        let race = GameTerm.RaceName(character.GetCharacterRace, gender)
        let tribe = GameTerm.ClanName(character.GetCharacterTribe, gender)
        let displayGender = if character.GetCharacterGender = XivGender.Female then "Femme" else "Masc"
        $"{displayGender} {race} {tribe}"
        
    member _.FacingLabel = CameraState.facingLabel ()
    member _.ZoomPercentText = CameraState.zoomPercentText ()
    
    member _.IsOrbitTool = CameraState.toolBadge CameraState.Orbit <> String.Empty
    member _.IsPanTool = CameraState.toolBadge CameraState.Pan <> String.Empty
    member _.IsZoomTool = CameraState.toolBadge CameraState.Zoom <> String.Empty
    
    //Whether the button labels are active on a given tool
    member _.OrbitOnLeft = CameraState.leftTool = CameraState.Orbit
    member _.PanOnLeft = CameraState.leftTool = CameraState.Pan
    member _.ZoomOnLeft = CameraState.leftTool = CameraState.Zoom
    member _.OrbitOnRight = CameraState.rightTool = CameraState.Orbit
    member _.PanOnRight = CameraState.rightTool = CameraState.Pan
    member _.ZoomOnRight = CameraState.rightTool = CameraState.Zoom
    member _.CameraLegendLeft = CameraState.leftTool
    member _.CameraLegendRight = CameraState.rightTool
    
    member _.IsTurntable = CameraState.turntable
    
    member _.IsWorldLight = CameraState.lightMode = CameraState.WorldLight
    member _.LightModeTooltip =
        if CameraState.lightMode = CameraState.WorldLight then
            "Fixed Lighting (mimics a sun)"
        else
            "Pinned to Camera (Legacy Behavior)"
            
    member _.StatusContext =
        if ActivityState.isBusy () then ActivityState.current ()
        else
            match current with
            | :? CharacterViewModel -> "Character"
            | :? GlamourViewModel -> "Glamour"
            | _ -> "Ready"
            
    member _.DocumentName =
        match GlamourFile.currentFile () with
        | Some path -> System.IO.Path.GetFileNameWithoutExtension path
        | None -> "Untitled"
        
    member this.DocumentTitle = $"{this.DocumentName} - {this.PreviewLabel}"
    member _.IsDocumentDirty = DocumentState.isDirty ()
    member _.ThemeName = ThemeService.current ()
    member _.ThemeTooltip  =
        if ThemeService.isFollowingSystem () then
            "Following System"
        else
            $"{ThemeService.current ()} \n Click toggles, ctrl+click resets to System"
    member _.VisibilityTip = "Toggle Render Chrome Visibility"
    
    member this.VisibilityToggle
        with get() = chromeHidden
        and set (v: bool) =
            if v <> chromeHidden then
                chromeHidden <- v
                propChanged.Trigger(this, PropertyChangedEventArgs(nameof this.VisibilityToggle))
                propChanged.Trigger(this, PropertyChangedEventArgs(nameof this.ChromeVisible))

                
    member _.ChromeVisible = not chromeHidden

    
    member private this.ShowCharacterEditor() = navigator.Navigate editors.Character
        
    //Quick little thing to prevent accidental base character changes to a saved file, since this can affect how things look
    member val private AskedAboutCharacter = false with get, set
    
    

    member this.NavigateGlamourCommand : ICommand = SimpleCommand(fun _ -> navigator.Navigate editors.Glamour)
        

    interface INotifyPropertyChanged with
        [<CLIEvent>]
        member _.PropertyChanged = propChanged.Publish


    member val InitializationStateMessage =
        match initState with
        | ValidConfig _ -> "Configuration file is present and valid, game path is valid, ready to go!"
        | InvalidGamePath -> "Configuration is present and valid, but the game path is invalid. Will show the game path dialog."
        | InvalidConfig msg -> $"Configuration is present but invalid. {msg} Showing first time setup."
        | NoConfig -> "Configuration not found. Showing first time setup.."
        
        
    // Commands    
    member this.NavigateCharacterCommand : ICommand =
        SimpleCommand(fun _ ->
            match GlamourFile.currentFile () with
            | Some _ when not this.AskedAboutCharacter ->
                async {
                    let! answer =
                        AppWindows.choose
                            "Adjust Character?"
                            ("You are about to change the character appearance in a saved file. "
                            + "This can affect how certain gear items look, gear compatibility, "
                            + "or available skin color options for the character. \n\n"
                            + "Would you like to start a new file?")
                            (Some true)
                            "Continue"
                            "New File"
                            "Stay Here"
                            
                    AppWindows.onUi (fun () ->
                        match answer with
                        | AppWindows.OptionA ->
                            this.AskedAboutCharacter <- true
                            this.ShowCharacterEditor()
                        | AppWindows.OptionB ->
                            GlamourFile.forget ()
                            this.AskedAboutCharacter <- true
                            this.ShowCharacterEditor()
                        | AppWindows.OptionC ->
                            ()
                    )                            
                } |> Async.StartImmediate
            | _ -> this.ShowCharacterEditor()
        )
        
    member _.ReturnHomeCommand : ICommand =
        SimpleCommand(fun _ ->
            let viewModel = HomeViewModel(initState, navigator, editors)
            navigator.Navigate viewModel
        )
        
    member _.SetDensityCommand : ICommand =
        SimpleCommand(fun p ->
            match p with
            | :? string as value -> UiState.setGlamDensity value
            | _ -> ()
        )
        
    member _.ToggleTurntableCommand : ICommand =
        SimpleCommand(fun _ -> CameraState.setTurnTable (not CameraState.turntable))
        
    member _.FrameCharacterCommand : ICommand =
        SimpleCommand( fun _ ->
            CameraState.frameScene ()
            CameraState.notifyChanged ()
        )
        
    member _.ResetViewCommand : ICommand =
        SimpleCommand(fun _ ->
            CameraState.camera.ResetOrientation()
            CameraState.frameScene ()
            CameraState.notifyChanged ()
        )
        
    member _.ToggleLightModeCommand : ICommand =
        SimpleCommand(fun _ -> CameraState.toggleLightMode ())
