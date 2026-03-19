module CharacterService


open GearItemService


//========================================================================
//      Base Character Model
//========================================================================

// Race information
let mutable _currentRace            : string            = "Hyur"
let mutable _currentTribe           : string            = "Midlander"
let mutable _currentGender          : string            = "Male"


// Base Parts
let mutable _currentHairModel       : GearItem option   = None
let mutable _currentEarModel        : GearItem option   = None
let mutable _currentFaceModel       : GearItem option   = None
let mutable _currentTailModel       : GearItem option   = None


//========================================================================
//      Character Customizations
//========================================================================

// Integer (Slider) Customizations
let mutable _currentHeight          : int               = 50
let mutable _muscleTone             : int               = 50
let mutable _currentBustSize        : int               = 50
let mutable _earLength              : int               = 50
let mutable _tailLength             : int               = 50


// Color Customizations
let mutable _currentEyeColor        : SharpDX.Color     = SharpDX.Color.Black
let mutable _currentOddEyeColor     : SharpDX.Color     = SharpDX.Color.Black
let mutable _currentHairColor       : SharpDX.Color     = SharpDX.Color.Black
let mutable _currentHighlightColor  : SharpDX.Color     = SharpDX.Color.Black
let mutable _currentSkinColor       : SharpDX.Color     = SharpDX.Color.Black
let mutable _currentLipColor        : SharpDX.Color     = SharpDX.Color.Black
let mutable _currentTattooColor     : SharpDX.Color     = SharpDX.Color.Black


// Boolean (Toggle) Customizations
let mutable _addHighlightColor      : bool              = false
let mutable _oddEyes                : bool              = false
let mutable _tattooReverse          : bool              = false


// Background Toggles
let mutable _hasMuscleTone          : bool              = true
let mutable _isFemale               : bool              = false
let mutable _hasEarLength           : bool              = false
let mutable _hasTailLength          : bool              = false
let mutable _hasEarShape            : bool              = false
let mutable _hasFangLength          : bool              = false

// String (Radio Selector) Customizations
let mutable _currentJaw             : string            = ""
let mutable _currentEyeShape        : string            = ""
let mutable _currentIrisSize        : string            = ""
let mutable _currentEyebrows        : string            = ""
let mutable _currentNose            : string            = ""
let mutable _currentMouth           : string            = ""
let mutable _currentLipIntensity    : string            = ""
let mutable _currentEarShape        : string            = ""
let mutable _currentFangLength      : string            = ""
let mutable _currentPaintIntensity  : string            = ""


// Image (Index) Customizations
// TODO...


//========================================================================
//      Equipment
//========================================================================

// Equipped Gear
let mutable _currentHeadGear        : GearItem option   = None
let mutable _currentBodyGear        : GearItem option   = None
let mutable _currentHandGear        : GearItem option   = None
let mutable _currentLegsGear        : GearItem option   = None
let mutable _currentFeetGear        : GearItem option   = None


// Equipped Accessories
let mutable _currentPrimaryTool     : GearItem option   = None
let mutable _currentSecondaryTool   : GearItem option   = None
let mutable _currentEarringItem     : GearItem option   = None
let mutable _currentNecklaceItem    : GearItem option   = None
let mutable _currentBraceletItem    : GearItem option   = None
let mutable _currentLeftRingItem    : GearItem option   = None
let mutable _currentRightRingItem   : GearItem option   = None