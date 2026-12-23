namespace Hydaelyn_Clothiers.ViewModels


open Avalonia.Media

open GearFilterService
open GearItemService
open Constants

open Hydaelyn_Clothiers
open Hydaelyn_Clothiers.Services
open Hydaelyn_Clothiers.Services.CharacterService
open Hydaelyn_Clothiers.Services.EquipSlot
open Hydaelyn_Clothiers.Services.Stains

open Serilog

open System
open System.Windows.Input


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
        UIEvents.Raised.Add(fun name ->
            match name with
            | name when name = Constants.cCharacterChangedIdentity ->
                match self.TryGetTarget() with
                | true, vm -> vm.ScheduleFilter()
                | _ -> ()
            | "GlamourDensityChanged" ->
                match self.TryGetTarget() with
                | true, vm -> vm.RefreshDensity()
                | _ -> ()
            | _ -> ()
        )


    //Don't reinitialize on view switches, we don't need to keep reloading gear, that's wasteful
    let mutable _initialized : bool = false


    // Internal functions
    
    let belongsIn (slot: GearItemSlot) (item: GearItem) : bool =
        let fits = Set.contains slot (GearItemService.slotsOccupiedBy item)
        match slot with
        | GearItemSlot.MainHand -> fits && not (item.Item.Name.Contains("Off Hand"))
        | GearItemSlot.OffHand  -> fits && not (item.Item.Name.Contains("Main Hand"))
        | GearItemSlot.FingerL  -> fits && item.Item.Name.Contains("Left")
        | GearItemSlot.FingerR  -> fits && item.Item.Name.Contains("Right")
        | _ -> fits
        
    let slotName (slot: GearItemSlot) =
        match slot with
        | GearItemSlot.Head     -> "Head"
        | GearItemSlot.Body     -> "Body"
        | GearItemSlot.Hand     -> "Hand"
        | GearItemSlot.Legs     -> "Legs"
        | GearItemSlot.Feet     -> "Feet"
        | GearItemSlot.MainHand -> "MainHand"
        | GearItemSlot.OffHand  -> "OffHand"
        | GearItemSlot.Ears     -> "Earring"
        | GearItemSlot.Neck     -> "Necklace"
        | GearItemSlot.Wrists   -> "Bracelet"
        | GearItemSlot.FingerL  -> "LRing"
        | GearItemSlot.FingerR  -> "RRing"
        | _                     -> "Unknown"
        
    let gearEvent = SlotEvents.gearEvent
    let dyeEvent = SlotEvents.dyeEvent
    
    let armorSlots =
        [ GearItemSlot.Head; GearItemSlot.Body; GearItemSlot.Hand; GearItemSlot.Legs; GearItemSlot.Feet ]
    let mutable equipmentSlots : SlotViewModel list = []
    let mutable accessorySlots : SlotViewModel list = []
    let mutable allSlots : SlotViewModel list = []
    
    let mutable activeSlot : GearItemSlot option = None
    let mutable activeDyeChannel = 1
    let mutable dyeGroups : StainGroup list = []
    let mutable wardrobeColumns = 2
    let mutable wardrobeRows : (GearItemViewModel list * int * GearItemViewModel list list) option = None
    let mutable similarOf : GearItemViewModel option = None
    let mutable similarItems : GearItemViewModel list = []
        
    let mutable reconciling = false

    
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
        this.RaisePropertyChanged(nameof this.ActiveFilterCount)
        this.RaisePropertyChanged(nameof this.ActiveFilterLabel)

        // We then use that to populate the per-slot lists
        this.FilteredGear <- _filteredGearList
        for slot in allSlots do
            slot.Refresh()
        this.RefreshWardrobe()
        
    member private this.SortGearItems() =
        this.FilteredGear <- _filteredGearList
        for slot in allSlots do
            slot.Refresh()
        this.RefreshWardrobe()

    member internal this.ScheduleFilter() =
        filterDebounce.Stop()
        filterDebounce.Start()
        
    member internal this.ReconcileCoverage() =
        if not reconciling then
            reconciling <- true
            try
                let coveredBy =
                    this.AllSlots
                    |> List.choose (fun source ->
                        match character.GetGearSlot source.Slot with
                        | Some worn ->
                            let covered = GearItemService.slotsBlockedBy worn.Item
                            if Set.isEmpty covered then None else Some (source, worn.Item.Item.Name, covered)
                        | None -> None
                    )
                let blockerOf (slot: GearItemSlot) =
                    coveredBy
                    |> List.tryPick (fun (source, name, covered) ->
                        if Set.contains slot covered && source.Slot <> slot then Some name else None
                    )
                for target in this.AllSlots do
                    match blockerOf target.Slot with
                    | Some name -> target.Lock name
                    | None -> target.Unlock()
            finally
                reconciling <- false
            this.RefreshDyeStudio()
            this.RefreshWardrobe()

    // Default "Naked" Gear
    // Grabs the default "Naked" gear for the provided slot. Prefers "The Emperor's New [slot]" over SmallClothes
    // Useful to have so that the user can safely remove gear even when filters are applied to the gear lists
    member private this.DefaultGear(slot: GearItemSlot) : GearItem =
        GearFilterService.GetDefaultItem _fullGearList slot
        |> Option.defaultValue Unchecked.defaultof<GearItem>


    // Initialize the data
    // Populates the gear cache, assigns default gear to empty slots, then applies basic global filters
    member this.InitializeDataAsync =
        async {
            if _initialized then () else
            _initialized <- true            
            try
                let! loadedGear = GetCachedEquipment()
                _fullGearList <- loadedGear
                do! StainService.prime ()
                let! groups = StainService.getGroups ()
                dyeGroups <- groups
                this.RaisePropertyChanged(nameof this.DyeGroups)
                
                for slot in this.AllSlots do
                    if List.contains slot.Slot armorSlots && character.GetGearSlot(slot.Slot).IsNone then
                        slot.Remove()
                this.ApplyFilters()
                this.ReconcileCoverage()
                for slot in this.AllSlots do
                    slot.Reload()
                this.RefreshDyeStudio()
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
            
    member _.ActiveFilterCount =
        [
            not (Set.isEmpty jobs.SelectedJobs)
            _characterLevel < 100
            _itemLevel < 9999
            _racialRestrictions
            _onlyCrafted
            _useProfile
        ]
        |> List.filter id
        |> List.length
        
    member this.ActiveFilterLabel =
        match this.ActiveFilterCount with
        | 0 -> "None Active"
        | n -> $"{n} Active"

    //===============================================================
    //  Gear Lists
    //===============================================================
    
    member private this.BuildSlots() =
        if List.isEmpty allSlots then
            let host = this :> ISlotHost
            let slot s label = SlotViewModel(host, s, label, gearEvent s, dyeEvent s)
            equipmentSlots <-
                [
                  slot GearItemSlot.MainHand "Main Hand"
                  slot GearItemSlot.OffHand "Off Hand"
                  slot GearItemSlot.Head "Head"
                  slot GearItemSlot.Body "Body"
                  slot GearItemSlot.Hand "Hands"
                  slot GearItemSlot.Legs "Legs"
                  slot GearItemSlot.Feet "Feet"
                ]
                
            accessorySlots <-
                [
                  slot GearItemSlot.Ears "Earrings"
                  slot GearItemSlot.Neck "Necklace"
                  slot GearItemSlot.Wrists "Bracelets"
                  slot GearItemSlot.FingerR "Right Ring"
                  slot GearItemSlot.FingerL "Left Ring"
                ]
            allSlots <- equipmentSlots @ accessorySlots

    // Filtered Gear
    member this.FilteredGear
        with get() = _filteredGearList
        and set(v) = this.SetValue(&_filteredGearList, v)
        

    member _.EquipmentSlots : SlotViewModel list =
        this.BuildSlots()
        equipmentSlots
        
    member this.WeaponSlots : SlotViewModel list =
        this.BuildSlots()
        equipmentSlots |> List.truncate 2
        
    member this.ArmorSlots : SlotViewModel list =
        this.BuildSlots()
        equipmentSlots |> List.skip 2
        
    member _.AccessorySlots : SlotViewModel list =
        this.BuildSlots()
        accessorySlots
        
    member this.AllSlots : SlotViewModel list =
        this.BuildSlots()
        allSlots
        
    member _.ActiveSlotLabel =
        match activeSlot with
        | Some slot ->
            allSlots
            |> List.tryFind (fun s -> s.Slot = slot)
            |> Option.map (fun s -> s.Label)
            |> Option.defaultValue "Equipment"
        | None -> "Equipment"
        
    interface ISlotHost with
        member this.Items slot search = this.SlotList slot search
        member this.RemoveTo slot =
            if List.contains slot armorSlots then this.DefaultGear slot
            else Unchecked.defaultof<GearItem>
        member this.SlotChanged() = this.ReconcileCoverage()
        member _.IsActiveSlot slot = activeSlot = Some slot
        member this.SlotActivated slot =
            for other: SlotViewModel in this.AllSlots do
                if other.Slot <> slot then other.IsExpanded <- false
            activeSlot <- Some slot
            similarOf <- None
            similarItems <- []
            this.RefreshSimilar()
            this.RaisePropertyChanged(nameof this.ActiveSlotLabel)
            for s: SlotViewModel in this.AllSlots do s.RefreshActive()
            this.RefreshDyeStudio()
            this.RefreshWardrobe()
            
            
    member _.DyeGroups = dyeGroups
    member private this.ActiveSlotModel : SlotViewModel option =
        match activeSlot with
        | Some slot -> this.AllSlots |> List.tryFind (fun s -> s.Slot = slot)
        | None -> None
    
    member this.HasActiveSlot = this.ActiveSlotModel.IsSome
    
    member this.ActiveDyeChannel
        with get () = activeDyeChannel
        and set (value: int) =
            if value <> activeDyeChannel then
                activeDyeChannel <- value
                this.RaisePropertyChanged(nameof this.ActiveDyeChannel)
                this.RaisePropertyChanged(nameof this.IsChannel1Active)
                this.RaisePropertyChanged(nameof this.IsChannel2Active)
                this.RaisePropertyChanged(nameof this.CanApplyDye)
    
    member this.IsChannel1Active = activeDyeChannel = 1
    member this.IsChannel2Active = activeDyeChannel = 2
    member this.CanApplyDye =
        match activeDyeChannel with
        | 1 -> this.EnableChannel1
        | 2 -> this.EnableChannel2
        | _ -> false
    member this.EnableChannel1 =
        this.ActiveSlotModel |> Option.map (fun s -> s.EnableDye1) |> Option.defaultValue false
    member this.EnableChannel2 =
        this.ActiveSlotModel |> Option.map (fun s -> s.EnableDye2) |> Option.defaultValue false
    member this.Channel1Name =
        this.ActiveSlotModel |> Option.map (fun s -> s.Dye1Name) |> Option.defaultValue "No Dye"
    member this.Channel2Name =
        this.ActiveSlotModel |> Option.map (fun s -> s.Dye2Name) |> Option.defaultValue "No Dye"
    member this.Channel1Brush =
        this.ActiveSlotModel |> Option.map (fun s -> s.Dye1Brush) |> Option.defaultValue (Brushes.Transparent :> IBrush)
    member this.Channel2Brush =
        this.ActiveSlotModel |> Option.map (fun s -> s.Dye2Brush) |> Option.defaultValue (Brushes.Transparent :> IBrush)
        
        
    member _.IsSimplified = UiState.isSimplified ()
    member _.IsAdvanced = UiState.isAdvanced ()
    member this.RefreshDensity() =
        this.RaisePropertyChanged(nameof this.IsSimplified)
        this.RaisePropertyChanged(nameof this.IsAdvanced)
    
    member this.WardrobeItems : GearItemViewModel list =
        this.ActiveSlotModel |> Option.map (fun s -> s.Items) |> Option.defaultValue []
    member _.WardrobeColumns = wardrobeColumns
    
    member this.SetWardrobeWidth(width: float) =
        let next = max 1 (int (width/215.0))
        if next <> wardrobeColumns then
            wardrobeColumns <- next
            this.RaisePropertyChanged(nameof this.WardrobeColumns)
            this.RaisePropertyChanged(nameof this.WardrobeRows)
            this.RaisePropertyChanged(nameof this.SimilarRows)
            
    member this.WardrobeRows : GearItemViewModel list list =
        let items = this.WardrobeItems
        match wardrobeRows with
        | Some (source, columns, rows) when obj.ReferenceEquals(source, items) && columns = wardrobeColumns -> rows
        | _ ->
            let rows = items |> List.chunkBySize wardrobeColumns
            wardrobeRows <- Some (items, wardrobeColumns, rows)
            rows
            
    member this.StepWardrobe (columnsAcross: int) (rowsDown: int) : int option =
        match this.ActiveSlotModel with
        | Some slot when slot.IsEnabled ->
            let items = this.WardrobeItems
            let count = List.length items
            if count = 0 then None
            else
                let current = items |> List.tryFindIndex (fun card -> card.IsEquipped)
                let target =
                    match current with
                    | None -> 0
                    | Some index ->
                        let lastRow = (count - 1) / wardrobeColumns
                        let stepped = index + columnsAcross + rowsDown * wardrobeColumns
                        if stepped >= count && rowsDown > 0 && index / wardrobeColumns < lastRow then count - 1
                        else stepped
                if target < 0 || target >= count || Some target = current then None
                else
                    (this.EquipFromWardrobeCommand).Execute(items.[target])
                    Some (target / wardrobeColumns)
        | _ -> None
        
    member this.WardrobeTitle =
        match this.ActiveSlotModel with
        | Some slot -> $"WARDROBE / {slot.Label}"
        | None -> "WARDROBE"
        
    member this.WardrobeCount =
        this.ActiveSlotModel |> Option.map (fun s -> s.ItemCount) |> Option.defaultValue 0
    
    member this.IsActiveSlotEnabled =
        this.ActiveSlotModel |> Option.map (fun s -> s.IsEnabled) |> Option.defaultValue true
        
    member this.ActiveSlotBlockedBy =
        this.ActiveSlotModel |> Option.map (fun s -> s.BlockedBy) |> Option.defaultValue String.Empty
    
    member this.WardrobeSearch
        with get () =
            this.ActiveSlotModel |> Option.map (fun s -> s.Search) |> Option.defaultValue String.Empty
        and set (value: string) =
           match this.ActiveSlotModel with
            | Some slot ->
               slot.Search <- value
               this.RefreshWardrobe()
            | None -> ()
    
    member this.HasWardrobeSearch = not (String.IsNullOrEmpty this.WardrobeSearch)
    
    
    member _.IsSimilarOpen = similarOf.IsSome
    member _.SimilarTitle =
        match similarOf with
        | Some item -> $"SIMILAR TO {item.Name.ToUpperInvariant()}"
        | None -> "SIMILAR"
        
    member _.SimilarCount = List.length similarItems
    member _.SimilarItems : GearItemViewModel list = similarItems
    member this.SimilarRows : GearItemViewModel list list =
        similarItems |> List.chunkBySize wardrobeColumns
        
        
    member this.RefreshSimilar() =
        for name in
            [
                nameof this.IsSimilarOpen; nameof this.SimilarTitle; nameof this.SimilarCount
                nameof this.SimilarItems; nameof this.SimilarRows
            ] do
            this.RaisePropertyChanged(name)
            
    member this.RefreshWardrobe() =
        for name in
            [
                nameof this.WardrobeItems; nameof this.WardrobeRows; nameof this.WardrobeTitle
                nameof this.WardrobeCount; nameof this.WardrobeSearch
                nameof this.HasWardrobeSearch
                nameof this.IsActiveSlotEnabled; nameof this.ActiveSlotBlockedBy
            ] do
            this.RaisePropertyChanged(name)


    //===============================================================
    // Commands
    //===============================================================

    // Initialize
    // Initialize the data. Should run when the view loads
    member this.InitializeCommand : ICommand =
        SimpleCommand(fun _ ->
            this.InitializeDataAsync |> Async.StartImmediate
        )
        
    //Select Dye Channel
    member this.SelectDyeChannelCommand : ICommand =
        SimpleCommand(fun param ->
            match param with
            | :? string as value ->
                match Int32.TryParse value with
                | true, channel -> this.ActiveDyeChannel <- channel
                | _ -> ()
            | _ -> ()
        )
        
    //Apply Dye Command
    member this.ApplyDyeCommand : ICommand =
        SimpleCommand(fun param ->
            match param, this.ActiveSlotModel with
            | (:? Stain as stain), Some slot ->
                if activeDyeChannel = 2 then slot.Dye2 <- stain.Id else slot.Dye1 <- stain.Id
                this.RefreshDyeStudio()
            | _ -> ()
        )
    
    //Clear Active Dye
    member this.ClearActiveDyeCommand : ICommand =
        SimpleCommand(fun param ->
            match param, this.ActiveSlotModel with
            | (:? string as channel), Some slot ->
                slot.ClearDyeCommand.Execute channel
                this.RefreshDyeStudio()
            | _ -> ()
        )
        
    //Refresh Dye Studio
    member this.RefreshDyeStudio() =
        for name in
            [
                nameof this.HasActiveSlot
                nameof this.EnableChannel1; nameof this.EnableChannel2
                nameof this.Channel1Name; nameof this.Channel2Name
                nameof this.Channel1Brush; nameof this.Channel2Brush
                nameof this.CanApplyDye
            ] do
            this.RaisePropertyChanged(name)
            
    //Wardrobe Commands
    member this.ClearWardrobeSearchCommand : ICommand =
        SimpleCommand(fun _ -> this.WardrobeSearch <- String.Empty)
        
    member this.EquipFromWardrobeCommand : ICommand =
        SimpleCommand(fun param ->
            match param, this.ActiveSlotModel with
            | (:? GearItemViewModel as item), Some slot ->
                slot.SelectedItem <- item
                this.RefreshWardrobe()
                this.RefreshDyeStudio()
                if similarOf.IsSome then
                    match similarOf with
                    | Some card -> (this.ShowSimilarCommand).Execute(card)
                    | None -> ()
            | _ -> ()
        )
        
     member this.ShowSimilarCommand : ICommand =
        SimpleCommand(fun param ->
            match param with
            | :? GearItemViewModel as card ->
                let worn =
                    this.ActiveSlotModel
                    |> Option.bind (fun slot ->
                        match character.GetGearSlot slot.Slot with
                        | Some g -> Some g.Item.Item
                        | None -> None
                    )
                similarOf <- Some card
                similarItems <-
                    GearItemService.variantsOf card.Source
                    |> List.map (fun item ->
                        let isWorn =
                            match worn with
                            | Some w -> obj.ReferenceEquals(item.Item, w)
                            | None -> false
                        GearItemViewModel(item, isWorn)
                    )
                this.RefreshSimilar()
            | _ -> ()
        )
        
    member this.CloseSimilarCommand : ICommand =
        SimpleCommand(fun _ ->
            similarOf <- None
            similarItems <- []
            this.RefreshSimilar()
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
        
    //Sort Time!
    
    //Alphabetic Ascending (A-Z)
    member val SortAlphabeticAscending : ICommand =
        SimpleCommand(fun _ ->
            _filteredGearList <- SortAlphaAsc _filteredGearList
            this.SortGearItems()
        )
    
    //Alphabetic Descending (Z-A)
    member val SortAlphabeticDescending : ICommand =
        SimpleCommand(fun _ ->
            _filteredGearList <- SortAlphaDesc _filteredGearList
            this.SortGearItems()
        )
        
    //Character Level Ascending
    member val SortCharacterAscending : ICommand =
        SimpleCommand(fun _ ->
            _filteredGearList <- SortCharLevelAsc _filteredGearList
            this.SortGearItems()
        )
        
    //Character Level Descending
    member val SortCharacterDescending : ICommand =
        SimpleCommand(fun _ ->
            _filteredGearList <- SortCharLevelDesc _filteredGearList
            this.SortGearItems()
        )
        
    //Item Level Ascending
    member val SortItemLevelAscending : ICommand =
        SimpleCommand(fun _ ->
            _filteredGearList <- SortItemLevelAsc _filteredGearList
            this.SortGearItems()
        )
    
    //Item Level Descending
    member val SortItemLevelDescending : ICommand =
        SimpleCommand(fun _ ->
            _filteredGearList <- SortItemLevelDesc _filteredGearList
            this.SortGearItems()
        )
    
    //Rarity Ascending
    member val SortRarityAscending : ICommand =
        SimpleCommand(fun _ ->
            _filteredGearList <- SortRarityAsc _filteredGearList
            this.SortGearItems()
        )
        
    //Rarity Descending
    member val SortRarityDescending : ICommand =
        SimpleCommand(fun _ ->
            _filteredGearList <- SortRarityDesc _filteredGearList
            this.SortGearItems()
        )
        
    member this.ResetSlots() =
        for slot in this.AllSlots do
            slot.Unlock()
            slot.Remove()
        this.ReconcileCoverage()
        
    member this.ReloadFromState() =
        if not _fullGearList.IsEmpty then
            this.ApplyFilters()
            for slot in allSlots do
                slot.Reload()
            this.ReconcileCoverage()

    // Make initializable
    interface IInitializableViewModel with
        member _.InitializeAsync (): Async<unit> =
            this.InitializeDataAsync