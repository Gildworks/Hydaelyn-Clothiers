namespace Hydaelyn_Clothiers.Views

open Avalonia
open Avalonia.Controls
open Avalonia.Markup.Xaml

type MainView () as this = 
    inherit UserControl ()

    do 
        this.InitializeComponent()
        this.Loaded.Add(fun _ ->
            match this.FindControl<Grid>("ContentArea") with
            | null -> ()
            | contentArea -> RenderPane.referenceVisual <- Some (contentArea :> Visual)
        )

    member private this.InitializeComponent() =
        AvaloniaXamlLoader.Load(this)

