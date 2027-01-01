namespace Hydaelyn_Clothiers.Views

open Avalonia
open Avalonia.Controls
open Avalonia.Controls.Primitives
open Avalonia.Input
open Avalonia.Interactivity
open Avalonia.Markup.Xaml

open Hydaelyn_Clothiers.ViewModels

type MainView () as this = 
    inherit UserControl ()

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
            
            let clickOrCtrlClick (name: string) (onClick: unit -> unit) (onCtrlClick: unit -> unit) =
                match this.FindControl<Button>(name) with
                | null -> ()
                | button ->
                    let ctrlHeld = ref false
                    button.AddHandler(
                        InputElement.PointerPressedEvent,
                        (fun _ (e: PointerPressedEventArgs) ->
                            ctrlHeld.Value <- e.KeyModifiers.HasFlag KeyModifiers.Control
                        ), RoutingStrategies.Tunnel
                    )
                    button.Click.Add(fun _ ->
                        if ctrlHeld.Value then onCtrlClick () else onClick ()
                        ctrlHeld.Value <- false
                    )
            clickOrCtrlClick "ThemeToggle" ThemeService.toggle ThemeService.followsSystem
            
            match this.FindControl<Thumb>("PaneEdge"), this.DataContext with
            | null, _ -> ()
            | edge, (:? MainViewModel as vm) ->
                edge.DragDelta.Add(fun e -> vm.Sidebar.PaneWidth <- vm.Sidebar.PaneWidth + e.Vector.X)
                edge.DragCompleted.Add(fun _ -> vm.Sidebar.KeepWidth())
            | _ -> ()
            
            clickOrCtrlClick "RendererRecovery"
                (fun () -> UIEvents.publish Constants.cRendererRebuild)
                (fun () -> UIEvents.publish Constants.cRendererReinitialize)
        )

    member private this.InitializeComponent() =
        AvaloniaXamlLoader.Load(this)

