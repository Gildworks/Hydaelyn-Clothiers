namespace Hydaelyn_Clothiers.Services.Models

open xivModdingFramework.General.Enums

open xivModdingFramework.Models.DataContainers
open xivModdingFramework.Models.Helpers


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
    let getCenterPoint () : int * int * int =
        0, 0, 0


    // This is where we get the skeleton
    // I'm not going to lie, I'm not sure I fully understand this part
    // So just be warned ahead of time, I may break this up incorrectly at first
    // That is to say, check here first if the model is being weird.
