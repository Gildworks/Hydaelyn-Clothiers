namespace Hydaelyn_Clothiers.Views

open Avalonia
open Avalonia.Controls
open Avalonia.Input
open Avalonia.Interactivity
open Avalonia.Markup.Xaml
open Avalonia.Threading
open Avalonia.VisualTree

open Hydaelyn_Clothiers
open Hydaelyn_Clothiers.ViewModels

open System.Collections.Generic
open System.ComponentModel

open Serilog

type GlamourView () as this = 
    inherit UserControl ()

    do 
        this.InitializeComponent()
        this.Loaded.Add(fun _ ->
            match this.DataContext with
            | :? IInitializableViewModel as vm ->
                vm.InitializeAsync() |> Async.StartImmediate
            | _ -> ()
            
            match this.FindControl<ListBox>("WardrobeList") with
            | null -> ()
            | wardrobe ->
                let report () =
                    match this.DataContext with
                    | :? GlamourViewModel as vm -> vm.SetWardrobeWidth wardrobe.Bounds.Width
                    | _ -> ()
                report ()
                wardrobe.PropertyChanged.Add(fun e ->
                    if e.Property = Visual.BoundsProperty then report ()    
                )
                match this.DataContext with
                | :? GlamourViewModel as vm ->
                    let positions = Dictionary<string, Vector>()
                    let shown = ref vm.ActiveSlotLabel
                    let scrollMemory = (vm :> INotifyPropertyChanged).PropertyChanged.Subscribe(fun e ->
                        if e.PropertyName = nameof vm.ActiveSlotLabel && vm.ActiveSlotLabel <> shown.Value then
                            match wardrobe.FindDescendantOfType<ScrollViewer>() with
                            | null -> ()
                            | scroller ->
                                positions[shown.Value] <- scroller.Offset
                                let target =
                                    match positions.TryGetValue vm.ActiveSlotLabel with
                                    | true, offset -> offset
                                    | _ -> Vector.Zero
                                Dispatcher.UIThread.Post((fun () -> scroller.Offset <- target), DispatcherPriority.Background)
                                
                            shown.Value <- vm.ActiveSlotLabel
                    )
                    this.Unloaded.Add(fun _ -> scrollMemory.Dispose())
                | _ -> ()
                wardrobe.AddHandler(
                    InputElement.KeyDownEvent,
                    (fun _ (e: KeyEventArgs) ->
                        match this.ArrowOf e, this.DataContext with
                        | Some (across, down), (:? GlamourViewModel as vm) ->
                            if not wardrobe.IsFocused then wardrobe.Focus() |> ignore
                            match vm.StepWardrobe across down with
                            | Some row -> wardrobe.ScrollIntoView row
                            | None -> ()
                            e.Handled <- true
                        | _ -> ()
                    ),
                    RoutingStrategies.Tunnel
                )
                for name in [ "DyePalette"; "DyePaletteCompact" ] do
                    match this.FindControl<ItemsControl>(name) with
                    | null -> ()
                    | palette -> this.WalkButtons palette "hc-dye-card"
        )
        
    member private _.ArrowOf (e: KeyEventArgs) : (int * int) option =
        if e.KeyModifiers <> KeyModifiers.None then None
        else
            match e.Key with
            | Key.Left -> Some (-1, 0)
            | Key.Right -> Some (1, 0)
            | Key.Up -> Some (0, -1)
            | Key.Down -> Some (0, 1)
            | _ -> None
            
    member private this.WalkButtons (container: Control) (buttonClass: string) =
        container.AddHandler(
            InputElement.KeyDownEvent,
            (fun _ (e: KeyEventArgs) ->
                match this.ArrowOf e, e.Source with
                | Some (across, down), (:? Button as from) when from.Classes.Contains buttonClass ->
                    // Every such button on screen, with where its middle is
                    let placed =
                        container.GetVisualDescendants()
                        |> Seq.choose (fun visual ->
                            match visual with
                            | :? Button as button when button.Classes.Contains buttonClass && button.IsEffectivelyVisible ->
                                let middle = Point(button.Bounds.Width / 2.0, button.Bounds.Height / 2.0)
                                let at = button.TranslatePoint(middle, container)
                                if at.HasValue then Some (button, at.Value) else None
                            | _ -> None)
                        |> List.ofSeq
                    let sameRow (a: Point) (b: Point) = abs (a.Y - b.Y) < from.Bounds.Height / 2.0
                    let ordered =
                        placed |> List.sortWith (fun (_, a) (_, b) ->
                            if sameRow a b then compare a.X b.X else compare a.Y b.Y)
                    match ordered |> List.tryFindIndex (fun (button, _) -> obj.ReferenceEquals(button, from)) with
                    | None -> ()
                    | Some index ->
                        let _, here = ordered[index]
                        let target =
                            if across <> 0 then
                                ordered |> List.tryItem (index + across) |> Option.map fst
                            else
                                let beyond =
                                    ordered
                                    |> List.filter (fun (_, at) ->
                                        not (sameRow at here) && (if down > 0 then at.Y > here.Y else at.Y < here.Y))
                                match beyond with
                                | [] -> None
                                | _ ->
                                    let _, nearest = beyond |> List.minBy (fun (_, at) -> abs (at.Y - here.Y))
                                    beyond
                                    |> List.filter (fun (_, at) -> sameRow at nearest)
                                    |> List.minBy (fun (_, at) -> abs (at.X - here.X))
                                    |> fst
                                    |> Some
                        match target with
                        | Some button ->
                            button.Focus(NavigationMethod.Directional) |> ignore
                            button.BringIntoView()
                            match button.Command with
                            | null -> ()
                            | command ->
                                if command.CanExecute button.CommandParameter then
                                    command.Execute button.CommandParameter
                        | None -> ()
                        e.Handled <- true
                | _ -> ()),
            RoutingStrategies.Tunnel)
        
    member private _.SlotOf (sender: obj) : SlotViewModel option =
        match sender with
        | :? Control as control ->
            match control.DataContext with
            | :? SlotViewModel as slot -> Some slot
            | _ -> None
        | _ -> None
        
    member private _.IsRightClick (e: PointerReleasedEventArgs) =
        e.InitialPressMouseButton = MouseButton.Right
        
    member private this.OnSlotRightClick (sender: obj) (e: PointerReleasedEventArgs) =
        if this.IsRightClick e then
            match this.SlotOf sender with
            | Some slot ->
                slot.Remove()
                e.Handled <- true
            | None -> ()
            
    member private this.OnDyeRightClick (sender: obj) (e: PointerReleasedEventArgs) =
        if this.IsRightClick e then
            match sender with
            | :? Control as control ->
                let channel =
                    match control.Tag with
                    | :? string as tag -> tag
                    | _ -> ""
                match this.SlotOf sender with
                | Some slot when channel <> "" ->
                    slot.ClearDyeCommand.Execute channel
                    e.Handled <- true
                | _ -> ()
            | _ -> ()
            
    member private this.OnChannelRightClick (sender: obj) (e: PointerReleasedEventArgs) =
        if this.IsRightClick e then
            match sender, this.DataContext with
            | :? Control as control, (:? GlamourViewModel as vm) ->
                match control.Tag with
                | :? string as channel ->
                    vm.ClearActiveDyeCommand.Execute channel
                    e.Handled <- true
                | _ -> ()
            | _ -> ()

    member private this.InitializeComponent() =
        AvaloniaXamlLoader.Load(this)