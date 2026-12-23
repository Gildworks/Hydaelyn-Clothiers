module GearFilterService

open ConfigService

open Hydaelyn_Clothiers.Services
open Hydaelyn_Clothiers.Services.EquipSlot

open GearItemService

open Serilog

open xivModdingFramework.General.Enums


let canCraft (profile: CrafterProfile) (recipe: CraftingInfo) : bool =
    let levelOk =
        match Map.tryFind recipe.Job profile.CrafterLevels with
        | Some level -> level >= recipe.RecipeLevel
        | None -> false
    let book = int recipe.MasterBook.Book
    levelOk && (book = int MasterBook.noBook || Set.contains book profile.MasterBooks)

let FilterGear  (allGear: GearItem list) 
                (restrictToRace: bool) (onlyCrafted: bool) (useProfile: bool)
                (race: XivBaseRace) (gender: XivGender)
                (filterJobs: Set<Job>) 
                (characterLevel: int) (itemLevel: int) : GearItem List =
    // Load the user's config file in case they want to apply the Crafter Profile
    let cfg = ConfigService.Current()

    let filteredList =
        allGear
        // We're going to run several filter operations. There's probably a much better way to do this, but I don't know it.
        // The idea is that the list should be getting shorter with every filter so we're not running dozens of expensive operations on the whole list
        // So, in theory, we want to order these from least to most specific so we're clearing large swaths of items at each step

        // First up, if the user has racial/gendered equipment restrictions enabled, we need to apply those filters.
        // We start with the gender, since that's the most concise and, in theory, knocks out a bunch of items at the jump
        // (Realistically, there's not, like, a *ton* of gendered equipment, but the racial stuff is very helpful, so we might as well do both at the same time)

        // Note, after a few more months of thinking, I'm actually starting to reverse my position on this workflow.
        // If the point is to knock out as many items at once as possible, it's probably better to start with the *most* specific first.
        // I think I want to retool the order a bit in the future, so the next comment line is just for laying out how I think it should go.
        // Crafting Filters (if applicable) -> Job -> Level -> Item Level -> Gender -> Race
        
        // Additionally, it might be worth it to think about breaking each filter stage up into its own method and simply calling the methods here.
        |> List.filter (fun item ->
            if not restrictToRace then true else
            match gender with
            | XivGender.Male ->
                match int item.EquipRestrict with
                | 0 | 1 | 2 | 4
                | 6 | 8 | 10 | 12
                | 14 | 16 | 18 -> true                
                | _ -> false
            | XivGender.Female ->
                match int item.EquipRestrict with
                | 0 | 1 | 3 | 5
                | 7 | 9 | 11 | 13
                | 15 | 17 | 19 -> true
                | _ -> false
            | _ -> true
        )
        
        // Now we'll do the racial restrictions
        |> List.filter (fun item ->
            if not restrictToRace then true else
            match race with
            | XivBaseRace.Hyur ->
                match int item.EquipRestrict with
                | 0 | 1 | 2 | 3
                | 4 | 5 -> true
                | _ -> false
            | XivBaseRace.Elezen ->
                match int item.EquipRestrict with
                | 0 | 1 | 2 | 3
                | 6 | 7 -> true
                | _ -> false
            | XivBaseRace.Lalafell ->
                match int item.EquipRestrict with
                | 0 | 1 | 2 | 3
                | 8 | 9 -> true
                | _ -> false
            | XivBaseRace.Miqote ->
                match int item.EquipRestrict with
                | 0 | 1 | 2 | 3
                | 10 | 11 -> true
                | _ -> false
            | XivBaseRace.Roegadyn ->
                match int item.EquipRestrict with
                | 0 | 1 | 2 | 3
                | 12 | 13 -> true
                | _ -> false
            | XivBaseRace.AuRa ->
                match int item.EquipRestrict with
                | 0 | 1 | 2 | 3
                | 14 | 15 -> true
                | _ -> false
            | XivBaseRace.Hrothgar ->
                match int item.EquipRestrict with
                | 0 | 1 | 2 | 3
                | 16 | 19 -> true
                | _ -> false
            | XivBaseRace.Viera->
                match int item.EquipRestrict with
                | 0 | 1 | 2 | 3
                | 17 | 18 -> true
                | _ -> false
            | _ -> true // Technically should never hit, just here in case.
        )

        // Next up, if the user only wants to see craftable items, we'll do that.
        // This one, is great, it's a short filter and when applied should knock out a good majority of items
        |> List.filter (fun item ->
            if not onlyCrafted then true else
            if item.CraftingDetails.Length > 0 then true else false
        )

        // In the same vein as above, if the user wants to only see items that *they* can craft, we'll apply the Crafter Profile here.
        // We'll also make sure that if the user enables this and doesn't have a Crafting Profile filled out, it doesn't affect the list at all

        // In keeping with the trend of broad to specific, we'll first knock out any recipes the user doesn't have the Master Recipe book for
        |> List.filter (fun item ->
            if not useProfile then true else
            match cfg |> Option.bind (fun config -> config.CrafterProfile) with
            | None -> true
            | Some profile -> item.CraftingDetails |> List.exists (canCraft profile)
        )

        // Now we'll start filtering out by character specific details, starting with job
        |> List.filter (fun item ->
            if filterJobs.Count <= 0 then true
            elif Set.isEmpty item.CanEquip then true
            else filterJobs |> Set.exists (fun job -> Jobs.canEquip job item.CanEquip)
        )

        // Next is character level
        |> List.filter (fun item ->
            item.CharacterLevel <= characterLevel
        )

        // And finally, the item level
        |> List.filter (fun item ->
            item.ItemLevel <= itemLevel
        )

    // Then we simply return the resulting list
    // The beauty of this is it is pretty easy to add more filter categories, but again, there is probably a better way to do this.
    filteredList
    
    
let SortAlphaAsc (gear: GearItem list) : GearItem List =
    gear
    |> List.sortBy _.Item.Name
    
let SortAlphaDesc (gear: GearItem list) : GearItem List =
    gear
    |> List.sortByDescending _.Item.Name
    
let SortCharLevelAsc (gear: GearItem list) : GearItem List =
    gear
    |> List.sortBy _.CharacterLevel
    
let SortCharLevelDesc (gear: GearItem list) : GearItem List =
    gear
    |> List.sortByDescending _.CharacterLevel
    
let SortItemLevelAsc (gear: GearItem list) : GearItem List =
    gear
    |> List.sortBy _.ItemLevel
    
let SortItemLevelDesc (gear: GearItem list) : GearItem List =
    gear
    |> List.sortByDescending _.ItemLevel
    
let SortRarityAsc (gear: GearItem list) : GearItem List =
    gear
    |> List.sortBy _.Rarity
    
let SortRarityDesc (gear: GearItem list) : GearItem List =
    gear
    |> List.sortByDescending _.Rarity

//Matching Default Gear by ItemID now, so that this doesn't break with other languages.
let private defaultItemIds : Map<GearItemSlot, int> =
    Map [
        Head,       10032        // The Emperor's New Hat
        Body,       10033        // The Emperor's New Robe
        Hand,       10034        // The Emperor's New Gloves
        Legs,       10035        // The Emperor's New Breeches
        Feet,       10036        // The Emperor's New Boots
        Ears,        9293        // The Emperor's New Earrings
        Neck,        9292        // The Emperor's New Necklace
        Wrists,      9294        // The Emperor's New Bracelet
        FingerL,     9295        // The Emperor's New Ring
        FingerR,     9295
        MainHand,   13775        // The Emperor's New Fists
        OffHand,    30067        // The Emperor's New Shield
    ]
    
let GetDefaultItem (gearList: GearItem list) (gearSlot: GearItemSlot) =
    match Map.tryFind gearSlot defaultItemIds with
    | None -> None
    | Some itemId ->
        let slotCategories = GearItemService.categoriesFor gearSlot
        match gearList |> List.filter(fun i -> i.Item.ExdID = itemId && Set.contains i.EquipSlot slotCategories) with
        | item :: _ -> Some item
        | [] ->
            Log.Warning("No default item could be matched.")
            None