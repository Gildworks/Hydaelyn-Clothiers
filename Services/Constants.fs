module Constants

let cHeadString : string = "met"
let cBodyString : string = "top"
let cHandString : string = "glv"
let cLegsString : string = "dwn"
let cFeetString : string = "sho"


let cHairSlotString : string = "hair"
let cEarsSlotString : string = "zear"
let cFaceSlotString : string = "face"
let cTailSlotString : string = "tail"

let cHairPrefix : string = "h"
let cEarsPrefix : string = "z"
let cFacePrefix : string = "f"
let cTailPrefix : string = "t"

let cHairSuffix : string = "hir"
let cEarsSuffix : string = "zer"
let cFaceSuffix : string = "fac"
let cTailSuffix : string = "til"


// Property Changed Names
[<Literal>]
let cGearChangeHeadSlot : string = "GearChangedHead"

[<Literal>]
let cGearChangeBodySlot : string = "GearChangedBody"

[<Literal>]
let cGearChangeHandSlot : string = "GearChangedHand"

[<Literal>]
let cGearChangeLegsSlot : string = "GearChangedLegs"

[<Literal>]
let cGearChangeFeetSlot : string = "GearChangedFeet"


[<Literal>]
let cDyeChangeHeadSlot1 : string = "DyeChanged_HeadSlot1"

[<Literal>]
let cDyeChangeBodySlot1 : string = "DyeChanged_BodySlot1"

[<Literal>]
let cDyeChangeHandSlot1 : string = "DyeChanged_HandSlot1"

[<Literal>]
let cDyeChangeLegsSlot1 : string = "DyeChanged_LegsSlot1"

[<Literal>]
let cDyeChangeFeetSlot1 : string = "DyeChanged_FeetSlot1"


[<Literal>]
let cDyeChangeHeadSlot2 : string = "DyeChanged_HeadSlot2"

[<Literal>]
let cDyeChangeBodySlot2 : string = "DyeChanged_BodySlot2"

[<Literal>]
let cDyeChangeHandSlot2 : string = "DyeChanged_HandSlot2"

[<Literal>]
let cDyeChangeLegsSlot2 : string = "DyeChanged_LegsSlot2"

[<Literal>]
let cDyeChangeFeetSlot2 : string = "DyeChanged_FeetSlot2"



let cDyeList    : string list =
    let dyeDict = 
        let res =
            System.Threading.Tasks.Task.Run<System.Collections.Generic.Dictionary<int,string>>(fun () ->
                xivModdingFramework.Materials.FileTypes.STM.GetDyeNames()
            ).Result
        res |> Seq.map(fun kvp -> kvp.Value) |> Seq.toList
    dyeDict