namespace Hydaelyn_Clothiers.Services.Models

open GearItemService

open xivModdingFramework.Items.Interfaces
open xivModdingFramework.General.Enums


module ModelLoader =

    let LoadTTModelFromItem (item: IItemModel) (race: XivRace) (slot: EquipmentSlot)=
        task {
            let! model =
                try
                    let slotAbbr =
                        match slot with

        }