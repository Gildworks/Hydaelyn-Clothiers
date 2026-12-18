//module CharacterService
namespace Hydaelyn_Clothiers.Services.CharacterService

open GearItemService

open Hydaelyn_Clothiers.Services.EquipSlot

open System

open xivModdingFramework.General.Enums
open xivModdingFramework.Items.DataContainers
open xivModdingFramework.Models.ModelTextures


module CharacterService =

    type LipIntensity =
        | Dark
        | Light
        | NoColor

    type CharacterColorCustomizations =
        {
            Hair            : SharpDX.Color
            ApplyHighlights : bool
            HairHighlight   : SharpDX.Color option
            MainEye         : SharpDX.Color
            Heterochromia   : bool
            OddEye          : SharpDX.Color option
            Skin            : SharpDX.Color
            Lips            : SharpDX.Color
            LipIntensity    : LipIntensity
            Tattoo          : SharpDX.Color
            Facepaint       : SharpDX.Color
        }
        
    type CharacterColorSelections =
        {
            Skin            : int
            Hair            : int
            Highlights      : int
            Eye             : int
            OddEye          : int
            Lip             : int
            Tattoo          : int
            FacePaint       : int
        }
        static member Unset =
            { Skin = -1; Hair = -1; Highlights = -1; Eye = -1; OddEye = -1; Lip = -1; Tattoo = -1; FacePaint = -1 }
            
            
    type FaceCustomizations =
        {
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
        static member Default =
            {
                Features = 0; Eyebrows = 0; EyeShape = 0
                IrisSize = 0; Nose = 0; Jaw = 0
                Mouth = 0; EarShape = 0; FacePaint = 0
                FacePaintFlipped = false; FacePaintLight = false
                FurPattern = 1
            }

    type CharacterCustomizations =
        {
            Height          : int
            MuscleTone      : int option
            Bust            : int option
            EarLength       : int option
            TailLength      : int option
            Face            : FaceCustomizations
            Colors          : CharacterColorCustomizations
            ColorSelections : CharacterColorSelections
        }

    type CharacterModel =
        {
            Race            : XivBaseRace
            Tribe           : XivSubRace
            Gender          : XivGender
            Hair            : XivCharacter option
            Ears            : XivCharacter option
            Face            : XivCharacter option
            Tail            : XivCharacter option
            Customizations  : CharacterCustomizations
        }
 

    type DyedGear =
        {
            Item        : GearItem
            DyeSlot1    : int option
            DyeSlot2    : int option
            // FFXIV data accounts for 4 dye slots, displaying 2 to the players
            // Slots 3 and 4 are included here but commented out for now.
            // This will make implementing later easier, if the game adds them.
            //DyeSlot3    : int option
            //DyeSlot4    : int option
        }


    type GlamourModel =
        {
            Head            : DyedGear option
            Body            : DyedGear option
            Hands           : DyedGear option
            Legs            : DyedGear option
            Feet            : DyedGear option

            PrimaryTool     : DyedGear option
            SecondaryTool   : DyedGear option
            Earrings        : DyedGear option
            Necklace        : DyedGear option
            Bracelets       : DyedGear option
            LeftRing        : DyedGear option
            RightRing       : DyedGear option
        }


    //========================================================================
    //      Defaults
    //========================================================================
    //================================
    //      Character
    //================================

    let _defaultColors = 
        {
            Hair = SharpDX.Color.Black
            ApplyHighlights = false
            HairHighlight = None
            MainEye = SharpDX.Color.Black
            Heterochromia = false
            OddEye = None
            Skin = SharpDX.Color.Tan
            Lips = SharpDX.Color.Red
            LipIntensity = LipIntensity.NoColor
            Tattoo = SharpDX.Color.BlueViolet
            Facepaint = SharpDX.Color.AliceBlue
        }

    let _defaultCustomizations =
        {
            Height = 50
            MuscleTone = Some 50
            Bust = None
            EarLength = None
            TailLength = None
            Face = FaceCustomizations.Default
            Colors = _defaultColors
            ColorSelections = CharacterColorSelections.Unset
        }

    let _defaultCharacter : CharacterModel =
        {
            Race = XivBaseRace.Hyur
            Tribe = XivSubRace.Hyur_Midlander
            Gender = XivGender.Male
            Hair = None
            Ears = None
            Face = None
            Tail = None
            Customizations = _defaultCustomizations
        }


    //================================
    //      Glamour
    //================================

    let _defaultGear : GlamourModel =
        {
            Head = None
            Body = None
            Hands = None
            Legs = None
            Feet = None

            PrimaryTool = None
            SecondaryTool = None
            Earrings = None
            Necklace = None
            Bracelets = None
            LeftRing = None
            RightRing = None
        }

    //===============================================================
    // Character Service Definition
    //===============================================================

    type GlamourService() =
        let mutable _characterModel = _defaultCharacter
        let mutable _glamourModel = _defaultGear


        //============================
        // Character Methods
        //============================

        // Race
        member this.GetCharacterRace =
            _characterModel.Race

        member this.SetCharacterRace (v: XivBaseRace) =
            _characterModel <- { _characterModel with Race = v }


        // Tribe
        member this.GetCharacterTribe =
            _characterModel.Tribe

        member this.SetCharacterTribe (v: XivSubRace) =
            _characterModel <- { _characterModel with Tribe = v }


        // Gender
        member this.GetCharacterGender =
            _characterModel.Gender

        member this.SetCharacterGender (v: XivGender) =
            _characterModel <- { _characterModel with Gender = v }


        // Hairstyle
        member this.GetCharacterHairstyle =
            _characterModel.Hair

        member this.SetCharacterHairStyle (v: XivCharacter option) =
            _characterModel <- { _characterModel with Hair = v }


        // Face
        member this.GetCharacterFace =
            _characterModel.Face

        member this.SetCharacterFace (v: XivCharacter option) =
            _characterModel <- { _characterModel with Face = v }


        // Ears
        member this.GetCharacterEars =
            _characterModel.Ears

        member this.SetCharacterEars (v: XivCharacter option) =
            _characterModel <- { _characterModel with Ears = v }

        
        // Tail
        member this.GetCharacterTail =
            _characterModel.Tail

        member this.SetCharacterTail (v: XivCharacter option) =
            _characterModel <- { _characterModel with Tail = v }


        // Customizations
        member this.GetCharacterCustomizations =
            _characterModel.Customizations

        member this.SetCharacterCustomizations (v: CharacterCustomizations) =
            _characterModel <- { _characterModel with Customizations = v }


        // Get Full Race
        member this.GetCharacterFullRace =
            match _characterModel.Race with
            | XivBaseRace.Hyur ->
                match _characterModel.Tribe, _characterModel.Gender with
                | XivSubRace.Hyur_Midlander, XivGender.Male -> XivRace.Hyur_Midlander_Male
                | XivSubRace.Hyur_Midlander, XivGender.Female -> XivRace.Hyur_Midlander_Female
                | XivSubRace.Hyur_Highlander, XivGender.Male -> XivRace.Hyur_Highlander_Male
                | XivSubRace.Hyur_Highlander, XivGender.Female -> XivRace.Hyur_Highlander_Female
                | _ -> failwith "Unknown or invalid tribe or gender for base race"
            | XivBaseRace.Elezen ->
                match _characterModel.Gender with
                | XivGender.Male -> XivRace.Elezen_Male
                | XivGender.Female -> XivRace.Elezen_Female
                | _ -> failwith "Unknown or invalid gender for base race"

            | XivBaseRace.Lalafell ->
                match _characterModel.Gender with
                | XivGender.Male -> XivRace.Lalafell_Male
                | XivGender.Female -> XivRace.Lalafell_Female
                | _ -> failwith "Unknown or invalid gender for base race"
            | XivBaseRace.Miqote ->
                match _characterModel.Gender with
                | XivGender.Male -> XivRace.Miqote_Male
                | XivGender.Female -> XivRace.Miqote_Female
                | _ -> failwith "Unknown or invalid gender for base race"
            | XivBaseRace.Roegadyn ->
                match _characterModel.Gender with
                | XivGender.Male -> XivRace.Roegadyn_Male
                | XivGender.Female -> XivRace.Roegadyn_Female
                | _ -> failwith "Unknown or invalid gender for base race"
            | XivBaseRace.AuRa ->
                match _characterModel.Gender with
                | XivGender.Male -> XivRace.AuRa_Male
                | XivGender.Female -> XivRace.AuRa_Female
                | _ -> failwith "Unknown or invalid gender for base race"
            | XivBaseRace.Hrothgar ->
                match _characterModel.Gender with
                | XivGender.Male -> XivRace.Hrothgar_Male
                | XivGender.Female -> XivRace.Hrothgar_Female
                | _ -> failwith "Unknown or invalid gender for base race"
            | XivBaseRace.Viera ->
                match _characterModel.Gender with
                | XivGender.Male -> XivRace.Viera_Male
                | XivGender.Female -> XivRace.Viera_Female
                | _ -> failwith "Unknown or invalid gender for base race"
            | _ -> failwith "Unknown base race"


        // Get Glamour model
        member this.GetGlamourModel =
            _glamourModel

        // Get Character model
        member this.GetCharacterModel =
            _characterModel


        //============================
        // Gear Methods
        //============================

        member this.GetGearSlot (slot: GearItemSlot) : DyedGear option =
                match slot with
                // Main Gear
                | GearItemSlot.Head -> _glamourModel.Head
                | GearItemSlot.Body -> _glamourModel.Body
                | GearItemSlot.Hand -> _glamourModel.Hands
                | GearItemSlot.Legs -> _glamourModel.Legs
                | GearItemSlot.Feet -> _glamourModel.Feet

                // Accessories
                | GearItemSlot.MainHand -> _glamourModel.PrimaryTool
                | GearItemSlot.OffHand -> _glamourModel.SecondaryTool
                | GearItemSlot.Ears -> _glamourModel.Earrings
                | GearItemSlot.Neck -> _glamourModel.Necklace
                | GearItemSlot.Wrists -> _glamourModel.Bracelets
                | GearItemSlot.FingerL -> _glamourModel.LeftRing
                | GearItemSlot.FingerR -> _glamourModel.RightRing
                | _ -> None //Shouldn't ever hit this, but here just in case.


        member this.SetGearSlot (slot: GearItemSlot) (item: DyedGear option) =
                match slot with
                // Main Gear
                | GearItemSlot.Head -> _glamourModel <- { _glamourModel with Head = item }
                | GearItemSlot.Body -> _glamourModel <- { _glamourModel with Body = item }
                | GearItemSlot.Hand -> _glamourModel <- { _glamourModel with Hands = item }
                | GearItemSlot.Legs -> _glamourModel <- { _glamourModel with Legs = item }
                | GearItemSlot.Feet -> _glamourModel <- { _glamourModel with Feet = item }

                // Accessories
                | GearItemSlot.MainHand -> _glamourModel <- { _glamourModel with PrimaryTool = item }
                | GearItemSlot.OffHand -> _glamourModel <- { _glamourModel with SecondaryTool = item }
                | GearItemSlot.Ears -> _glamourModel <- { _glamourModel with Earrings = item }
                | GearItemSlot.Neck -> _glamourModel <- { _glamourModel with Necklace = item }
                | GearItemSlot.Wrists -> _glamourModel <- { _glamourModel with Bracelets = item }
                | GearItemSlot.FingerL -> _glamourModel <- { _glamourModel with LeftRing = item }
                | GearItemSlot.FingerR -> _glamourModel <- { _glamourModel with RightRing = item }
                | _ -> () //Shouldn't ever hit this, but here just in case.


        member this.GetDyedGear (item: GearItem) (dyeSlot1: int option) (dyeSlot2: int option) : DyedGear =
            {
                Item = item
                DyeSlot1 = dyeSlot1
                DyeSlot2 = dyeSlot2
            }


        //============================
        // Character Part Methods
        //============================

        member this.GetCharacterPart (slot: GearItemSlot) : XivCharacter option =
            match slot with
            | GearItemSlot.Hair -> _characterModel.Hair
            | GearItemSlot.Face -> _characterModel.Face
            | GearItemSlot.Ear -> _characterModel.Ears
            | GearItemSlot.Tail -> _characterModel.Tail
            | _ -> None //Shouldn't hit this, just a fallback.

        member this.SetCharacterPart (slot: GearItemSlot) (item: XivCharacter option) =
            match slot with
            | GearItemSlot.Hair -> _characterModel <- { _characterModel with Hair = item }
            | GearItemSlot.Face -> _characterModel <- { _characterModel with Face = item }
            | GearItemSlot.Ear  -> _characterModel <- { _characterModel with Ears = item }
            | GearItemSlot.Tail -> _characterModel <- { _characterModel with Tail = item }
            | _ -> () //Shouldn't hit this, just putting it here for completeness.

module CharacterState =
    let character = CharacterService.GlamourService()
    
module RaceFeature =
    type Kind =
        | MuscleTone
        | EarSize
        | TailLength
        | EarLength
        
    let ofRace (race: XivBaseRace) : Kind =
        match race with
        | XivBaseRace.Hyur | XivBaseRace.Roegadyn -> MuscleTone
        | XivBaseRace.Elezen | XivBaseRace.Lalafell -> EarSize
        | XivBaseRace.Viera -> EarLength
        | _ -> TailLength


// Quick module to just convert between our custom colors and XIV Modding Framework's
module CharacterColors =
    
    let toCustomModelColors (colors: CharacterService.CharacterColorCustomizations) : CustomModelColors =
        let custom = CustomModelColors()

        custom.SkinColor <- colors.Skin
        custom.EyeColor <- colors.MainEye
        custom.HairColor <- colors.Hair
        custom.TattooColor <- colors.Tattoo

        //Since the framework still samples the highlight color even when it's disabled,
        //  we just match it to the main hair color if the highlights are disabled.
        custom.HairHighlightColor <-
            if colors.ApplyHighlights then
                colors.HairHighlight
                |> Option.defaultValue colors.Hair
                |> Nullable
            else
                Nullable colors.Hair

        // Lip color intensity set to "None" should just use the neutral default
        match colors.LipIntensity with
        | CharacterService.LipIntensity.Dark
        | CharacterService.LipIntensity.Light -> custom.LipColor <- colors.Lips
        | CharacterService.LipIntensity.NoColor ->
            custom.LipColor <- SharpDX.Color(0uy, 0uy, 0uy, 0uy)

        custom

    // Limbal Ring Stuff
    let supportsLimbalRing (race: XivBaseRace) = race = XivBaseRace.AuRa
    
    let limbalRings (race: XivBaseRace) (features: int) : float32 * float32 =
        if not (supportsLimbalRing race) then 0.0f, 0.0f
        else
            let bit b = if (features >>> b) &&& 1 = 1 then 1.0f else 0.0f
            bit 6, bit 5
            
            
    let private decoded (c: SharpDX.Color) =
        let square (b: byte) =
            let v = float32 b/255.0f in v * v
        [| square c.R; square c.G; square c.B; float32 c.A / 255.0f |]
        
    let private decodedPaint (c: SharpDX.Color) =
        let square (b: byte) =
            let v = float32 b/255.0f
            float32 (min 255 (int (v * v * 255.0f))) / 255.0f
        [| square c.R; square c.G; square c.B; float32 c.A / 255.0f |]            
            
    // Face Paint Stuff
    let private facePaintUV (flipped: bool) =
        if flipped then [| -1.0f; 1.0f; 0.0f; 0.0f |] else [| 1.0f; 0.0f; 0.0f; 0.0f |]

    let toPalette
        (colors: CustomModelColors)
        (oddEye: SharpDX.Color option)
        (limbalRings: float32 * float32)
        (muscle: float32)
        (facePaint: SharpDX.Color option)
        (fpFlipped: bool) : float32[] =
            
        let highlight =
            if colors.HairHighlightColor.HasValue then colors.HairHighlightColor.Value
            else colors.HairColor
            
        let ringLeft, ringRight = limbalRings
        let eyeSlot (ring: float32) (c: SharpDX.Color) =
            let v = decoded c
            v[3] <- ring
            v
            
        let skinSlot =
            let v = decoded colors.SkinColor
            v[3] <- muscle
            v

        Array.concat [
            skinSlot
            decoded colors.HairColor
            decoded highlight
            eyeSlot ringLeft colors.EyeColor
            decoded colors.LipColor
            decoded colors.TattooColor
            eyeSlot ringRight (defaultArg oddEye colors.EyeColor)
            (
                match facePaint with
                | Some paint -> decodedPaint paint
                | None -> [| 0.0f; 0.0f; 0.0f; 0.0f |]
            )
            facePaintUV fpFlipped
        ]
