namespace Hydaelyn_Clothiers.Views

open Avalonia.Controls
open Avalonia.Markup.Xaml

type DefaultsView () as this =
    inherit UserControl ()

    do this.InitializeComponent()

    member private this.InitializeComponent() =
        AvaloniaXamlLoader.Load(this)
