namespace Hydaelyn_Clothiers.ViewModels


open ReactiveUI

open System.ComponentModel
open System.Runtime.CompilerServices


type ViewModelBase() =
    inherit ReactiveObject()

    let propertyChanged = Event<PropertyChangedEventHandler, PropertyChangedEventArgs>()


    interface INotifyPropertyChanged with
        [<CLIEvent>]
        member _.PropertyChanged = propertyChanged.Publish


    member this.RaisePropertyChanged([<CallerMemberName>] ?name) =
        let propertyName = defaultArg name ""
        propertyChanged.Trigger(this, PropertyChangedEventArgs(propertyName))
        UIEvents.publish propertyName


    member this.SetValue<'T>(field: byref<'T>, value: 'T, [<CallerMemberName>] ?name: string) =
        match name with
        | Some n ->
            if not (System.Object.Equals(field, value)) then
                field <- value
                this.RaisePropertyChanged(n)
        | None -> ()
