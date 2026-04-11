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

open xivModdingFramework.Models.DataContainers
open xivModdingFramework.Models.Helpers
open xivModdingFramework.Models.ModelTextures

open xivModdingFramework.Mods


module GetGeometry =

    let vertexList = ResizeArray<HCVertex>()
    let indexList = ResizeArray<int16>()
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


    // Internal function to get all of the required materials
    let private getAllMaterials 
        (models: TTModel list) 
        (race: XivRace)
        (tribe: XivSubRace) 
        (item: IItemModel) 
        (tx: ModTransaction) : Async<IDictionary<string, MaterialTextures>> =
        let uniqueMaterals =
            models
                |> List.collect (fun model ->
                    model.Materials
                    |> Seq.toList
                )
                |> Set.ofList

        async {
            let! finalMaterials =
                uniqueMaterals
                |> Set.toList
                |> List.map (fun path -> async {
                    let customColors = new CustomModelColors()
                    let ownerModel = models |> List.find (fun input -> input.Materials.Contains(path))
                    let! mtrl = ResolveMaterial.resolveMtrl ownerModel race tribe path item
                    let! prepared = TextureData.getHCMaterial mtrl customColors |> Async.AwaitTask
                    return (path, prepared)
                })
                |> Async.Parallel
            let matDictionary = dict finalMaterials
            
            return matDictionary
        }


    // Alright, here's where things get a little hinky.
    // The following internal functions were originally designed to produce a GPU buffer specific to Veldrid
    // With the new modular approach, we need to instead return the actual vertex/index data with the material data attached as well
    // Just gonna take it step by step, starting at the lowest level and making a new function for each level.
    // If any other developers are seeing this later, these notes are mostly for me, so feel free to laugh
    let private getRawVertices (mesh: TTMeshGroup) (skeleton: IDictionary<string, int>)=
        //let materialPath = mesh.Material
        //if not (vArray.ContainsKey(materialPath)) then
        //    vArray.[materialPath] <- (ResizeArray<TTVertex>(), ResizeArray<uint16>())

        //let (vertList, indList) = vArray.[materialPath]

        //let outVerts = ResizeArray<HCVertex>()
        //let outInds = ResizeArray<int16>()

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

                // You know....I'm not sure I need like 90% of this right here
                // To walk through my thought process, I think this is mostly just logic to transform the TTVertex into my previous custom Vertex data
                // But that vertex data was specific to Veldrid, so for this section, I'm thinking I should just...keep the vertex data as TTVertex
                // And then convert it into any custom vertex type in the engine-specific modules.
                // No wait, I understand it now, transform to my custom vertex, which is no longer Veldrid specific. Output the vertex and index list.
                // Render control/pipeline grabs those lists. Done.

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


    let getGeometryFromCharacter () =
        vertexList.Clear()
        indexList.Clear()

        let characterState = CharacterState.character
        let glamState = characterState.GetGlamourModel
        let race = characterState.GetCharacterFullRace

        let slotModels =
            [ GearItemSlot.Head; GearItemSlot.Body; GearItemSlot.Hand; GearItemSlot.Legs; GearItemSlot.Feet]
            |> List.choose (fun slot ->
                characterState.GetGearSlot(slot)
                |> Option.map (fun item ->
                    let model =
                        ModelLoader.loadTTModel item.Item.Item race slot
                        |> Async.AwaitTask
                        |> Async.RunSynchronously
                    (slot, model)
                )
            )

        let allModels = slotModels |> List.map snd

        let masterSkeleton = getSkeleton allModels race
        let boneLookup = boneLookupByIndex masterSkeleton

        for (_slot, model) in slotModels do
            fixModel model race |> ignore
            for mesh in model.MeshGroups do
                getRawVertices mesh boneLookup

        let boneTransforms = calculateBoneTransforms masterSkeleton

        vertexList, indexList, boneTransforms