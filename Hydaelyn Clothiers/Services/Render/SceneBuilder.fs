namespace Hydaelyn_Clothiers.Services.Render

open Avalonia.Data
open GearItemService
open Hydaelyn_Clothiers.Services.CharacterService
open Hydaelyn_Clothiers.Services.EquipSlot
open Hydaelyn_Clothiers.Services.Materials
open Hydaelyn_Clothiers.Services.Models

open Serilog

open System
open System.Collections.Generic
open System.Threading

open xivModdingFramework.General.Enums
open xivModdingFramework.Items.Interfaces
open xivModdingFramework.Materials.DataContainers

type SlotBuildOutcome =
    | SlotGeometry of (MeshData * PreparedMaterial * XivMtrl) list
    | SlotHidden
    | SlotEmpty


type SlotCompositionSnapshot =
    {
        Slot            : GearItemSlot
        LivePaths       : string list
        BaseMaterials   : IDictionary<string, XivMtrl>
        Dye1            : int
        Dye2            : int
    }


type SlotMaterialUpdate =
    {
        Slot            : GearItemSlot
        LiveColorSets   : (string * float32[]) list
    }


type BuildRequest =
    {
        GeometrySlots   : Set<GearItemSlot>
        MaterialSlots   : Set<GearItemSlot>
        RebuildSkeleton : bool
    }


type BuildResult =
    {
        Flags               : VisibilityFlags.ActiveFlags
        Skeleton            : SkeletonState option
        GeometryOutcomes    : (GearItemSlot * SlotBuildOutcome) list
        MaterialUpdates     : SlotMaterialUpdate list
        Tiles               : TileSet option
        Lighting            : LightingTables option
    }


module SceneBuilder =

    let renderableGearSlots =
        [
            GearItemSlot.Head; GearItemSlot.Body; GearItemSlot.Hand; GearItemSlot.Legs; GearItemSlot.Feet
            GearItemSlot.Ears; GearItemSlot.Neck; GearItemSlot.Wrists; GearItemSlot.FingerR; GearItemSlot.FingerL
            GearItemSlot.MainHand; GearItemSlot.OffHand
        ]

    let renderablePartSlots =
        [ GearItemSlot.Hair; GearItemSlot.Face; GearItemSlot.Ear; GearItemSlot.Tail ]

    let renderableSlots = renderableGearSlots @ renderablePartSlots

    let slotItem (slot: GearItemSlot) : (IItemModel * int * int) option =
        match slot with
        | GearItemSlot.Hair | GearItemSlot.Face
        | GearItemSlot.Ear  | GearItemSlot.Tail ->
            CharacterState.character.GetCharacterPart(slot)
            |> Option.map (fun part -> part :> IItemModel, -1, -1)
        | GearItemSlot.OffHand when (CharacterState.character.GetGearSlot slot).IsNone ->
            CharacterState.character.GetGearSlot(GearItemSlot.MainHand)
            |> Option.bind (fun gear ->
                match gear.Item.Item.PairedItem with
                | null -> None
                | paired when gear.Item.Item.Name.Contains("Main Hand") ->
                    Some (paired :> IItemModel,
                          (gear.DyeSlot1 |> Option.defaultValue -1),
                          (gear.DyeSlot2 |> Option.defaultValue -1)      
                    )
                | _ -> None
            )
        | _ ->
            CharacterState.character.GetGearSlot(slot)
            |> Option.map (fun gear ->
                gear.Item.Item :> IItemModel,
                (gear.DyeSlot1 |> Option.defaultValue -1),
                (gear.DyeSlot2 |> Option.defaultValue -1))
            
    type private SlotAttempt =
        | Finished of GearItemSlot * SlotBuildOutcome
        | SkeletonStale of GearItemSlot * string list


    let private buildSlot
        (ct: CancellationToken)
        (skeleton: SkeletonState)
        (skeletonIsCurrent: bool)
        (flags: VisibilityFlags.ActiveFlags)
        (hidden: Set<GearItemSlot>)
        (colors: xivModdingFramework.Models.ModelTextures.CustomModelColors)
        (race: XivRace) (tribe: XivSubRace)
        (slot: GearItemSlot) : Async<SlotAttempt> =
        async {
            ct.ThrowIfCancellationRequested()
            if Set.contains slot hidden then
                return Finished (slot, SlotHidden)
            else
                match slotItem slot with
                | None -> return Finished (slot, SlotEmpty)
                | Some (item, dye1, dye2) ->
                    try
                        match GetGeometry.buildSlotGeometry slot item dye1 dye2 colors flags race tribe skeleton.BoneLookup skeleton.BoneWorlds skeletonIsCurrent with
                        | SkeletonLacks bones -> return SkeletonStale (slot, bones)
                        | Geometry [] -> return Finished (slot, SlotHidden)
                        | Geometry meshes ->
                            let prepared =
                                meshes
                                |> List.map (fun (meshData, matData, baseMtrl) ->
                                    ct.ThrowIfCancellationRequested()
                                    let material =
                                        match matData with
                                        | LiveData live -> PreparedLive (MaterialPreparation.prepareLiveGear live)
                                        | ColoredData colored -> PreparedColored (MaterialPreparation.prepareLiveCharacter colored)
                                    meshData, material, baseMtrl)
                            return Finished (slot, SlotGeometry prepared)
                    with
                    | :? OperationCanceledException as cancelled -> return raise cancelled
                    | ex ->
                        Log.Error(ex, "Could not build {Slot} for {Item}; leaving that slot empty rather than failing the whole character", box slot, box item.Name)
                        return Finished (slot, SlotEmpty)
        }

    let private buildMaterialUpdate
        (ct: CancellationToken)
        (_: xivModdingFramework.Models.ModelTextures.CustomModelColors)
        (snapshot: SlotCompositionSnapshot) : Async<SlotMaterialUpdate> =
        async {
            ct.ThrowIfCancellationRequested()

            let! liveColorSets =
                snapshot.LivePaths
                |> List.map (fun path -> async {
                    let! floats = RawMaterials.dyedColorsetFloats snapshot.BaseMaterials[path] snapshot.Dye1 snapshot.Dye2
                    return path, floats
                })
                |> Async.Sequential

            return {
                Slot = snapshot.Slot
                LiveColorSets = List.ofArray liveColorSets
            }
        }

    let build
        (request: BuildRequest)
        (materialSnapshots: SlotCompositionSnapshot list)
        (existingSkeleton: SkeletonState option)
        (previousFlags: VisibilityFlags.ActiveFlags)
        (ct: CancellationToken) : Async<BuildResult> =
        async {
            ct.ThrowIfCancellationRequested()

            let colors =
                CharacterColors.toCustomModelColors CharacterState.character.GetCharacterCustomizations.Colors
            let race = CharacterState.character.GetCharacterFullRace
            let tribe = CharacterState.character.GetCharacterTribe

            let gearItems =
                renderableGearSlots
                |> List.choose (fun slot ->
                    CharacterState.character.GetGearSlot(slot)
                    |> Option.map (fun gear -> slot, gear.Item.Item :> IItemModel))
            let! flags = VisibilityFlags.aggregateFlags gearItems

            let geometrySlots =
                if flags <> previousFlags then Set.ofList renderableSlots
                else request.GeometrySlots

            ct.ThrowIfCancellationRequested()
            let skeleton, rebuiltSkeleton =
                match existingSkeleton, request.RebuildSkeleton with
                | Some existing, false -> existing, None
                | _ ->
                    let built = GetGeometry.buildSkeletonState ()
                    built, Some built

            ct.ThrowIfCancellationRequested()

            let hidden = VisibilityFlags.hiddenSlots flags CharacterState.character.GetCharacterRace

            let buildSlots (against: SkeletonState) (isCurrent: bool) (slots: Set<GearItemSlot>) =
                slots
                |> Set.toList
                |> List.map (buildSlot ct against isCurrent flags hidden colors race tribe)
                |> fun computations -> Async.Parallel(computations, maxDegreeOfParallelism = 4)

            let! attempts = buildSlots skeleton rebuiltSkeleton.IsSome geometrySlots

            let lacking =
                attempts
                |> Array.choose (function SkeletonStale (slot, bones) -> Some (slot, bones) | Finished _ -> None)

            let! _, rebuiltSkeleton, attempts =
                async {
                    if Array.isEmpty lacking then
                        return skeleton, rebuiltSkeleton, attempts
                    else
                        for slot, bones in lacking do
                            Log.Information("{Slot} is weighted to bones the skeleton does not have ({Bones}); rebuilding the skeleton",box slot, box (String.concat ", " bones))
                        ct.ThrowIfCancellationRequested()
                        let fresh = GetGeometry.buildSkeletonState ()
                        let! all = buildSlots fresh true (Set.ofList renderableSlots)
                        return fresh, Some fresh, all
                }

            let outcomes =
                attempts
                |> Array.map (function
                    | Finished (slot, outcome) -> slot, outcome
                    | SkeletonStale (slot, _) -> slot, SlotEmpty)

            let geometrySlots =
                if Array.isEmpty lacking then geometrySlots else Set.ofList renderableSlots
            let! materialUpdates =
                materialSnapshots
                |> List.filter (fun snapshot -> not (geometrySlots.Contains snapshot.Slot))
                |> List.map (buildMaterialUpdate ct colors)
                |> fun computations -> Async.Parallel(computations, maxDegreeOfParallelism = 4)
            let needsTiles =
                outcomes
                |> Array.exists (fun (_, outcome) ->
                    match outcome with
                    | SlotGeometry meshes -> not meshes.IsEmpty
                    | _ -> false)

            let! tiles =
                if needsTiles then
                    async {
                        let! t = TileTextures.getTiles ()
                        return Some t
                    }
                else
                    async.Return None
                    
            let! lighting =
                if needsTiles then
                    async {
                        let! tables = LightingTables.getTables ()
                        return Some tables
                    }
                else
                    async.Return None

            return {
                Flags = flags
                Skeleton = rebuiltSkeleton
                GeometryOutcomes = List.ofArray outcomes
                MaterialUpdates = List.ofArray materialUpdates
                Tiles = tiles
                Lighting = lighting
            }
        }