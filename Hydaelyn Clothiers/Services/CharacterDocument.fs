module CharacterDocument

open ConfigService

open Hydaelyn_Clothiers.Services
open Hydaelyn_Clothiers.Services.CharacterItem
open Hydaelyn_Clothiers.Services.CharacterService
open Hydaelyn_Clothiers.Services.CharacterService.CharacterService
open Hydaelyn_Clothiers.Services.EquipSlot

open Serilog

open System
open System.Text.Json.Nodes
open System.Threading.Tasks

open xivModdingFramework.General.Enums

type CharacterDocument =
    {
        Race            : XivBaseRace
        Tribe           : XivSubRace
        Gender          : XivGender
        
        Hair            : int option
        Face            : int option
        Ears            : int option
        Tail            : int option
        
        Skin            : int
        HairColor       : int
        Highlights      : int
        ApplyHighlights : bool
        Eyes            : int
        OddEye          : int
        Heterochromia   : bool
        LimbalRing      : bool
        Lips            : int
        LipIntensity    : LipIntensity
        Tattoo          : int
        FacePaintColor  : int
        
        Height          : int
        Bust            : int option
        MuscleTone      : int option
        EarLength       : int option
        TailLength      : int option
        
        Features        : int
        Eyebrows        : int
        EyeShape        : int
        IrisSize        : int
        Nose            : int
        Jaw             : int
        Mouth           : int
        EarShape        : int
        
        FacePaint       : int
        FacePaintFlipped: bool
        FacePaintLight  : bool
        FurPattern      : int
    }
    
[<Literal>]
let private CurrentVersion = 1
[<Literal>]
let private LimbalRingBits = 0b1100000
let fallbackIdentity : DefaultIdentity =
    { Race = XivBaseRace.Hyur; Tribe = XivSubRace.Hyur_Midlander; Gender = XivGender.Male }

let ofIdentity (identity: DefaultIdentity) : CharacterDocument =
    {
        Race = identity.Race
        Tribe = identity.Tribe
        Gender = identity.Gender
        
        Hair = None
        Face = None
        Ears = None
        Tail = None
        
        Skin = -1
        HairColor = -1
        Highlights = -1
        ApplyHighlights = false
        Eyes = -1
        OddEye = -1
        Heterochromia = false
        LimbalRing = false
        Lips = -1
        LipIntensity = LipIntensity.NoColor
        Tattoo = -1
        FacePaintColor = -1
        
        Height = 50
        Bust = None
        MuscleTone = Some 50
        EarLength = None
        TailLength = None
        
        Features = 0
        Eyebrows = 0
        EyeShape = 0
        IrisSize = 0
        Nose = 0
        Jaw = 0
        Mouth = 0
        EarShape = 0
        
        FacePaint = 0
        FacePaintFlipped = false
        FacePaintLight = false
        FurPattern = 1
    }

let identityOf (document: CharacterDocument) : DefaultIdentity =
    { Race = document.Race; Tribe = document.Tribe; Gender = document.Gender }
    
let describeIdentity (identity: DefaultIdentity) : string =
    let race = GameTerm.RaceName(identity.Race, identity.Gender)
    let clan = GameTerm.ClanName(identity.Tribe, identity.Gender)
    $"{race}, {clan}, {CharacterOptions.genderDisplayName identity.Gender}"
    
let describe (document: CharacterDocument) : string = describeIdentity (identityOf document)
    
//Current character in the app as a document
let capture () : CharacterDocument =
    let character = CharacterState.character
    let customizations = character.GetCharacterCustomizations
    let colors = customizations.Colors
    let selections = customizations.ColorSelections
    let partNumber slot =
        character.GetCharacterPart slot |> Option.map (fun p -> p.ModelInfo.SecondaryID)
    {
        Race = character.GetCharacterRace
        Tribe = character.GetCharacterTribe
        Gender = character.GetCharacterGender
        
        Hair = partNumber GearItemSlot.Hair
        Face = partNumber GearItemSlot.Face
        Ears = partNumber GearItemSlot.Ear
        Tail = partNumber GearItemSlot.Tail
        
        Skin = selections.Skin
        HairColor = selections.Hair
        Highlights = selections.Highlights
        ApplyHighlights = colors.ApplyHighlights
        Eyes = selections.Eye
        OddEye = selections.OddEye
        Heterochromia = colors.Heterochromia
        LimbalRing =
            CharacterColors.supportsLimbalRing character.GetCharacterRace
            && customizations.Face.Features &&& LimbalRingBits <> 0
        Lips = selections.Lip
        LipIntensity = colors.LipIntensity
        Tattoo = selections.Tattoo
        FacePaintColor = selections.FacePaint
        
        Height = customizations.Height
        Bust = customizations.Bust
        MuscleTone = customizations.MuscleTone
        EarLength = customizations.EarLength
        TailLength = customizations.TailLength
        
        Features = customizations.Face.Features
        Eyebrows = customizations.Face.Eyebrows
        EyeShape = customizations.Face.EyeShape
        IrisSize = customizations.Face.IrisSize
        Nose = customizations.Face.Nose
        Jaw = customizations.Face.Jaw
        Mouth = customizations.Face.Mouth
        EarShape = customizations.Face.EarShape
        
        FacePaint = customizations.Face.FacePaint
        FacePaintFlipped = customizations.Face.FacePaintFlipped
        FacePaintLight = customizations.Face.FacePaintLight
        FurPattern = customizations.Face.FurPattern
    }
    
let private replaced = Event<unit>()

let Replaced = replaced.Publish
let mutable private inFlight : Task = Task.CompletedTask

let apply (document: CharacterDocument) : Async<unit> =
    async {
        let fullRace =
            let probe = GlamourService()
            probe.SetCharacterRace document.Race
            probe.SetCharacterTribe document.Tribe
            probe.SetCharacterGender document.Gender
            probe.GetCharacterFullRace
            
        let! allParts = CharacterParts.getCharacterParts ()
        let partFor slot (number: int option) =
            let parts = CharacterParts.partsForRace allParts fullRace slot
            number
            |> Option.bind (fun n -> parts |> List.tryFind (fun p -> p.ModelInfo.SecondaryID = n))
            |> Option.orElse (List.tryHead parts)
            
        let raceId = CharacterOptions.charaMakeRaceId document.Tribe document.Gender
        let lipKind =
            match document.LipIntensity with
            | LipIntensity.Light -> ColorPalette.LipLight
            | _ -> ColorPalette.LipDark
        let paintKind =
            if document.FacePaintLight then ColorPalette.FacePaintLight else ColorPalette.FacePaintDark
        let kinds =
            [ ColorPalette.Skin; ColorPalette.Hair; ColorPalette.Highlights; ColorPalette.EyeColor; lipKind; ColorPalette.Tattoo; paintKind ]
        let! palettes =
            kinds
            |> List.map (fun kind ->
                async {
                    let! palette = ColorPalette.getPalette raceId kind ColorPalette.Render
                    return kind, palette
                }    
            )
            |> Async.Sequential
        let paletteOf kind = palettes |> Array.find (fun (k, _) -> k = kind) |> snd
        
        let resolve kind (stored: int) =
            let count = (paletteOf kind).Colors.Length
            if stored >= 0 && stored < count then stored else ColorPalette.Defaults.forPaletteKind kind
        let colorAt kind index =
            (paletteOf kind).Colors |> List.tryItem index |> Option.map (ColorPalette.toRenderColor kind)
            
        let skin = resolve ColorPalette.Skin document.Skin
        let hair = resolve ColorPalette.Hair document.HairColor
        let highlights = resolve ColorPalette.Highlights document.Highlights
        let eyes = resolve ColorPalette.EyeColor document.Eyes
        let oddEye =
            if document.OddEye >= 0 then resolve ColorPalette.EyeColor document.OddEye else -1
        let lips = resolve lipKind document.Lips
        let tattoo = resolve ColorPalette.Tattoo document.Tattoo
        let facePaint = resolve paintKind document.FacePaintColor
        
        do! AppWindows.onUiAsync (fun () ->
            let character = CharacterState.character
            character.SetCharacterRace document.Race
            character.SetCharacterTribe document.Tribe
            character.SetCharacterGender document.Gender
            
            character.SetCharacterPart GearItemSlot.Hair (partFor GearItemSlot.Hair document.Hair)
            character.SetCharacterPart GearItemSlot.Face (partFor GearItemSlot.Face document.Face)
            character.SetCharacterPart GearItemSlot.Ear (partFor GearItemSlot.Ear document.Ears)
            character.SetCharacterPart GearItemSlot.Tail (partFor GearItemSlot.Tail document.Tail)
           
            let current = character.GetCharacterCustomizations
            let colors = current.Colors
            character.SetCharacterCustomizations
                { current with
                    Height = document.Height
                    Bust = document.Bust
                    MuscleTone = document.MuscleTone
                    EarLength = document.EarLength
                    TailLength = document.TailLength
                    Face =
                        {
                            Features = document.Features
                            Eyebrows = document.Eyebrows
                            EyeShape = document.EyeShape
                            IrisSize = document.IrisSize
                            Nose = document.Nose
                            Jaw = document.Jaw
                            Mouth = document.Mouth
                            EarShape = document.EarShape
                            FacePaint = document.FacePaint
                            FacePaintFlipped = document.FacePaintFlipped
                            FacePaintLight = document.FacePaintLight
                            FurPattern = document.FurPattern
                        }
                    ColorSelections =
                        { Skin = skin; Hair = hair; Highlights = highlights; Eye = eyes; OddEye = oddEye; Lip = lips; Tattoo = tattoo; FacePaint = facePaint }
                    Colors =
                        { colors with
                            Skin = colorAt ColorPalette.Skin skin |> Option.defaultValue colors.Skin
                            Hair = colorAt ColorPalette.Hair hair |> Option.defaultValue colors.Hair
                            HairHighlight = colorAt ColorPalette.Highlights highlights
                            ApplyHighlights = document.ApplyHighlights
                            MainEye = colorAt ColorPalette.EyeColor eyes |> Option.defaultValue colors.MainEye
                            OddEye = if oddEye >= 0 then colorAt ColorPalette.EyeColor oddEye else None
                            Heterochromia = document.Heterochromia
                            Lips = colorAt lipKind lips |> Option.defaultValue colors.Lips
                            LipIntensity = document.LipIntensity
                            Tattoo = colorAt ColorPalette.Tattoo tattoo |> Option.defaultValue colors.Tattoo
                            Facepaint = colorAt paintKind facePaint |> Option.defaultValue colors.Facepaint
                        }
                }
            UIEvents.publish Constants.cCharacterChangedIdentity
            UIEvents.publish Constants.cCharacterCustomizationsChanged
            UIEvents.publish Constants.cCharacterChangedColors
            replaced.Trigger()
            DocumentState.setBaseline()
        )
    }
    
let applyInBackground (document: CharacterDocument) : unit =
    let work =
        async {
            try do! apply document
            with ex -> Log.Error("Could not apply the character: {Exception}", ex)
        }
    inFlight <- Async.StartAsTask work
    
let settled () : Async<unit> = Async.AwaitTask inFlight


//Writing to and reading from JSON
let private text (v: string) : JsonNode | null = JsonValue.Create(v) :> JsonNode | null
let private number (v: int)  : JsonNode | null = JsonValue.Create(v) :> JsonNode | null
let private flag (v: bool)   : JsonNode | null = JsonValue.Create(v) :> JsonNode | null

let toJson (document: CharacterDocument) : JsonObject =
    let root = JsonObject()
    root["Version"] <- number CurrentVersion
    root["Race"] <- text (string document.Race)
    root["Tribe"] <- text (string document.Tribe)
    root["Gender"] <- text (string document.Gender)
    
    let parts = JsonObject()
    let part (name: string) (value: int option) = value |> Option.iter (fun n -> parts[name] <- number n)
    part "Hair" document.Hair
    part "Face" document.Face
    part "Ears" document.Ears
    part "Tail" document.Tail
    root["Parts"] <- parts

    let colors = JsonObject()
    colors["Skin"] <- number document.Skin
    colors["Hair"] <- number document.HairColor
    colors["Highlights"] <- number document.Highlights
    colors["ApplyHighlights"] <- flag document.ApplyHighlights
    colors["Eyes"] <- number document.Eyes
    colors["OddEye"] <- number document.OddEye
    colors["Heterochromia"] <- flag document.Heterochromia
    colors["LimbalRing"] <- flag document.LimbalRing
    colors["Lips"] <- number document.Lips
    colors["LipIntensity"] <- text (string document.LipIntensity)
    colors["Tattoo"] <- number document.Tattoo
    colors["FacePaintColor"] <- number document.FacePaintColor
    root["Colors"] <- colors

    let body = JsonObject()
    body["Height"] <- number document.Height
    let slider (name: string) (value: int option) = value |> Option.iter (fun n -> body[name] <- number n)
    slider "Bust" document.Bust
    slider "MuscleTone" document.MuscleTone
    slider "EarLength" document.EarLength
    slider "TailLength" document.TailLength
    root["Body"] <- body
    
    let face = JsonObject()
    face.["Features"] <- number document.Features
    face.["Eyebrows"] <- number document.Eyebrows
    face.["EyeShape"] <- number document.EyeShape
    face.["IrisSize"] <- number document.IrisSize
    face.["Nose"] <- number document.Nose
    face.["Jaw"] <- number document.Jaw
    face.["Mouth"] <- number document.Mouth
    face.["EarShape"] <- number document.EarShape
    face.["FacePaint"] <- number document.FacePaint
    face.["FacePaintFlipped"] <- flag document.FacePaintFlipped
    face.["FacePaintLight"] <- flag document.FacePaintLight
    face.["FurPattern"] <- number document.FurPattern
    root.["FaceOptions"] <- face
    
    root
    
let private child (node: JsonNode) (key: string) : JsonNode | null =
    match node with
    | :? JsonObject as o ->
        let mutable value : JsonNode | null = null
        if o.TryGetPropertyValue(key, &value) then value else null
    | _ -> null

let private intOf (node: JsonNode) : int option =
    match node with
    | :? JsonValue as v ->
        match v.TryGetValue<int>() with
        | true, i -> Some i
        | _ -> None
    | _ -> None

let private boolOf (node: JsonNode) : bool option =
    match node with
    | :? JsonValue as v ->
        match v.TryGetValue<bool>() with
        | true, b -> Some b
        | _ -> None
    | _ -> None

let private enumOf<'E when 'E : struct and 'E : (new : unit -> 'E) and 'E :> ValueType> (node: JsonNode) : 'E option =
    match node with
    | :? JsonValue as v ->
        match v.TryGetValue<string>() with
        | true, name ->
            match Enum.TryParse<'E>(name, true) with
            | true, value -> Some value
            | _ -> None
        | _ -> None
    | _ -> None

let private lipIntensityOf (node: JsonNode) : LipIntensity option =
    match node with
    | :? JsonValue as v ->
        match v.TryGetValue<string>() with
        | true, "Dark" -> Some LipIntensity.Dark
        | true, "Light" -> Some LipIntensity.Light
        | true, "NoColor" -> Some LipIntensity.NoColor
        | _ -> None
    | _ -> None
    

let fromJson (node: JsonNode) : CharacterDocument option =
    match enumOf<XivBaseRace> (child node "Race"), enumOf<XivSubRace> (child node "Tribe"), enumOf<XivGender> (child node "Gender") with
    | Some race, Some tribe, Some gender when tribe.GetBaseRace() = race ->
        let blank = ofIdentity { Race = race; Tribe = tribe; Gender = gender }
        let parts = child node "Parts"
        let colors = child node "Colors"
        let body = child node "Body"
        let face = child node "FaceOptions"
        let index (key: string) fallback = intOf (child colors key) |> Option.defaultValue fallback
        let toggle (key: string) fallback = boolOf (child colors key) |> Option.defaultValue fallback
        let option (key: string) fallback = intOf (child face key) |> Option.defaultValue fallback
        let faceFlag (key: string) fallback = boolOf (child face key) |> Option.defaultValue fallback
        let features =
            match intOf (child face "Features") with
            | Some bits -> bits
            | None when toggle "LimbalRing" false
                        && CharacterColors.supportsLimbalRing race -> LimbalRingBits
            | None -> 0
        Some
            { blank with
                Hair = intOf (child parts "Hair")
                Face = intOf (child parts "Face")
                Ears = intOf (child parts "Ears")
                Tail = intOf (child parts "Tail")
                Skin = index "Skin" blank.Skin
                HairColor = index "Hair" blank.HairColor
                Highlights = index "Highlights" blank.Highlights
                ApplyHighlights = toggle "ApplyHighlights" blank.ApplyHighlights
                Eyes = index "Eyes" blank.Eyes
                OddEye = index "OddEye" blank.OddEye
                Heterochromia = toggle "Heterochromia" blank.Heterochromia
                LimbalRing = toggle "LimbalRing" blank.LimbalRing
                Lips = index "Lips" blank.Lips
                LipIntensity = lipIntensityOf (child colors "LipIntensity") |> Option.defaultValue blank.LipIntensity
                Tattoo = index "Tattoo" blank.Tattoo
                FacePaintColor = index "FacePaintColor" blank.FacePaintColor
                Height = intOf (child body "Height") |> Option.defaultValue blank.Height
                Bust = intOf (child body "Bust") |> Option.orElse blank.Bust
                MuscleTone = intOf (child body "MuscleTone") |> Option.orElse blank.MuscleTone
                EarLength = intOf (child body "EarLength") |> Option.orElse blank.EarLength
                TailLength = intOf (child body "TailLength") |> Option.orElse blank.TailLength
                Features = features
                Eyebrows = option "Eyebrows" blank.Eyebrows
                EyeShape = option "EyeShape" blank.EyeShape
                IrisSize = option "IrisSize" blank.IrisSize
                Nose = option "Nose" blank.Nose
                Jaw = option "Jaw" blank.Jaw
                Mouth = option "Mouth" blank.Mouth
                EarShape = option "EarShape" blank.EarShape
                FacePaint = option "FacePaint" blank.FacePaint
                FacePaintFlipped = faceFlag "FacePaintFlipped" blank.FacePaintFlipped
                FacePaintLight = faceFlag "FacePaintLight" blank.FacePaintLight
                FurPattern = option "FurPattern" blank.FurPattern }
    | _ -> None
    
    
let parse (json: string) : CharacterDocument option =
    try fromJson (JsonNode.Parse json)
    with ex ->
        Log.Warning("A saved character could not be read from the file: {Message}", ex.Message)
        None
        
let serialize (document: CharacterDocument) : string = (toJson document).ToJsonString()

//Adding multiple default slots. Only one is assignable for now though
[<Literal>]
let private ActiveSlotKey = "activeCharacterSlot"

[<Literal>]
let PlateCount = 4

let activeSlot () : int =
    match UiPreferences.get ActiveSlotKey with
    | Some stored ->
        match Int32.TryParse stored with
        | true, slot when slot >= 1 && slot <= PlateCount -> slot
        | _ -> 1
    | None -> 1
    
let setActiveSlot (slot: int) =
    if slot >= 1 && slot <= PlateCount then
        UiPreferences.set ActiveSlotKey (Some (string slot))

let plate (slot: int) : CharacterDocument option =
    Current() |> Option.bind (fun c -> Map.tryFind slot c.Plates) |> Option.bind parse
    
let savedDefault () : CharacterDocument option = plate (activeSlot ())

let defaultDocument () : CharacterDocument =
    savedDefault ()
    |> Option.orElse (Current() |> Option.bind _.DefaultIdentity |> Option.map ofIdentity)
    |> Option.defaultWith (fun () -> ofIdentity fallbackIdentity)
    
let saveCurrentToPlate (slot: int) : Result<unit, string> =
    let document = capture ()
    let saved =
        Update(fun c ->
            {
                c with
                    Plates = Map.add slot (serialize document) c.Plates
                    DefaultIdentity = if slot = activeSlot () then Some (identityOf document) else c.DefaultIdentity
            }
        )
    if saved = Ok () then setActiveSlot slot
    saved