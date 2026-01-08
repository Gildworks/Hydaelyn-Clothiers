namespace Hydaelyn_Clothiers.ViewModels


open Avalonia

open CharacterService
open GearFilterService
open GearItemService
open GetPaths

open Hydaelyn_Clothiers
open Hydaelyn_Clothiers.Services
open Hydaelyn_Clothiers.Services.EquipSlot
open Hydaelyn_Clothiers.Services.Models

open Serilog

open System
open System.Windows.Input
open System.Numerics


type GlamourViewModel() as this =
    inherit ViewModelBase()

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

    // Slot-specific Search Fields
    // Main Gear
    let mutable _headSearch         : string        = String.Empty
    let mutable _bodySearch         : string        = String.Empty
    let mutable _handSearch         : string        = String.Empty
    let mutable _legsSearch         : string        = String.Empty
    let mutable _feetSearch         : string        = String.Empty

    // Accessories
    let mutable _primaryTools       : GearItem list = List.empty
    let mutable _secondaryTools     : GearItem list = List.empty
    let mutable _earringItems       : GearItem list = List.empty
    let mutable _necklaceItems      : GearItem list = List.empty
    let mutable _braceletItems      : GearItem list = List.empty
    let mutable _leftRingItems      : GearItem list = List.empty
    let mutable _rightRingItems     : GearItem list = List.empty


    // Filter fields
    let mutable _racialRestrictions     : bool      = false
    let mutable _onlyCrafted            : bool      = false
    let mutable _useProfile             : bool      = false
    let mutable _filterJobs             : Set<Job>  = Set.empty
    let mutable _characterLevel         : int       = 1
    let mutable _itemLevel              : int       = 9999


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
        _filteredGearList <- FilterGear _fullGearList _racialRestrictions _onlyCrafted _useProfile _currentRace _currentGender _filterJobs _characterLevel _itemLevel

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
            try
                let! loadedGear = GetEquipment() |> Async.StartAsTask |> Async.AwaitTask
                _fullGearList <- loadedGear
                if _currentHeadGear.IsNone then
                    this.SelectedHeadItem <- this.DefaultGear(GearItemSlot.Head)
                if _currentBodyGear.IsNone then
                    this.SelectedBodyItem <- this.DefaultGear(GearItemSlot.Body)
                if _currentHandGear.IsNone then
                    this.SelectedHandItem <- this.DefaultGear(GearItemSlot.Hand)
                if _currentLegsGear.IsNone then
                    this.SelectedLegsItem <- this.DefaultGear(GearItemSlot.Legs)
                if _currentFeetGear.IsNone then
                    this.SelectedFeetItem <- this.DefaultGear(GearItemSlot.Feet)
                if _currentPrimaryTool.IsNone then
                    this.SelectedPrimaryTool <- this.DefaultGear(GearItemSlot.MainHand)
                if _currentSecondaryTool.IsNone then
                    this.SelectedSecondaryTool <- this.DefaultGear(GearItemSlot.OffHand)
                if _currentEarringItem.IsNone then
                    this.SelectedEarringItem <- this.DefaultGear(GearItemSlot.Ears)
                if _currentNecklaceItem.IsNone then
                    this.SelectedNecklaceItem <- this.DefaultGear(GearItemSlot.Neck)
                if _currentBraceletItem.IsNone then
                    this.SelectedBraceletItem <- this.DefaultGear(GearItemSlot.Wrists)
                if _currentLeftRingItem.IsNone then
                    this.SelectedLeftRingItem <- this.DefaultGear(GearItemSlot.FingerL)
                if _currentRightRingItem.IsNone then
                    this.SelectedRightRingItem <- this.DefaultGear(GearItemSlot.FingerR)
                this.ApplyFilters()
            with ex ->
                Log.Fatal("Could not populate equipment list! {Message}", ex.Message)
        }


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

    //Gear Lists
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
    
    // Body Gear
    member this.BodyGear
        with get() = _bodyGear
        and private set(v) = this.SetValue(&_bodyGear, v)
        member this.BodySearch
            with get() = _bodySearch
            and private set(t) =
                this.SetValue(&_bodySearch, t)
                this.SlotSearch Body _bodySearch

    // Hand Gear
    member this.HandGear
        with get() = _handGear
        and private set(v) = this.SetValue(&_handGear, v)
    member this.HandSearch
            with get() = _handSearch
            and private set(t) =
                this.SetValue(&_handSearch, t)
                this.SlotSearch Hand _handSearch

    // Legs Gear
    member this.LegsGear
        with get() = _legsGear
        and private set(v) = this.SetValue(&_legsGear, v)
    member this.LegsSearch
            with get() = _legsSearch
            and private set(t) =
                this.SetValue(&_legsSearch, t)
                this.SlotSearch Legs _legsSearch

    // Feet Gear
    member this.FeetGear
        with get() = _feetGear
        and private set(v) = this.SetValue(&_feetGear, v)
    member this.FeetSearch
            with get() = _feetSearch
            and private set(t) =
                this.SetValue(&_feetSearch, t)
                this.SlotSearch Feet _feetSearch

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


    // Selected Items
    // Head Gear
    member this.SelectedHeadItem
        with get() = _currentHeadGear |> Option.toObj
        and set(v: GearItem) =
            let next =
                if obj.ReferenceEquals(v, null) then None else Some v
            this.SetValue(&_currentHeadGear, next)

    // Body Gear
    member this.SelectedBodyItem
        with get() = _currentBodyGear |> Option.toObj
        and set(v: GearItem) =
            let next =
                if obj.ReferenceEquals(v, null) then None else Some v
            this.SetValue(&_currentBodyGear, next)

    // Hand Gear
    member this.SelectedHandItem
        with get() = _currentHandGear |> Option.toObj
        and set(v: GearItem) =
            let next =
                if obj.ReferenceEquals(v, null) then None else Some v
            this.SetValue(&_currentHandGear, next)

    // Legs Gear
    member this.SelectedLegsItem
        with get() = _currentLegsGear |> Option.toObj
        and set(v: GearItem) =
            let next =
                if obj.ReferenceEquals(v, null) then None else Some v
            this.SetValue(&_currentLegsGear, next)

    // Feet Gear
    member this.SelectedFeetItem
        with get() = _currentFeetGear |> Option.toObj
        and set(v: GearItem) =
            let next =
                if obj.ReferenceEquals(v, null) then None else Some v
            this.SetValue(&_currentFeetGear, next)


    // Selected Tools and Accessories
    // Primary Tool
    member this.SelectedPrimaryTool
        with get() = _currentPrimaryTool |> Option.toObj
        and set(v: GearItem) =
            let next =
                if obj.ReferenceEquals(v, null) then None else Some v
            this.SetValue(&_currentPrimaryTool, next)

    // Selected Tools and Accessories
    // Primary Tool
    member this.SelectedSecondaryTool
        with get() = _currentSecondaryTool |> Option.toObj
        and set(v: GearItem) =
            let next =
                if obj.ReferenceEquals(v, null) then None else Some v
            this.SetValue(&_currentSecondaryTool, next)

    // Selected Tools and Accessories
    // Primary Tool
    member this.SelectedEarringItem
        with get() = _currentEarringItem |> Option.toObj
        and set(v: GearItem) =
            let next =
                if obj.ReferenceEquals(v, null) then None else Some v
            this.SetValue(&_currentEarringItem, next)

    // Selected Tools and Accessories
    // Primary Tool
    member this.SelectedNecklaceItem
        with get() = _currentNecklaceItem |> Option.toObj
        and set(v: GearItem) =
            let next =
                if obj.ReferenceEquals(v, null) then None else Some v
            this.SetValue(&_currentNecklaceItem, next)

    // Selected Tools and Accessories
    // Primary Tool
    member this.SelectedBraceletItem
        with get() = _currentBraceletItem |> Option.toObj
        and set(v: GearItem) =
            let next =
                if obj.ReferenceEquals(v, null) then None else Some v
            this.SetValue(&_currentBraceletItem, next)

    // Selected Tools and Accessories
    // Primary Tool
    member this.SelectedLeftRingItem
        with get() = _currentLeftRingItem |> Option.toObj
        and set(v: GearItem) =
            let next =
                if obj.ReferenceEquals(v, null) then None else Some v
            this.SetValue(&_currentLeftRingItem, next)

    // Selected Tools and Accessories
    // Primary Tool
    member this.SelectedRightRingItem
        with get() = _currentRightRingItem |> Option.toObj
        and set(v: GearItem) =
            let next =
                if obj.ReferenceEquals(v, null) then None else Some v
            this.SetValue(&_currentRightRingItem, next)


    // Commands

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