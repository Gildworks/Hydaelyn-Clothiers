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
    
    // Quick function to simply return an XivMtrl for a given model and race
    let resolveMtrl (model: TTModel) (race: XivRace) (tribe: XivSubRace) (matPath: string) (item: IItemModel) (tx: ModTransaction) : Async<XivMtrl> =
        let raceCode = race.GetRaceCodeInt()
        let target = $"c{raceCode:D4}"
        let material =
            task {
                let! path = 
                    task {
                        try
                            let! loaded = Mtrl.GetXivMtrl(matPath, item, false, tx)
                            let skinBase = Regex.Replace(loaded.MTRLPath, @"c\d{4}", target, RegexOptions.IgnoreCase)
                            let xaelaTail = Regex.Replace(skinBase, "t00", "t01", RegexOptions.IgnoreCase)
                            let xaelaBody = Regex.Replace(xaelaTail, "b00", "b01", RegexOptions.IgnoreCase)
                            let xaelaBase = Regex.Replace(xaelaBody, "f00", "f01", RegexOptions.IgnoreCase) 

                            if loaded.ShaderPack = ShaderHelpers.EShaderPack.Skin then
                                try
                                    let! skinReturn = Mtrl.GetXivMtrl(skinBase, true, tx) |> Async.AwaitTask
                                    match tribe with
                                    | XivSubRace.AuRa_Xaela ->
                                        try
                                            let! xaelaReturn = Mtrl.GetXivMtrl(xaelaBase, true, tx) |> Async.AwaitTask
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
                                let! skinReturn = Mtrl.GetXivMtrl(skinBase, true, tx) |> Async.AwaitTask
                                match tribe with
                                | XivSubRace.AuRa_Xaela ->
                                    try
                                        let! xaelaReturn = Mtrl.GetXivMtrl(xaelaBase, true, tx) |> Async.AwaitTask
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
                        Mtrl.GetXivMtrl(path, true, tx) |> Async.AwaitTask
                    with ex ->
                        Log.Error("Failure resolving material: {Message}", ex.Message)
                        raise ex

                return mat
            } |> Async.AwaitTask
        material