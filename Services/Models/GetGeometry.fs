namespace Hydaelyn_Clothiers.Services.Models

open Hydaelyn_Clothiers.Services.CharacterService
open Hydaelyn_Clothiers.Services.EquipSlot
open Hydaelyn_Clothiers.Services.Materials
open Hydaelyn_Clothiers.Services.Render
open Hydaelyn_Clothiers.Converters


open Serilog

open System.Collections.Generic
open System.Numerics

open xivModdingFramework.General.Enums

open xivModdingFramework.Items.Interfaces

open xivModdingFramework.Materials.DataContainers

open xivModdingFramework.Models.DataContainers
open xivModdingFramework.Models.Helpers
open xivModdingFramework.Models.ModelTextures

open xivModdingFramework.Mods

type MeshData =
    {
        MaterialPath    : string
        Vertices        : HCVertex[]
        Indices         : int16[]
    }

type SlotMaterialData =
    | LiveData of LiveMaterialData
    | ColoredData of LiveCharacterData


module GetGeometry =

    let skeleton = List<SkeletonData>()
    
    // Quick internal function to adjust the model to the selected race
    let private fixModel (model: TTModel) (race: XivRace) : TTModel =
        async {
            do! ModelModifiers.RaceConvert(model, race) |> Async.AwaitTask
            do ModelModifiers.FixUpSkinReferences(model, race)

            return model
        } |> Async.RunSynchronously


    // External function to get the center of the currently rendered model
    // Mostly useful for camera positioning
    // Just a stub for now, figure this out later.
    let getCenterPoint (model: TTModel) : int * int * int =
        0, 0, 0


    // This is where we get the skeleton
    // I'm not going to lie, I'm not sure I fully understand this part
    // So just be warned ahead of time, I may break this up incorrectly at first
    // That is to say, check here first if the model is being weird.


    // Internal function to get the skeleton data
    let private getSkeleton (models: TTModel list) (race: XivRace) : SkeletonData list =
        let pathsList = models |> List.map (fun input -> input.Source)
        let pathsArray = ResizeArray(pathsList)
        let boneDictionary = TTModel.ResolveFullBoneHeirarchy(race, pathsArray, (fun _ msg -> Log.Error("[SKLB] {msg}", msg)))

        boneDictionary.Values 
            |> Seq.sortBy (fun bone -> bone.BoneNumber) 
            |> Seq.toList


    // Internal function to get bones by index
    let private boneLookupByIndex (skel: SkeletonData list) : IDictionary<string, int> =
        skel
            |> List.indexed
            |> List.map (fun (i, bone) -> (bone.BoneName, i))
            |> dict


    // Alright, here's where things get a little hinky.
    // The following internal functions were originally designed to produce a GPU buffer specific to Veldrid
    // With the new modular approach, we need to instead return the actual vertex/index data with the material data attached as well
    // Just gonna take it step by step, starting at the lowest level and making a new function for each level.
    // If any other developers are seeing this later, these notes are mostly for me, so feel free to laugh

    let private boneInfluence (mesh: TTMeshGroup) (vert: TTVertex) (boneName: string) : float32 =
        let mutable influence = 0.0f
        for i = 0 to vert.BoneIds.Length - 1 do
            let localBoneIndex = int vert.BoneIds.[i]
            if localBoneIndex < mesh.Bones.Count && mesh.Bones.[localBoneIndex].Contains(boneName) then
                influence <- influence + (float32 vert.Weights.[i]) / 255.0f
        influence

    let private getRawVertices 
        (mesh: TTMeshGroup) 
        (skeleton: IDictionary<string, int>)
        (bustCenter: SharpDX.Vector3)
        (customizations: CharacterService.CharacterCustomizations) =
        
        let materialPath = mesh.Material
        let vertexList = ResizeArray<HCVertex>()
        let indexList = ResizeArray<int16>()

        let bustPercent = customizations.Bust |> Option.defaultValue 50 |> float32
        let heightFactor = BodyScaling.heightScale (float32 customizations.Height)

        for part in mesh.Parts do
            let vOffset = vertexList.Count
            for vert in part.Vertices do
                let mutable boneIndices = Array.create 4 0.0f
                let mutable boneWeights = Array.create 4 0.0f

                for i = 0 to 3 do
                    let localBoneIndex = int vert.BoneIds.[i]
                    if localBoneIndex < mesh.Bones.Count then
                        let boneName = mesh.Bones.[localBoneIndex]
                        if skeleton.ContainsKey(boneName) then
                            boneIndices.[i] <- float32 skeleton.[boneName]
                            boneWeights.[i] <- (float32 vert.Weights.[i])/255.0f

                let handednessFloat = if vert.Handedness then 1.0f else 0.0f

                let mutable scaledPosition = vert.Position

                let bustInfluence = boneInfluence mesh vert Constants.cBustBoneName
                if bustInfluence > 0.0f then
                    let scale = BodyScaling.bustScale bustPercent
                    let effectiveScale = 1.0f + (scale - 1.0f) * bustInfluence
                    scaledPosition <- bustCenter + (scaledPosition - bustCenter) * effectiveScale

                scaledPosition <- scaledPosition * heightFactor

                vertexList.Add(HCVertex(
                    SharpToNumerics.vec3 vert.Position,
                    SharpToNumerics.vec3 vert.Normal,
                    SharpToNumerics.convertColor vert.VertexColor,
                    SharpToNumerics.convertColor vert.VertexColor2,
                    SharpToNumerics.vec2 vert.UV1,
                    SharpToNumerics.vec2 vert.UV2,
                    SharpToNumerics.vec2 vert.UV3,
                    SharpToNumerics.vec3 vert.Tangent,
                    SharpToNumerics.vec3 vert.Binormal,
                    SharpToNumerics.vec3 vert.FlowDirection,
                    handednessFloat,
                    Vector4(boneIndices.[0], boneIndices.[1], boneIndices.[2], boneIndices.[3]),
                    Vector4(boneWeights.[0], boneWeights.[1], boneWeights.[2], boneWeights.[3])
                ))
            for ind in part.TriangleIndices do
                let res = int16 (vOffset + ind)
                indexList.Add(res)

        (materialPath, vertexList, indexList)

    // Okay, now bone transforms, maybe?
    let private calculateBoneTransforms (skel: SkeletonData list) : Matrix4x4[] =
        let boneCount = skel.Length
        if boneCount = 0 then
            [| |]
        else
            let worldMatrices = Array.create boneCount Matrix4x4.Identity
            let finalTransforms = Array.create boneCount Matrix4x4.Identity

            // Build world matrices WITHOUT custom scaling first
            for i = 0 to boneCount - 1 do
                let bone = skel.[i]
                let parentIndex = bone.BoneParent
        
                let localMatrix = 
                    Matrix4x4(
                        bone.PoseMatrix.[0], bone.PoseMatrix.[1], bone.PoseMatrix.[2], bone.PoseMatrix.[3],
                        bone.PoseMatrix.[4], bone.PoseMatrix.[5], bone.PoseMatrix.[6], bone.PoseMatrix.[7],
                        bone.PoseMatrix.[8], bone.PoseMatrix.[9], bone.PoseMatrix.[10], bone.PoseMatrix.[11],
                        bone.PoseMatrix.[12], bone.PoseMatrix.[13], bone.PoseMatrix.[14], bone.PoseMatrix.[15]
                    ) 
                    |> Matrix4x4.Transpose
    
                if parentIndex > -1 then
                    worldMatrices.[i] <- localMatrix * worldMatrices.[parentIndex]
                else
                    worldMatrices.[i] <- localMatrix

            // Apply custom scaling in the final skinning matrix calculation
            for i = 0 to boneCount - 1 do
                let bone = skel.[i]

                let invBindMatrix = new Matrix4x4(
                    bone.InversePoseMatrix.[0], bone.InversePoseMatrix.[1], bone.InversePoseMatrix.[2], bone.InversePoseMatrix.[3],
                    bone.InversePoseMatrix.[4], bone.InversePoseMatrix.[5], bone.InversePoseMatrix.[6], bone.InversePoseMatrix.[7],
                    bone.InversePoseMatrix.[8], bone.InversePoseMatrix.[9], bone.InversePoseMatrix.[10], bone.InversePoseMatrix.[11],
                    bone.InversePoseMatrix.[12], bone.InversePoseMatrix.[13], bone.InversePoseMatrix.[14], bone.InversePoseMatrix.[15]
                )

                let skinningMatrix = worldMatrices.[i] * invBindMatrix

                finalTransforms.[i] <- Matrix4x4.Transpose(skinningMatrix)

            finalTransforms


    //Now gathering everything that contributes to the bones (which is pretty much everything, I think?)
    let private allEquippedItems () : (GearItemSlot * IItemModel) list =
        let characterState = CharacterState.character
        let gearItems =
            [ GearItemSlot.Head; GearItemSlot.Body; GearItemSlot.Hand; GearItemSlot.Legs; GearItemSlot.Feet ]
            |> List.choose (fun slot ->
                characterState.GetGearSlot(slot)
                |> Option.map (fun gear -> slot, gear.Item.Item :> IItemModel)
            )
        let charaItems =
            [ GearItemSlot.Hair; GearItemSlot.Face; GearItemSlot.Ear; GearItemSlot.Tail ]
            |> List.choose (fun slot ->
                characterState.GetCharacterPart(slot)
                |> Option.map (fun part -> slot, part :> IItemModel)
            )
        gearItems @ charaItems


    let buildSkeletonState () : SkeletonState =
        let characterState = CharacterState.character
        let race = characterState.GetCharacterFullRace
        let slotModels = 
            allEquippedItems ()
            |> List.choose (fun (slot, item) ->
                try
                    ModelLoader.loadTTModel item race slot
                    |> Async.AwaitTask |> Async.RunSynchronously
                    |> fun m -> fixModel m race
                    |> Some
                with ex ->
                    Log.Error("Part for {Slot} didn't have a model. Skipping. {Message}", slot, ex.Message)
                    None
            )
        let skel = getSkeleton slotModels race
        {   
            Skeleton = skel
            BoneLookup = boneLookupByIndex skel
            BoneTransforms = calculateBoneTransforms skel
        }

    let private modelCenter (model: TTModel) : SharpDX.Vector3 =
        let mutable sum = SharpDX.Vector3.Zero
        let mutable count = 0
        for mesh in model.MeshGroups do
            for part in mesh.Parts do
                for vert in part.Vertices do
                    sum <- sum + vert.Position
                    count <- count + 1
        if count = 0 then SharpDX.Vector3.Zero else sum / float32 count


    let buildSlotGeometry
        (slot: GearItemSlot)
        (item: IItemModel)
        (dye1: int) (dye2: int)
        (colors: CustomModelColors)
        (visibility: VisibilityFlags.ActiveFlags)
        (race: XivRace) (tribe: XivSubRace)
        (boneLookup: IDictionary<string, int>) : (MeshData * SlotMaterialData * XivMtrl) list =

        let customizations = CharacterState.character.GetCharacterCustomizations

        let model =
            ModelLoader.loadTTModel item race slot
            |> Async.AwaitTask |> Async.RunSynchronously
            |> fun m -> fixModel m race
            |> VisibilityFlags.applyMeshFlags visibility

        let bustCenter = modelCenter model

        [ for mesh in model.MeshGroups do
            let (matPath, verts, inds) = getRawVertices mesh boneLookup bustCenter customizations
            let mtrl = ResolveMaterial.resolveMtrl model race tribe matPath item |> Async.RunSynchronously
            if mtrl.ShaderPack <> ShaderHelpers.EShaderPack.CharacterOcclusion then
                let materialData =
                    if RawMaterials.isEligible mtrl then
                        RawMaterials.loadRawMaterial mtrl dye1 dye2
                        |> Async.RunSynchronously
                        |> Option.map LiveData
                    elif RawMaterials.isColorEligible mtrl then
                        let hasUv2 = verts |> Seq.exists (fun v -> v.UV2.X <> 0.0f)
                        RawMaterials.loadCharacterMaterial mtrl
                        |> Async.RunSynchronously
                        |> Option.map ColoredData
                    else
                        None

                match materialData with
                | Some material ->
                    let meshData = {
                        MaterialPath = matPath
                        Vertices = verts.ToArray()
                        Indices = inds.ToArray()
                    }
                    yield (meshData, material, mtrl)
                | None ->
                    Log.Warning(
                        "[Render] Skipping mesh: no live path for {Pack} material {Path}",
                        mtrl.ShaderPack, matPath)
        ]