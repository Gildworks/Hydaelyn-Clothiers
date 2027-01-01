namespace Hydaelyn_Clothiers.Views

open Avalonia.Controls
open Avalonia.Markup.Xaml

type FilterPaneView () as this =
    inherit UserControl ()
    
    do AvaloniaXamlLoader.Load(this)