namespace Hydaelyn_Clothiers.ViewModels

open ConfigService

open Hydaelyn_Clothiers.Services
open Hydaelyn_Clothiers.ViewModels.Navigation

open Serilog

open System
open System.Collections.ObjectModel
open System.ComponentModel
open System.Windows.Input

type FirstRunStepViewModel(number: int, title: string) =
    inherit ViewModelBase()
    
    let mutable isCurrent = false
    let mutable isDone = false
    
    member _.Number = number
    member _.Title = title
    member _.Label = $"{number} {title}"
    member this.IsCurrent
        with get() = isCurrent
        and set(v: bool) =
            if v <> isCurrent then
                isCurrent <- v
                this.RaisePropertyChanged(nameof this.IsCurrent)
    member this.IsDone
        with get() = isDone
        and set(v: bool) =
            if v <> isDone then
                isDone <- v
                this.RaisePropertyChanged(nameof this.IsDone)
                
type FirstRunViewModel(initState: InitializationState, navigator: INavigator, icons: IIconService) as this =
    inherit ViewModelBase()
    
    [<Literal>]
    let GameStep = 0
    
    [<Literal>]
    let CrafterStep = 1
    
    [<Literal>]
    let PatreonStep = 2
    
    [<Literal>]
    let DefaultsStep = 3
    
    let previous = ConfigService.Current()
    let readProfile () =
        ConfigService.Current() |> Option.bind (fun c -> c.CrafterProfile)
    let game = GameSettingsViewModel(previous)
    let defaults = DefaultsViewModel(previous |> Option.bind (fun c -> c.DefaultIdentity))
    let mutable crafter : CrafterProfileViewModel option = None
    let mutable patreonId = previous |> Option.bind (fun c -> c.PatreonId)
    let mutable connectedHere = false
    let mutable finished = false
    
    let steps =
        ObservableCollection<FirstRunStepViewModel>(
            [
                FirstRunStepViewModel(1, "Game Data")
                FirstRunStepViewModel(2, "Crafter Profile")
                FirstRunStepViewModel(3, "Patreon Connection")
                FirstRunStepViewModel(4, "Character Defaults")
            ]    
        )
    let mutable step = GameStep
    let mutable busy = false
    let mutable error = ""
    let mutable loadedFrom : (string * string) option = None
    let mutable keepCrafter = false
    let mutable keepDefaults = false
    
    let patreon =
        PatreonViewModel(fun memberId ->
            if finished then
                ConfigService.Update(fun c -> { c with PatreonId = Some memberId }) |> ignore
            else
                patreonId <- Some memberId
                connectedHere <- true
                this.RaiseState()
        )
        
    let intro =
        match initState, ConfigService.loadStatus () with
        | InvalidGamePath, _ -> "Could not locate Final Fantasy XIV from your settings. Please reselect the location."
        | InvalidConfig message, _ -> $"Game data could not be loaded. Please check your install folder and language. \n {message}"
        | _, Corrupt _ -> "Your settings file could not be read. A backup of it has been created. Running you through first time setup again to restore it."
        | _ -> "The location of your Final Fantasy XIV install is required. Everything else is optional, but can be changed later in the settings."
        
    let showStep (next: int) =
        step <- next
        error <- ""
        steps |> Seq.iteri (fun i s ->
            s.IsCurrent <- (i = next)
            s.IsDone <- (i < next)
        )
        this.RaiseState()
        
    let setBusy (isBusy: bool) (message: string) =
        busy <- isBusy
        error <- message
        this.RaiseState()
        
    let loadGame () =
        match game.ResolvedPath with
        | None -> ()
        | Some path ->
            let source = (path.ToLowerInvariant(), game.SelectedLanguage)
            if loadedFrom = Some source then showStep CrafterStep
            else
                setBusy true String.Empty
                GameInstall.applyUICulture (Some game.SelectedLanguage)
                async {
                    let! outcome = GameInstall.initialize path (Some game.SelectedLanguage)
                    AppWindows.onUi (fun () ->
                        match outcome with
                        | Ok () ->
                            if loadedFrom.IsSome then CrafterData.reset ()
                            loadedFrom <- Some source
                            crafter <- Some (CrafterProfileViewModel(readProfile, icons))
                            busy <- false
                            showStep CrafterStep
                        | Error message ->
                            Log.Error("First-time Setup could not load the game data: {Message}", message)
                            setBusy false $"The game data could not be loaded: {message}"
                    )
                } |> Async.StartImmediate
                
    let finish () =
        match game.ResolvedPath with
        | None -> showStep GameStep
        | Some path ->
            let baseConfig =
                previous
                |> Option.defaultValue
                    { GamePath = path; GameLanguage = None; CrafterProfile = None; PatreonId = None; DefaultIdentity = None; Plates = Map.empty }
            let config =
                { baseConfig with
                    GamePath = path
                    GameLanguage = Some game.SelectedLanguage
                    CrafterProfile =
                        match crafter with
                        | Some section when keepCrafter -> section.ToProfile()
                        | _ -> readProfile ()
                    PatreonId = patreonId
                    DefaultIdentity =
                        if keepDefaults then Some (defaults.ToIdentity()) else baseConfig.DefaultIdentity
                }
            match ConfigService.Save config with
            | Error message ->
                setBusy false $"Your settings could not be saved: {message}"
            | Ok () ->
                finished <- true
                Startup.run (ValidConfig config)
                navigator.Navigate(HomeViewModel(ValidConfig config, navigator, icons))
                
    do
        defaults.IsLocked <- (previous |> Option.bind (fun c -> Map.tryFind (CharacterDocument.activeSlot ()) c.Plates)).IsSome
        showStep GameStep
        (game :> INotifyPropertyChanged).PropertyChanged.Add(fun e ->
            if e.PropertyName = nameof game.IsValid then this.RaiseState()
        )
    
    member _.Intro = intro
    member _.Steps = steps
    member _.StepHeading =
        match step with
        | GameStep -> "Final Fantasy XIV Location"
        | CrafterStep -> "Set up your Crafter Profile (Optional)"
        | PatreonStep -> "Connect your Patreon account (Optional)"
        | _ -> "Set up a default character"
    member _.StepDescription =
        match step with
        | GameStep -> "Set the install location for your game install and the language you play in."
        | CrafterStep -> "With a Crafter Profile set, you can filter craftable items to only include what your character can actually craft, Control and Craftsmanship notwithstanding. Optional"
        | PatreonStep -> "Connect your Patreon account for member benefits!"
        | _ -> $"Here you can set a default character race to load. Optional, defaults to {CharacterDocument.describeIdentity CharacterDocument.fallbackIdentity}."
    member _.CurrentSection : obj =
        match step with
        | GameStep -> box game
        | CrafterStep -> crafter |> Option.map box |> Option.toObj
        | PatreonStep -> box patreon
        | _ -> box defaults
    member _.IsBusy = busy
    member _.BusyMessage = "Loading game data. This may take a few minutes if it's your first time."
    member _.ErrorMessage = error
    member _.HasError = not (String.IsNullOrEmpty error)
    member _.CanGoBack = step > GameStep && not busy
    member _.CanSkip = step > GameStep && not busy
    member _.PrimaryLabel =
        if step = DefaultsStep then "Finish" else "Next"
    member _.CanContinue =
        not busy
        && match step with
            | GameStep -> game.IsValid
            | PatreonStep -> connectedHere
            | _ -> true
    member _.BackCommand : ICommand =
        SimpleCommand( fun _ -> if step > GameStep && not busy then showStep (step - 1))
    
    member _.SkipCommand : ICommand =
        SimpleCommand(fun _ ->
            if not busy then
                match step with
                | CrafterStep ->
                    keepCrafter <- false
                    showStep PatreonStep
                | PatreonStep -> showStep DefaultsStep
                | DefaultsStep ->
                    keepDefaults <- false
                    finish ()
                | _ -> ()
        )
    
    member _.ContinueCommand : ICommand =
        SimpleCommand(fun _ ->
            if not busy then
                match step with
                | GameStep -> loadGame ()
                | CrafterStep ->
                    keepCrafter <- true
                    showStep PatreonStep
                | PatreonStep -> if connectedHere then showStep DefaultsStep
                | _ ->
                    keepDefaults <- true
                    finish ()
        )
        
    member this.RaiseState() =
        for name in
            [
                nameof this.StepHeading; nameof this.StepDescription; nameof this.CurrentSection
                nameof this.IsBusy; nameof this.ErrorMessage; nameof this.HasError
                nameof this.CanGoBack; nameof this.CanSkip; nameof this.PrimaryLabel; nameof this.CanContinue
            ] do
                this.RaisePropertyChanged(name)