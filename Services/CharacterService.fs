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

// Integer Customizations
let mutable _currentHeight          : int               = 50
let mutable _currentBustSize        : int               = 50


// Color Customizations
let mutable _currentEyeColor        : SharpDX.Color     = SharpDX.Color.Black
let mutable _currentHairColor       : SharpDX.Color     = SharpDX.Color.Black
let mutable _currentHighlightColor  : SharpDX.Color     = SharpDX.Color.Black
let mutable _currentSkinColor       : SharpDX.Color     = SharpDX.Color.Black
let mutable _currentLipColor        : SharpDX.Color     = SharpDX.Color.Black
let mutable _currentTattooColor     : SharpDX.Color     = SharpDX.Color.Black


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