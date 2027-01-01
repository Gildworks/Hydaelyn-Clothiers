namespace Hydaelyn_Clothiers.Views

open Avalonia.Controls
open Avalonia.Input
open Avalonia.Markup.Xaml

open Hydaelyn_Clothiers.ViewModels

type AnimationPaneView () as this =
    inherit UserControl ()
    
    do AvaloniaXamlLoader.Load(this)
    
    member private this.OnChoiceReleased (sender: obj) (e: PointerReleasedEventArgs) : unit =
        if e.InitialPressMouseButton = MouseButton.Right then
            match sender, this.DataContext with
            | :? Control as control, (:? AnimationPaneViewModel as vm) ->
                vm.StopCommand.Execute control.DataContext
                e.Handled <- true
            | _ -> ()