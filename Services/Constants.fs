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

let cDyeList    : string list =
    let dyeDict = 
        let res =
            System.Threading.Tasks.Task.Run<System.Collections.Generic.Dictionary<int,string>>(fun () ->
                xivModdingFramework.Materials.FileTypes.STM.GetDyeNames()
            ).Result
        res |> Seq.map(fun kvp -> kvp.Value) |> Seq.toList
    dyeDict