namespace Hydaelyn_Clothiers.Services.Models

open Hydaelyn_Clothiers.Services

open xivModdingFramework.Items.DataContainers
open xivModdingFramework.Items.Interfaces

//This is here because things can get a bit wibbly with main hand vs off hand, especially for monks and crafter/gatherers.

module WeaponPairs =
    
    let isFistWeapon (item: IItemModel) : bool =
        let id = item.ModelInfo.PrimaryID
        id >= 1601 && id <= 1650
        
    let offFist (main: XivGear) : XivGear =
        let fist = main.Clone() :?> XivGear
        fist.ModelInfo.PrimaryID <- main.ModelInfo.PrimaryID + 50
        fist.Name <- main.Name.Replace(FrameworkTerm.MainHand, FrameworkTerm.OffHand)
        fist.PairedItem <- Unchecked.defaultof<XivGear>
        fist
        
    let gauntlets (main: XivGear) (gloves: XivGear) : XivGear option =
        match withNull main.PairedItem with
        | null -> None
        | sub when sub.ModelInfo.PrimaryID > 0 ->
            let worn = gloves.Clone() :?> XivGear
            worn.ModelInfo.PrimaryID <- sub.ModelInfo.PrimaryID
            worn.ModelInfo.SecondaryID <- 0
            worn.ModelInfo.ImcSubsetID <- sub.ModelInfo.SecondaryID
            worn.Name <- main.Name.Replace(FrameworkTerm.MainHand, GameTerm.Hands)
            worn.PairedItem <- Unchecked.defaultof<XivGear>
            Some worn
        | _ -> None