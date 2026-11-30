namespace Hydaelyn_Clothiers.Views

open Avalonia
open Avalonia.Controls
open Avalonia.Markup.Xaml

type MainWindow() as this = 
    inherit Window ()
    
    [<Literal>]
    let ChromeKey = "windowChrome"

    do
        this.InitializeComponent()
        let useSystemChrome =
            match UiPreferences.get ChromeKey with
            | Some value -> value.Equals("system", System.StringComparison.OrdinalIgnoreCase)
            | None -> false
            
        this.WindowDecorations <- WindowDecorations.Full
        this.ExtendClientAreaToDecorationsHint <- not useSystemChrome

    member private this.InitializeComponent() =
        AvaloniaXamlLoader.Load(this)