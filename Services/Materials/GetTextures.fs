namespace Hydaelyn_Clothiers.Services.Materials

// IMPORTANT READ READ READ
// This file may be fully deprecated at this point, since I'm doing live materials like the game does.
// In addition to the live materials being faster (since they process on the GPU instead of the CPU), it results in *much* higher quality.
// I'm only leaving this in on the off chance that I discover later that there is an issue with the live material path.
open xivModdingFramework.Materials.DataContainers
open xivModdingFramework.Models.ModelTextures
open xivModdingFramework.Models.DataContainers

open Serilog

open System.Threading.Tasks


type ColorSpace =
    | Linear
    | SRgb


type PixelLayout =
    | RGBA8


type TextureUsage =
    | Diffuse
    | Specular
    | Roughness
    | Metalness
    | Normal
    | AmbientOcclusion
    | Emission
    | Subsurface
    | Alpha


type TextureMap =
    {
        TextureBytes    : byte[]
        ColorSpace      : ColorSpace
        Layout          : PixelLayout
        Width           : int
        Height          : int
        Usage           : TextureUsage
    }


type MaterialTextures =
    {
        Diffuse         : TextureMap
        Specular        : TextureMap
        Roughness       : TextureMap
        Metalness       : TextureMap
        Normal          : TextureMap
        AO              : TextureMap
        Emission        : TextureMap
        SSS             : TextureMap
        Alpha           : TextureMap
    }


module TextureData =
    
    // Quick internal function to get the real texture dimensions
    // Most textures will match the XIV Modding Framework data exactly
    // When it doesn't, it is invariably a square texture (usually of a solid color)
    // This function makes sure that the output texture map dimensions matches the actual dimensions perfectly
    // It also adds an error to the log if a texture doesn't match for some reason, and prompts the user to report the bug in the Discord along with all relevant data
    // Hopefully this will let me know if FFXIV ever changes their texture maps or if XIV Modding Framework ever returns broken data
    let private getRealDimensions (fWidth: int) (fHeight: int) (data: byte[]) =        
        let referenceSize = fWidth*fHeight*4

        if data.Length = referenceSize then
            fWidth, fHeight
        else
            let totalPixels = data.Length/4
            let side = int (sqrt (float totalPixels))
            if side * side = totalPixels then 
                side, side
            else             
                if fWidth > 0 && totalPixels % fWidth = 0 then
                    fWidth, totalPixels/fWidth
                elif fHeight > 0 && totalPixels % fHeight = 0 then
                    totalPixels/fHeight, fHeight
                else
                    let mutable bestW = totalPixels
                    let mutable bestH = 1
                    for w in 2 .. int (sqrt (float totalPixels)) do
                        if totalPixels % w = 0 then
                            bestW <- w
                            bestH <- totalPixels / w
                    bestW, bestH

    
    // Quick internal function to map our TextureUsage to XIV Modding Framework's ModelTextureDate Usage field and return the appropriate byte array
    let private getTextureByUsage (usage: TextureUsage) (maps: ModelTextureData) : byte[] =
        match usage with
        | Diffuse -> maps.Diffuse
        | Specular -> maps.Specular
        | Roughness -> maps.Roughness
        | Metalness -> maps.Metalness
        | Normal -> maps.Normal
        | AmbientOcclusion -> maps.Occlusion
        | Emission -> maps.Emissive
        | Subsurface -> maps.Subsurface
        | Alpha -> maps.Alpha


    // Internal logic to return a single TextureMap based on usage
    // Honestly, it probably doesn't have to be this explicit and modular, but I like it better this way
    let private getTextureMap (usage: TextureUsage) (maps: ModelTextureData) (cSpace: ColorSpace) (layout: PixelLayout) : TextureMap =
        let rawBytes = getTextureByUsage usage maps
        let textureWidth, textureHeight = getRealDimensions maps.Width maps.Height rawBytes
        {
            TextureBytes = rawBytes
            ColorSpace = cSpace
            Layout = layout
            Width = textureWidth
            Height = textureHeight
            Usage = usage
        }


    // Externally available function to pull a full material's textures
    let getHCMaterial (mat: XivMtrl) (colors: CustomModelColors) : Task<MaterialTextures> =
        task {
            let! modelTextures = ModelTexture.GetModelMaps(mat, true, colors)
            let diffuseTex = getTextureMap Diffuse modelTextures SRgb RGBA8
            let specTex = getTextureMap Specular modelTextures SRgb RGBA8
            let roughTex = getTextureMap Roughness modelTextures Linear RGBA8
            let metalTex = getTextureMap Metalness modelTextures Linear RGBA8
            let normalTex = getTextureMap Normal modelTextures Linear RGBA8
            let ambientTex = getTextureMap AmbientOcclusion modelTextures Linear RGBA8
            let emissionTex = getTextureMap Emission modelTextures SRgb RGBA8
            let subsurfTex = getTextureMap Subsurface modelTextures Linear RGBA8
            let alphaTex = getTextureMap Alpha modelTextures Linear RGBA8

            return {
                Diffuse = diffuseTex
                Specular = specTex
                Roughness = roughTex
                Metalness = metalTex
                Normal = normalTex
                AO = ambientTex
                Emission = emissionTex
                SSS = subsurfTex
                Alpha = alphaTex
            }
        }