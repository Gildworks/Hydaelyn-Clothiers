module GearFilterService

open ConfigService

open Hydaelyn_Clothiers.Services
open Hydaelyn_Clothiers.Services.EquipSlot

open GearItemService

open xivModdingFramework.General.Enums

let FilterGear  (allGear: GearItem list) 
                (restrictToRace: bool) (onlyCrafted: bool) (useProfile: bool)
                (race: XivBaseRace) (gender: XivGender)
                (filterJobs: Set<Job>) 
                (characterLevel: int) (itemLevel: int) : GearItem List =
    // Load the user's config file in case they want to apply the Crafter Profile
    let cfg = ConfigService.Load()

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
            match cfg with
            | Some config ->
                match config.CrafterProfile with
                | Some profile ->
                    // First we have to check if the item has a recipe in the first place.
                    // In theory, it always should, since most users will apply both Only Crafted and Apply Crafter Profile
                    // But we want to make sure that users have the option to select only one or the other and not have identical results
                    let mutable compatibleBooks = false
                    let masterRecipes =
                        item.CraftingDetails
                        |> List.filter (fun b -> (int b.MasterBook.Book) > 1)
                    if masterRecipes.Length <= 0 then true else
                    for row in masterRecipes do
                        match Map.tryFind row.MasterBook.DisplayName profile.MasterBooks with
                        | Some book ->
                            compatibleBooks <- book
                        | None -> ()
                    compatibleBooks
                | None ->
                    // Right now, if the user hasn't set up a Crafter Profile, we just ignore the filter.
                    // Eventually, we should instead prompt the user to fill out the Crafter Profile.
                    // In that case, if the user opts out of creating the Crafter Profile, it should automatically deselect this filter.
                    // Alternatively, we could, in the future, disable this filter option if there is no Crafter Profile
                    // In which case, it should have a hover tooltip explaining that it is unavailable until the Crafter Profile has been generated.
                    true
            | None ->
                // This option is only here for completeness. If the config file doesn't exist, no items will be displayed anyway, since the game data hasn't been set.
                // That being said, in the future, if this is somehow hit, it might be useful to pop up the First Time Run dialog.
                true
        )

        // Now that we've knocked those out, we can check the user level
        // Eventually, I might want to also have Crafting and Control filters, but that will have to wait until after packet capture is implemented
        // Mostly because Crafting and Control stats change so frequently that I doubt users will want to manually track those per-job
        |> List.filter (fun item ->
            if not useProfile then true else
            match cfg with
            | Some config ->
                match config.CrafterProfile with
                | Some profile ->
                    let mutable classLvlOK = false
                    for row in item.CraftingDetails do
                        match Map.tryFind row.Job profile.CrafterLevels with
                        | Some level ->
                            if level >= row.RecipeLevel then classLvlOK <- true
                        | None -> ()
                    classLvlOK
                | None -> 
                    // Again, similar to above, if the user hasn't set up the Crafter Profile, we currently simply ignore the filter.
                    // In the future, this should be more explicit as to what's happening.
                    // Either disabling the filter option itself, or prompting the user to create one.
                    true
            | None -> 
                // Once again, as above, this should, in theory, never be hit, and is included just to prevent "Incomplete Pattern Match" warnings.
                // But if it is somehow hit, we should prompt the user to create the config file.
                true
        )

        // Now we'll start filtering out by character specific details, starting with job
        |> List.filter (fun item ->
            if filterJobs.Count <= 0 then true else
            let mutable canEquip = false
            for job in filterJobs do
                if Jobs.canEquip job item.CanEquip then canEquip <- true else ()
            canEquip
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


let GetDefaultItem (gearSlot: GearItemSlot) =
    let slot =
            match gearSlot with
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

    let initialList =
        async {
            let! gearList = GetEquipment() |> Async.StartAsTask |> Async.AwaitTask
            return gearList
        } |> Async.RunSynchronously

    let tryGetEmperorsGear =
        initialList
        |> List.filter(fun i -> i.Item.Name.Contains("Emperor's"))
        |> List.filter(fun i -> List.contains i.EquipSlot slot)
        |> List.tryHead

    let tryGetSmallClothes =
        initialList
        |> List.filter(fun i -> i.Item.Name.Contains("SmallClothes"))
        |> List.filter(fun i -> List.contains i.EquipSlot slot)
        |> List.tryHead

    if tryGetEmperorsGear.IsNone then tryGetSmallClothes.Value else tryGetEmperorsGear.Value