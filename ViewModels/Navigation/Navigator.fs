namespace Hydaelyn_Clothiers.ViewModels.Navigation


open System
open ReactiveUI.Primitives.Signals


type Navigator(initialVm: obj) =
    let subject = new BehaviorSignal<obj>(initialVm)
    interface INavigator with
        member _.CurrentViewModel = subject :> IObservable<obj>
        member _.Current with get() = subject.Value
        member _.Navigate vm = subject.OnNext vm