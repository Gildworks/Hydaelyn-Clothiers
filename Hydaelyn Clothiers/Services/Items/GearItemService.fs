module GearItemService

open System
open Hydaelyn_Clothiers.Services
open Hydaelyn_Clothiers.Services.EquipSlot

open System.Collections.Generic

open xivModdingFramework.Exd.Enums
open xivModdingFramework.Exd.FileTypes
open xivModdingFramework.Items.Categories
open xivModdingFramework.Items.DataContainers

// Master recipe book enum
type MasterBook =
    | noBook = 0
    | crpI = 1 | bsmI = 2 | armI = 3 | gsmI = 4
    | ltwI = 5 | wvrI = 6 | alcI = 7 | culI = 8
    | crpGlam = 9 | bsmGlam = 10 | armGlam = 11 | gsmGlam = 12
    | ltwGlam = 13 | wvrGlam = 14 | alcGlam = 15 | culGlam = 16
    | crpDemi = 17 | bsmDemi = 18 | armDemi = 19 | gsmDemi = 20
    | ltwDemi = 21 | wvrDemi = 22 | alcDemi = 23 | crpII = 24
    | bsmII = 25 | armII = 26 | gsmII = 27 | ltwII = 28
    | wvrII = 29 | alcII = 30 | culII = 31 | crpIII = 32
    | bsmIII = 33 | armIII = 34 | gsmIII = 35 | ltwIII = 36
    | wvrIII = 37 | alcIII = 38 | culIII = 39 | crpIV = 40
    | bsmIV = 41 | armIV = 42 | gsmIV = 43 | ltwIV = 44
    | wvrIV = 45 | alcIV = 46 | culIV = 47 | crpV = 48
    | bsmV = 49 | armV = 50 | gsmV = 51 | ltwV = 52
    | wvrV = 53 | alcV = 54 | culV = 55 | crpVI = 56
    | bsmVI = 57 | armVI = 58 | gsmVI = 59 | ltwVI = 60
    | wvrVI = 61 | alcVI = 62 | culVI = 63 | crpVII = 64
    | bsmVII = 65 | armVII = 66 | gsmVII = 67 | ltwVII = 68
    | wvrVII = 69 | alcVII = 70 | culVII = 71 | crpVIII = 72
    | bsmVIII = 73 | armVIII = 74 | gsmVIII = 75 | ltwVIII = 76
    | wvrVIII = 77 | alcVIII = 78 | culVIII = 79 | crpIX = 80
    | bsmIX = 81 | armIX = 82 | gsmIX = 83 | ltwIX = 84
    | wvrIX = 85 | alcIX = 86 | culIX = 87 | crpX = 88
    | bsmX = 89 | armX = 90 | gsmX = 91 | ltwX = 92
    | wvrX = 93 | alcX = 94 | culX = 95 | crpXI = 96
    | bsmXI = 97 | armXI = 98 | gsmXI = 99 | ltwXI = 100
    | wvrXI = 101 | alcXI = 102 | culXI = 103 | crpXII = 104
    | bsmXII = 105 | armXII = 106 | gsmXII = 107 | ltwXII = 108
    | wvrXII = 109 | alcXII = 110 | culXII = 111


// Master recipe book item definition
type MasterBookItem = 
    {
        Book                            : MasterBook
        DisplayName                     : string
    }
    with override this.ToString (): string = 
                this.DisplayName





// Racial/Gendered equipment restrictions
type EquipRestriction =
    | None = 0
    | Unknown = 1
    | AllMale = 2
    | AllFemale = 3
    | HyurMale = 4
    | HyurFemale = 5
    | ElezenMale = 6
    | ElezenFemale = 7
    | LalafellMale = 8
    | LalafellFemale = 9
    | MiqoteMale = 10
    | MiqoteFemale = 11
    | RoegadynMale = 12
    | RoegadynFemale = 13
    | AuRaMale = 14
    | AuRaFemale = 15
    | HrothgarMale = 16
    | VieraFemale = 17
    | VieraMale = 18
    | HrothgarFemale = 19


// Crafting information
type CraftingInfo =
    {
        RecipeId                    : int
        Job                         : Job
        RecipeLevel                 : int
        RecipeStars                 : int
        MasterBook                  : MasterBookItem
    }
    
//Rarity Flags
type Rarity =
    | Normal
    | Uncommon
    | Rare
    | Epic
    | Relic
    override this.ToString() =
        match this with
        | Normal -> "Normal"
        | Uncommon -> "Uncommon"
        | Rare -> "Rare"
        | Epic -> "Epic"
        | Relic -> "Relic"
        
module Rarity =
    let ofColumn (value: int) =
        match value with
        | 2 -> Uncommon
        | 3 -> Rare
        | 4 -> Epic
        | 7 -> Relic
        | _ -> Normal


// Fully assembled gear item
type GearItem =
    {
        Item                        : XivGear
        ExdRow                      : Ex.ExdRow
        ItemLevel                   : int
        CharacterLevel              : int
        EquipRestrict               : EquipRestriction
        CanEquip                    : Set<Job>
        EquipSlot                   : int
        CraftingDetails             : CraftingInfo list
        DyeSlots                    : int
        IconId                      : int
        Rarity                      : Rarity
    }
    override this.ToString (): string = 
        this.Item.Name
    member this.Icon = GearIconService.getIcon this.IconId
        
type SlotCategory =
    {
        Occupies        : Set<GearItemSlot>
        Blocks          : Set<GearItemSlot>
    }
    static member Empty = { Occupies = Set.empty; Blocks = Set.empty }
    
let private categoryColumns : GearItemSlot option list =
    [
        Some MainHand; Some OffHand; Some Head; Some Body; Some Hand
        None
        Some Legs; Some Feet; Some Ears; Some Neck; Some Wrists
        Some FingerR; Some FingerL
        None
    ]
    
let mutable private slotCategories : Map<int, SlotCategory> = Map.empty

let private readSlotCategories () : Async<Map<int, SlotCategory>> =
    async {
        let ex = Ex()
        let! rows = ex.ReadExData(XivEx.equipslotcategory) |> Async.AwaitTask
        return
            rows
            |> Seq.map(fun kvp ->
                let row = kvp.Value
                let mutable occupies = Set.empty
                let mutable blocks = Set.empty
                categoryColumns
                |> List.iteri(fun column slot ->
                    match slot with
                    | None -> ()
                    | Some slot when column < row.Columns.Count ->
                        match row.GetColumn(column) :?> sbyte |> int with
                        | 1 -> occupies <- Set.add slot occupies
                        | -1 -> blocks <- Set.add slot blocks
                        | _ -> ()
                    | Some _ -> ())
                kvp.Key, { Occupies = occupies; Blocks = blocks }
                )
            |> Map.ofSeq
    }
    
let categoryOf (category: int) : SlotCategory =
    slotCategories |> Map.tryFind category |> Option.defaultValue SlotCategory.Empty
    
let categoriesFor (slot: GearItemSlot) : Set<int> =
    slotCategories
    |> Map.filter(fun _ category -> Set.contains slot category.Occupies)
    |> Map.toSeq
    |> Seq.map fst
    |> Set.ofSeq
    
let slotsOccupiedBy (item: GearItem) : Set<GearItemSlot> = (categoryOf item.EquipSlot).Occupies
let slotsBlockedBy (item: GearItem) : Set<GearItemSlot> = (categoryOf item.EquipSlot).Blocks
let bringsOffHand (item: GearItem) = Set.contains OffHand (slotsBlockedBy item)
let private isHalf (half: string) (item: GearItem) : bool = item.Item.Name.EndsWith $" - {half}"
let isMainHandHalf (item: GearItem) : bool = isHalf FrameworkTerm.MainHand item
let belongsIn (slot: GearItemSlot) (item: GearItem) : bool =
    let fits = Set.contains slot (slotsOccupiedBy item)
    match slot with
    | MainHand | OffHand -> fits && not (isHalf FrameworkTerm.OffHand item)
    | FingerL -> fits && isHalf FrameworkTerm.Left item
    | FingerR -> fits && isHalf FrameworkTerm.Right item
    | _ -> fits

//Variant models (Same model, different textures)
let private modelKey (item: GearItem) =
    item.Item.ModelInfo.PrimaryID, item.Item.ModelInfo.SecondaryID, item.EquipSlot
    
let mutable private variantsByModel : Map<int * int * int, GearItem list> = Map.empty

let variantsOf (item: GearItem) : GearItem list =
    variantsByModel
    |> Map.tryFind (modelKey item)
    |> Option.defaultValue [ item ]


//===       Data Processing Methods         ===///

// Get an Exd sheet
let getExdData (exd: XivEx) =
    async {
        let ex = Ex()
        return! ex.ReadExData(exd) |> Async.AwaitTask
    }


// Convert Exd data into a Map
let exdToMap (exdDictionary: Dictionary<int, Ex.ExdRow>) : Map<int, Ex.ExdRow> =
    exdDictionary
    |> Seq.map (fun kvp -> kvp.Key, kvp.Value)
    |> Map.ofSeq


// Finally, let's put it all together to actually generate a list of GearItems
let GetEquipment() : Async<GearItem list> =
    async {

        //===           Load Game Data          ===///

        // Actual xivModdingFramework style list of items
        let! gearListAsync =
            async {
                let gear = Gear()
                return! gear.GetGearList() |> Async.AwaitTask
            } |> Async.StartChild
            
        let! slotCategoriesAsync        = readSlotCategories ()                 |> Async.StartChild

        // Item data from Exd Sheets
        let! itemExdAsync               = getExdData(XivEx.item)                |> Async.StartChild
        let! classJobCategoryAsync      = getExdData(XivEx.classjobcategory)    |> Async.StartChild
        let! recipeListAsync            = getExdData(XivEx.recipe)              |> Async.StartChild
        let! recipeLvlTableAsync        = getExdData(XivEx.recipeleveltable)    |> Async.StartChild
        let! recipeLUTAsync             = getExdData(XivEx.recipelookup)        |> Async.StartChild
        let! recipeBookAsync            = getExdData(XivEx.secretrecipebook)    |> Async.StartChild


        //===           Get Async Results           ===///

        // Item related lists
        let! categories                 = slotCategoriesAsync
        slotCategories <- categories
        
        let! gearList                   = gearListAsync
        let! itemExd                    = itemExdAsync
        let! classJobCategoryExd        = classJobCategoryAsync

        // Crafting related lists
        let! recipeExd                  = recipeListAsync
        let! recipeLvlExd               = recipeLvlTableAsync
        let! recipeLuTExd               = recipeLUTAsync
        let! recipeBookExd              = recipeBookAsync


        //===           Convert Game Data to Maps           ===///
        
        // Item Data
        let itemMap                     = exdToMap itemExd
        let classJobCategory            = exdToMap classJobCategoryExd |> Map.map(fun _ -> Jobs.jobsFromRow)

        // Recipe Data
        let recipe                      = exdToMap recipeExd
        let recipeLvl                   = exdToMap recipeLvlExd
        let recipeLUT                   = exdToMap recipeLuTExd
        let recipeBook                  = exdToMap recipeBookExd


        //===           Construct GearItem from Data            ===///
        let gearItems =
            gearList
            |> List.ofSeq
            |> List.choose (fun gear ->
                match Map.tryFind gear.ExdID itemMap with
                | Some exdRow ->
                    
                    // Get the values from the specified columns in the Exd
                    let equipRestrictValue = exdRow.GetColumn(42) :?> byte |> int
                    let itemLevel = exdRow.GetColumn(11) :?> uint16 |> int
                    let equipLevel = exdRow.GetColumn(40) :?> byte |> int
                    let equipRestrictType = enum<EquipRestriction> equipRestrictValue
                    let cjCategory = exdRow.GetColumn(43) :?> byte |> int
                    let dyeSlots = exdRow.GetColumn(28) :?> byte |> int
                    let iconId = exdRow.GetColumn(10) :?> uint16 |> int
                    let rarity = exdRow.GetColumn(12) :?> byte |> int |> Rarity.ofColumn
                    let equipSlot = exdRow.GetColumn(17) :?> byte |> int

                    // Figure out what classes/jobs can equip this item, default to all
                    let classJobs = Map.tryFind cjCategory classJobCategory |> Option.defaultValue Jobs.noJobs

                    // Get the crafting details, if there are any
                    // This is a bit convoluted because there's a lot of cross-referencing between tables
                    // Don't ask me how I do it, I just did it, it was HARD
                    let craftRecipe =
                        match Map.tryFind gear.ExdID recipeLUT with
                        | Some lookupRow ->
                            List.indexed Jobs.crafters
                            |> List.choose (fun (colIndex, job) ->
                                let recipeId = lookupRow.GetColumn(colIndex) :?> uint16 |> int
                                if recipeId > 0 then
                                    match Map.tryFind recipeId recipe with
                                    | Some recipeRow ->
                                        let recipeLevelTableId = recipeRow.GetColumn(2) :?> uint16 |> int
                                        let masterBookRowId = recipeRow.GetColumn(34) :?> uint16 |> int
                                        let masterBook: MasterBookItem =
                                            match Map.tryFind masterBookRowId recipeBook with
                                            | Some bookRow ->
                                                { Book = enum<MasterBook> (recipeRow.GetColumn(34) :?> uint16 |> int); DisplayName = bookRow.GetColumn(1) :?> string }
                                            | None ->
                                                { Book = MasterBook.noBook; DisplayName = String.Empty }

                                        let requiredLevel, recipeStars =
                                            match Map.tryFind recipeLevelTableId recipeLvl with
                                            | Some levelRow ->
                                                levelRow.GetColumn(0) :?> byte |> int, levelRow.GetColumn(1) :?> byte |> int
                                            | None -> 0, 0
                                        Some {
                                            RecipeId = recipeId;
                                            Job = job;
                                            RecipeLevel = requiredLevel;
                                            RecipeStars = recipeStars;
                                            MasterBook = masterBook
                                        }
                                    | None -> None
                                else None
                            )
                        | None -> List.empty

                    Some {
                        Item = gear
                        ExdRow = exdRow
                        IconId = iconId
                        Rarity = rarity
                        ItemLevel = itemLevel
                        CharacterLevel = equipLevel
                        EquipRestrict = equipRestrictType
                        CanEquip = classJobs
                        EquipSlot = equipSlot
                        CraftingDetails = craftRecipe
                        DyeSlots = dyeSlots
                    }
                | None -> None
            )
        variantsByModel <-
            gearItems
            |> List.groupBy modelKey
            |> Map.ofList
        return gearItems
    }


//Caching the gear list app-wide so it only loads the one time.
let private equipmentCache = AsyncCache<GearItem list>(GetEquipment)

let GetCachedEquipment() : Async<GearItem list> =
    equipmentCache.Get()