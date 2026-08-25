namespace Hydaelyn_Clothiers.Services.Models

open Hydaelyn_Clothiers.Services.EquipSlot

open Constants

open Serilog

open System
open System.Collections.Generic
open System.Numerics
open System.Threading.Tasks

open xivModdingFramework.Items.Interfaces
open xivModdingFramework.General.Enums
open xivModdingFramework.Models.DataContainers
open xivModdingFramework.Models.FileTypes


// TODO: Rewrite to not use modules, break up each section to its own function, call the functions directly.
// TODO: Perhaps make it so that the internal functions that don't need to be accessed from outside are private and only expose the desired function
// TODO (Potentially): Add another function for Accessory loading (only if accessory loading differs from Gear loading)

module ModelLoader =
    let slotInformation (slot: GearItemSlot) : (string*string*string) =
        match slot with
        | GearItemSlot.Head -> cHeadString, "", ""
        | GearItemSlot.Body -> cBodyString, "", ""
        | GearItemSlot.Hand -> cHandString, "", ""
        | GearItemSlot.Legs -> cLegsString, "", ""
        | GearItemSlot.Feet -> cFeetString, "", ""
        | GearItemSlot.Hair -> cHairSlotString, cHairPrefix, cHairSuffix
        | GearItemSlot.Face -> cFaceSlotString, cFacePrefix, cFaceSuffix
        | GearItemSlot.Ear -> cEarsSlotString, cEarsPrefix, cEarsSuffix
        | GearItemSlot.Tail -> cTailSlotString, cTailPrefix, cTailSuffix
        | _ -> "", "", ""


    let loadGearItem (item: IItemModel) (race: XivRace) (slot: GearItemSlot) : Task<TTModel> =
        let (category, _, _) = slotInformation slot
        let raceCode = race.GetRaceCode()
        let mdlPath =
            if item.ModelInfo.PrimaryID > 0 then
                $"chara/equipment/e{item.ModelInfo.PrimaryID:D4}/model/c{raceCode}e{item.ModelInfo.PrimaryID:D4}_{category}.mdl"
            else
                $"chara/equipment/e0279/model/c{raceCode}e0279_{category}.mdl"

        task {
            try
                let! res = Mdl.GetTTModel(mdlPath, true) |> Async.AwaitTask
                if obj.ReferenceEquals(res, null) then
                    Log.Debug("Couldn't find a model in this step, trying the next race.")
                    raise (exn "Couldn't find a model in this step, trying the next race.")
                return res
            with ex ->
                Log.Error("Failed to load model for {Item}: {Message}", item.Name, ex.Message)
                return raise ex
        }


    let loadCharacterItem (item: IItemModel) (race: XivRace) (slot: GearItemSlot) : Task<TTModel> =
        let (category, prefix, suffix) = slotInformation slot
        let mdlPath = $"chara/human/c{item.ModelInfo.PrimaryID:D4}/obj/{category}/{prefix}{item.ModelInfo.SecondaryID:D4}/model/c{item.ModelInfo.PrimaryID:D4}{prefix}{item.ModelInfo.SecondaryID:D4}_{suffix}.mdl"

        task {
            try
                return! Mdl.GetTTModel(mdlPath, true) |> Async.AwaitTask
            with ex ->
                Log.Error("Failed to load {Slot} model: {Message}", slot, ex.Message)
                return raise ex
        }


    let rec walkRaceTree (item: IItemModel) (races: XivRace list) (targetRace: XivRace) (slot: GearItemSlot): Async<TTModel> =
        async {
            match races with
            | [] ->
                Log.Fatal("Failed to load any model for item {ItemName} across full race tree", item.Name)
                return raise (exn "Failed to load any model after all fallback attempts")
            | race::rest ->
                try
                    return! loadGearItem item race slot |> Async.AwaitTask
                with ex ->
                    return! walkRaceTree item rest race slot
        }


    let rec tryResolveModelRace (slot: string) (races: XivRace list) (originalRace: XivRace) (eqdp: Dictionary<XivRace, EquipmentDeformationParameter>) : Async<XivRace> =
        async {
            match races with
            | [] ->
                return originalRace
            | race::rest ->
                match eqdp.TryGetValue(race) with
                | true, param when param.HasModel ->
                    return race
                | _ ->
                    return! tryResolveModelRace slot rest originalRace eqdp
        }


    let loadTTModel (item: IItemModel) (race: XivRace) (slot: GearItemSlot) : Task<TTModel> =
        task {
            let raceTree = XivRaces.GetModelPriorityList(race) |> Seq.toList

            match slot with
            | GearItemSlot.Hair | GearItemSlot.Ear
            | GearItemSlot.Face | GearItemSlot.Tail ->
                return! loadCharacterItem item race slot
            | _ ->
                try
                    return! loadGearItem item race slot |> Async.AwaitTask
                with _ ->
                    Log.Debug("No model for selected race, walking race tree...")
                    return! walkRaceTree item raceTree race slot
        }

module BodyScaling =

    let private scaleCurve (percent: float32) : Vector3 =
        let p = Math.Clamp(percent, 0.0f, 300.0f)
        Vector3(
            0.92f + p * 0.0016f,
            0.816f + p * 0.00368f,
            0.8f + p * 0.004f
        )

    let bustScale (percent: float32) : float32 =
        (scaleCurve percent).Z

    let heightScale (percent: float32) : float32 =
        (scaleCurve percent).Y