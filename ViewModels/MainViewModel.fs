namespace Hydaelyn_Clothiers.ViewModels

open ConfigService

open System.ComponentModel
open System.Runtime.CompilerServices
open System.Windows.Input

open Hydaelyn_Clothiers.ViewModels.Navigation


type MainViewModel(initState: InitializationState, navigator: INavigator) as this =
    inherit ViewModelBase()
    let mutable current = navigator.Current
    let propChanged = new Event<_,_>()


    do
        navigator.CurrentViewModel.Subscribe(fun vm ->
            current <- vm
            propChanged.Trigger(this, PropertyChangedEventArgs("CurrentViewModel"))
            propChanged.Trigger(this, PropertyChangedEventArgs("IsCharacterActive"))
            propChanged.Trigger(this, PropertyChangedEventArgs("IsGlamourActive"))
        ) |> ignore

        RenderPane.Changed.Add(fun () ->
            propChanged.Trigger(this, PropertyChangedEventArgs("RenderMargin"))
            propChanged.Trigger(this, PropertyChangedEventArgs("RenderVisible"))
        )


    member _.CurrentViewModel = current

    member _.RenderMargin = RenderPane.margin ()
    member _.RenderVisible = RenderPane.isHosted ()

    member _.IsCharacterActive = (current :? CharacterViewModel)
    member _.IsGlamourActive = (current :? GlamourViewModel)

    member _.NavigateTo(vm: obj) = navigator.Navigate vm


    member _.ReturnHomeCommand : ICommand =
        SimpleCommand(fun _ ->
            let viewModel = HomeViewModel(initState, navigator)
            navigator.Navigate viewModel
        )

    member val private CharacterEditor : CharacterViewModel option = None with get, set
    member val private GlamourEditor : GlamourViewModel option = None with get, set

    member this.NavigateCharacterCommand : ICommand =
        SimpleCommand(fun _ ->
            let viewModel =
                match this.CharacterEditor with
                | Some vm -> vm
                | None ->
                    let vm = CharacterViewModel()
                    this.CharacterEditor <- Some vm
                    vm
            navigator.Navigate viewModel
        )

    member this.NavigateGlamourCommand : ICommand =
        SimpleCommand(fun _ ->
            let viewModel =
                match this.GlamourEditor with
                | Some vm -> vm
                | None ->
                    let vm = GlamourViewModel()
                    this.GlamourEditor <- Some vm
                    vm
            navigator.Navigate viewModel
        )
        

    interface INotifyPropertyChanged with
        [<CLIEvent>]
        member _.PropertyChanged = propChanged.Publish


    member val InitializationStateMessage =
        match initState with
        | ValidConfig _ -> "Configuration file is present and valid, game path is valid, ready to go!"
        | InvalidGamePath -> "Configuration is present and valid, but the game path is invalid. Will show the game path dialog."
        | InvalidConfig msg -> $"Configuration is present but invalid. {msg} Showing first time setup."
        | NoConfig -> "Configuration not found. Showing first time setup.."
