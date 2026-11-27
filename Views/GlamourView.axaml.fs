namespace Hydaelyn_Clothiers.Views

open Avalonia
open Avalonia.Controls
open Avalonia.Input
open Avalonia.Interactivity
open Avalonia.Markup.Xaml

open Hydaelyn_Clothiers
open Hydaelyn_Clothiers.ViewModels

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
        )
        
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