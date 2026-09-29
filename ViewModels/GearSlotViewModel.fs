namespace Hydaelyn_Clothiers.ViewModels

open Constants
open GearItemService

open Hydaelyn_Clothiers.Services.EquipSlot
open Hydaelyn_Clothiers.Services.CharacterService

open Serilog

open System
open System.Windows.Input


type GearSlotViewModel(slot: GearItemSlot,
                       title: string,
                       gearChanged: string,
                       dyeChanged: int -> string,
                       listFor: string -> GearItem list,
                       removeTo: unit -> GearItem,
                       changed: unit -> unit) as this =
    inherit ViewModelBase()
    
    let character = CharacterState.character
    let mutable items : GearItem list = List.Empty
    let mutable search : string = String.Empty
    let mutable blockedBy: string option = None
    
    member _.Slot = slot
    member _.Title = title
    member _.DyeList = cDyeList
    
    member _.BlockedBy = blockedBy |> Option.defaultValue ""
    member _.IsLocked = blockedBy.IsSome
    member _.IsEnabled = blockedBy.IsNone
    
    member private this.RaiseLock() =
        for name in [ nameof this.BlockedBy; nameof this.IsLocked; nameof this.IsEnabled ] do
            this.RaisePropertyChanged(name)
            
    member internal this.Lock (blocker: string) =
        if blockedBy <> Some blocker then
            blockedBy <- Some blocker
            this.Remove()
            this.RaiseLock()
            
    member internal this.Unlock() =
        if blockedBy.IsSome then
            blockedBy <- None
            this.RaiseLock()
    
    member this.Items
        with get() = items
        and private set (v: GearItem list) =
            this.SetValue(&items, v)
            this.RaisePropertyChanged(nameof this.ItemCount)
            
    member _.ItemCount = items.Length
    
    member this.Search
        with get() = search
        and set (v: string) =
            let v = if String.IsNullOrEmpty v then String.Empty else v
            if v <> search then
                search <- v
                this.RaisePropertyChanged(nameof this.Search)
                this.Refresh()
                
    member this.Refresh() =
        this.Items <- listFor search
        this.RaisePropertyChanged(nameof this.SelectedItem)
    
    member this.SelectedItem
        with get() : GearItem =
            match character.GetGearSlot slot with
            | Some worn -> worn.Item
            | None -> Unchecked.defaultof<GearItem>
        and set (v: GearItem) =
            if not (obj.ReferenceEquals(v, null)) && blockedBy.IsNone then
                match character.GetGearSlot slot with
                | Some worn when obj.ReferenceEquals(worn.Item.Item, v.Item) -> ()
                | _ -> this.Wear(Some { Item = v; DyeSlot1 = None; DyeSlot2 = None })

    member private this.Wear (next: CharacterService.DyedGear option) =
        character.SetGearSlot slot next
        this.RaisePropertyChanged(gearChanged)
        this.RaiseDyes()
        changed ()
                
    member this.Remove() =
        let item = removeTo ()
        this.Wear(if obj.ReferenceEquals(item, null) then None else Some { Item = item; DyeSlot1 = None; DyeSlot2 = None })
        this.Refresh()
        
        
    member private _.DyeOf (channel: int) : int =
        match character.GetGearSlot slot with
        | Some worn -> (if channel = 1 then worn.DyeSlot1 else worn.DyeSlot2) |> Option.defaultValue -1
        | None -> -1
        
    member private this.SetDye (channel: int) (dye: int) =
        match character.GetGearSlot slot with
        | Some worn ->
            let value = if dye < 0 then None else Some dye
            let updated =
                if channel = 1 then { worn with DyeSlot1 = value }
                else { worn with DyeSlot2 = value }
            character.SetGearSlot slot (Some updated)
            this.RaisePropertyChanged(dyeChanged channel)
            this.RaisePropertyChanged(if channel = 1 then nameof this.Dye1 else nameof this.Dye2)
        | None -> ()
        
    member private _.CanDye (channel: int) : bool =
        match character.GetGearSlot slot with
        | Some worn -> worn.Item.DyeSlots >= channel
        | None -> false
        
    member this.Dye1
        with get() = this.DyeOf 1
        and set (v: int) = this.SetDye 1 v
        
    member this.Dye2
        with get() = this.DyeOf 2
        and set (v: int) = this.SetDye 2 v
        
    member this.EnableDye1 = this.CanDye 1
    member this.EnableDye2 = this.CanDye 2
    
    member private this.RaiseDyes() =
        for name in
            [
                nameof this.EnableDye1; nameof this.EnableDye2; nameof this.Dye1; nameof this.Dye2
            ] do
                this.RaisePropertyChanged(name)
                
    member this.Reload() =
        this.RaisePropertyChanged(nameof this.SelectedItem)
        this.RaiseDyes()
        
        
    member val ClearSearchCommand : ICommand =
        SimpleCommand(fun _ -> this.Search <- String.Empty) :> ICommand
        
    member val RemoveCommand : ICommand =
        SimpleCommand(fun _ -> this.Remove()) :> ICommand
        
    member val ClearDyeCommand : ICommand =
        SimpleCommand(fun parameter ->
            let channel =
                match parameter with
                | :? int as n -> Some n
                | :? string as s ->
                    match Int32.TryParse s with
                    | true, n -> Some n
                    | _ -> None
                | _ -> None
            match channel with
            | Some n when n = 1 || n = 2 -> this.SetDye n (-1)
            | _ -> Log.Error("Dye clear pressed on {Slot} with an invalid channel number.", slot)
        ) :> ICommand