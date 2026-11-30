namespace Hydaelyn_Clothiers.Views

open Avalonia
open Avalonia.Controls
open Avalonia.Markup.Xaml

open xivModdingFramework.Cache

type HomeView () as this = 
    inherit UserControl ()

    do this.InitializeComponent()

    member private this.InitializeComponent() =
        AvaloniaXamlLoader.Load(this)