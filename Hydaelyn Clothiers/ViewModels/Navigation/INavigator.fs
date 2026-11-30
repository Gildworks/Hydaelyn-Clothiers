namespace Hydaelyn_Clothiers.ViewModels.Navigation

open System


type INavigator =
    abstract CurrentViewModel       : IObservable<obj>
    abstract Current                : obj with get
    abstract Navigate               : obj -> unit