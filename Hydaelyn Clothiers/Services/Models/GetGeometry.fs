namespace Hydaelyn_Clothiers.Services.Models

open Constants

open Hydaelyn_Clothiers.Services.CharacterService
open Hydaelyn_Clothiers.Services.EquipSlot
open Hydaelyn_Clothiers.Services.Materials
open Hydaelyn_Clothiers.Services.Render
open Hydaelyn_Clothiers.Converters


open Serilog

open System.Collections.Generic
open System.Numerics

open xivModdingFramework.General.Enums
open xivModdingFramework.Items.Interfaces
open xivModdingFramework.Materials.DataContainers
open xivModdingFramework.Models.DataContainers
open xivModdingFramework.Models.Helpers
open xivModdingFramework.Models.ModelTextures
open xivModdingFramework.Variants.FileTypes

type MeshData =
    {
        MaterialPath    : string
        Vertices        : HCVertex[]
        Indices         : int16[]
    }

type SlotMaterialData =
    | LiveData of LiveMaterialData
    | ColoredData of LiveCharacterData
    
    
type SlotGeometry =
    | Geometry of (MeshData * SlotMaterialData * XivMtrl) list
    | SkeletonLacks of string list


module GetGeometry =

    let skeleton = List<SkeletonData>()
    
    // Quick internal function to adjust the model to the selected race
    // Gotta throw early for null values so shit can stop crashing all the time.
    let private fixModel (model: TTModel) (race: XivRace) : TTModel =
        if obj.ReferenceEquals(model, null) then
            Log.Error("Model conversion failed due to a null model: {Model}; {Race}", model, race)
            failwith "Model was null, nothing to convert."
        async {
            do! ModelModifiers.RaceConvert(model, race) |> Async.AwaitTask
            do ModelModifiers.FixUpSkinReferences(model, race)

            return model
        } |> Async.RunSynchronously


    // External function to get the center of the currently rendered model
    // Mostly useful for camera positioning
    // Just a stub for now, figure this out later.
    let getCenterPoint (model: TTModel) : int * int * int =
        0, 0, 0


    // This is where we get the skeleton
    // I'm not going to lie, I'm not sure I fully understand this part
    // So just be warned ahead of time, I may break this up incorrectly at first
    // That is to say, check here first if the model is being weird.


    // Internal function to get the skeleton data
    let private getSkeleton (models: TTModel list) (race: XivRace) : SkeletonData list =
        let pathsList = models |> List.map (fun input -> input.Source)
        let pathsArray = ResizeArray(pathsList)
        let boneDictionary = TTModel.ResolveFullBoneHeirarchy(race, pathsArray, (fun _ msg -> Log.Error("[SKLB] {msg}", msg)))

        boneDictionary.Values 
            |> Seq.sortBy (fun bone -> bone.BoneNumber) 
            |> Seq.toList


    // Internal function to get bones by index
    let private boneLookupByIndex (skel: SkeletonData list) : IDictionary<string, int> =
        skel
            |> List.indexed
            |> List.map (fun (i, bone) -> (bone.BoneName, i))
            |> dict


    // Alright, here's where things get a little hinky.
    // The following internal functions were originally designed to produce a GPU buffer specific to Veldrid
    // With the new modular approach, we need to instead return the actual vertex/index data with the material data attached as well
    // Just gonna take it step by step, starting at the lowest level and making a new function for each level.
    // If any other developers are seeing this later, these notes are mostly for me, so feel free to laugh

    let private boneInfluence (mesh: TTMeshGroup) (vert: TTVertex) (boneName: string) : float32 =
        let mutable influence = 0.0f
        for i = 0 to vert.BoneIds.Length - 1 do
            let localBoneIndex = int vert.BoneIds[i]
            if localBoneIndex < mesh.Bones.Count && mesh.Bones[localBoneIndex].Contains(boneName) then
                influence <- influence + (float32 vert.Weights[i]) / 255.0f
        influence
        
    let private shapingBoneOf
        (boneNameFragment: string)
        (mesh: TTMeshGroup)
        (vert: TTVertex)
        (skeleton: IDictionary<string, int>) : (string * float32) option =
        let mutable bestName = ""
        let mutable bestWeight = 0.0f
        let mutable total = 0.0f
        for i = 0 to vert.BoneIds.Length - 1 do
            let localBoneIndex = int vert.BoneIds[i]
            if localBoneIndex < mesh.Bones.Count then
                let name = mesh.Bones[localBoneIndex]
                if name.Contains(boneNameFragment) then
                    let w = (float32 vert.Weights[i])/255.0f
                    total <- total + w
                    if w > bestWeight && skeleton.ContainsKey name then
                        bestWeight <- w
                        bestName <- name
        if bestName = "" || total <= 0.0f then None else Some (bestName, min total 1.0f)
        
    let private paletteIndex (skeleton: IDictionary<string, int>) (boneName: string) : int option =
        match skeleton.TryGetValue boneName with
        | true, index when index < cBonePaletteSize -> Some index
        | _ -> None
        
        
    // Check to make sure all the bones are present since Squenix decided it'd be a good idea to hide some
    //bones in the gear instead of having them all in the skeleton like NORMAL PEOPLE >:{
    let bonesMissingFrom (skeleton: IDictionary<string, int>) (model: TTModel) : string list =
        let missing = HashSet<string>()
        for mesh in model.MeshGroups do
            let weighted = Array.zeroCreate<bool> mesh.Bones.Count
            for part in mesh.Parts do
                for vert in part.Vertices do
                    for i = 0 to 3 do
                        let local = int vert.BoneIds[i]
                        if vert.Weights[i] > 0uy && local < weighted.Length then
                            weighted[local] <- true
            for local = 0 to weighted.Length - 1 do
                if weighted[local] && (paletteIndex skeleton mesh.Bones[local]).IsNone then
                    missing.Add mesh.Bones[local] |> ignore
        List.ofSeq missing

    let private getRawVertices 
        (mesh: TTMeshGroup) 
        (skeleton: IDictionary<string, int>)
        (boneWorlds: Matrix4x4[])
        (scales: BodyScaling.Scales)
        (customizations: CharacterService.CharacterCustomizations) =
        
        let materialPath = mesh.Material
        let vertexList = ResizeArray<HCVertex>()
        let indexList = ResizeArray<int16>()
        
        let heightFactor = scales.Height
        
        //Buncha weird rules and math on bones, matrix math escapes me, I'm gonna be so for real with anyone reading this:
        //I fully had AI help with this part, I am ashamed, but I don't think it would have ever gotten done if I didn't.
        //Someday, I expect to rewrite this, once I've had time to learn how to do matrix math and all that properly,
        //instead of how I learned it in high school in goddamn 2006, but until then, AI slop it is, I'm so sorry
        let uniform (f: float32) = Vector3(f, f, f)
        let sameBone (name: string) = name
        let tailRoot (_: string) = cTailRootBoneName
        let earRoot (name: string) =
            if name.EndsWith("_r") then cVieraEarRootRight
            else cVieraEarRootLeft
        let shapingRules =
            [
                cBustBoneName, sameBone, scales.Bust
                cTailBoneName, tailRoot, uniform scales.Tail
                cVieraEarBoneName, earRoot, uniform scales.Ear
                cFaceEarBoneName, sameBone, uniform scales.Ear
            ]
            
        let fallbackBone = paletteIndex skeleton cRootBoneName |> Option.defaultValue 0

        for part in mesh.Parts do
            let vOffset = vertexList.Count
            for vert in part.Vertices do
                let mutable boneIndices = Array.create 4 0.0f
                let mutable boneWeights = Array.create 4 0.0f

                for i = 0 to 3 do
                    let localBoneIndex = int vert.BoneIds[i]
                    if localBoneIndex < mesh.Bones.Count then
                        let boneName = mesh.Bones[localBoneIndex]
                        if skeleton.ContainsKey(boneName) then
                            boneIndices[i] <- float32 skeleton[boneName]
                            boneWeights[i] <- (float32 vert.Weights[i])/255.0f

                let handednessFloat = if vert.Handedness then 1.0f else 0.0f
                let mutable shaped = false

                let mutable scaledPosition = vert.Position

                for fragment, frameBoneOf, scale in shapingRules do
                    if not shaped then
                        match shapingBoneOf fragment mesh vert skeleton with
                        | Some (matchedBone, influence) when skeleton.ContainsKey(frameBoneOf matchedBone) ->
                            let boneIndex = skeleton[frameBoneOf matchedBone]
                            let mutable inverse = Matrix4x4.Identity
                            if boneIndex < boneWorlds.Length
                                && Matrix4x4.Invert(boneWorlds[boneIndex], &inverse) then
                                let world = boneWorlds[boneIndex]
                                let p = Vector3(scaledPosition.X, scaledPosition.Y, scaledPosition.Z)
                                let local = Vector3.Transform(p, inverse)
                                let scaled =
                                    Vector3(local.X*scale.X, local.Y*scale.Y, local.Z*scale.Z)
                                let moved = Vector3.Transform(scaled, world)
                                let blended = Vector3.Lerp(p, moved, influence)
                                scaledPosition <- SharpDX.Vector3(blended.X, blended.Y, blended.Z)
                                shaped <- true
                        | _ -> ()

                scaledPosition <- scaledPosition * heightFactor

                vertexList.Add(HCVertex(
                    SharpToNumerics.vec3 scaledPosition,
                    SharpToNumerics.vec3 vert.Normal,
                    SharpToNumerics.convertColor vert.VertexColor,
                    SharpToNumerics.convertColor vert.VertexColor2,
                    SharpToNumerics.vec2 vert.UV1,
                    SharpToNumerics.vec2 vert.UV2,
                    SharpToNumerics.vec2 vert.UV3,
                    SharpToNumerics.vec3 vert.Tangent,
                    SharpToNumerics.vec3 vert.Binormal,
                    SharpToNumerics.vec3 vert.FlowDirection,
                    handednessFloat,
                    Vector4(boneIndices[0], boneIndices[1], boneIndices[2], boneIndices[3]),
                    Vector4(boneWeights[0], boneWeights[1], boneWeights[2], boneWeights[3])
                ))
            for ind in part.TriangleIndices do
                let res = int16 (vOffset + ind)
                indexList.Add(res)

        (materialPath, vertexList, indexList)

    // Okay, now bone transforms, maybe?
    let private calculateBoneTransforms (skel: SkeletonData list) : Matrix4x4[] * Matrix4x4[] =
        let boneCount = skel.Length
        if boneCount = 0 then
            [| |], [| |]
        else
            let worldMatrices = Array.create boneCount Matrix4x4.Identity
            let finalTransforms = Array.create boneCount Matrix4x4.Identity
            
            let indexOfNumber = Dictionary<int, int>()
            skel |> List.iteri (fun i bone -> indexOfNumber[bone.BoneNumber] <- i)

            // Build world matrices WITHOUT custom scaling first
            for i = 0 to boneCount - 1 do
                let bone = skel[i]
                let parentIndex = bone.BoneParent
        
                let localMatrix = 
                    Matrix4x4(
                        bone.PoseMatrix[0], bone.PoseMatrix[1], bone.PoseMatrix[2], bone.PoseMatrix[3],
                        bone.PoseMatrix[4], bone.PoseMatrix[5], bone.PoseMatrix[6], bone.PoseMatrix[7],
                        bone.PoseMatrix[8], bone.PoseMatrix[9], bone.PoseMatrix[10], bone.PoseMatrix[11],
                        bone.PoseMatrix[12], bone.PoseMatrix[13], bone.PoseMatrix[14], bone.PoseMatrix[15]
                    ) 
                    |> Matrix4x4.Transpose
    
                if parentIndex > -1 then
                    worldMatrices[i] <- localMatrix * worldMatrices[parentIndex]
                else
                    worldMatrices[i] <- localMatrix

            // Apply custom scaling in the final skinning matrix calculation
            for i = 0 to boneCount - 1 do
                let bone = skel[i]

                let invBindMatrix =
                    match Matrix4x4.Invert worldMatrices[i] with
                    | true, inverse -> inverse
                    | _ ->
                        Matrix4x4(
                            bone.InversePoseMatrix[0], bone.InversePoseMatrix[1], bone.InversePoseMatrix[2], bone.InversePoseMatrix[3],
                            bone.InversePoseMatrix[4], bone.InversePoseMatrix[5], bone.InversePoseMatrix[6], bone.InversePoseMatrix[7],
                            bone.InversePoseMatrix[8], bone.InversePoseMatrix[9], bone.InversePoseMatrix[10], bone.InversePoseMatrix[11],
                            bone.InversePoseMatrix[12], bone.InversePoseMatrix[13], bone.InversePoseMatrix[14], bone.InversePoseMatrix[15]
                        )

                finalTransforms[i] <- invBindMatrix*worldMatrices[i]

            finalTransforms, worldMatrices


    //Now gathering everything that contributes to the bones (which is pretty much everything, I think?)
    let private allEquippedItems () : (GearItemSlot * IItemModel) list =
        let characterState = CharacterState.character
        let gearItems =
            [ GearItemSlot.Head; GearItemSlot.Body; GearItemSlot.Hand; GearItemSlot.Legs; GearItemSlot.Feet ]
            |> List.choose (fun slot ->
                characterState.GetGearSlot(slot)
                |> Option.map (fun gear -> slot, gear.Item.Item :> IItemModel)
            )
        let charaItems =
            [ GearItemSlot.Hair; GearItemSlot.Face; GearItemSlot.Ear; GearItemSlot.Tail ]
            |> List.choose (fun slot ->
                characterState.GetCharacterPart(slot)
                |> Option.map (fun part -> slot, part :> IItemModel)
            )
        gearItems @ charaItems
        
        
    let private currentScales () : BodyScaling.Scales =
        let characterState = CharacterState.character
        let customizations = characterState.GetCharacterCustomizations
        let percent (v: int option) = v |> Option.defaultValue 50 |> float32
        BodyScaling.scalesFor
            characterState.GetCharacterTribe
            characterState.GetCharacterGender
            (float32 customizations.Height)
            (percent customizations.Bust)
            (percent customizations.TailLength)
            (percent customizations.EarLength)
        |> Async.RunSynchronously


    let buildSkeletonState () : SkeletonState =
        let characterState = CharacterState.character
        let race = characterState.GetCharacterFullRace
        let slotModels = 
            allEquippedItems ()
            |> List.choose (fun (slot, item) ->
                try
                    ModelLoader.loadTTModel item race slot
                    |> Async.AwaitTask |> Async.RunSynchronously
                    |> fun m -> fixModel m race
                    |> Some
                with ex ->
                    Log.Error("Part for {Slot} didn't have a model. Skipping. {Message}", slot, ex.Message)
                    None
            )
        let skel = getSkeleton slotModels race
        let transforms, worlds = calculateBoneTransforms skel
        {   
            Skeleton = skel
            BoneLookup = boneLookupByIndex skel
            BoneTransforms = transforms
            BoneWorlds = worlds
        }

    let private modelCenter (model: TTModel) : SharpDX.Vector3 =
        let mutable sum = SharpDX.Vector3.Zero
        let mutable count = 0
        for mesh in model.MeshGroups do
            for part in mesh.Parts do
                for vert in part.Vertices do
                    sum <- sum + vert.Position
                    count <- count + 1
        if count = 0 then SharpDX.Vector3.Zero else sum / float32 count


    let buildSlotGeometry
        (slot: GearItemSlot)
        (item: IItemModel)
        (dye1: int) (dye2: int)
        (colors: CustomModelColors)
        (visibility: VisibilityFlags.ActiveFlags)
        (race: XivRace) (tribe: XivSubRace)
        (boneLookup: IDictionary<string, int>)
        (boneWorlds: Matrix4x4[]) : (MeshData * SlotMaterialData * XivMtrl) list =

        let customizations = CharacterState.character.GetCharacterCustomizations
        let variantMask =
            try
                if Imc.UsesImc item then
                    let entry = Imc.GetImcInfo(item) |> Async.AwaitTask |> Async.RunSynchronously
                    if isNull (box entry) then 0xFFFFus else entry.AttributeMask
                else 0xFFFFus
            with ex ->
                Log.Warning("No IMC entry for {Item}; Drawing all mesh parts: {Message}", item.Name, ex.Message)
                0xFFFFus

        let model =
            ModelLoader.loadTTModel item race slot
            |> Async.AwaitTask |> Async.RunSynchronously
            |> fun m -> fixModel m race
            |> VisibilityFlags.applyVariantMask variantMask
            |> VisibilityFlags.applyMeshFlags visibility CharacterState.character.GetCharacterRace slot
            |> fun m ->
                match slot with
                | GearItemSlot.Face -> FaceParts.apply customizations.Face m
                | GearItemSlot.Hair when CharacterState.character.GetCharacterRace = XivBaseRace.Hrothgar ->
                    FaceParts.applyToHair customizations.Face m
                | _ -> m
            
        let missing = bonesMissingFrom boneLookup model

        let scales = currentScales ()
        
        let drawable () =
            [ for mesh in model.MeshGroups do
                let matPath, verts, inds = getRawVertices mesh boneLookup boneWorlds scales customizations
                let mtrl = ResolveMaterial.resolveMtrl model race tribe customizations.Face.FurPattern matPath item |> Async.RunSynchronously
                if mtrl.ShaderPack <> ShaderHelpers.EShaderPack.CharacterOcclusion then
                    let materialData =
                        if RawMaterials.isEligible mtrl then
                            RawMaterials.loadRawMaterial mtrl dye1 dye2
                            |> Async.RunSynchronously
                            |> Option.map LiveData
                        elif RawMaterials.isColorEligible mtrl then
                            let decal =
                                if slot = GearItemSlot.Face && mtrl.ShaderPack = ShaderHelpers.EShaderPack.Skin
                                then RawMaterials.loadFacePaint customizations.Face.FacePaint |> Async.RunSynchronously
                                else None
                            RawMaterials.loadCharacterMaterial mtrl
                            |> Async.RunSynchronously
                            |> Option.map (fun data -> ColoredData { data with Decal = decal })
                        else
                            None

                    match materialData with
                    | Some material ->
                        let meshData = {
                            MaterialPath = matPath
                            Vertices = verts.ToArray()
                            Indices = inds.ToArray()
                        }
                        yield (meshData, material, mtrl)
                    | None ->
                        Log.Warning(
                            "[Render] Skipping mesh: no live path for {Pack} material {Path}",
                            mtrl.ShaderPack, matPath)
            ]
            
        if not missing.IsEmpty && not skeletonIsCurrent then
            SkeletonLacks missing
        else
            if not missing.IsEmpty then
                Log.Warning("Skeleton is being stupid. {Slot}: {Item} is asking for bones nothing has. Expect graphical issues.", slot, item.Name)
            Geometry (drawable ())