namespace Hydaelyn_Clothiers.Services.Materials

open Serilog

open System.Text.RegularExpressions

open xivModdingFramework.General.Enums

open xivModdingFramework.Items.Interfaces

open xivModdingFramework.Materials.DataContainers
open xivModdingFramework.Materials.FileTypes

open xivModdingFramework.Models.DataContainers

open xivModdingFramework.Mods


module ResolveMaterial =
    
    //Hroth stuff because they just HAVE to be difficult
    let private furPatternSet =
        Regex(@"^(chara/human/c1[56]01/obj/(?:body|tail)/[bt]\d{4}/material/)v\d{4}/", RegexOptions.IgnoreCase)

    let private withFurPattern (furPattern: int) (path: string) =
        if furPattern >= 1 && furPattern <= 5 then
            furPatternSet.Replace(path, sprintf "${1}v%04d/" furPattern)
        else path
        
    //Resolve weapon materials in case they are weird.
    let private resolveWeaponMtrl (matPath: string) (item: IItemModel) : Async<XivMtrl> =
        async {
            match WeaponMaterials.materialPath item matPath with
            | Some path -> return! Mtrl.GetXivMtrl(path, true) |> Async.AwaitTask
            | None -> return null
        }
    
    // Quick function to simply return an XivMtrl for a given model and race
    let resolveMtrl (model: TTModel) (race: XivRace) (tribe: XivSubRace) (furPattern: int) (matPath: string) (item: IItemModel) : Async<XivMtrl> =
        if model.Source.StartsWith("chara/weapon/") then resolveWeaponMtrl matPath item else
        let raceCode = race.GetRaceCodeInt()
        let target = $"c{raceCode:D4}"
        let material =
            task {
                let! path = 
                    task {
                        try
                            let! loaded = Mtrl.GetXivMtrl(matPath, item, false)
                            let skinBase = Regex.Replace(loaded.MTRLPath, @"c\d{4}", target, RegexOptions.IgnoreCase)
                            let xaelaTail = Regex.Replace(skinBase, "t00", "t01", RegexOptions.IgnoreCase)
                            let xaelaBody = Regex.Replace(xaelaTail, "b00", "b01", RegexOptions.IgnoreCase)
                            let xaelaBase = Regex.Replace(xaelaBody, "f00", "f01", RegexOptions.IgnoreCase) 

                            if loaded.ShaderPack = ShaderHelpers.EShaderPack.Skin then
                                try
                                    let! skinReturn = Mtrl.GetXivMtrl(skinBase, true) |> Async.AwaitTask
                                    match tribe with
                                    | XivSubRace.AuRa_Xaela ->
                                        try
                                            let! xaelaReturn = Mtrl.GetXivMtrl(xaelaBase, true) |> Async.AwaitTask
                                            return xaelaReturn.MTRLPath
                                        with _ ->
                                            return skinReturn.MTRLPath
                                    | _ ->
                                        return skinReturn.MTRLPath
                                with _ ->
                                    return loaded.MTRLPath
                            else return loaded.MTRLPath
                        with
                        | _ ->
                            let basePath = Mtrl.GetMtrlPath(model.Source, matPath)
                            let skinBase = Regex.Replace(basePath, @"c\d{4}", target, RegexOptions.IgnoreCase)
                            let xaelaTail = Regex.Replace(skinBase, "t00", "t01", RegexOptions.IgnoreCase)
                            let xaelaBody = Regex.Replace(xaelaTail, "b00", "b01", RegexOptions.IgnoreCase)
                            let xaelaBase = Regex.Replace(xaelaBody, "f00", "f01", RegexOptions.IgnoreCase) 
                            try
                                let! skinReturn = Mtrl.GetXivMtrl(skinBase, true) |> Async.AwaitTask
                                match tribe with
                                | XivSubRace.AuRa_Xaela ->
                                    try
                                        let! xaelaReturn = Mtrl.GetXivMtrl(xaelaBase, true) |> Async.AwaitTask
                                        return xaelaReturn.MTRLPath
                                    with _ ->
                                        return skinReturn.MTRLPath
                                | _ ->
                                    return skinReturn.MTRLPath
                            with _ ->
                                return basePath
                    } |> Async.AwaitTask
                let! mat =
                    try
                        Mtrl.GetXivMtrl(withFurPattern furPattern path, true) |> Async.AwaitTask
                    with ex ->
                        Log.Error("Failure resolving material: {Message}", ex.Message)
                        raise ex

                return mat
            } |> Async.AwaitTask
        material