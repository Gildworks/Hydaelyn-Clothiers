namespace Hydaelyn_Clothiers.ViewModels


open Avalonia

open GearFilterService
open GearItemService
open Constants

open Hydaelyn_Clothiers
open Hydaelyn_Clothiers.Services
open Hydaelyn_Clothiers.Services.EquipSlot
open Hydaelyn_Clothiers.Services.CharacterService


open Serilog

open System
open System.Windows.Input
open System.Numerics


type GlamourViewModel(icons: IIconService, crafterLevels: Map<string, int>) as this =
    inherit ViewModelBase()

    // Current character state
    let character = CharacterState.character

    // Filter pane fields
    let mutable isFilterPaneOpen: bool = false
    let mutable isQuickChangePaneOpen: bool = false
    let jobs = JobsViewModel(icons, crafterLevels)
    do
        jobs.SelectionChanged.Add(fun () -> this.ScheduleFilter())

    // Gear cache fields
    // Separate lists for the full fear list and the filtered list
    // This ensures that, when needed, we can ignore the filters (eg default gear)
    let mutable _fullGearList       : GearItem list = List.empty
    let mutable _filteredGearList   : GearItem list = List.empty

    // Filter fields
    let mutable _racialRestrictions     : bool      = false
    let mutable _onlyCrafted            : bool      = false
    let mutable _useProfile             : bool      = false
    let mutable _characterLevel         : int       = 100
    let mutable _itemLevel              : int       = 9999
    
    //Filter debounce so that rapid changes don't flood the system
    let filterDebounce =
        let t = new Timers.Timer(200.0)
        t.AutoReset <- false
        t
    do
        filterDebounce.Elapsed.Add(fun _ ->
            Avalonia.Threading.Dispatcher.UIThread.Post(fun () -> this.ApplyFilters())
        )
        let self = WeakReference<GlamourViewModel>(this)
        GlamourFile.Replaced.Add( fun () ->
            match self.TryGetTarget() with
            | true, vm -> vm.ReloadFromState()
            | _ -> ()
        )


    //Don't reinitialize on view switches, we don't need to keep reloading gear, that's wasteful
    let mutable _initialized : bool = false


    // Internal functions
    
    let belongsIn (slot: GearItemSlot) (item: GearItem) : bool =
        let fits equipSlots = List.contains item.EquipSlot equipSlots
        match slot with
        | GearItemSlot.Head     -> fits GearItemService.Head
        | GearItemSlot.Body     -> fits GearItemService.Body
        | GearItemSlot.Hand     -> fits GearItemService.Gloves
        | GearItemSlot.Legs     -> fits GearItemService.Legs
        | GearItemSlot.Feet     -> fits GearItemService.Feet
        | GearItemSlot.MainHand -> fits GearItemService.MainHand && not (item.Item.Name.Contains("Off Hand"))
        | GearItemSlot.OffHand  -> fits GearItemService.OffHand && not (item.Item.Name.Contains("Main Hand"))
        | GearItemSlot.Ears     -> fits GearItemService.Ears
        | GearItemSlot.Neck     -> fits GearItemService.Neck
        | GearItemSlot.Wrists   -> fits GearItemService.Wrists
        | GearItemSlot.FingerL  -> fits GearItemService.FingerL && item.Item.Name.Contains("Left")
        | GearItemSlot.FingerR  -> fits GearItemService.FingerR && item.Item.Name.Contains("Right")
        | _ -> false
        
    let slotFor (slot: GearItemSlot) (title: string) (gearChanged: string) (dyeChanged: int -> string) (removeTo: unit -> GearItem) =
        GearSlotViewModel(slot, title, gearChanged, dyeChanged, (fun search -> this.SlotList slot search), removeTo)
        
    let armor slot title gearChanged dye1 dye2 =
        slotFor slot title gearChanged (fun channel -> if channel = 1 then dye1 else dye2) (fun () -> this.DefaultGear slot)
        
    let optional slot title name =
        slotFor slot title (cGearChangedPrefix + name) (fun channel -> $"{cDyeChangedPrefix}{name}Slot{channel}")
            (fun () -> Unchecked.defaultof<GearItem>)
            
    let equipment =
        [
            optional GearItemSlot.MainHand "Primary Weapon/Tool" "MainHand"
            armor GearItemSlot.Head "Head" cGearChangeHeadSlot cDyeChangeHeadSlot1 cDyeChangeHeadSlot2
            armor GearItemSlot.Body "Body" cGearChangeBodySlot cDyeChangeBodySlot1 cDyeChangeBodySlot2
            armor GearItemSlot.Hand "Hand" cGearChangeHandSlot cDyeChangeHandSlot1 cDyeChangeHandSlot2
            armor GearItemSlot.Legs "Legs" cGearChangeLegsSlot cDyeChangeLegsSlot1 cDyeChangeLegsSlot2
            armor GearItemSlot.Feet "Feet" cGearChangeFeetSlot cDyeChangeFeetSlot1 cDyeChangeFeetSlot2
        ]

    let accessories =
        [
            optional GearItemSlot.OffHand "Secondary Weapon/Tool" "OffHand"
            optional GearItemSlot.Ears "Earring" "Earring"
            optional GearItemSlot.Neck "Necklace" "Necklace"
            optional GearItemSlot.Wrists "Bracelet" "Bracelet"
            optional GearItemSlot.FingerL "Left Ring" "LRing"
            optional GearItemSlot.FingerR "Right Ring" "RRing"
        ]
        
    let allSlots = equipment @ accessories
    let armorSlots =
        [ GearItemSlot.Head; GearItemSlot.Body; GearItemSlot.Hand; GearItemSlot.Legs; GearItemSlot.Feet ]

    
    // Internal Methods
    
    member private this.WithEquipped (slot: GearItemSlot) (items: GearItem list) : GearItem list =
        match character.GetGearSlot slot with
        | Some worn when not (items |> List.exists (fun i -> obj.ReferenceEquals(i.Item, worn.Item.Item))) ->
            worn.Item :: items
        | _ -> items
        
    member private this.SlotList (slot: GearItemSlot) (search: string) : GearItem list =
        let term = search.ToLowerInvariant()
        _filteredGearList
        |> List.filter (belongsIn slot)
        |> List.filter (fun i -> i.Item.Name.ToLowerInvariant().Contains(term))
        |> this.WithEquipped slot

    // Apply Filters
    member private this.ApplyFilters() =
        //First get any applied filter parameters
        
        // First, we feed the gear list into the filter logic to get the filtered list
        _filteredGearList <-
            FilterGear _fullGearList _racialRestrictions _onlyCrafted _useProfile
                character.GetCharacterRace character.GetCharacterGender
                jobs.SelectedJobs _characterLevel _itemLevel

        // We then use that to populate the per-slot lists
        this.FilteredGear <- _filteredGearList
        for slot in allSlots do
            slot.Refresh()

    member private this.ScheduleFilter() =
        filterDebounce.Stop()
        filterDebounce.Start()

    // Default "Naked" Gear
    // Grabs the default "Naked" gear for the provided slot. Prefers "The Emperor's New [slot]" over SmallClothes
    // Useful to have so that the user can safely remove gear even when filters are applied to the gear lists
    member private this.DefaultGear(slot: GearItemSlot) : GearItem =
        let equipSlot =
            match slot with
            | Head -> GearItemService.Head
            | Body -> GearItemService.Body
            | Hand -> GearItemService.Gloves
            | Legs -> GearItemService.Legs
            | Feet -> GearItemService.Feet
            | MainHand          -> GearItemService.MainHand
            | OffHand           -> GearItemService.OffHand
            | Ears              -> GearItemService.Ears
            | Neck              -> GearItemService.Neck
            | Wrists            -> GearItemService.Wrists
            | FingerL           -> GearItemService.FingerL
            | FingerR           -> GearItemService.FingerR
        let tryGetEmperorsGear = _fullGearList 
                                |> List.filter(fun i -> i.Item.Name.Contains("Emperor's"))
                                |> List.filter (fun i -> List.contains i.EquipSlot equipSlot)
                                |> List.tryHead
        if tryGetEmperorsGear.IsNone then
            let tryGetSmallClothes = _fullGearList
                                        |> List.filter(fun i -> i.Item.Name.Contains("SmallClothes"))
                                        |> List.filter (fun i -> List.contains i.EquipSlot equipSlot)
                                        |> List.tryHead
            tryGetSmallClothes.Value
        else
            tryGetEmperorsGear.Value


    // Initialize the data
    // Populates the gear cache, assigns default gear to empty slots, then applies basic global filters
    member this.InitializeDataAsync =
        async {
            if _initialized then () else
            _initialized <- true            
            try
                let! loadedGear = GetCachedEquipment()
                _fullGearList <- loadedGear
                for slot in allSlots do
                    if List.contains slot.Slot armorSlots && character.GetGearSlot(slot.Slot).IsNone then
                        slot.SelectedItem <- this.DefaultGear(slot.Slot)
                this.ApplyFilters()
            with ex ->
                Log.Fatal("Could not populate equipment list! {Message}", ex.Message)
        }

    // Binding Members
    // These are the actual values that are accessible and editable by the UI

    // Filter pane
    // Simple Boolean Toggle that flips based on if the filter panel is open or not
    member this.IsFilterOpen
        with get() = isFilterPaneOpen
        and set v = this.SetValue(&isFilterPaneOpen, v)
            
    member _.Jobs = jobs            
            
    // Quick Change Pane
    member this.IsQuickChangeOpen
        with get() = isQuickChangePaneOpen
        and set v = this.SetValue(&isQuickChangePaneOpen, v)
            
            
    //===============================================================
    //  Filter Members
    //===============================================================
    
    member this.CharacterLevel
        with get() = _characterLevel
        and set v =
            this.SetValue(&_characterLevel, v)
            this.ApplyFilters()
        
    member this.ItemLevel
        with get() = _itemLevel
        and set v =
            this.SetValue(&_itemLevel, v)
            this.ApplyFilters()
        
    member this.OnlyCrafted
        with get() = _onlyCrafted
        and set v =
            this.SetValue(&_onlyCrafted, v)
            this.ApplyFilters()
        
    member this.ApplyCrafterProfile
        with get() = _useProfile
        and set v =
            this.SetValue(&_useProfile, v)
            this.ApplyFilters()
        
    member this.EnforceRestricts
        with get() = _racialRestrictions
        and set v =
            this.SetValue(&_racialRestrictions, v)
            this.ApplyFilters()


    //===============================================================
    //  Gear Lists
    //===============================================================

    // Filtered Gear
    member this.FilteredGear
        with get() = _filteredGearList
        and set(v) = this.SetValue(&_filteredGearList, v)

    member _.EquipmentSlots : GearSlotViewModel list = equipment
    member _.AccessorySlots : GearSlotViewModel list = accessories


    //===============================================================
    // Commands
    //===============================================================

    // Initialize
    // Initialize the data. Should run when the view loads
    member this.InitializeCommand : ICommand =
        SimpleCommand(fun _ ->
            this.InitializeDataAsync |> Async.StartImmediate
        )


    // Filter Panel Toggle
    // Toggles whether the filter panel is open or closed.
    member val FilterToggleCommand : ICommand =
        SimpleCommand(fun _ ->
            if this.IsQuickChangeOpen then this.IsQuickChangeOpen <- not this.IsQuickChangeOpen
            this.IsFilterOpen <- not this.IsFilterOpen
        )
        
    //Quick Change Panel Toggle
    member val QuickChangeToggleCommand : ICommand =
        SimpleCommand(fun _ ->
            if this.IsFilterOpen then this.IsFilterOpen <- not this.IsFilterOpen
            this.IsQuickChangeOpen <- not this.IsQuickChangeOpen    
        )
        
    member this.ReloadFromState() =
        if not _fullGearList.IsEmpty then
            this.ApplyFilters()
            for slot in allSlots do
                slot.Reload()

    // Make initializable
    interface IInitializableViewModel with
        member _.InitializeAsync (): Async<unit> =
            this.InitializeDataAsync