namespace Hydaelyn_Clothiers.ViewModels


open Avalonia

open GearFilterService
open GearItemService
open Constants

open Hydaelyn_Clothiers
open Hydaelyn_Clothiers.Services
open Hydaelyn_Clothiers.Services.EquipSlot
open Hydaelyn_Clothiers.Services.Models
open Hydaelyn_Clothiers.Services.CharacterService


open Serilog

open System
open System.Windows.Input
open System.Numerics


type GlamourViewModel() as this =
    inherit ViewModelBase()

    // Current character state
    let character = CharacterState.character

    // Filter pane fields
    let mutable isPaneOpen : bool = false
    let mutable filterButtonMargin  : Thickness = Thickness(0)

    // Gear cache fields
    // Separate lists for the full fear list and the filtered list
    // This ensures that, when needed, we can ignore the filters (eg default gear)
    let mutable _fullGearList       : GearItem list = List.empty
    let mutable _filteredGearList   : GearItem list = List.empty

    // Slot-specific gear fields
    // Main Gear
    let mutable _headGear           : GearItem list = List.empty
    let mutable _bodyGear           : GearItem list = List.empty
    let mutable _handGear           : GearItem list = List.empty
    let mutable _legsGear           : GearItem list = List.empty
    let mutable _feetGear           : GearItem list = List.empty

    // Accessories
    let mutable _primaryTools       : GearItem list = List.empty
    let mutable _secondaryTools     : GearItem list = List.empty
    let mutable _earringItems       : GearItem list = List.empty
    let mutable _necklaceItems      : GearItem list = List.empty
    let mutable _braceletItems      : GearItem list = List.empty
    let mutable _leftRingItems      : GearItem list = List.empty
    let mutable _rightRingItems     : GearItem list = List.empty

    // Slot-specific Search Fields
    // Main Gear
    let mutable _headSearch         : string        = String.Empty
    let mutable _bodySearch         : string        = String.Empty
    let mutable _handSearch         : string        = String.Empty
    let mutable _legsSearch         : string        = String.Empty
    let mutable _feetSearch         : string        = String.Empty

    //Accessories


    // Filter fields
    let mutable _racialRestrictions     : bool      = false
    let mutable _onlyCrafted            : bool      = false
    let mutable _useProfile             : bool      = false
    let mutable _filterJobs             : Set<Job>  = Set.empty
    let mutable _characterLevel         : int       = 1
    let mutable _itemLevel              : int       = 9999


    //Don't reinitialize on view switches, we don't need to keep reloading gear, that's wasteful
    let mutable _initialized : bool = false


    // Internal functions

    // Clear Equipment Slot
    let clearEquip (p: obj) =
        match p with
        | :? GearItemSlot as slot ->
            let defaultItem = this.DefaultGear(slot)
            match slot with
            | Head -> this.SelectedHeadItem <- defaultItem
            | Body -> this.SelectedBodyItem <- defaultItem
            | Hand -> this.SelectedHandItem <- defaultItem
            | Legs -> this.SelectedLegsItem <- defaultItem
            | Feet -> this.SelectedFeetItem <- defaultItem
            | MainHand -> this.SelectedPrimaryTool <- defaultItem
            | OffHand -> this.SelectedSecondaryTool <- defaultItem
            | Ears -> this.SelectedEarringItem <- defaultItem
            | Neck -> this.SelectedNecklaceItem <- defaultItem
            | Wrists -> this.SelectedBraceletItem <- defaultItem
            | FingerL -> this.SelectedLeftRingItem <- defaultItem
            | FingerR -> this.SelectedRightRingItem <- defaultItem
        | _ ->
            Log.Error("Clear button pressed, but somehow no slot was provided. Probably a code error.")


    // Internal Methods

    // Apply Filters
    member private this.ApplyFilters() =
        // First, we feed the gear list into the filter logic to get the filtered list
        _filteredGearList <- FilterGear _fullGearList _racialRestrictions _onlyCrafted _useProfile character.GetCharacterRace character.GetCharacterGender _filterJobs _characterLevel _itemLevel

        // We then use that to populate the per-slot lists
        this.FilteredGear <- _filteredGearList
        //Main Gear
        this.HeadGear <- this.FilteredGear |> List.filter(fun i -> List.contains i.EquipSlot GearItemService.Head)
        this.BodyGear <- this.FilteredGear |> List.filter(fun i -> List.contains i.EquipSlot GearItemService.Body)
        this.HandGear <- this.FilteredGear |> List.filter(fun i -> List.contains i.EquipSlot GearItemService.Gloves)
        this.LegsGear <- this.FilteredGear |> List.filter(fun i -> List.contains i.EquipSlot GearItemService.Legs)
        this.FeetGear <- this.FilteredGear |> List.filter(fun i -> List.contains i.EquipSlot GearItemService.Feet)

        // Accessories
        this.PrimaryTool <- this.FilteredGear   |> List.filter(fun i -> List.contains i.EquipSlot GearItemService.MainHand)     |> List.filter(fun i -> not (i.Item.Name.Contains("Off Hand")))
        this.SecondaryTool <- this.FilteredGear |> List.filter(fun i -> List.contains i.EquipSlot GearItemService.OffHand)      |> List.filter(fun i -> not (i.Item.Name.Contains("Main Hand")))
        this.Earrings <- this.FilteredGear      |> List.filter(fun i -> List.contains i.EquipSlot GearItemService.Ears)
        this.Necklace <- this.FilteredGear      |> List.filter(fun i -> List.contains i.EquipSlot GearItemService.Neck)
        this.Bracelets <- this.FilteredGear     |> List.filter(fun i -> List.contains i.EquipSlot GearItemService.Wrists)
        this.LeftRing <- this.FilteredGear      |> List.filter(fun i -> List.contains i.EquipSlot GearItemService.FingerL)      |> List.filter(fun i -> i.Item.Name.Contains("Left"))
        this.RightRing <- this.FilteredGear     |> List.filter(fun i -> List.contains i.EquipSlot GearItemService.FingerR)      |> List.filter(fun i -> i.Item.Name.Contains("Right"))


    // Search Functionality
    member private this.SlotSearch (slot: GearItemSlot) (searchTerm: string) =
        match slot with
        | Head ->
            this.HeadGear <-
                this.FilteredGear
                |> List.filter(fun i -> List.contains i.EquipSlot GearItemService.Head)
                |> List.filter(fun i -> i.Item.Name.ToLowerInvariant().Contains(searchTerm.ToLowerInvariant()))
        | Body ->
            this.BodyGear <-
                this.FilteredGear
                |> List.filter(fun i -> List.contains i.EquipSlot GearItemService.Body)
                |> List.filter(fun i -> i.Item.Name.ToLowerInvariant().Contains(searchTerm.ToLowerInvariant()))
        | Hand ->
            this.HandGear <-
                this.FilteredGear
                |> List.filter(fun i -> List.contains i.EquipSlot GearItemService.Gloves)
                |> List.filter(fun i -> i.Item.Name.ToLowerInvariant().Contains(searchTerm.ToLowerInvariant()))
        | Legs ->
            this.LegsGear <-
                this.FilteredGear
                |> List.filter(fun i -> List.contains i.EquipSlot GearItemService.Legs)
                |> List.filter(fun i -> i.Item.Name.ToLowerInvariant().Contains(searchTerm.ToLowerInvariant()))
        | Feet ->
            this.FeetGear <-
                this.FilteredGear
                |> List.filter(fun i -> List.contains i.EquipSlot GearItemService.Feet)
                |> List.filter(fun i -> i.Item.Name.ToLowerInvariant().Contains(searchTerm.ToLowerInvariant()))
        | MainHand ->
            this.PrimaryTool <-
                this.FilteredGear
                |> List.filter(fun i -> List.contains i.EquipSlot GearItemService.MainHand)
                |> List.filter(fun i -> not (i.Item.Name.Contains("Off Hand")))
                |> List.filter(fun i -> i.Item.Name.ToLowerInvariant().Contains(searchTerm.ToLowerInvariant()))
        | OffHand ->
            this.SecondaryTool <-
                this.FilteredGear
                |> List.filter(fun i -> List.contains i.EquipSlot GearItemService.OffHand)
                |> List.filter(fun i -> not (i.Item.Name.Contains("Main Hand")))
                |> List.filter(fun i -> i.Item.Name.ToLowerInvariant().Contains(searchTerm.ToLowerInvariant()))
        | Ears ->
            this.Earrings <-
                this.FilteredGear
                |> List.filter(fun i -> List.contains i.EquipSlot GearItemService.Ears)
                |> List.filter(fun i -> i.Item.Name.ToLowerInvariant().Contains(searchTerm.ToLowerInvariant()))
        | Neck ->
            this.Necklace <-
                this.FilteredGear
                |> List.filter(fun i -> List.contains i.EquipSlot GearItemService.Neck)
                |> List.filter(fun i -> i.Item.Name.ToLowerInvariant().Contains(searchTerm.ToLowerInvariant()))
        | Wrists ->
            this.Bracelets <-
                this.FilteredGear
                |> List.filter(fun i -> List.contains i.EquipSlot GearItemService.Wrists)
                |> List.filter(fun i -> i.Item.Name.ToLowerInvariant().Contains(searchTerm.ToLowerInvariant()))
        | FingerL ->
            this.LeftRing <-
                this.FilteredGear
                |> List.filter(fun i -> List.contains i.EquipSlot GearItemService.FingerL)
                |> List.filter(fun i -> not (i.Item.Name.Contains("Right")))
                |> List.filter(fun i -> i.Item.Name.ToLowerInvariant().Contains(searchTerm.ToLowerInvariant()))
        | FingerR ->
            this.RightRing <-
                this.FilteredGear
                |> List.filter(fun i -> List.contains i.EquipSlot GearItemService.FingerR)
                |> List.filter(fun i -> not (i.Item.Name.Contains("Left")))
                |> List.filter(fun i -> i.Item.Name.ToLowerInvariant().Contains(searchTerm.ToLowerInvariant()))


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
                let! loadedGear = GetEquipment() |> Async.StartAsTask |> Async.AwaitTask
                _fullGearList <- loadedGear
                if character.GetGearSlot(GearItemSlot.Head).IsNone then
                    this.SelectedHeadItem <- this.DefaultGear(GearItemSlot.Head)
                if character.GetGearSlot(GearItemSlot.Body).IsNone then
                    this.SelectedBodyItem <- this.DefaultGear(GearItemSlot.Body)
                if character.GetGearSlot(GearItemSlot.Hand).IsNone then
                    this.SelectedHandItem <- this.DefaultGear(GearItemSlot.Hand)
                if character.GetGearSlot(GearItemSlot.Legs).IsNone then
                    this.SelectedLegsItem <- this.DefaultGear(GearItemSlot.Legs)
                if character.GetGearSlot(GearItemSlot.Feet).IsNone then
                    this.SelectedFeetItem <- this.DefaultGear(GearItemSlot.Feet)
                if character.GetGearSlot(GearItemSlot.MainHand).IsNone then
                    this.SelectedPrimaryTool <- this.DefaultGear(GearItemSlot.MainHand)
                if character.GetGearSlot(GearItemSlot.OffHand).IsNone then
                    this.SelectedSecondaryTool <- this.DefaultGear(GearItemSlot.OffHand)
                if character.GetGearSlot(GearItemSlot.Ears).IsNone then
                    this.SelectedEarringItem <- this.DefaultGear(GearItemSlot.Ears)
                if character.GetGearSlot(GearItemSlot.Neck).IsNone then
                    this.SelectedNecklaceItem <- this.DefaultGear(GearItemSlot.Neck)
                if character.GetGearSlot(GearItemSlot.Wrists).IsNone then
                    this.SelectedBraceletItem <- this.DefaultGear(GearItemSlot.Wrists)
                if character.GetGearSlot(GearItemSlot.FingerL).IsNone then
                    this.SelectedLeftRingItem <- this.DefaultGear(GearItemSlot.FingerL)
                if character.GetGearSlot(GearItemSlot.FingerR).IsNone then
                    this.SelectedRightRingItem <- this.DefaultGear(GearItemSlot.FingerR)
                this.ApplyFilters()
            with ex ->
                Log.Fatal("Could not populate equipment list! {Message}", ex.Message)
        }

    member this.DyeStringList = cDyeList


    // Binding Members
    // These are the actual values that are accessible and editable by the UI

    // Filter pane
    // Simple Boolean Toggle that flips based on if the filter panel is open or not
    member this.IsFilterOpen
        with get() = isPaneOpen
        and set(v) =
            this.SetValue(&isPaneOpen, v)
            this.FilterButtonMargin <- (if v then Thickness(10) else Thickness(0))


    // Filter Button Margin
    // This needs to change based on whether the pane is open or not.
    // There is probably a better way, but I like the cleanliness of this.
    member this.FilterButtonMargin
        with get() = filterButtonMargin
        and set(v) =
            if v <> filterButtonMargin then
                this.SetValue(&filterButtonMargin, v)


    //===============================================================
    //  Gear Lists
    //===============================================================

    // Filtered Gear
    member this.FilteredGear
        with get() = _filteredGearList
        and set(v) = this.SetValue(&_filteredGearList, v)

    // Head Gear
    member this.HeadGear
        with get() = _headGear
        and private set(v) = this.SetValue(&_headGear, v)
    member this.HeadSearch
        with get() = _headSearch
        and private set(t) = 
            this.SetValue(&_headSearch, t)
            this.SlotSearch Head _headSearch
    member this.EnableHeadDye1
        with get() = this.EnableDyeSlot 1 this.SelectedHeadItem
    member this.EnableHeadDye2
        with get() = this.EnableDyeSlot 2 this.SelectedHeadItem
    
    // Body Gear
    member this.BodyGear
        with get() = _bodyGear
        and private set(v) = this.SetValue(&_bodyGear, v)
    member this.BodySearch
        with get() = _bodySearch
        and private set(t) =
            this.SetValue(&_bodySearch, t)
            this.SlotSearch Body _bodySearch
    member this.EnableBodyDye1
        with get() = this.EnableDyeSlot 1 this.SelectedBodyItem
    member this.EnableBodyDye2
        with get() = this.EnableDyeSlot 2 this.SelectedBodyItem


    // Hand Gear
    member this.HandGear
        with get() = _handGear
        and private set(v) = this.SetValue(&_handGear, v)
    member this.HandSearch
            with get() = _handSearch
            and private set(t) =
                this.SetValue(&_handSearch, t)
                this.SlotSearch Hand _handSearch
    member this.EnableHandDye1
        with get() = this.EnableDyeSlot 1 this.SelectedHandItem
    member this.EnableHandDye2
        with get() = this.EnableDyeSlot 2 this.SelectedHandItem

    // Legs Gear
    member this.LegsGear
        with get() = _legsGear
        and private set(v) = this.SetValue(&_legsGear, v)
    member this.LegsSearch
            with get() = _legsSearch
            and private set(t) =
                this.SetValue(&_legsSearch, t)
                this.SlotSearch Legs _legsSearch
    member this.EnableLegsDye1
        with get() = this.EnableDyeSlot 1 this.SelectedLegsItem
    member this.EnableLegsDye2
        with get() = this.EnableDyeSlot 2 this.SelectedLegsItem

    // Feet Gear
    member this.FeetGear
        with get() = _feetGear
        and private set(v) = this.SetValue(&_feetGear, v)
    member this.FeetSearch
            with get() = _feetSearch
            and private set(t) =
                this.SetValue(&_feetSearch, t)
                this.SlotSearch Feet _feetSearch
    member this.EnableFeetDye1
        with get() = this.EnableDyeSlot 1 this.SelectedFeetItem
    member this.EnableFeetDye2
        with get() = this.EnableDyeSlot 2 this.SelectedFeetItem

    // Primary Tool
    member this.PrimaryTool
        with get() = _primaryTools
        and private set(v) = this.SetValue(&_primaryTools, v)

    // Secondary Tool
    member this.SecondaryTool
        with get() = _secondaryTools
        and private set(v) = this.SetValue(&_secondaryTools, v)

    // Earrings
    member this.Earrings
        with get() = _earringItems
        and private set(v) = this.SetValue(&_earringItems, v)

    // Necklace
    member this.Necklace
        with get() = _necklaceItems
        and private set(v) = this.SetValue(&_necklaceItems, v)

    // Bracelets
    member this.Bracelets
        with get() = _braceletItems
        and private set(v) = this.SetValue(&_braceletItems, v)

    // Left Ring
    member this.LeftRing
        with get() = _leftRingItems
        and private set(v) = this.SetValue(&_leftRingItems, v)

    // Right Ring
    member this.RightRing
        with get() = _rightRingItems
        and private set(v) = this.SetValue(&_rightRingItems, v)


    //===============================================================
    // Selected Items
    //===============================================================

    //============================
    // Helper Methods
    //============================

    member private this.GetSlotItem (slot: GearItemSlot) =
        character.GetGearSlot(slot)
        |> Option.map (fun dg -> dg.Item)
        |> Option.toObj

    member private this.SetSlotItem (slot: GearItemSlot) (prop: string) (v: GearItem) =
        let next : CharacterService.DyedGear option =
            if obj.ReferenceEquals(v, null) then None
            else Some { Item = v; DyeSlot1 = None; DyeSlot2 = None }
        character.SetGearSlot slot next
        this.RaisePropertyChanged(prop)

    member this.EnableDyeSlot (slot: int) (item: GearItem) : bool =
        if obj.ReferenceEquals(item, null) then
            false
        else
            item.DyeSlots >= slot       

    member private this.GetDyeIndex (slot: GearItemSlot) (dye: int) : int =
        match character.GetGearSlot(slot) with
        | Some dg ->
            let dyeOpt = if dye = 1 then dg.DyeSlot1 else dg.DyeSlot2 //May need to expand later if additional dye slots are added
            dyeOpt |> Option.defaultValue -1
        | None -> -1

    member private this.SetDyeIndex (slot: GearItemSlot) (dyeSlot: int) (dye: int) (prop: string) =
        match character.GetGearSlot(slot) with
        | Some dg ->
            let dyeIdx = if dye < 0 then None else Some dye
            let updated =
                if dyeSlot = 1 then { dg with DyeSlot1 = dyeIdx }
                else { dg with DyeSlot2 = dyeIdx} //May need to expand later if additional dye slots are added.
            character.SetGearSlot slot (Some updated)
            this.RaisePropertyChanged(prop)
        | None -> ()


    //============================
    // Main Gear
    //============================

    // Head Gear
    member this.SelectedHeadItem
        with get() = this.GetSlotItem(GearItemSlot.Head)
        and set(v: GearItem) = 
            this.SetSlotItem GearItemSlot.Head "GearChangedHead" v
            this.RaisePropertyChanged(nameof(this.EnableHeadDye1))
            this.RaisePropertyChanged(nameof(this.EnableHeadDye2))
            this.RaisePropertyChanged(nameof(this.SelectedHeadDye1))
            this.RaisePropertyChanged(nameof(this.SelectedHeadDye2))
    member this.SelectedHeadDye1
        with get() = this.GetDyeIndex GearItemSlot.Head 1
        and set(v) = this.SetDyeIndex GearItemSlot.Head 1 v "DyeChanged_HeadSlot1"
    member this.SelectedHeadDye2
        with get() = this.GetDyeIndex GearItemSlot.Head 2
        and set(v) = this.SetDyeIndex GearItemSlot.Head 2 v "DyeChanged_HeadSlot2"

    // Body Gear
    member this.SelectedBodyItem
        with get() = this.GetSlotItem(GearItemSlot.Body)
        and set(v: GearItem) = 
            this.SetSlotItem GearItemSlot.Body "GearChangedBody" v
            this.RaisePropertyChanged(nameof(this.EnableBodyDye1))
            this.RaisePropertyChanged(nameof(this.EnableBodyDye2))
            this.RaisePropertyChanged(nameof(this.SelectedBodyDye1))
            this.RaisePropertyChanged(nameof(this.SelectedBodyDye2))
    member this.SelectedBodyDye1
        with get() = this.GetDyeIndex GearItemSlot.Body 1
        and set(v) = this.SetDyeIndex GearItemSlot.Body 1 v "DyeChanged_BodySlot1"
    member this.SelectedBodyDye2
        with get() = this.GetDyeIndex GearItemSlot.Body 2
        and set(v) = this.SetDyeIndex GearItemSlot.Body 2 v "DyeChanged_BodySlot2"

    // Hand Gear
    member this.SelectedHandItem
        with get() = this.GetSlotItem(GearItemSlot.Hand)
        and set(v: GearItem) = 
            this.SetSlotItem GearItemSlot.Hand "GearChangedHand" v
            this.RaisePropertyChanged(nameof(this.EnableHandDye1))
            this.RaisePropertyChanged(nameof(this.EnableHandDye2))
            this.RaisePropertyChanged(nameof(this.SelectedHandDye1))
            this.RaisePropertyChanged(nameof(this.SelectedHandDye2))
    member this.SelectedHandDye1
        with get() = this.GetDyeIndex GearItemSlot.Hand 1
        and set(v) = this.SetDyeIndex GearItemSlot.Hand 1 v "DyeChanged_HandSlot1"
    member this.SelectedHandDye2
        with get() = this.GetDyeIndex GearItemSlot.Hand 2
        and set(v) = this.SetDyeIndex GearItemSlot.Hand 2 v "DyeChanged_HandSlot2"

    // Legs Gear
    member this.SelectedLegsItem
        with get() = this.GetSlotItem(GearItemSlot.Legs)
        and set(v: GearItem) = 
            this.SetSlotItem GearItemSlot.Legs "GearChangedLegs" v
            this.RaisePropertyChanged(nameof(this.EnableLegsDye1))
            this.RaisePropertyChanged(nameof(this.EnableLegsDye2))
            this.RaisePropertyChanged(nameof(this.SelectedLegsDye1))
            this.RaisePropertyChanged(nameof(this.SelectedLegsDye2))
    member this.SelectedLegsDye1
        with get() = this.GetDyeIndex GearItemSlot.Legs 1
        and set(v) = this.SetDyeIndex GearItemSlot.Legs 1 v "DyeChanged_LegsSlot1"
    member this.SelectedLegsDye2
        with get() = this.GetDyeIndex GearItemSlot.Legs 2
        and set(v) = this.SetDyeIndex GearItemSlot.Legs 2 v "DyeChanged_LegsSlot2"

    // Feet Gear
    member this.SelectedFeetItem
        with get() = this.GetSlotItem(GearItemSlot.Feet)
        and set(v: GearItem) = 
            this.SetSlotItem GearItemSlot.Feet "GearChangedFeet" v
            this.RaisePropertyChanged(nameof(this.EnableFeetDye1))
            this.RaisePropertyChanged(nameof(this.EnableFeetDye2))
            this.RaisePropertyChanged(nameof(this.SelectedFeetDye1))
            this.RaisePropertyChanged(nameof(this.SelectedFeetDye2))
    member this.SelectedFeetDye1
        with get() = this.GetDyeIndex GearItemSlot.Feet 1
        and set(v) = this.SetDyeIndex GearItemSlot.Feet 1 v "DyeChanged_FeetSlot1"
    member this.SelectedFeetDye2
        with get() = this.GetDyeIndex GearItemSlot.Feet 2
        and set(v) = this.SetDyeIndex GearItemSlot.Feet 2 v "DyeChanged_FeetSlot2"


    //============================
    // Accessories
    //============================

    // Primary Tool
    member this.SelectedPrimaryTool
        with get() = this.GetSlotItem(GearItemSlot.MainHand)
        and set(v: GearItem) = this.SetSlotItem GearItemSlot.MainHand "GearChangedMainHand" v

    // Secondary Tool
    member this.SelectedSecondaryTool
        with get() = this.GetSlotItem(GearItemSlot.OffHand)
        and set(v: GearItem) = this.SetSlotItem GearItemSlot.OffHand "GearChangedOffHand" v

    // Earring Item
    member this.SelectedEarringItem
        with get() = this.GetSlotItem(GearItemSlot.Ears)
        and set(v: GearItem) = this.SetSlotItem GearItemSlot.Ears "GearChangedEarring" v

    // Necklace Item
    member this.SelectedNecklaceItem
        with get() = this.GetSlotItem(GearItemSlot.Neck)
        and set(v: GearItem) = this.SetSlotItem GearItemSlot.Neck "GearChangedNecklace" v

    // Bracelet Item
    member this.SelectedBraceletItem
        with get() = this.GetSlotItem(GearItemSlot.Wrists)
        and set(v: GearItem) = this.SetSlotItem GearItemSlot.Wrists "GearChangedBracelet" v

    // Left Ring Item
    member this.SelectedLeftRingItem
        with get() = this.GetSlotItem(GearItemSlot.FingerL)
        and set(v: GearItem) = this.SetSlotItem GearItemSlot.FingerL "GearChangedLRing" v

    // Right Ring Item
    member this.SelectedRightRingItem
        with get() = this.GetSlotItem(GearItemSlot.FingerR)
        and set(v: GearItem) = this.SetSlotItem GearItemSlot.FingerR "GearChangedRRing" v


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
            this.IsFilterOpen <- not this.IsFilterOpen
        )


    // Clear Slot
    // Removes the currently selected item, replacing it with the default for that slot
    member val ClearSlotCommand : ICommand =
        SimpleCommand(clearEquip) :> ICommand

    // Make initializable
    interface IInitializableViewModel with
        member _.InitializeAsync (): Async<unit> =
            this.InitializeDataAsync