namespace Hydaelyn_Clothiers.Services.Materials

open Serilog

open System.Collections.Concurrent

open xivModdingFramework.Items.Interfaces
open xivModdingFramework.Mods
open xivModdingFramework.Variants.DataContainers
open xivModdingFramework.Variants.FileTypes

//Some weapons get their materials differently than other items
//Namely two-handed weapons and stuff like that.
//Gotta account for that so things like ninja daggers stop having one show up white.
module WeaponMaterials =
    let private sharedHalves = 0xC4050008u
    let fileId (id: int) =
        let kind, index = id / 100, id % 100
        if kind <= 31 && ((sharedHalves >>> kind) &&& 1u) = 1u && index > 50 then id - 50 else id
    
    let private imcFiles = ConcurrentDictionary<string, Imc.FullImcInfo option>()
    
    let imcEntry (item: IItemModel) : XivImc option =
        let id, body = fileId item.ModelInfo.PrimaryID, item.ModelInfo.SecondaryID
        let path = $"chara/weapon/w{id:D4}/obj/body/b{body:D4}/b{body:D4}.imc"
        let info =
            imcFiles.GetOrAdd(path, fun path ->
                try
                    let tx = ModTransaction.BeginReadonlyTransaction()
                    if tx.FileExists(path).Result then Some (Imc.GetFullImcInfo(path, false, tx).Result)
                    else None
                with ex ->
                    Log.Warning("Could not read {Path}: {Message}", path, ex.Message)
                    None)
        info |> Option.map _.GetEntry(item.ModelInfo.ImcSubsetID, null)
        
    let materialPath (item: IItemModel) (name: string) : string option =
        let name = name.TrimStart('/')
        let id, body = item.ModelInfo.PrimaryID, item.ModelInfo.SecondaryID
        let variant = imcEntry item |> Option.map (fun e -> int e.MaterialSet) |> Option.defaultValue 1
        let filed = fileId id
        if variant = 0 then None
        elif filed <> id && name.Length >= 8 then
            let renamed = name.Substring(0, 4) + $"{filed:D4}" + name.Substring(8)
            Some $"chara/weapon/w{filed:D4}/obj/body/b{body:D4}/material/v{variant:D4}/{renamed}"
        elif id / 100 = 20 && name.Length > 14 && name.[14] = 'c' then
            Some "chara/weapon/w2001/obj/body/b0001/material/v0001/mt_w2001b0001_c.mtrl"
        else Some $"chara/weapon/w{id:D4}/obj/body/b{body:D4}/material/v{variant:D4}/{name}"