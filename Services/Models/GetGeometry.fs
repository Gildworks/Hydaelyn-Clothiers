namespace Hydaelyn_Clothiers.Services.Models

open Hydaelyn_Clothiers.Services.Materials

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