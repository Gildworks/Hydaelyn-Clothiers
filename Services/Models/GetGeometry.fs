namespace Hydaelyn_Clothiers.Services.Models

open Hydaelyn_Clothiers.Services.Materials
open Hydaelyn_Clothiers.Services.Render

open Serilog

open System.Collections.Generic

open xivModdingFramework.General.Enums

open xivModdingFramework.Items.Interfaces

open xivModdingFramework.Models.DataContainers
open xivModdingFramework.Models.Helpers
open xivModdingFramework.Models.ModelTextures

open xivModdingFramework.Mods


module GetGeometry =
    
    // Quick internal function to adjust the model to the selected race
    let private fixModel (model: TTModel) (race: XivRace) : Async<TTModel> =
        async {
            do! ModelModifiers.RaceConvert(model, race) |> Async.AwaitTask
            do ModelModifiers.FixUpSkinReferences(model, race)

            return model
        }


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
    let private getSkeleton (models: TTModel list) (race: XivRace) (tx: ModTransaction) : SkeletonData list =
        let pathsList = models |> List.map (fun input -> input.Source)
        let pathsArray = ResizeArray(pathsList)
        let boneDictionary = TTModel.ResolveFullBoneHeirarchy(race, pathsArray, (fun _ msg -> Log.Error("[SKLB] {msg}", msg)), tx)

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
                    let! mtrl = ResolveMaterial.resolveMtrl ownerModel race tribe path item tx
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
    let private getRawVertices (mesh: TTMeshGroup) (vArray: Dictionary<string, ResizeArray<TTVertex> * ResizeArray<uint16>>) (skeleton: IDictionary<string, int>)=
        let materialPath = mesh.Material
        if not (vArray.ContainsKey(materialPath)) then
            vArray.[materialPath] <- (ResizeArray<TTVertex>(), ResizeArray<uint16>())

        let (vertexList, indexList) = vArray.[materialPath]

        let outVerts = ResizeArray<HCVertex>()
        let outInds = ResizeArray<int16>()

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

                vertexList.Add(vert)
                // You know....I'm not sure I need like 90% of this right here
                // To walk through my thought process, I think this is mostly just logic to transform the TTVertex into my previous custom Vertex data
                // But that vertex data was specific to Veldrid, so for this section, I'm thinking I should just...keep the vertex data as TTVertex
                // And then convert it into any custom vertex type in the engine-specific modules.
                // No wait, I understand it now, transform to my custom vertex, which is no longer Veldrid specific. Output the vertex and index list.
                // Render control/pipeline grabs those lists. Done.
