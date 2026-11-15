module UiState

open SharpDX.Direct2D1

//App-level UI Parameters.
//Glamour density option lives here so it survives view changes as well as relaunches
//NPC Parts toggle lives here for the same reason.
[<Literal>]
let Simplified = "Simple"

[<Literal>]
let Advanced = "Advanced"

[<Literal>]
let private DensityKey = "glamourDensity"

[<Literal>]
let private NpcPartsKey = "showNPCParts"

let mutable private density =
    match UiPreferences.get DensityKey with
    | Some value when value = Advanced -> Advanced
    | _ -> Simplified
    
let glamourDensity () = density
let isSimplified () = density = Simplified
let isAdvanced () = density = Advanced

let mutable private showNPC =
    match UiPreferences.get NpcPartsKey with
    | Some value -> value = "true"
    | None -> false //Off by default, since NPC building isn't a primary goal of HC
    
let showNPCParts () = showNPC


let setShowNPCParts (value: bool) =
    if value <> showNPC then
        showNPC <- value
        UiPreferences.set NpcPartsKey (Some(if value then "true" else "false"))
        
let setGlamDensity (value: string) =
    let value = if value = Advanced then Advanced else Simplified
    if value <> density then
        density <- value
        UiPreferences.set DensityKey (Some value)
        UIEvents.publish "GlamourDensityChanged"