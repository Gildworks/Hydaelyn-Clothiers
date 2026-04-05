namespace Hydaelyn_Clothiers.Services.Materials

open System
open System.Threading.Tasks

open xivModdingFramework.Materials.DataContainers
open xivModdingFramework.Materials.FileTypes
open xivModdingFramework.Models.ModelTextures

module DyeMaterial =
    let addDyeToMaterial (dye1: int) (dye2: int) (colors: CustomModelColors) (inputMtrl: XivMtrl) : Task<XivMtrl> =
        let outputMat = inputMtrl.Clone() :?> XivMtrl
        task {
            let! stainTemplate = STM.GetStainingTemplateFile(STM.EStainingTemplate.Dawntrail)
            if outputMat.ColorSetData <> null
                && outputMat.ColorSetData.Count >= 1024
                && outputMat.ColorSetDyeData <> null
                && outputMat.ColorSetDyeData.Length = 128 then
                
                for idx in 0 .. 31 do
                    let csRow = idx / 2
                    let isBRow = (idx % 2) = 1

                    let off         = idx * 4
                    let bit0_flags    = outputMat.ColorSetDyeData.[off + 0]
                    let bit2_index    = outputMat.ColorSetDyeData.[off + 2]
                    let bit3_channel  = outputMat.ColorSetDyeData.[off + 3]
                    
                    let templateIndex : uint16 =
                        uint16 bit2_index ||| (uint16 (bit3_channel &&& 0x07uy) <<< 8)

                    let templateKey : uint16 =
                        (templateIndex % 1000us) + 1000us

                    let channel : int =
                        int ((bit3_channel >>> 3) &&& 0x03uy)


                    let flags : uint32  = uint32 bit0_flags
                    let useDiffuse      = (flags &&& 0x01u) <> 0u
                    let useSpecular     = (flags &&& 0x02u) <> 0u
                    let useEmission     = (flags &&& 0x04u) <> 0u
                    let useSpecPower    = (flags &&& 0x08u) <> 0u
                    let useMetallic     = (flags &&& 0x10u) <> 0u
                    let useRoughness    = (flags &&& 0x20u) <> 0u

                    if templateKey <> 0us 
                        && templateKey <> UInt16.MaxValue
                        && (useDiffuse || useSpecular || useEmission || useSpecPower || useMetallic || useRoughness) then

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
                                for mapping in StainingTemplateEntry.TemplateEntryOffsetToColorsetOffset.[STM.EStainingTemplate.Dawntrail] do
                                    let templateComponentFileOffset = mapping.Key
                                    let colorsetComponentDataOffset = mapping.Value
                                    let dyedComponentHalfs = templateEntry.GetData(templateComponentFileOffset, dyeToApply)
                                    if dyedComponentHalfs <> null
                                        && dyedComponentHalfs.Length > 0 then

                                        for k in 0 .. dyedComponentHalfs.Length - 1 do
                                            let index = csRowLett + colorsetComponentDataOffset + k
                                            if index < outputMat.ColorSetData.Count then
                                                outputMat.ColorSetData.[index] <- dyedComponentHalfs.[k]

            return outputMat
        }