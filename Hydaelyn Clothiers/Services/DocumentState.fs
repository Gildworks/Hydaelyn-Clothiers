module DocumentState

open System

open GearItemService

open Hydaelyn_Clothiers.Services.CharacterItem
open Hydaelyn_Clothiers.Services.CharacterService
open Hydaelyn_Clothiers.Services.CharacterService.CharacterService

open xivModdingFramework.General.Enums
open xivModdingFramework.Items.DataContainers

//A state describing a document. Tracks changes for the unsaved changes marker.
//Only things that would affect a save file are tracked, and only when they change from whatever their original value was.
type private Snapshot =
    {
        Race            : XivBaseRace
        Tribe           : XivSubRace
        Gender          : XivGender
        Parts           : string list
        Selections      : CharacterColorSelections
        OddEye          : SharpDX.Color option
        Facepaint       : SharpDX.Color
        ApplyHighlights : bool
        Heterochromia   : bool
        LipIntensity    : LipIntensity
        Height          : int
        MuscleTone      : int
        Bust            : int
        EarLength       : int
        TailLength      : int
        Face            : FaceCustomizations
        Gear            : (string * int * int) list
    }
    
let private partKey (part: XivCharacter option) =
    match part with
    | Some p -> p.Name
    | None -> String.Empty
    
let private gearKey (gear: DyedGear option) =
    match gear with
    | Some g -> g.Item.Item.Name, defaultArg g.DyeSlot1 -1, defaultArg g.DyeSlot2 -1
    | None -> String.Empty, -1, -1
    
let resolveSelections (selections: CharacterColorSelections) (intensity: LipIntensity) (paintLight: bool) =
    let resolve kind stored =
        if stored >= 0 then stored else ColorPalette.Defaults.forPaletteKind kind
    {
        Skin = resolve ColorPalette.Skin selections.Skin
        Hair = resolve ColorPalette.Hair selections.Hair
        Highlights = resolve ColorPalette.Hair selections.Highlights
        Eye = resolve ColorPalette.EyeColor selections.Eye
        Lip =
            resolve
                (match intensity with
                 | LipIntensity.Light -> ColorPalette.LipLight
                 | _ -> ColorPalette.LipDark
                )
                selections.Lip
        Tattoo = resolve ColorPalette.Tattoo selections.Tattoo
        FacePaint =
            resolve
                (if paintLight then ColorPalette.FacePaintLight else ColorPalette.FacePaintDark)
                selections.FacePaint
        OddEye = selections.OddEye
    }
    
let private slider (value: int option) = defaultArg value 50

let private snapshot () : Snapshot =
    let character = CharacterState.character
    let model = character.GetCharacterModel
    let gear = character.GetGlamourModel
    let customizations = model.Customizations
    let colors = customizations.Colors
    {
        Race = model.Race
        Tribe = model.Tribe
        Gender = model.Gender
        Parts = [ partKey model.Hair; partKey model.Ears; partKey model.Face; partKey model.Tail ]
        
        Selections = resolveSelections customizations.ColorSelections colors.LipIntensity customizations.Face.FacePaintLight
        OddEye = colors.OddEye
        Facepaint = colors.Facepaint
        ApplyHighlights = colors.ApplyHighlights
        Heterochromia = colors.Heterochromia
        LipIntensity = colors.LipIntensity
        
        Height = customizations.Height
        MuscleTone = slider customizations.MuscleTone
        Bust = slider customizations.Bust
        EarLength = slider customizations.EarLength
        TailLength = slider customizations.TailLength
        Face = customizations.Face
        Gear =
            [
                gearKey gear.Head; gearKey gear.Body; gearKey gear.Hands; gearKey gear.Legs; gearKey gear.Feet
                gearKey gear.PrimaryTool; gearKey gear.SecondaryTool
                gearKey gear.Earrings; gearKey gear.Necklace; gearKey gear.Bracelets
                gearKey gear.LeftRing; gearKey gear.RightRing
            ]
    }
    
let mutable private baseline : Snapshot option = None
let mutable private dirty = false
let private changed = Event<unit>()
let Changed = changed.Publish
let isDirty () = dirty

let private adoptMaterializedDefaults (baseSnapshot: Snapshot) (current: Snapshot) =
    let fillPart (baseKey: string) currentKey =
        if baseKey = String.Empty then currentKey else baseKey
    let fillGear (baseKey: string, baseDye1, baseDye2) (currentKey, currentDye1, currentDye2) =
        if baseKey = String.Empty then (currentKey, currentDye1, currentDye2)
        else (baseKey, baseDye1, baseDye2)
    { baseSnapshot with
        Parts = List.map2 fillPart baseSnapshot.Parts current.Parts
        Gear = List.map2 fillGear baseSnapshot.Gear current.Gear
    }
    
let private refresh () =
    let next =
        match baseline with
        | Some b ->
            let current = snapshot ()
            let b = adoptMaterializedDefaults b current
            baseline <- Some b
            current <> b
        | None -> false
    if next <> dirty then
        dirty <- next
        changed.Trigger()
        
let setBaseline () =
    baseline <- Some (snapshot ())
    refresh ()
    
let initialize () =
    setBaseline ()
    UIEvents.Raised.Add(fun _ -> refresh ())