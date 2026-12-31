namespace Hydaelyn_Clothiers.ViewModels

open Avalonia.Media.Imaging

open GearItemService

open Hydaelyn_Clothiers.Services
open Hydaelyn_Clothiers.Services.EquipSlot
open Hydaelyn_Clothiers.Services.Stains
open Hydaelyn_Clothiers.Services.CharacterService

open Serilog

open System
open System.ComponentModel
open System.Threading.Tasks
open System.Windows.Input

//Collapsing the slots into a single view model so I can make a single change instead of hand coding every block.

type GearItemViewModel(item: GearItem, isEquipped: bool) =
    let mutable equipped = isEquipped
    let propertyChanged = Event<PropertyChangedEventHandler, PropertyChangedEventArgs>()
    new(item: GearItem) = GearItemViewModel(item, false)
    
    member _.Source = item
    member _.Name = item.Item.Name
    member _.Icon : Task<Bitmap | null> = item.Icon
    member _.Rarity = item.Rarity
    member _.RarityName = string item.Rarity
    member this.IsEquipped
        with get() = equipped
        and set (v: bool) =
            if v <> equipped then
                equipped <- v
                propertyChanged.Trigger(this, PropertyChangedEventArgs(nameof this.IsEquipped))
                
    interface INotifyPropertyChanged with
        [<CLIEvent>]
        member _.PropertyChanged = propertyChanged.Publish
        
        
    member _.LevelText = $"iLvl {item.ItemLevel} · Lvl {item.CharacterLevel}"
    member _.SourceText =
        match item.CraftingDetails with
        | recipe :: _ -> $"Crafted · {Jobs.displayName recipe.Job} {recipe.RecipeLevel}"
        | [] -> "Not Crafted"
    
    member val VariantCount = List.length (variantsOf item)
    member this.HasVariants = this.VariantCount > 1
    override this.ToString() = item.Item.Name
    
    
type ISlotHost =
    abstract Items : GearItemSlot -> string -> GearItem list
    abstract RemoveTo : GearItemSlot -> GearItem
    abstract SlotChanged : unit -> unit
    abstract SlotActivated : GearItemSlot -> unit
    abstract IsActiveSlot : GearItemSlot -> bool
    
    
type SlotViewModel(host: ISlotHost,
                   slot: GearItemSlot,
                   label: string,
                   gearChanged: string,
                   dyeChanged: int -> string) as this =
    inherit ViewModelBase()
    
    let character = CharacterState.character
    let mutable expanded : bool = false
    let mutable items : GearItem list = List.empty
    let mutable search : string = String.Empty
    let mutable blockedBy : string option = None
    
    let equipped () =
        match character.GetGearSlot slot with
        | Some worn -> Some worn.Item
        | None -> None
        
    let mutable cached : GearItemViewModel list option = None
    
    let wrapped () =
        match cached with
        | Some built -> built
        | None ->
            let wornItem = equipped () |> Option.map (fun i -> i.Item)
            let built =
                items
                |> List.map (fun item ->
                    let isWorn =
                        match wornItem with
                        | Some worn -> obj.ReferenceEquals(item.Item, worn)
                        | None -> false
                    GearItemViewModel(item, isWorn)
                )
            cached <- Some built
            built
            
    let invalidate () = cached <- None
    
    let markWorn () =
        match cached with
        | None -> ()
        | Some built ->
            let wornItem = equipped () |> Option.map _.Item
            for row in built do
                row.IsEquipped <-
                    match wornItem with
                    | Some worn -> obj.ReferenceEquals(row.Source.Item, worn)
                    | None -> false
    
    member _.Slot = slot
    member _.Label = label
    member _.Title = label
    member _.BlockedBy = blockedBy |> Option.defaultValue String.Empty
    member _.IsLocked = blockedBy.IsSome
    member _.IsEnabled = blockedBy.IsNone
    
    member private this.RaiseLock() =
        for name in
            [
                nameof this.BlockedBy; nameof this.IsLocked; nameof this.IsEnabled
            ]
            do
                this.RaisePropertyChanged(name)
                
    member internal this.Lock (blocker: string) =
        if blockedBy <> Some blocker then
            blockedBy <- Some blocker
            this.Remove()
            this.IsExpanded <- false
            this.RaiseLock()
            
    member internal this.Unlock() =
        if blockedBy.IsSome then
            blockedBy <- None
            this.RaiseLock()
            
            
    member _.Items = wrapped ()
    member _.ItemCount = items.Length
    member _.HasSearch = not (String.IsNullOrEmpty search)
    
    member this.Search
        with get() = search
        and set (v: string) =
            let v = if String.IsNullOrEmpty v then String.Empty else v
            if v <> search then
                search <- v
                this.RaisePropertyChanged(nameof this.Search)
                this.RaisePropertyChanged(nameof this.HasSearch)
                this.Refresh()
                
    member this.Refresh() =
        items <- host.Items slot search
        invalidate ()
        this.RaisePropertyChanged(nameof this.Items)
        this.RaisePropertyChanged(nameof this.ItemCount)
        this.RaisePropertyChanged(nameof this.SelectedItem)
        
    
    member _.HasItem = (equipped ()).IsSome
    member _.ItemName =
        equipped ()
        |> Option.map (fun i ->
            i.Item.Name
        )
        |> Option.defaultValue "Empty"
    member _.Icon : Task<Bitmap | null> =
        match equipped () with
        | Some item -> item.Icon
        | None -> Task.FromResult<Bitmap | null>(null)
    member _.Rarity =
        equipped ()
        |> Option.map (fun i ->
            i.Rarity    
        )
        |> Option.defaultValue Rarity.Normal
    member this.SelectedItem
        with get() : GearItemViewModel =
            match equipped () with
            | Some worn ->
                wrapped ()
                |> List.tryFind (fun row -> obj.ReferenceEquals(row.Source.Item, worn.Item))
                |> Option.defaultValue (GearItemViewModel(worn, true))
            | None -> Unchecked.defaultof<GearItemViewModel>
        and set (v: GearItemViewModel) =
            if not (obj.ReferenceEquals(v, null)) && blockedBy.IsNone then
                match equipped () with
                | Some worn when obj.ReferenceEquals(worn.Item, v.Source.Item) -> ()
                | _ -> this.Wear(Some { Item = v.Source; DyeSlot1 = None; DyeSlot2 = None })
                
    
    member private this.Wear (next: CharacterService.DyedGear option) =
        character.SetGearSlot slot next
        this.RaisePropertyChanged(gearChanged)
        markWorn ()
        this.RefreshRow()
        host.SlotChanged()
        
    member this.Remove() =
        let item = host.RemoveTo slot
        this.Wear(if obj.ReferenceEquals(item, null) then None else Some {Item = item; DyeSlot1 = None; DyeSlot2 = None})
        this.Refresh()
        
    member private _.DyeOf (channel: int) : int =
        match character.GetGearSlot slot with
        | Some worn -> (if channel = 1 then worn.DyeSlot1 else worn.DyeSlot2) |> Option.defaultValue StainService.NoDye
        | None -> StainService.NoDye
        
    member private this.SetDye (channel: int) (dye: int)=
        match character.GetGearSlot slot with
        | Some worn when worn.Item.DyeSlots < channel -> ()
        | Some worn ->
            let value = if dye < 0 then None else Some dye
            let updated =
                if channel = 1 then { worn with DyeSlot1 = value }
                else {worn with DyeSlot2 = value }
            character.SetGearSlot slot (Some updated)
            this.RaisePropertyChanged(dyeChanged channel)
            if channel = 1 then
                this.RaisePropertyChanged(nameof this.Dye1)
                this.RaisePropertyChanged(nameof this.Dye1Name)
                this.RaisePropertyChanged(nameof this.Dye1Brush)
            else
                this.RaisePropertyChanged(nameof this.Dye2)
                this.RaisePropertyChanged(nameof this.Dye2Name)
                this.RaisePropertyChanged(nameof this.Dye2Brush)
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
    member this.Dye1Name = StainService.nameOf (this.DyeOf 1)
    member this.Dye2Name = StainService.nameOf (this.DyeOf 2)
    member this.Dye1Brush = StainService.brushOf (this.DyeOf 1)
    member this.Dye2Brush = StainService.brushOf (this.DyeOf 2)
    
    member _.IsActive = host.IsActiveSlot slot
    member _.ActivateCommand : ICommand =
        SimpleCommand(fun _ -> host.SlotActivated slot)
        
    member this.IsExpanded
        with get() = expanded
        and set (v: bool) =
            if v <> expanded then
                expanded <- v
                this.RaisePropertyChanged(nameof this.IsExpanded)
                if v then
                    this.RaisePropertyChanged(nameof this.Items)
                    host.SlotActivated slot
                    
    member private this.RefreshRow() =
        for name in
            [
                nameof this.ItemName; nameof this.Icon; nameof this.HasItem; nameof this.Rarity
                nameof this.EnableDye1; nameof this.EnableDye2
                nameof this.Dye1; nameof this.Dye2
                nameof this.Dye1Name; nameof this.Dye2Name
                nameof this.Dye1Brush; nameof this.Dye2Brush
                nameof this.SelectedItem
            ]
            do
                this.RaisePropertyChanged(name)
                
    member this.RefreshActive() = this.RaisePropertyChanged(nameof this.IsActive)
    member this.Reload() =
        invalidate ()
        this.RaisePropertyChanged(nameof this.Items)
        this.RefreshRow()
        
    member _.ClearSearchCommand : ICommand =
        SimpleCommand(fun _ -> this.Search <- String.Empty)
    member _.ClearCommand : ICommand =
        SimpleCommand(fun _ -> this.Remove())
    member _.ClearDyeCommand : ICommand =
        SimpleCommand(fun param ->
            let channel =
                match param with
                | :? int as n -> Some n
                | :? string as s ->
                    match Int32.TryParse s with
                    | true, n -> Some n
                    | _ -> None
                | _ -> None
            match channel with
            | Some n when n = 1 || n = 2 -> this.SetDye n -1
            | _ -> Log.Error("Dye clear pressed on {Slot} without a channel of 1 or 2, probably my bad, sorry.", slot)
        )