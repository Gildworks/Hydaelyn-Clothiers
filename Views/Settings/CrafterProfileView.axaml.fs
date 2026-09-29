namespace Hydaelyn_Clothiers.Views

open Avalonia.Controls
open Avalonia.Markup.Xaml

type CrafterProfileView () as this =
    inherit UserControl ()

    do this.InitializeComponent()

    member private this.InitializeComponent() =
        AvaloniaXamlLoader.Load(this)
