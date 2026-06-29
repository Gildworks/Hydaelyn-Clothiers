//module CharacterService
namespace Hydaelyn_Clothiers.Services.CharacterService


open GearItemService

open Hydaelyn_Clothiers.Services.EquipSlot

open xivModdingFramework.General.Enums


module CharacterService =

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
            LipIntensity    : string
            Tattoo          : SharpDX.Color
            Facepaint       : SharpDX.Color
        }

    type CharacterCustomizations =
        {
            Height          : int
            HasMuscle       : bool
            MuscleTone      : int option
            IsFemale        : bool
            Bust            : int option
            HasEarSlider    : bool
            EarLength       : int option
            HasTailSlider   : bool
            TailLength      : int option
            Colors          : CharacterColorCustomizations
        }

    type CharacterModel =
        {
            Race            : XivBaseRace
            Tribe           : XivSubRace
            Gender          : XivGender
            Hair            : GearItem option
            Ears            : GearItem option
            Face            : GearItem option
            Tail            : GearItem option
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
            LipIntensity = "Dark"
            Tattoo = SharpDX.Color.BlueViolet
            Facepaint = SharpDX.Color.AliceBlue
        }

    let _defaultCustomizations =
        {
            Height = 50
            HasMuscle = true
            MuscleTone = Some 50
            IsFemale = false
            Bust = None
            HasEarSlider = false
            EarLength = None
            HasTailSlider = false
            TailLength = None
            Colors = _defaultColors
        }

    let _defaultCharacter : CharacterModel =
        {
            Race = XivBaseRace.Hyur
            Tribe = XivSubRace.Hyur_Midlander
            Gender = XivGender.Female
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

        member this.SetCharacterHairStyle (v: GearItem option) =
            _characterModel <- { _characterModel with Hair = v }


        // Ears
        member this.GetCharacterEars =
            _characterModel.Ears

        member this.SetCharacterEars (v: GearItem option) =
            _characterModel <- { _characterModel with Ears = v }

        
        // Tail
        member this.GetCharacterTail =
            _characterModel.Tail

        member this.SetCharacterTail (v: GearItem option) =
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


module CharacterState =
    let character = CharacterService.GlamourService()