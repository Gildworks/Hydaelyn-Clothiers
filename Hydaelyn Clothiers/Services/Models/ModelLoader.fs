namespace Hydaelyn_Clothiers.Services.Models

open Hydaelyn_Clothiers.Services
open Hydaelyn_Clothiers.Services.CharacterService
open Hydaelyn_Clothiers.Services.EquipSlot

open Constants

open Serilog

open System
open System.Numerics
open System.Threading.Tasks

open xivModdingFramework.Items.Interfaces
open xivModdingFramework.General.Enums
open xivModdingFramework.General.DataContainers
open xivModdingFramework.Models.DataContainers
open xivModdingFramework.Models.FileTypes
open xivModdingFramework.Mods
open xivModdingFramework.SqPack.FileTypes


// TODO: Rewrite to not use modules, break up each section to its own function, call the functions directly.
// TODO: Perhaps make it so that the internal functions that don't need to be accessed from outside are private and only expose the desired function
// TODO (Potentially): Add another function for Accessory loading (only if accessory loading differs from Gear loading)

module ModelLoader =
    let slotInformation (slot: GearItemSlot) : string * string * string =
        match slot with
        | GearItemSlot.Head -> cHeadString, String.Empty, String.Empty
        | GearItemSlot.Body -> cBodyString, String.Empty, String.Empty
        | GearItemSlot.Hand -> cHandString, String.Empty, String.Empty
        | GearItemSlot.Legs -> cLegsString, String.Empty, String.Empty
        | GearItemSlot.Feet -> cFeetString, String.Empty, String.Empty
        | GearItemSlot.Hair -> cHairSlotString, cHairPrefix, cHairSuffix
        | GearItemSlot.Face -> cFaceSlotString, cFacePrefix, cFaceSuffix
        | GearItemSlot.Ear -> cEarsSlotString, cEarsPrefix, cEarsSuffix
        | GearItemSlot.Tail -> cTailSlotString, cTailPrefix, cTailSuffix
        | GearItemSlot.Ears -> cEarringString, String.Empty, String.Empty
        | GearItemSlot.Neck -> cNecklaceString, String.Empty, String.Empty
        | GearItemSlot.Wrists -> cBraceletString, String.Empty, String.Empty
        | GearItemSlot.FingerR -> cRingRightString, String.Empty, String.Empty
        | GearItemSlot.FingerL -> cRingLeftString, String.Empty, String.Empty
        | _ -> String.Empty, String.Empty, String.Empty
        
        
    let isAccessory (slot: GearItemSlot) =
        match slot with
        | GearItemSlot.Ears | GearItemSlot.Neck | GearItemSlot.Wrists
        | GearItemSlot.FingerR | GearItemSlot.FingerL -> true
        | _ -> false
        
    let isWeapon (slot: GearItemSlot) =
        match slot with
        | GearItemSlot.MainHand | GearItemSlot.OffHand -> true
        | _ -> false
        
    let private weaponModelPath (item: IItemModel) =
        let id = item.ModelInfo.PrimaryID
        let body = item.ModelInfo.SecondaryID
        $"chara/weapon/w{id:D4}/obj/body/b{body:D4}/model/w{id:D4}b{body:D4}.mdl"
        
    let weaponModelExists (item: IItemModel) =
        ModTransaction.BeginReadonlyTransaction().FileExists(weaponModelPath item).Result
        
    let loadWeapon (item: IItemModel) : Task<TTModel> =
        let path = weaponModelPath item
        task {
            let! model = Mdl.GetTTModel(path, false) |> Async.AwaitTask
            if obj.ReferenceEquals(model, null) then
                return raise (exn $"No model file at {path}")
            else
                return model
        }


    let loadGearItem (item: IItemModel) (race: XivRace) (slot: GearItemSlot) : Task<TTModel> =
        let category, _, _ = slotInformation slot
        let raceCode = race.GetRaceCode()
        let mdlPath =
            if isAccessory slot then
                $"chara/accessory/a{item.ModelInfo.PrimaryID:D4}/model/c{raceCode}a{item.ModelInfo.PrimaryID:D4}_{category}.mdl"
            elif item.ModelInfo.PrimaryID > 0 then
                $"chara/equipment/e{item.ModelInfo.PrimaryID:D4}/model/c{raceCode}e{item.ModelInfo.PrimaryID:D4}_{category}.mdl"
            else
                $"chara/equipment/e0279/model/c{raceCode}e0279_{category}.mdl"

        task {
            try
                let! res = Mdl.GetTTModel(mdlPath, false) |> Async.AwaitTask
                if obj.ReferenceEquals(res, null) then
                    Log.Debug("Couldn't find a model in this step, trying the next race.")
                    raise (exn "Couldn't find a model in this step, trying the next race.")
                return res
            with ex ->
                Log.Error("Failed to load model for {Item}: {Message}", item.Name, ex.Message)
                return raise ex
        }


    let loadCharacterItem (item: IItemModel) (_: XivRace) (slot: GearItemSlot) : Task<TTModel> =
        let category, prefix, suffix = slotInformation slot
        let wanted = item.ModelInfo.SecondaryID
        let pathFor (itemID: int) =
            $"chara/human/c{item.ModelInfo.PrimaryID:D4}/obj/{category}/{prefix}{itemID:D4}/model/c{item.ModelInfo.PrimaryID:D4}{prefix}{itemID:D4}_{suffix}.mdl"
            
        //We gotta stop throwing errors on missing stuff, it's causing crashes where there shouldn't be. Return null instead.
        let rec firstExisting (ids: int list) (tried: string list) : Task<TTModel> =
            task {
                match ids with
                | [] ->
                    return raise (exn (sprintf "No model file at %s"
                                    (String.Join(" or ", List.rev tried))))
                | id :: rest ->
                    let path = pathFor id
                    let! found = Mdl.GetTTModel(path, false) |> Async.AwaitTask
                    if obj.ReferenceEquals(found, null) then
                        return! firstExisting rest (path :: tried)
                    else
                        if id <> wanted then
                            Log.Debug("{Slot} {Wanted} didn't have its own model. Using {Shared} instead.", slot, wanted, id)
                        return found
            }
            
        task {
            try
                let candidates =
                    if wanted >= 101 then [ wanted; wanted - 100 ] else [ wanted ]
                return! firstExisting candidates []
            with ex ->
                Log.Error("Failed to load {Slot} model: {Message}", slot, ex.Message)
                return raise ex
        }


    let rec walkRaceTree (item: IItemModel) (races: XivRace list) (_: XivRace) (slot: GearItemSlot): Async<TTModel> =
        async {
            match races with
            | [] ->
                Log.Fatal("Failed to load any model for item {ItemName} across full race tree", item.Name)
                return raise (exn "Failed to load any model after all fallback attempts")
            | race::rest ->
                try
                    return! loadGearItem item race slot |> Async.AwaitTask
                with _ ->
                    return! walkRaceTree item rest race slot
        }


    let private raceByTable (item: IItemModel) (slot: GearItemSlot) (candidates: XivRace list) : Task<XivRace option> =
        task {
            try
                if item.ModelInfo.PrimaryID <= 0 then
                    return None
                else
                    let category, _, _ = slotInformation slot
                    let! table =
                        Eqp().GetEquipmentDeformationParameters(item.ModelInfo.PrimaryID, category, isAccessory slot) |> Async.AwaitTask
                    if isNull table then
                        return None
                    else
                        return
                            candidates
                            |> List.tryFind (fun race ->
                                match table.TryGetValue race with
                                | true, entry -> entry.HasModel
                                | _ -> false
                            )
            with ex ->
                Log.Debug("No racial model table entry for {Item}: {Message}", item.Name, ex.Message)
                return None
        }


    let loadTTModel (item: IItemModel) (race: XivRace) (slot: GearItemSlot) : Task<TTModel> =
        task {
            let raceTree = XivRaces.GetModelPriorityList(race) |> Seq.toList

            match slot with
            | GearItemSlot.Hair | GearItemSlot.Ear
            | GearItemSlot.Face | GearItemSlot.Tail ->
                return! loadCharacterItem item race slot
            | GearItemSlot.MainHand | GearItemSlot.OffHand ->
                return! loadWeapon item
            | _ ->
                let byFile () =
                    task {
                        try
                            return! loadGearItem item race slot |> Async.AwaitTask
                        with _ ->
                            Log.Debug("No model for the selected race, walking the tree..")
                            return! walkRaceTree item raceTree race slot
                    }
                let! tableRace = raceByTable item slot (race :: raceTree |> List.distinct)
                match tableRace with
                | Some chosen ->
                    try
                        return! loadGearItem item chosen slot |> Async.AwaitTask
                    with _ -> return! byFile ()
                | None -> return! byFile ()
        }

module BodyScaling =

    let private lerp (min: float32) (max: float32) (percent: float32) =
        let t = Math.Clamp(percent, 0.0f, 100.0f)/100.0f
        min + (max - min)*t
        
    let private loadParameterSet () : Async<CharaMakeParameterSet> =
        async {
            let! data = Dat.ReadFile(cCmpPath, false) |> Async.AwaitTask
            return CharaMakeParameterSet(data)
        }
        
    let private parameterCache =
        AsyncCache<CharaMakeParameterSet>(loadParameterSet)
        
    type Scales =
        {
            Height  : float32
            Bust    : Vector3
            Tail    : float32
            Ear     : float32
        }
        static member Neutral =
            { Height = 1.0f; Bust = Vector3.One; Tail = 1.0f; Ear = 1.0f }
            
    let scalesFor (tribe: XivSubRace) (gender: XivGender)
                  (heightPercent: float32) (bustPercent: float32)
                  (tailPercent: float32) (earsPercent: float32) : Async<Scales> =
        async {
            try
                let! parameters = parameterCache.Get()
                let p = parameters.GetScalingParameter(tribe, gender)
                let earRace =
                    match RaceFeature.ofRace (tribe.GetBaseRace()) with
                    | RaceFeature.EarSize | RaceFeature.EarLength -> true
                    | _ -> false

                return {
                    Height = lerp p.MinSize p.MaxSize heightPercent
                    Bust =
                        Vector3(
                            lerp p.BustMinX p.BustMaxX bustPercent,
                            lerp p.BustMinY p.BustMaxY bustPercent,
                            lerp p.BustMinZ p.BustMaxZ bustPercent
                        )
                    Tail = lerp p.MinTail p.MaxTail tailPercent
                    Ear = if earRace then lerp p.MinTail p.MaxTail earsPercent else 1.0f
                }
            with _ ->
                return Scales.Neutral
        }
        
    let muscleDepth (tribe: XivSubRace) (gender: XivGender) (tone: int option) : Async<float32> =
        async {
            if RaceFeature.ofRace (tribe.GetBaseRace()) <> RaceFeature.MuscleTone then
                return 1.0f
            else
                try
                    let! parameters = parameterCache.Get()
                    let p = parameters.GetScalingParameter(tribe, gender)
                    return lerp p.MinTail p.MaxTail (float32 (defaultArg tone 50))
                with _ ->
                    return 1.0f
        }