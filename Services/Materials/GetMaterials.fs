namespace Hydaelyn_Clothiers.Services.Materials

open System.Collections.Generic

open xivModdingFramework.Materials.DataContainers
open xivModdingFramework.Models.ModelTextures


module GetMaterials =
    let buildSlotMaterials  (dye1: int) (dye2: int)
                            (baseMaterials: IDictionary<string, XivMtrl>)
                            (materialPaths: string list)
                            : MaterialTextures list =
        materialPaths
        |> List.map (fun path ->
            let baseMtrl = baseMaterials.[path]
            let dyed = DyeMaterial.addDyeToMaterial dye1 dye2 baseMtrl |> Async.AwaitTask |> Async.RunSynchronously
            TextureData.getHCMaterial dyed (CustomModelColors()) |> Async.AwaitTask |> Async.RunSynchronously
        )