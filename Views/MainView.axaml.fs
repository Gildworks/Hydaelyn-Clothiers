namespace Hydaelyn_Clothiers.Views

open Avalonia
open Avalonia.Controls
open Avalonia.Controls.Primitives
open Avalonia.Input
open Avalonia.Interactivity
open Avalonia.Markup.Xaml

type MainView () as this = 
    inherit UserControl ()
    
    let mutable holdingCtrl : bool = false //Gonna use ctrl/cmd as a modifier key for a bunch of stuff.

    do 
        this.InitializeComponent()
        this.Loaded.Add(fun _ ->
            match this.FindControl<Grid>("ContentArea") with
            | null -> ()
            | contentArea -> RenderPane.referenceVisual <- Some (contentArea :> Visual)
            
            //This is how I intend to change the selected tool on the new tool strip
            let assignTool (name: string) (tool: string) =
                match this.FindControl<ToggleButton>(name) with
                | null -> ()
                | button ->
                    button.AddHandler(
                        InputElement.PointerPressedEvent,
                        (fun _ (e: PointerPressedEventArgs) ->
                            let props = e.GetCurrentPoint(button).Properties
                            if props.IsRightButtonPressed then
                                CameraState.setTool "Right" tool
                                e.Handled <- true
                            elif props.IsLeftButtonPressed then
                                CameraState.setTool "Left" tool
                        ),
                        RoutingStrategies.Tunnel
                    )
            assignTool "ToolOrbit" CameraState.Orbit
            assignTool "ToolPan" CameraState.Pan
            assignTool "ToolZoom" CameraState.Zoom
            
            match this.FindControl<Button>("ThemeToggle") with
            | null -> ()
            | themeToggle ->
                themeToggle.AddHandler(
                    InputElement.PointerPressedEvent,
                    (fun _ (e: PointerPressedEventArgs) ->
                        holdingCtrl <- e.KeyModifiers.HasFlag KeyModifiers.Control
                    ),
                    RoutingStrategies.Tunnel
                )
                themeToggle.Click.Add(fun _ ->
                    if holdingCtrl then ThemeService.followsSystem () else ThemeService.toggle ()
                    holdingCtrl <- false
                )
            )

    member private this.InitializeComponent() =
        AvaloniaXamlLoader.Load(this)

