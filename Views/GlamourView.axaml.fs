namespace Hydaelyn_Clothiers.Views

open Avalonia
open Avalonia.Controls
open Avalonia.Markup.Xaml

open Hydaelyn_Clothiers

type GlamourView () as this = 
    inherit UserControl ()

    do 
        this.InitializeComponent()
        this.Loaded.Add(fun _ ->
            match this.DataContext with
            | :? IInitializableViewModel as vm ->
                vm.InitializeAsync() |> Async.StartImmediate
            | _ -> ()
        )

    member private this.InitializeComponent() =
        AvaloniaXamlLoader.Load(this)