namespace Hydaelyn_Clothiers.Services.Render

open System.Linq
open ResourceLoader

open Hydaelyn_Clothiers.Services.Materials

open System
open System.Collections.Concurrent
open System.Text

open Veldrid
open Veldrid.SPIRV


type MipMode =
    | NoMips
    | Filtered
    | Decimated


type PreparedTexture =
    {
        Levels      : (int * int * byte[]) list
        SRgb        : bool
    }


type PreparedLiveGearMaterial =
    {
        Diffuse             : PreparedTexture option
        Normal              : PreparedTexture
        Mask                : PreparedTexture option
        Index               : PreparedTexture option
        ColorSet            : float32[]
        EmissiveMultiplier  : float32[]
        AlphaMultiplier     : float32
        AllowTranslucency   : bool
        NormalScale         : float32
        TileLodBias         : float32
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


type PreparedLiveCharacterMaterial =
    {
        Diffuse             : PreparedTexture option
        Normal              : PreparedTexture
        Mask                : PreparedTexture option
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
        LinearizeDiffuseInShader : bool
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
        Decal               : PreparedTexture option
        SheenRate           : float32
        SheenTint           : float32
        SheenAperture       : float32
        SpecularColor       : float32[]
        SphereMapIndex      : float32
        IrisThickness       : float32
        IrisGlow            : float32[]
    }


type PreparedMaterial =
    | PreparedLive of PreparedLiveGearMaterial
    | PreparedColored of PreparedLiveCharacterMaterial


//Okay so we're switching from compiled spv files to loading shader code at compile time.
//This also helps with the open source mindset since people don't have to know how to compile the shader code to update it.
module ShaderCompiler =
    let private loadSourceText (path: string) : string =
        //Adding a trim because of the way some editors save text files
        Encoding.UTF8.GetString(LoadResourceBytes path).TrimStart('\uFEFF')
        
    let rec private withIncludes (path: string) : string =
        let folder =
            match path.LastIndexOf '/' with
            | -1 -> ""
            | slash -> path.Substring(0, slash + 1)
        (loadSourceText path).Split('\n')
        |> Array.map (fun line ->
            let trimmed = line.Trim()
            if trimmed.StartsWith "#include" then
                withIncludes (folder + trimmed.Substring(8).Trim().Trim('"'))
            else
                line
        )
        |> String.concat "\n"

    //Cache the compiled shader code, not sure if that speeds things up, but maybe?
    let private spirvCache = ConcurrentDictionary<string * ShaderStages * (string * string) list, byte[]>()

    let compileGLSL (path: string) (stage: ShaderStages) (defines: (string * string) list) : byte[] =
        spirvCache.GetOrAdd(
            (path, stage, defines),
            fun _ ->
                let macros =
                    defines
                    |> List.map (fun (name, value) -> MacroDefinition(name, value))
                    |> Array.ofList

                let result =
                    SpirvCompilation.CompileGlslToSpirv(
                        withIncludes path,
                        System.IO.Path.GetFileName(path),
                        stage,
                        GlslCompileOptions(false, macros)
                    )
                result.SpirvBytes
        )


//Mip mapping! Gets rid of that weird sparkle in hair when zooming out.
//I don't think the data has built-in mip mapping, so I'm just building it by hand, cause fuck it, you know?
//If I find out later that it does have mip maps built in, "I shall be very put out."
module MipMapBuilder =
    let mipLevelCount (width: int) (height: int) : int =
        1 + int (Math.Floor(Math.Log2(float (max 1 (max width height)))))

    //get a 2x2 pixel square, average it to one pixel. Clamp edges.
    let private halve (width: int) (height: int) (rgba: byte[]) : int * int * byte[] =
        let outW = max 1 (width/2)
        let outH = max 1 (height/2)
        let output = Array.zeroCreate<byte> (outW * outH * 4)

        for y in 0 .. outH - 1 do
            let y0 = min (height - 1) (y*2)
            let y1 = min (height - 1) (y*2 + 1)
            for x in 0 .. outW - 1 do
                let x0 = min (width - 1) (x*2)
                let x1 = min (width - 1) (x*2 + 1)
                let i00 = (y0*width + x0)*4
                let i10 = (y0*width + x1)*4
                let i01 = (y1*width + x0)*4
                let i11 = (y1*width + x1)*4
                let dst = (y*outW + x)*4
                for c in 0 .. 3 do
                    let sum = int rgba.[i00 + c] + int rgba.[i10 + c] + int rgba.[i01 + c] + int rgba.[i11 + c]
                    output.[dst + c] <- byte (sum/4)
        outW, outH, output


    //Nearest-Neighbor decimation, because sometimes the above is just actually straight up wrong in ways that mess up the visuals
    let private decimateHalve (width: int) (height: int) (rgba: byte[]) : int * int * byte[] =
        let outW = max 1 (width / 2)
        let outH = max 1 (height / 2)
        let output = Array.zeroCreate<byte> (outW * outH * 4)

        for y in 0 .. outH - 1 do
            let sy = min (height - 1) (y * 2)
            for x in 0 .. outW - 1 do
                let sx = min (width - 1) (x * 2)
                let src = (sy * width + sx) * 4
                let dst = (y * outW + x) * 4
                for c in 0 .. 3 do
                    output.[dst + c] <- rgba.[src + c]

        outW, outH, output


    let private chainWith halveFn (width: int) (height: int) (rgba: byte[]) : (int * int * byte[]) list =
        let rec build w h (pixels: byte[]) acc =
            if w <= 1 && h <= 1 then
                List.rev ((w, h, pixels) :: acc)
            else
                let nw, nh, next = halveFn w h pixels
                build nw nh next ((w, h, pixels) :: acc)
        build width height rgba []


    //The actual full chain, including level 0, largest first
    let buildChain (width: int) (height: int) (rgba: byte[]) : (int * int * byte[]) list =
        chainWith halve width height rgba


    //The same as above, just with the decimate halve.
    let buildDecimatedChain (width: int) (height: int) (rgba: byte[]) : (int * int * byte[]) list =
        chainWith decimateHalve width height rgba


module MaterialPreparation =
    let prepareTexture (width: int) (height: int) (pixels: byte[]) (srgb: bool) (mips: MipMode) : PreparedTexture =
        {
            Levels =
                match mips with
                | NoMips -> [ (width, height, pixels) ]
                | Filtered -> MipMapBuilder.buildChain width height pixels
                | Decimated -> MipMapBuilder.buildDecimatedChain width height pixels
            SRgb = srgb
        }


    let private prepareFromRaw (raw: RawTexture) (srgb: bool) (mips: MipMode) : PreparedTexture =
        prepareTexture raw.Width raw.Height raw.Pixels srgb mips


    let prepareLiveGear (data: LiveMaterialData) : PreparedLiveGearMaterial =
        {
            Diffuse = data.Diffuse |> Option.map (fun raw -> prepareFromRaw raw true Filtered)
            Normal = prepareFromRaw data.Normal false Filtered
            Mask = data.Mask |> Option.map (fun raw -> prepareFromRaw raw false Filtered)
            Index = data.Index |> Option.map (fun raw -> prepareFromRaw raw false Decimated)
            ColorSet = data.ColorSet
            EmissiveMultiplier = data.EmissiveMultiplier
            AlphaMultiplier = data.AlphaMultiplier
            AllowTranslucency = data.AllowTranslucency
            NormalScale = data.NormalScale
            TileLodBias = data.TileLodBias
            OcclusionFloor = data.OcclusionFloor
            Through = data.Through
            GrazePower = data.GrazePower
            GrazeStrength = data.GrazeStrength
            VertexAlphaBlend = data.VertexAlphaBlend
            GlassNormalBlend = data.GlassNormalBlend
            LegacyCompat = data.LegacyCompat
            SpecularMapGloss = data.SpecularMapGloss
            VertexColorMask = data.VertexColorMask
        }


    let prepareLiveCharacter (data: LiveCharacterData) : PreparedLiveCharacterMaterial =
        {
            Diffuse = data.Diffuse |> Option.map (fun raw -> prepareFromRaw raw (not data.LinearizeDiffuseInShader) Filtered)
            Normal = prepareFromRaw data.Normal false Filtered
            Mask = data.Mask |> Option.map (fun raw -> prepareFromRaw raw false Filtered)
            DiffuseMultiplier = data.DiffuseMultiplier
            EmissiveMultiplier = data.EmissiveMultiplier
            SecondaryColor = data.SecondaryColor
            AlphaMultiplier = data.AlphaMultiplier
            AllowTranslucency = data.AllowTranslucency
            ShaderId = data.ShaderId
            BonusRole = data.BonusRole
            BonusBlends = data.BonusBlends
            SecondBonusRole = data.SecondBonusRole
            IsHrothgar = data.IsHrothgar
            IsBodySkin = data.IsBodySkin
            AlphaFromUv2 = data.AlphaFromUv2
            LinearizeDiffuseInShader = data.LinearizeDiffuseInShader
            AlphaThreshold = data.AlphaThreshold
            NormalScale = data.NormalScale
            VertexAlphaBlend = data.VertexAlphaBlend
            LodBias = data.LodBias
            LipRoughness = data.LipRoughness
            IrisSpecular = data.IrisSpecular
            IrisSize = data.IrisSize
            IrisRingRadii = data.IrisRingRadii
            IrisRingSoftness = data.IrisRingSoftness
            IrisSkinTintRange = data.IrisSkinTintRange
            IrisOptionMix = data.IrisOptionMix
            IrisRingBlend = data.IrisRingBlend
            IrisRingColor = data.IrisRingColor
            TileScale = data.TileScale
            TileLayer = data.TileLayer
            TileStrength = data.TileStrength
            TileLodBias = data.TileLodBias
            Decal = data.Decal |> Option.map (fun raw -> prepareFromRaw raw false Filtered)
            SheenRate = data.SheenRate
            SheenTint = data.SheenTint
            SheenAperture = data.SheenAperture
            SpecularColor = data.SpecularColor
            SphereMapIndex = data.SphereMapIndex
            IrisThickness = data.IrisThickness
            IrisGlow = data.IrisGlow
        }