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
        ) |> ignore


    member _.CurrentViewModel = current
    member _.NavigateTo(vm: obj) = navigator.Navigate vm


    member _.ReturnHomeCommand : ICommand =
        SimpleCommand(fun _ ->
            let viewModel = HomeViewModel(initState, navigator)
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
