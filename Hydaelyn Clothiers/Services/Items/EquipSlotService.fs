namespace Hydaelyn_Clothiers.Services.EquipSlot

type GearItemSlot =
| MainHand
| OffHand
| Head
| Body
| Hand
| Legs
| Feet
| Ears
| Neck
| Wrists
| FingerL
| FingerR
| Face
| Hair
| Tail
| Ear


module SlotEvents =
    let slotName (slot: GearItemSlot) =
        match slot with
        | GearItemSlot.Head -> "Head"
        | GearItemSlot.Body -> "Body"
        | GearItemSlot.Hand -> "Hand"
        | GearItemSlot.Legs -> "Legs"
        | GearItemSlot.Feet -> "Feet"
        | GearItemSlot.MainHand -> "MainHand"
        | GearItemSlot.OffHand -> "OffHand"
        | GearItemSlot.Ears -> "Earring"
        | GearItemSlot.Neck -> "Necklace"
        | GearItemSlot.Wrists -> "Bracelet"
        | GearItemSlot.FingerL -> "LRing"
        | GearItemSlot.FingerR -> "RRing"
        | _ -> "Unknown"
        
    let gearEvent (slot: GearItemSlot) = Constants.cGearChangedPrefix + slotName slot
    let dyeEvent (slot: GearItemSlot) (channel: int) = Constants.cDyeChangedPrefix + slotName slot + $"Slot{channel}"