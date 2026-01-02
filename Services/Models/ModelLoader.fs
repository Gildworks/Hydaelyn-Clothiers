namespace Hydaelyn_Clothiers.Services.Models

open Hydaelyn_Clothiers.Services.EquipSlot

open GearItemService
open Constants

open Serilog

open System.Threading.Tasks

open xivModdingFramework.Items.Interfaces
open xivModdingFramework.General.Enums
open xivModdingFramework.Models.DataContainers
open xivModdingFramework.Models.FileTypes


// TODO: Rewrite to not use modules, break up each section to its own function, call the functions directly.
// TODO: Perhaps make it so that the internal functions that don't need to be accessed from outside are private and only expose the desired function
// TODO: Make a slot matching function to reduce code duplication
// TODO: Create separate functions for character model vs gear model loading, create parent switcher function to determine which to run
// TODO (Potentially): Add another function for Accessory loading (only if accessory loading differs from Gear loading)

module ModelLoader =
    // Everything needed to load a TTModel
    let eqp = new Eqp()

    // Core Model Loading Logic.
    // Returns a Task<TTModel>, is the basis for all following operations. It's a bit finicky because FFXIV has some crazy data optimizations strategies.
    // Essentially, *some* models have race-specific models (especially "base" races like Hyur, Lalafell, and Roegadyn), but not all do
    // Additionally, some models have gender-specific models, but not all do
    // So the model loading logic needs to first check if a unique model exists for the current race/gender/item combo, if it does, we get to skip a lot of work
    // If a model doesn't exist for the current combo, we need to walk back through a tree of racial inheritance that FFXIV uses
    // Thankfully, we get to abstract a lot of that away with XIV Modding Framework, but we still need a recursive function to just keep trying race/gender combos until we find one that works
    // Ultimately, if nothing works, we should always fall back to the Hyur Midlander Male model, since that is the common ancestor of all races and genders.
    let LoadTTModelFromItem (item: IItemModel) (race: XivRace) (slot: GearItemSlot) : Task<TTModel> =
        let basicLoadModel (item: IItemModel) (race: XivRace) (slot: GearItemSlot) : Task<TTModel> =
            task {
                let! model =
                    try
                        // First we grab the bits required to make the correct MDL path
                        let slotAbbr =
                            match slot with
                            | GearItemSlot.Head -> cHeadString
                            | GearItemSlot.Body -> cBodyString
                            | GearItemSlot.Hand -> cHandString
                            | GearItemSlot.Legs -> cLegsString
                            | GearItemSlot.Feet -> cFeetString
                            | _ -> ""
                        let raceCode = race.GetRaceCode()

                    
                        // Now we use those (along with some other item info) to create the full path (with options for SmallClothes)
                        let mdlPath =
                            if item.ModelInfo.PrimaryID > 0 then
                                $"chara/equipment/e{item.ModelInfo.PrimaryID:D4}/model/c{raceCode}e{item.ModelInfo.PrimaryID:D4}_{slotAbbr}/mdl"
                            else
                                $"chara/equipment/e0279/model/c{raceCode}e0279_{slotAbbr}.mdl"

                        // Now, using XIV Modding Framework, we pull the model!
                        try
                            Mdl.GetTTModel(mdlPath, true)
                        with ex ->
                            Log.Error("Failed to load model with normal approach")
                            raise ex
                    with ex ->
                        Log.Error("Failed to get TTModel for {Item}: {Message}", item.Name, ex.Message)
                        raise(ex)
                return model
            }

        // Backup approach because things get weird with race-specific models as well as other body parts.
        task {
            match slot with
            | GearItemSlot.Hair
            | GearItemSlot.Face
            | GearItemSlot.Tail
            | GearItemSlot.Ear ->
                let category, prefix, suffix =
                    match slot with
                    | GearItemSlot.Hair -> cHairSlotString, cHairPrefix, cHairSuffix
                    | GearItemSlot.Ear -> cEarsSlotString, cEarsPrefix, cEarsSuffix
                    | GearItemSlot.Face -> cFaceSlotString, cFacePrefix, cFaceSuffix
                    | GearItemSlot.Tail -> cTailSlotString, cTailPrefix, cTailSuffix

                let mdlPath = $"chara/human/c{item.ModelInfo.PrimaryID:D4}/obj/{category}/{prefix}{item.ModelInfo.SecondaryID:D4}/model/c{item.ModelInfo.PrimaryID:D4}{prefix}{item.ModelInfo.SecondaryID:D4}_{suffix}.mdl"
                try
                    return! Mdl.GetTTModel(mdlPath, true) |> Async.AwaitTask
                with ex ->
                    return raise ex
            | _ ->
                let rec resolveModelRace (item: IItemModel) (race: XivRace) (slot: GearItemSlot) (races: XivRace list) : Async<XivRace> =
                    let rec tryResolveRace (slot: string) (races: XivRace list) (originalRace: XivRace) (eqdp: System.Collections.Generic.Dictionary<XivRace, EquipmentDeformationParameter>) : Async<XivRace> =
                        async {
                            match races with
                            | [] ->
                                return originalRace
                            | race::rest ->
                                match eqdp.TryGetValue(race) with
                                | true, param when param.HasModel ->
                                    return race
                                | _ ->
                                    return! tryResolveRace slot rest originalRace eqdp
                        }

                    let searchSlot =
                        match slot with
                        | GearItemSlot.Head -> cHeadString
                        | GearItemSlot.Body -> cBodyString
                        | GearItemSlot.Hand -> cHandString
                        | GearItemSlot.Legs -> cLegsString
                        | GearItemSlot.Feet -> cFeetString
                        | _ -> ""


                    async {
                        let! eqdp = eqp.GetEquipmentDeformationParameters(item.ModelInfo.SecondaryID, searchSlot, false, false, false) |> Async.AwaitTask
                        return! tryResolveRace searchSlot races race eqdp
                    }

                let priorityList = XivRaces.GetModelPriorityList(race) |> Seq.toList
                let! resolvedRace = resolveModelRace item race slot priorityList


                let rec racialFallbacks (item: IItemModel) (races: XivRace list) (targetRace: XivRace): Async<TTModel> =
                    async {
                        match races with
                        | [] ->
                            Log.Fatal("Failed to load any model for item {ItemName} across all racial fallbacks", item.Name)
                            return raise (exn "Failed to load any model after all fallback attempts")
                        | race::rest ->
                            try
                                return! basicLoadModel item race slot |> Async.AwaitTask
                            with ex ->
                                return! racialFallbacks item rest race
                    }

                try
                    return! basicLoadModel item race slot |> Async.AwaitTask
                with _ ->
                    Log.Information("Failed with current settings, trying next race in list...")
                    return! racialFallbacks item priorityList resolvedRace
        }


