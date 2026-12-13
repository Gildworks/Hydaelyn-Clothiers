namespace Hydaelyn_Clothiers.Services.Materials

open System
open System.Threading.Tasks

open xivModdingFramework.Materials.DataContainers
open xivModdingFramework.Materials.FileTypes

module DyeMaterial =
    let addDyeToMaterial (dye1: int) (dye2: int) (inputMtrl: XivMtrl) : Task<XivMtrl> =
        let outputMat = inputMtrl.Clone() :?> XivMtrl
        task {
            let legacy = outputMat.ShaderPack = ShaderHelpers.EShaderPack.CharacterLegacy
            let templateFile =
                if legacy then STM.EStainingTemplate.Endwalker else STM.EStainingTemplate.Dawntrail
            let! stainTemplate = STM.GetStainingTemplateFile(templateFile)
            if outputMat.ColorSetData <> null
                && outputMat.ColorSetData.Count >= 1024
                && outputMat.ColorSetDyeData <> null
                && outputMat.ColorSetDyeData.Length = 128 then
                
                for idx in 0 .. 31 do
                    let csRow = idx / 2
                    let isBRow = (idx % 2) = 1

                    let off           = idx * 4
                    let bit2_index    = outputMat.ColorSetDyeData.[off + 2]
                    let bit3_channel  = outputMat.ColorSetDyeData.[off + 3]
                    
                    let templateIndex : uint16 =
                        uint16 bit2_index ||| (uint16 (bit3_channel &&& 0x07uy) <<< 8)

                    let templateKey : uint16 =
                        if legacy then templateIndex
                        else (templateIndex % 1000us) + 1000us

                    let channel : int =
                        int ((bit3_channel >>> 3) &&& 0x03uy)


                    let flags : uint32  =
                        uint32 outputMat.ColorSetDyeData[off + 0]
                        ||| (uint32 outputMat.ColorSetDyeData[off + 1] <<< 8)
                    let dyes (part: int) = ((flags >>> part) &&& 1u) <> 0u

                    if templateKey <> 0us 
                        && templateKey <> UInt16.MaxValue
                        && (flags &&& 0xFFFu) <> 0u then

                        match stainTemplate.GetTemplate(templateKey) with
                        | null -> ()
                        | templateEntry ->
                            let csRowBase = csRow * 64
                            let csRowLett = csRowBase + (if isBRow then 32 else 0)

                            let dyeToApply =
                                match channel with
                                | 0 | 2 -> dye1
                                | 1 | 3 -> dye2
                                | _     -> -1

                            if dyeToApply >= 0 then
                                for mapping in StainingTemplateEntry.TemplateEntryOffsetToColorsetOffset[templateFile] do
                                    let templateComponentFileOffset = mapping.Key
                                    let colorsetComponentDataOffset = mapping.Value
                                    let dyedComponentHalfs = templateEntry.GetData(templateComponentFileOffset, dyeToApply)
                                    if dyes templateComponentFileOffset
                                        && dyedComponentHalfs <> null
                                        && dyedComponentHalfs.Length > 0 then

                                        for k in 0 .. dyedComponentHalfs.Length - 1 do
                                            let index = csRowLett + colorsetComponentDataOffset + k
                                            if index < outputMat.ColorSetData.Count then
                                                outputMat.ColorSetData[index] <- dyedComponentHalfs[k]

            return outputMat
        }