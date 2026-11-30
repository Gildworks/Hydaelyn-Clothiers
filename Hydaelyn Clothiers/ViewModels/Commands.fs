namespace Hydaelyn_Clothiers.ViewModels

open System
open System.Windows.Input

type SimpleCommand(execute: obj -> unit, ?canExecute : obj -> bool) =
    let canExec = defaultArg canExecute (fun _ -> true)
    let canChanged = Event<EventHandler, EventArgs>()


    interface ICommand with
        [<CLIEvent>]
        member _.CanExecuteChanged = canChanged.Publish
        member _.CanExecute p = canExec p
        member _.Execute p = execute p


    member this.RaiseCanExecuteChanged() =
        canChanged.Trigger(this, EventArgs.Empty)