namespace Hydaelyn_Clothiers

type IInitializableViewModel =
    abstract member InitializeAsync : unit -> Async<unit>
