module GetPaths


open GearItemService

open xivModdingFramework.General.Enums
open xivModdingFramework.Materials.FileTypes
open xivModdingFramework.Models.DataContainers
open xivModdingFramework.Models.FileTypes

let getBodyPaths (gearItem: GearItem) (race: XivRace) : string * string =
    
    // We need to get the path to both the model and the material
    // The material, especially, needs to be accurate to the race and gender of the character
    // So first we're going to use the item and the race to grab *a* model.
    // This will need to be extended later to do the full race resolution, but for testing purposes, simple is fine
    async {
        let! ttModel = Mdl.GetTTModel(gearItem.Item, race) |> Async.AwaitTask
        let mtrlPath = Mtrl.GetMtrlPath(ttModel.Source, ttModel.Materials.[0])

        return ttModel.Source, mtrlPath
    } |> Async.RunSynchronously