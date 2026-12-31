module Constants

open System.Text.RegularExpressions

let cHeadString : string = "met"
let cBodyString : string = "top"
let cHandString : string = "glv"
let cLegsString : string = "dwn"
let cFeetString : string = "sho"

let cEarringString : string = "ear"
let cNecklaceString : string = "nek"
let cBraceletString : string = "wrs"
let cRingRightString : string = "rir"
let cRingLeftString : string = "ril"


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


// Bone names
let cBustBoneName : string = "j_mune"
let cTailBoneName : string = "n_sippo"
let cVieraEarBoneName : string = "j_zera"

let cFaceEarBoneName : string = "j_mimi"
let cEarringBoneName : string = "n_ear"
let cFaceEarRight : string = "j_mimi_r"
let cFaceEarLeft : string = "j_mimi_l"

let cRootBoneName : string = "n_root"

let cTailRootBoneName : string = "n_sippo_a"
let cVieraEarRootLeft : string = "j_zera_a_l"
let cVieraEarRootRight : string = "j_zera_a_r"

[<Literal>]
let cBonePaletteSize : int = 256


// Property Changed Names
[<Literal>]
let cGearChangedPrefix : string = "GearChanged"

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
let cDyeChangedPrefix : string = "DyeChanged_"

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


[<Literal>]
let cCharacterChangedPrefix : string = "CharacterChanged_"

[<Literal>]
let cCharacterChangedIdentity : string = cCharacterChangedPrefix + "Identity"

[<Literal>]
let cCharacterChangedHair : string = cCharacterChangedPrefix + "Hair"

[<Literal>]
let cCharacterChangedFace : string = cCharacterChangedPrefix + "Face"

[<Literal>]
let cCharacterChangedEar : string = cCharacterChangedPrefix + "Ear"

[<Literal>]
let cCharacterChangedTail : string = cCharacterChangedPrefix + "Tail"

[<Literal>]
let cCharacterChangedMuscleTone : string = cCharacterChangedPrefix + "MuscleTone"

[<Literal>]
let cCharacterChangedFaceDetail : string = cCharacterChangedPrefix + "FaceDetail"

[<Literal>]
let cCharacterChangedFaceLook : string = cCharacterChangedPrefix + "FaceLook"

[<Literal>]
let cCharacterChangedFurPattern : string = cCharacterChangedPrefix + "FurPattern"

[<Literal>]
let cRendererPrefix : string = "Renderer_"

[<Literal>]
let cRendererRebuild : string = cRendererPrefix + "Rebuild"

[<Literal>]
let cRendererReinitialize : string = cRendererPrefix + "Reinitialize"

[<Literal>]
let cAnimationSelectionChanged : string = "Animation_SelectionChanged"

[<Literal>]
let cAnimationTransportChanged : string = "Animation_TransportChanged"

[<Literal>]
let cAnimationStepForward : string = "Animation_StepForward"

[<Literal>]
let cAnimationStepBackwards : string = "Animation_StepBackwards"

[<Literal>]
let cAnimationRestart : string = "Animation_Restart"

[<Literal>]
let cCharacterColorChangedPrefix : string = "CharacterColorChanged_"

[<Literal>]
let cCharacterColorChangedSkin : string = cCharacterColorChangedPrefix + "Skin"

[<Literal>]
let cCharacterColorChangedHair : string = cCharacterColorChangedPrefix + "Hair"

[<Literal>]
let cCharacterColorChangedEyes : string = cCharacterColorChangedPrefix + "Eyes"

[<Literal>]
let cCharacterColorChangedLips : string = cCharacterColorChangedPrefix + "Lips"

[<Literal>]
let cCharacterColorChangedTats : string = cCharacterColorChangedPrefix + "Tats"

[<Literal>]
let cCharacterColorChangedPaint : string = cCharacterColorChangedPrefix + "Paint"

[<Literal>]
let cCharacterColorChangedHighlight : string = cCharacterColorChangedPrefix + "Highlight"

[<Literal>]
let cCharacterColorChangedEye : string = cCharacterColorChangedPrefix + "Eye"

[<Literal>]
let cCharacterColorChangedLip : string = cCharacterColorChangedPrefix + "Lip"

[<Literal>]
let cCharacterColorChangedTattoo : string = cCharacterColorChangedPrefix + "Tattoo"

[<Literal>]
let cCharacterChangedColors : string = cCharacterColorChangedPrefix + "Colors"


[<Literal>]
let cCharacterCustomizationsChanged : string = "CharacterCustomizationsChanged"

let cDyeList    : string list =
    let dyeDict = 
        let res =
            System.Threading.Tasks.Task.Run<System.Collections.Generic.Dictionary<int,string>>(fun () ->
                xivModdingFramework.Materials.FileTypes.STM.GetDyeNames()
            ).Result
        res |> Seq.map(fun kvp -> kvp.Value) |> Seq.toList
    dyeDict


//Adding some game data constants since they're referenced in a couple places
[<Literal>]
let cAlphaThresholdId : uint32 = 0x29AC0223u

[<Literal>]
let cDefaultSpecPower : float32 = 16.0f

[<Literal>]
let cEmissiveColorConstantId = 0x38A64362u

[<Literal>]
let cDiffuseColorConstantId = 0x2C2A34DDu

[<Literal>]
let cScleraColorConstantId  = 0x11C90091u

[<Literal>]
let cShaderIdConstantId     = 0x59BDA0B1u

[<Literal>]
let cNormalScaleConstantId  = 0xB5545FBBu

[<Literal>]
let cVertexAlphaConstantId  = 0xAD94E254u

[<Literal>]
let cLodBiasConstantId      = 0x39551220u

[<Literal>]
let cGrazePowerConstantId    = 0xD62BF368u

[<Literal>]
let cGrazeStrengthConstantId = 0xD07A6A65u

[<Literal>]
let cGlassNormalBlendConstantId = 0xAE4F649Cu

[<Literal>]
let cSpecularMapGlossConstantId = 0x15B70E35u

[<Literal>]
let cTileLodBiasConstantId  = 0x6421DD30u

[<Literal>]
let cOcclusionFloorConstantId = 0xB61D7498u

[<Literal>]
let cIrisSizeConstantId       = 0x37DEA328u

[<Literal>]
let cIrisRingRadiiConstantId  = 0xE18398AEu

[<Literal>]
let cIrisRingSoftConstantId   = 0x5B608CFEu

[<Literal>]
let cIrisSkinTintConstantId   = 0x1A60F60Eu

[<Literal>]
let cIrisOptionMixConstantId  = 0x29253809u

[<Literal>]
let cIrisRingBlendConstantId  = 0x285F72D2u

[<Literal>]
let cIrisRingColorConstantId  = 0x58DE06E2u

[<Literal>]
let cTileScaleConstantId      = 0x2E60B071u

[<Literal>]
let cTileLayerConstantId      = 0x4255F2F4u

[<Literal>]
let cTileStrengthConstantId   = 0x12C6AC9Fu

[<Literal>]
let cSkinTileLodBiasConstId   = 0x6421DD30u

[<Literal>]
let cLipRoughnessConstantId   = 0x3632401Au

[<Literal>]
let cIrisSpecularConstantId   = 0xCB0338DCu

[<Literal>]
let cSheenRateConstantId      = 0x800EE35Fu

[<Literal>]
let cSheenTintConstantId      = 0x1F264897u

[<Literal>]
let cSheenApertureConstantId  = 0xF490F76Eu

[<Literal>]
let cSphereMapIndexConstantId = 0x074953E9u

[<Literal>]
let cIrisThicknessConstantId  = 0x66C93D3Eu

[<Literal>]
let cIrisGlowMixConstantId    = 0x8EA14846u

[<Literal>]
let cIrisGlowScaleConstantId  = 0x7918D232u

[<Literal>]
let cIrisRingGlowConstantId   = 0x7DABA471u

[<Literal>]
let cSkinCompatKeyId        = 0xB616DC5Au

[<Literal>]
let cSkinCompatKeyValue     = 0x600EF9DFu

[<Literal>]
let cVertexColorModeKeyId   = 0xF52CCF05u

[<Literal>]
let cVertexColorMask        = 0xA7D2FF60u

[<Literal>]
let cSkinPartKeyId          = 0x380CAED0u

[<Literal>]
let cSkinPartBody           = 0x2BDB45F1u

[<Literal>]
let cSkinPartFace           = 0xF5673524u

[<Literal>]
let cSkinPartHrothgar       = 0x57FF3B64u

[<Literal>]
let cHairPartKeyId          = 0x24826489u

[<Literal>]
let cHairPartHair           = 0xF7B8956Eu

[<Literal>]
let cHairPartFace           = 0x6E5B8F10u


//Some default pack IDs since it'll make things easier to read.
[<Literal>]
let cPackGear = 0
[<Literal>]
let cPackIris = 1
[<Literal>]
let cPackSkin = 2
[<Literal>]
let cPackHair = 3
[<Literal>]
let cPackTattoo = 4
[<Literal>]
let cPackOcclusion = 5

[<Literal>]
let cRoleNone = 0
[<Literal>]
let cRoleSkin = 1
[<Literal>]
let cRoleHair = 2
[<Literal>]
let cRoleHairHighlight = 3
[<Literal>]
let cRoleEye = 4
[<Literal>]
let cRoleLip = 5
[<Literal>]
let cRoleTattoo = 6
[<Literal>]
let cThroughNone = 0

[<Literal>]
let cColorsetModern = 0
[<Literal>]
let cColorsetLegacy = 1
[<Literal>]
let cThroughSkin = 1
[<Literal>]
let cThroughBlend = 2
[<Literal>]
let cThroughGlass = 3


//Also adding some commonly accessed paths here, though not as literals because I think they might count as dynamic?
let cDummyTexturePattern = Regex("bgcommon\\/texture\\/.*dummy.*\\.tex")

//These paths are literals though.
[<Literal>]
let cTileNormPath = "chara/common/texture/tile_norm_array.tex"

[<Literal>]
let cTileOrbPath = "chara/common/texture/tile_orb_array.tex"

[<Literal>]
let cSphereMapPath = "chara/common/texture/sphere_d_array.tex"

[<Literal>]
let cCmpPath = "chara/xls/charamake/human.cmp"

[<Literal>]
let cShaderParamPath = "common/graphics/chara_shader_param.spm"

[<Literal>]
let cSssKernelPath = "common/graphics/texture/-sss_kernel_ssst.tex"

[<Literal>]
let cShaderTypeCount = 32

[<Literal>]
let cShaderTypeFloats = 16