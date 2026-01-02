module CharacterService


open GearItemService


// Race information
let mutable _currentRace             : string            = "Hyur"
let mutable _currentTribe            : string            = "Midlander"
let mutable _currentGender           : string            = "Male"


// Equipped Gear
let mutable _currentHeadGear         : GearItem option   = None
let mutable _currentBodyGear         : GearItem option   = None
let mutable _currentHandGear         : GearItem option   = None
let mutable _currentLegsGear         : GearItem option   = None
let mutable _currentFeetGear         : GearItem option   = None


// Equipped Accessories
let mutable _currentPrimaryTool      : GearItem option   = None
let mutable _currentSecondaryTool    : GearItem option   = None
let mutable _currentEarringItem      : GearItem option   = None
let mutable _currentNecklaceItem     : GearItem option   = None
let mutable _currentBraceletItem     : GearItem option   = None
let mutable _currentLeftRingItem     : GearItem option   = None
let mutable _currentRightRingItem    : GearItem option   = None