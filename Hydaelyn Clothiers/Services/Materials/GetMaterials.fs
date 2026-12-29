namespace Hydaelyn_Clothiers.Services.Materials

open Constants

open Serilog

open System

open xivModdingFramework.Materials.DataContainers
open xivModdingFramework.SqPack.FileTypes
open xivModdingFramework.Textures.Enums
open xivModdingFramework.Textures.FileTypes


//Some quick type definitions that will be used for building materials on the GPU instead of the CPU for speeeeeed
type RawTexture =
    {
        Width       : int
        Height      : int
        Pixels      : byte[]
    }

//This one is complicated because it's everything the shader needs to build the material essentially from "scratch".
type LiveMaterialData = 
    {
        Diffuse             : RawTexture option
        Normal              : RawTexture
        Mask                : RawTexture option
        Index               : RawTexture option
        ColorSet            : float32[]
        EmissiveMultiplier  : float32[]
        AlphaMultiplier     : float32
        AllowTranslucency   : bool
        NormalScale         : float32
        TileLodBias        : float32
        OcclusionFloor      : float32
        Through             : int
        GrazePower          : float32
        GrazeStrength       : float32
        VertexAlphaBlend    : float32
        GlassNormalBlend    : float32
        LegacyCompat        : bool
        SpecularMapGloss    : float32
        VertexColorMask     : bool
    }


//Same as above, but for character data rather than gear data
type LiveCharacterData =
    {
        Diffuse             : RawTexture option
        Normal              : RawTexture
        Mask                : RawTexture option
        DiffuseMultiplier   : float32[]
        EmissiveMultiplier  : float32[]
        SecondaryColor      : float32[]
        AlphaMultiplier     : float32
        AllowTranslucency   : bool
        ShaderId            : float32
        BonusRole           : int
        BonusBlends         : bool
        SecondBonusRole     : int
        IsHrothgar          : bool
        IsBodySkin          : bool
        AlphaFromUv2        : bool
        LinearizeDiffuseInShader    : bool
        AlphaThreshold      : float32
        NormalScale         : float32
        VertexAlphaBlend    : float32
        LodBias             : float32
        LipRoughness        : float32
        IrisSpecular        : float32
        IrisSize            : float32
        IrisRingRadii       : float32[]
        IrisRingSoftness    : float32[]
        IrisSkinTintRange   : float32[]
        IrisOptionMix       : float32
        IrisRingBlend       : float32
        IrisRingColor       : float32[]
        TileScale           : float32[]
        TileLayer           : float32
        TileStrength        : float32
        TileLodBias         : float32
        Decal               : RawTexture option
        SheenRate           : float32
        SheenTint           : float32
        SheenAperture       : float32
        SpecularColor       : float32[]
        SphereMapIndex      : float32
        IrisThickness       : float32
        IrisGlow            : float32[]
    }

//This is a fun one because it's mostly small repeating textures like chainmail or linen weave, stuff like that.
type TileSet =
    {
        NormalLayers        : RawTexture[]
        OrbLayers           : RawTexture[]
        SphereLayers        : RawTexture[]
    }


//This is where we send per-material parameters to the fragment shader to select the right shader branch/logic.
// This will be more important later when I finally get up the motivation to split the single uber shader into multiple files for each parameter/shader pack
module MaterialParams = 
    let shaderPackId (pack: ShaderHelpers.EShaderPack) : int =
        match pack with
        | ShaderHelpers.EShaderPack.Iris -> cPackIris
        | ShaderHelpers.EShaderPack.Skin -> cPackSkin
        | ShaderHelpers.EShaderPack.Hair -> cPackHair
        | ShaderHelpers.EShaderPack.CharacterTattoo -> cPackTattoo
        | ShaderHelpers.EShaderPack.CharacterOcclusion -> cPackOcclusion
        | _ -> cPackGear

    
    // The shder pack IDs being sent to the general shader. Hair is excluded because we do some Order Independant Transparency stuff that requires it to have its own shader.
    let coloredPackIds = [ cPackIris; cPackSkin ]

    // Does this material's color come from a color choice in the UI? False if it comes from a colorset.
    let isColoredPack (pack: ShaderHelpers.EShaderPack) : bool =
        match pack with
        | ShaderHelpers.EShaderPack.Iris
        | ShaderHelpers.EShaderPack.Skin
        | ShaderHelpers.EShaderPack.Hair
        | ShaderHelpers.EShaderPack.CharacterTattoo -> true
        | _ -> false


    // Quick ID to choose a legacy vs Dawntrail path. Technically I think all gear has been updated to the Dawntrail data, but we keep the legacy path in just in case.
    let colorsetVariant (pack: ShaderHelpers.EShaderPack) : int =
        match pack with
        | ShaderHelpers.EShaderPack.CharacterLegacy -> cColorsetLegacy
        | _ -> cColorsetModern

    let colorsetVariants = [ cColorsetModern; cColorsetLegacy ]


//Alright, this is probably the second biggest departure from the previous approach, and certainly the most technically advanced, I barely understand half of this.
//Essentially, FFXIV doesn't have baked textures for most of the gear, especially the newer gear. It's assembled on the GPU and pretty much created live.
//Baking this to a texture is a bit expensive and puts things that SHOULD be handled by the GPU onto the CPU.
//So instead, what I'm trying to do here is reconstruct how the game actually does materials and the like. It definitely seems to result in fewer obvious seams.
module RawMaterials =
    //Dawntrail introduced some differences into the colorset rows with the graphical update, so for simplicity's sake, I'm only handling the updated gear for now.
    //Eventually I'll try to do the same thing for legacy gear, but that's a whole can of worms I'm not ready to open yet.
    let isEligible (mtrl: XivMtrl) : bool =
        let hasShpk =
            match mtrl.ShaderPack with
            | ShaderHelpers.EShaderPack.Character
            | ShaderHelpers.EShaderPack.CharacterLegacy
            | ShaderHelpers.EShaderPack.CharacterGlass
            | ShaderHelpers.EShaderPack.CharacterScroll
            | ShaderHelpers.EShaderPack.CharacterInc
            | ShaderHelpers.EShaderPack.CharacterStockings 
            | ShaderHelpers.EShaderPack.CharacterReflection
            | ShaderHelpers.EShaderPack.CharacterTransparency -> true
            | _ -> false
        hasShpk
        && not (isNull mtrl.ColorSetData)
        && mtrl.ColorSetData.Count >= 1024


    let private alphaMultiplier (mtrl: XivMtrl) : float32 =
        let constant =
            mtrl.ShaderConstants
            |> Seq.tryFind (fun c -> c.ConstantId = cAlphaThresholdId)
        match constant with
        | Some c when c.Values.Count > 0 && c.Values[0] <> 0.0f -> 1.0f / c.Values[0]
        | _ -> 1.0f


    let private emissiveMultiplier (mtrl: XivMtrl) : float32[] =
        let constant =
            mtrl.ShaderConstants
            |> Seq.tryFind (fun c -> c.ConstantId = cEmissiveColorConstantId)
        match constant with
        | Some c when c.Values.Count >= 3 ->
            [| c.Values[0]*c.Values[0]; c.Values[1]*c.Values[1]; c.Values[2]*c.Values[2] |]
        | _ -> [| 1.0f; 1.0f; 1.0f |]


    let colorsetFloats (mtrl: XivMtrl) : float32[] =
        mtrl.ColorSetData
        |> Seq.truncate 1024
        |> Seq.map float32
        |> Array.ofSeq


    //Basically same as above, but this time taking dyes into account
    let dyedColorsetFloats (baseMtrl: XivMtrl) (dye1: int) (dye2: int) : Async<float32[]> =
        async {
            if dye1 < 0 && dye2 < 0 then return colorsetFloats baseMtrl
            else
                let! dyed = DyeMaterial.addDyeToMaterial dye1 dye2 baseMtrl |> Async.AwaitTask
                return colorsetFloats dyed
        }


    let private keyValue (mtrl: XivMtrl) (keyId: uint32) : uint32 option =
        mtrl.ShaderKeys
        |> Seq.tryFind (fun k -> k.KeyId = keyId)
        |> Option.map (fun k -> k.Value)


    //Color constants are stored as sRGB, we need to square them back to ~linear
    let private constColor (mtrl: XivMtrl) (constantId: uint32) (fallback: float32) : float32[] =
        match mtrl.ShaderConstants |> Seq.tryFind (fun c -> c.ConstantId = constantId) with
        | Some c when c.Values.Count >= 3 ->
            [| c.Values[0] * c.Values[0]; c.Values[1] * c.Values[1]; c.Values[2] * c.Values[2] |]
        | _ -> [| fallback * fallback; fallback * fallback; fallback * fallback |]


    let private floatConst (mtrl: XivMtrl) (constantId: uint32) (fallback: float32) : float32 =
        match mtrl.ShaderConstants |> Seq.tryFind (fun c -> c.ConstantId = constantId) with
        | Some c when c.Values.Count >= 1 -> c.Values[0]
        | _ -> fallback
        
        
    let private floatConst2 (mtrl: XivMtrl) (constantId: uint32) (fallback: float32 * float32) : float32[] =
        match mtrl.ShaderConstants |> Seq.tryFind (fun c -> c.ConstantId = constantId) with
        | Some c when c.Values.Count >= 2 -> [| c.Values[0]; c.Values[1] |]
        | _ -> [| fst fallback; snd fallback |]


    //Shaderpacks have things listed as bonus colors or something, handling that here
    let private bonusRoles (mtrl: XivMtrl) : int * bool * int =
        match mtrl.ShaderPack with
        | ShaderHelpers.EShaderPack.Skin ->
            if keyValue mtrl cSkinCompatKeyId = Some cSkinCompatKeyValue then
                cRoleNone, false, cRoleNone
            else
                match keyValue mtrl cSkinPartKeyId with
                | Some v when v = cSkinPartFace -> cRoleLip, true, cRoleNone
                | Some v when v = cSkinPartHrothgar ->
                    // Hrothgar fur: hair color, with the highlight as a second tone
                    cRoleHair, false, cRoleHairHighlight
                | Some v when v = cSkinPartBody -> cRoleNone, false, cRoleNone
                | Some _ -> cRoleNone, false, cRoleNone
                | None -> cRoleLip, true, cRoleNone

        | ShaderHelpers.EShaderPack.Hair ->
            match keyValue mtrl cHairPartKeyId with
            | Some v when v = cHairPartFace -> cRoleTattoo, false, cRoleNone
            | Some v when v = cHairPartHair -> cRoleHairHighlight, false, cRoleNone
            // No key: the bake's default is the highlight, falling back to hair
            | _ -> cRoleHairHighlight, false, cRoleNone

        | ShaderHelpers.EShaderPack.CharacterTattoo ->
            // Tattoo tints toward the tattoo color, or the highlight on faces
            match keyValue mtrl cHairPartKeyId with
            | Some v when v = cHairPartHair -> cRoleHairHighlight, false, cRoleNone
            | _ -> cRoleTattoo, false, cRoleNone

        | _ -> cRoleNone, false, cRoleNone


    let isColorEligible (mtrl: XivMtrl) : bool =
        match mtrl.ShaderPack with
        | ShaderHelpers.EShaderPack.Skin
        | ShaderHelpers.EShaderPack.Iris
        | ShaderHelpers.EShaderPack.CharacterTattoo
        | ShaderHelpers.EShaderPack.Hair
        | ShaderHelpers.EShaderPack.CharacterOcclusion -> true
        | _ -> false


    let loadRawMaterial (mtrl: XivMtrl) (dye1: int) (dye2: int) : Async<LiveMaterialData option> =
        async {
            if not (isEligible mtrl) then return None else

            let mutable diffuse : RawTexture option = None
            let mutable normal  : RawTexture option = None
            let mutable mask    : RawTexture option = None
            let mutable index   : RawTexture option = None

            let textures =
                mtrl.Textures
                |> Seq.filter (fun t ->
                    not (String.IsNullOrWhiteSpace t.Dx11Path)
                    && not (cDummyTexturePattern.IsMatch t.Dx11Path)
                )
                |> Seq.filter (fun t ->
                    t.Sampler.SamplerId <> ShaderHelpers.ESamplerId.g_SamplerSpecularMap1
                    && t.Sampler.SamplerId <> ShaderHelpers.ESamplerId.g_SamplerColorMap1
                    && t.Sampler.SamplerId <> ShaderHelpers.ESamplerId.g_SamplerNormalMap1
                    && t.Sampler.SamplerId <> ShaderHelpers.ESamplerId.g_SamplerWaveMap1                
                )
                |> List.ofSeq

            for tex in textures do
                let usage = mtrl.ResolveFullUsage(tex)
                let wanted =
                    match usage with
                    | XivTexType.Diffuse -> diffuse.IsNone
                    | XivTexType.Specular
                    | XivTexType.Mask
                    | XivTexType.Skin -> mask.IsNone
                    | XivTexType.Normal -> normal.IsNone
                    | XivTexType.Index -> index.IsNone
                    | _ -> false

                if wanted then
                    let! texData = Tex.GetXivTex(tex.Dx11Path, false) |> Async.AwaitTask
                    let! pixels = texData.GetRawPixels() |> Async.AwaitTask
                    let raw = { Width = texData.Width; Height = texData.Height; Pixels = pixels }
                    match usage with
                    | XivTexType.Diffuse -> diffuse <- Some raw
                    | XivTexType.Specular
                    | XivTexType.Mask
                    | XivTexType.Skin -> mask <- Some raw
                    | XivTexType.Normal -> normal <- Some raw
                    | XivTexType.Index -> index <- Some raw
                    | _ -> ()

            match normal with
            | None ->
                //If there's no normal map, there's also no index or opacity source, so we should just fall back to the old baked path to be safe
                return None
            | Some normalTex ->
                let! colorSet = dyedColorsetFloats mtrl dye1 dye2
                return Some {
                    Diffuse = diffuse
                    Normal = normalTex
                    Mask = mask
                    Index = index
                    ColorSet = colorSet
                    EmissiveMultiplier = emissiveMultiplier mtrl
                    AlphaMultiplier = alphaMultiplier mtrl
                    NormalScale = floatConst mtrl cNormalScaleConstantId 1.0f
                    TileLodBias = floatConst mtrl cTileLodBiasConstantId 0.0f
                    OcclusionFloor = floatConst mtrl cOcclusionFloorConstantId 0.0f
                    AllowTranslucency = int (mtrl.MaterialFlags &&& EMaterialFlags1.EnableTranslucency) <> 0
                    Through =
                        match mtrl.ShaderPack with
                        | ShaderHelpers.EShaderPack.CharacterStockings -> cThroughSkin
                        | ShaderHelpers.EShaderPack.CharacterTransparency -> cThroughBlend
                        | ShaderHelpers.EShaderPack.CharacterGlass -> cThroughGlass
                        | _ -> cThroughNone
                    GrazePower = floatConst mtrl cGrazePowerConstantId 2.0f
                    GrazeStrength = floatConst mtrl cGrazeStrengthConstantId 0.0f
                    VertexAlphaBlend = floatConst mtrl cVertexAlphaConstantId 0.0f
                    GlassNormalBlend = floatConst mtrl cGlassNormalBlendConstantId 0.0f
                    LegacyCompat =
                        mtrl.ShaderPack = ShaderHelpers.EShaderPack.CharacterLegacy
                        && keyValue mtrl cSkinCompatKeyId = Some cSkinCompatKeyValue
                    SpecularMapGloss = floatConst mtrl cSpecularMapGlossConstantId 0.0f
                    VertexColorMask =
                        match mtrl.ShaderPack with
                        | ShaderHelpers.EShaderPack.CharacterStockings -> true
                        | ShaderHelpers.EShaderPack.CharacterGlass -> false
                        | _ -> keyValue mtrl cVertexColorModeKeyId = Some cVertexColorMask
                }
        }

    let private hairAlphaFromUv2 (mtrl: XivMtrl) : bool =
        keyValue mtrl cHairPartKeyId <> Some cHairPartFace
        
    
    let takesFacePaint (mtrl: XivMtrl) : bool =
        mtrl.ShaderPack = ShaderHelpers.EShaderPack.Skin
        || (mtrl.ShaderPack = ShaderHelpers.EShaderPack.Hair
            && keyValue mtrl cHairPartKeyId = Some cHairPartFace)

    //Same as above, but for materials whose color comes from a palette selection rather than colorset data
    let loadCharacterMaterial (mtrl: XivMtrl) : Async<LiveCharacterData option> =
        async {
            if not (isColorEligible mtrl) then return None else

            let mutable diffuse     : RawTexture option = None
            let mutable normal      : RawTexture option = None
            let mutable mask        : RawTexture option = None

            let textures =
                mtrl.Textures
                |> Seq.filter (fun t ->
                    not (String.IsNullOrWhiteSpace t.Dx11Path)
                    && not (cDummyTexturePattern.IsMatch t.Dx11Path)
                )
                |> Seq.filter (fun t ->
                    t.Sampler.SamplerId <> ShaderHelpers.ESamplerId.g_SamplerSpecularMap1
                    && t.Sampler.SamplerId <> ShaderHelpers.ESamplerId.g_SamplerColorMap1
                    && t.Sampler.SamplerId <> ShaderHelpers.ESamplerId.g_SamplerNormalMap1
                    && t.Sampler.SamplerId <> ShaderHelpers.ESamplerId.g_SamplerWaveMap1
                )
                |> List.ofSeq

            for tex in textures do
                let usage = mtrl.ResolveFullUsage(tex)
                let wanted =
                    match usage with
                    | XivTexType.Diffuse -> diffuse.IsNone
                    | XivTexType.Specular
                    | XivTexType.Mask
                    | XivTexType.Skin -> mask.IsNone
                    | XivTexType.Normal -> normal.IsNone
                    | _ -> false

                if wanted then
                    let! texData = Tex.GetXivTex(tex.Dx11Path, false) |> Async.AwaitTask
                    let! pixels = texData.GetRawPixels() |> Async.AwaitTask
                    let raw =
                        {
                            Width = texData.Width
                            Height = texData.Height
                            Pixels = pixels
                        }
                    match usage with
                    | XivTexType.Diffuse -> diffuse <- Some raw
                    | XivTexType.Specular
                    | XivTexType.Mask
                    | XivTexType.Skin -> mask <- Some raw
                    | XivTexType.Normal -> normal <- Some raw
                    | _ -> ()

            match normal with
            | None -> return None
            | Some normalTex ->
                let bonusRole, bonusBlends, secondRole = bonusRoles mtrl
                return Some {
                    Diffuse = diffuse
                    Normal = normalTex
                    Mask = mask
                    DiffuseMultiplier = constColor mtrl cDiffuseColorConstantId 1.0f
                    EmissiveMultiplier = constColor mtrl cEmissiveColorConstantId 0.0f
                    SecondaryColor = constColor mtrl cScleraColorConstantId 1.0f
                    AlphaMultiplier = alphaMultiplier mtrl
                    AllowTranslucency = int (mtrl.MaterialFlags &&& EMaterialFlags1.EnableTranslucency) <> 0
                    ShaderId = floatConst mtrl cShaderIdConstantId 0.0f
                    BonusRole = bonusRole
                    BonusBlends = bonusBlends
                    SecondBonusRole = secondRole
                    IsHrothgar = (keyValue mtrl cSkinPartKeyId = Some cSkinPartHrothgar)
                    IsBodySkin =
                        mtrl.ShaderPack = ShaderHelpers.EShaderPack.Skin
                        && keyValue mtrl cSkinPartKeyId = Some cSkinPartBody
                    AlphaFromUv2 = hairAlphaFromUv2 mtrl
                    LinearizeDiffuseInShader =
                        (mtrl.ShaderPack = ShaderHelpers.EShaderPack.Skin
                         || mtrl.ShaderPack = ShaderHelpers.EShaderPack.Iris)
                    AlphaThreshold = floatConst mtrl cAlphaThresholdId 0.5f
                    NormalScale = floatConst mtrl cNormalScaleConstantId 0.5f
                    VertexAlphaBlend = floatConst mtrl cVertexAlphaConstantId 1.0f
                    LodBias = floatConst mtrl cLodBiasConstantId 0.0f
                    LipRoughness = floatConst mtrl cLipRoughnessConstantId 1.0f
                    IrisSpecular =
                        match mtrl.ShaderConstants |> Seq.tryFind (fun c -> c.ConstantId = cIrisSpecularConstantId) with
                        | Some c when c.Values.Count >= 3 ->
                            0.298910f * c.Values[0] + 0.586610f * c.Values[1] + 0.114480f * c.Values[2]
                        | _ -> 0.2f
                    IrisSize = floatConst mtrl cIrisSizeConstantId 0.2f
                    IrisRingRadii = floatConst2 mtrl cIrisRingRadiiConstantId (0.0f, 0.0f)
                    IrisRingSoftness = floatConst2 mtrl cIrisRingSoftConstantId (1.0f, 1.0f)
                    IrisSkinTintRange = floatConst2 mtrl cIrisSkinTintConstantId (0.0f, 0.0f)
                    IrisOptionMix = floatConst mtrl cIrisOptionMixConstantId 0.0f
                    IrisRingBlend = floatConst mtrl cIrisRingBlendConstantId 0.0f
                    IrisRingColor = constColor mtrl cIrisRingColorConstantId 0.0f
                    TileScale = floatConst2 mtrl cTileScaleConstantId (16.0f, 16.0f)
                    TileLayer = floatConst mtrl cTileLayerConstantId 0.0f
                    TileStrength = floatConst mtrl cTileStrengthConstantId 0.0f
                    TileLodBias = floatConst mtrl cSkinTileLodBiasConstId 0.0f
                    Decal = None
                    SheenRate = floatConst mtrl cSheenRateConstantId 0.0f
                    SheenTint = floatConst mtrl cSheenTintConstantId 0.0f
                    SheenAperture = floatConst mtrl cSheenApertureConstantId 1.0f
                    SpecularColor =
                        match mtrl.ShaderConstants |> Seq.tryFind (fun c -> c.ConstantId = cIrisSpecularConstantId) with
                        | Some c when c.Values.Count >= 3 -> [| c.Values[0]; c.Values[1]; c.Values[2] |]
                        | _ -> [| 1.0f; 1.0f; 1.0f |]
                    SphereMapIndex = floatConst mtrl cSphereMapIndexConstantId 0.0f
                    IrisThickness = floatConst mtrl cIrisThicknessConstantId 0.5f
                    IrisGlow =
                        [| floatConst mtrl cIrisGlowMixConstantId 0.0f
                           floatConst mtrl cIrisGlowScaleConstantId 1.0f
                           floatConst mtrl cIrisRingGlowConstantId 0.25f |]
                }                        
        }
        
    //Face Paint
    let loadFacePaint (paint: int) : Async<RawTexture option> =
        async {
            if paint <= 0 then return None else
            try
                let! tex =
                    Tex.GetXivTex($"chara/common/texture/decal_face/_decal_{paint}.tex", false)
                    |> Async.AwaitTask
                let! pixels = tex.GetRawPixels() |> Async.AwaitTask
                return Some { Width = tex.Width; Height = tex.Height; Pixels = pixels }
            with ex ->
                Log.Warning("No texture for face paint {Paint}: {Message}", paint, ex.Message)
                return None
        }


//This is where we handle the smaller, repeating patterns like chainmail or leather grain, stuff like that. This is a huge reason I wanted to adopt this technique, too.
module TileTextures =
    let mutable private cache   : TileSet option = None
    let private cacheLock = obj ()

    let private loadArray (path: string) : Async<RawTexture[]> =
        async {
            let! tex = Tex.GetXivTex(path, false) |> Async.AwaitTask
            let layerCount = max 1 tex.Layers
            let! layers =
                [ 0 .. layerCount - 1 ]
                |> List.map (fun layer ->
                    async {
                        let! pixels = tex.GetRawPixels(layer) |> Async.AwaitTask
                        return { Width = tex.Width; Height = tex.Height; Pixels = pixels }
                    }
                )
                |> Async.Sequential
            return layers
        }

    let getTiles () : Async<TileSet> =
        async {
            match cache with
            | Some tiles -> return tiles
            | None ->
                let! normals = loadArray cTileNormPath
                let! orbs = loadArray cTileOrbPath
                let! spheres = loadArray cSphereMapPath
                let tiles = { NormalLayers = normals; OrbLayers = orbs; SphereLayers = spheres }
                lock cacheLock (fun () ->
                    if cache.IsNone then cache <- Some tiles
                )
                return
                    match cache with
                    | Some cached -> cached
                    | None -> tiles
        }
        
        
//Let's get crazy with the lighting now! Copying lighting passes directly from the game.
type LightingTables =
    {
        ShaderTypes         : float32[]
        KernelWidth         : int
        KernelHeight        : int
        KernelPixels        : byte[]
    }
    
module LightingTables =
    let private crcTable : uint32[] =
        Array.init 256 (fun i ->
            let mutable c = uint32 i
            for _ in 1 .. 8 do
                c <- if c &&& 1u = 1u then (c >>> 1) ^^^ 0xEDB88320u else c >>> 1
            c
        )
        
    let private nameHash (name: string) : uint32 =
        let mutable c = 0u
        for b in System.Text.Encoding.ASCII.GetBytes name do
            c <- crcTable[int ((c ^^^ uint32 b) &&& 0xFFu)] ^^^ (c >>> 8)
        c
        
    let private fieldSlots : (string * int) list =
        [
            "LightingType", 0
            "SubSurfaceProfileID", 1
            "SubSurfaceWidth", 2
            "BackScatterPower", 3
            "SheenRate", 4
            "SheenTintRate", 5
            "SheenAperture", 6
            "UseSubSurfaceRate", 7
            "HairScatterColorShift", 8
            "HairSpecularPrimaryShift", 9
            "HairSpecularBackScatterShift", 10
            "HairSpecularSecondaryShift", 11
            "FurLength", 12
            "HairBackScatterRoughnessOffsetRate", 13
            "HairSecondaryRoughnessOffsetRate", 14
            "SubSurfacePower", 15
        ]
        
    let private slotOfHash = fieldSlots |> List.map (fun (name, slot) -> nameHash name, slot) |> dict
    
    let private lightingTypes =
        [ "DEFAULT", 0.0f; "HAIR", 1.0f; "LEGACY", 2.0f; "HALF", 3.0f ]
        |> List.map (fun (name, value) -> nameHash name, value)
        |> dict
        
    let private inDegrees = set [ 9; 10; 11 ]
    
    let private unlitByTable : float32[] = Array.zeroCreate (cShaderTypeCount * cShaderTypeFloats)
    
    let private parseShaderTypes (data: byte[]) : float32[] =
        let fieldCount = int data[4]
        let typeCount = int data[5]
        let wordsAt (offset: int) = int (BitConverter.ToUInt16(data, offset)) * 4
        let keysAt = wordsAt 6
        let recordsAt = wordsAt 10
        let fields =
            Array.init fieldCount (fun i ->
                BitConverter.ToUInt32(data, keysAt + 8 * i),
                BitConverter.ToUInt32(data, keysAt + 8 * i + 4)
            )
        let table = Array.zeroCreate<float32> (cShaderTypeCount * cShaderTypeFloats)
        for t in 0 .. (min typeCount cShaderTypeCount) - 1 do
            fields
            |> Array.iteri (fun i (hash, kind) ->
                match slotOfHash.TryGetValue hash with
                | true, slot ->
                    let at = recordsAt + (t * fieldCount + i) * 4
                    let value =
                        match kind with
                        | 0u -> BitConverter.ToSingle(data, at)
                        | 1u -> float32 (BitConverter.ToUInt32(data, at))
                        | _ ->
                            match lightingTypes.TryGetValue (BitConverter.ToUInt32(data, at)) with
                            | true, lightingType -> lightingType
                            | _ -> 0.0f
                    table[t * cShaderTypeFloats + slot] <-
                        if inDegrees.Contains slot then value * float32 Math.PI / 180.0f else value
                | _ -> ()
            )
        table
        
        
    [<Literal>]
    let private texFormatRgbaHalf = 0x2460u
    
    let private parseKernel (data: byte[]) : (int * int * byte[]) option =
        let format = BitConverter.ToUInt32(data, 4)
        let width = int (BitConverter.ToUInt16(data, 8))
        let height = int (BitConverter.ToUInt16(data, 10))
        let pixelsAt = int (BitConverter.ToUInt32(data, 28))
        let size = width * height * 8
        if format = texFormatRgbaHalf && pixelsAt + size <= data.Length then
            Some (width, height, Array.sub data pixelsAt size)
        else
            None
            
            
    let mutable private cache : LightingTables option = None
    
    let private load () : Async<LightingTables> =
        async {
            let! shaderTypes =
                async {
                    try
                        let! data = Dat.ReadFile(cShaderParamPath, false) |> Async.AwaitTask
                        return parseShaderTypes data
                    with ex ->
                        Log.Error("Couldn't read the lighting table, going with the old method.")
                        return unlitByTable
                }
            let! kernel =
                async {
                    try
                        let! data = Dat.ReadFile(cSssKernelPath, false) |> Async.AwaitTask
                        match parseKernel data with
                        | Some kernel -> return kernel
                        | None ->
                            Log.Error("Subsurface kernel is borked, rendering skin without it.")
                            return (1, 1, Array.zeroCreate 8)
                    with ex ->
                        Log.Error("Couldn't read the subsurface kernel, rendering skin without it.")
                        return (1, 1, Array.zeroCreate 8)
                }
            let width, height, pixels = kernel
            return {ShaderTypes = shaderTypes; KernelWidth = width; KernelHeight = height; KernelPixels = pixels}
        }
        
        
    let getTables () : Async<LightingTables> =
        async {
            match cache with
            | Some tables -> return tables
            | None ->
                let! tables = load ()
                cache <- Some tables
                return tables
        }