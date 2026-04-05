namespace Hydaelyn_Clothiers.Controls

open Avalonia
open Avalonia.Controls
open Avalonia.Media
open Avalonia.Media.Imaging
open Avalonia.Platform
open Avalonia.Threading

open Hydaelyn_Clothiers.Services.Render
open Hydaelyn_Clothiers.Converters

open System
open System.Numerics
open System.Runtime.InteropServices

open Veldrid

open xivModdingFramework.Models.FileTypes
open xivModdingFramework.Models.DataContainers
open xivModdingFramework.General.Enums


type VeldridControl() as this =
    inherit Control()
 
    let mutable renderer : VeldridRenderer option = None
    let mutable frontBitmap : WriteableBitmap option = None
    let mutable backBitmap : WriteableBitmap option = None
    let mutable renderCallbackAttached = false
    let mutable isDisposed = false
 
    /// The clear color Veldrid will use.  Cornflower blue by default — a classic.
    let mutable clearColor = RgbaFloat.Grey
 
    let ensureBitmaps (w: int) (h: int) =
        let needsRecreate =
            match frontBitmap with
            | Some bmp -> bmp.PixelSize.Width <> w || bmp.PixelSize.Height <> h
            | None -> true
        if needsRecreate && w > 0 && h > 0 then
            frontBitmap |> Option.iter (fun b -> b.Dispose())
            backBitmap |> Option.iter (fun b -> b.Dispose())
            let size = PixelSize(w, h)
            let dpi = Vector(96.0, 96.0)
            frontBitmap <- Some(new WriteableBitmap(size, dpi, Avalonia.Platform.PixelFormat.Rgba8888, AlphaFormat.Unpremul))
            backBitmap <- Some(new WriteableBitmap(size, dpi, Avalonia.Platform.PixelFormat.Rgba8888, AlphaFormat.Unpremul))
 
    let renderFrame () =
        if isDisposed then () else
 
        let bounds = this.Bounds
        let w = int bounds.Width
        let h = int bounds.Height
        if w <= 0 || h <= 0 then () else

        //Random dummy model to test geometry
        //This is going to be way too much code, but I want to see *something* tonight
        let mdlPath = "chara/equipment/e0755/model/c0101e0755_top.mdl"
        let vertList = ResizeArray<HCVertex>()
        let indList = ResizeArray<int16>()

        let ttModel = 
            async {
                let! res = Mdl.GetTTModel(mdlPath) |> Async.AwaitTask
                return res
            } |> Async.RunSynchronously

        let modelList = Collections.Generic.List<string>()
        modelList.Add(ttModel.Source)
        let masterBoneDict = TTModel.ResolveFullBoneHeirarchy(XivRace.Hyur_Highlander_Male, modelList, (fun isWarning msg -> printfn $"{msg}" ))
        let mutable skeleton : List<SkeletonData> = []
        skeleton <- masterBoneDict.Values |> Seq.sortBy (fun bone -> bone.BoneNumber) |> Seq.toList
        let masterBoneIndexLookup =
            skeleton
            |> List.indexed
            |> List.map (fun (i, bone) -> (bone.BoneName, i))
            |> dict

        let calculateBoneTranforms (skeleton: List<SkeletonData>) : Matrix4x4[] =
            let boneCount = skeleton.Length
            if boneCount = 0 then
                [| |]
            else
                let worldMatrices = Array.create boneCount Matrix4x4.Identity
                let finalTransforms = Array.create boneCount Matrix4x4.Identity

                // Build world matrices WITHOUT custom scaling first
                for i = 0 to boneCount - 1 do
                    let bone = skeleton.[i]
                    let parentIndex = bone.BoneParent
        
                    let localMatrix = 
                        Matrix4x4(
                            bone.PoseMatrix.[0], bone.PoseMatrix.[1], bone.PoseMatrix.[2], bone.PoseMatrix.[3],
                            bone.PoseMatrix.[4], bone.PoseMatrix.[5], bone.PoseMatrix.[6], bone.PoseMatrix.[7],
                            bone.PoseMatrix.[8], bone.PoseMatrix.[9], bone.PoseMatrix.[10], bone.PoseMatrix.[11],
                            bone.PoseMatrix.[12], bone.PoseMatrix.[13], bone.PoseMatrix.[14], bone.PoseMatrix.[15]
                        ) 
                        |> Matrix4x4.Transpose
    
                    if parentIndex > -1 then
                        worldMatrices.[i] <- localMatrix * worldMatrices.[parentIndex]
                    else
                        worldMatrices.[i] <- localMatrix

                // Apply custom scaling in the final skinning matrix calculation
                for i = 0 to boneCount - 1 do
                    let bone = skeleton.[i]

                    let invBindMatrix = new Matrix4x4(
                        bone.InversePoseMatrix.[0], bone.InversePoseMatrix.[1], bone.InversePoseMatrix.[2], bone.InversePoseMatrix.[3],
                        bone.InversePoseMatrix.[4], bone.InversePoseMatrix.[5], bone.InversePoseMatrix.[6], bone.InversePoseMatrix.[7],
                        bone.InversePoseMatrix.[8], bone.InversePoseMatrix.[9], bone.InversePoseMatrix.[10], bone.InversePoseMatrix.[11],
                        bone.InversePoseMatrix.[12], bone.InversePoseMatrix.[13], bone.InversePoseMatrix.[14], bone.InversePoseMatrix.[15]
                    )

                    let skinningMatrix = worldMatrices.[i] * invBindMatrix

                    finalTransforms.[i] <- Matrix4x4.Transpose(skinningMatrix)

                finalTransforms
        
        for mesh in ttModel.MeshGroups do
            for part in mesh.Parts do
                let vOffset = vertList.Count
                for vertex in part.Vertices do
                    let mutable boneIndices = Array.create 4 0.0f
                    let mutable boneWeights = Array.create 4 0.0f
                    for i=0 to 3 do
                        let localBoneIndex = int vertex.BoneIds.[i]
                        if localBoneIndex < mesh.Bones.Count then
                            let boneName = mesh.Bones.[localBoneIndex]
                            if masterBoneIndexLookup.ContainsKey(boneName) then
                                boneIndices.[i] <- float32 masterBoneIndexLookup.[boneName]
                                boneWeights.[i] <- (float32 vertex.Weights.[i]) / 255.0f
                    let handednessFloat = if vertex.Handedness then 1.0f else 0.0f
                    vertList.Add(HCVertex(
                        SharpToNumerics.vec3 vertex.Position,
                        SharpToNumerics.vec3 vertex.Normal,
                        SharpToNumerics.convertColor vertex.VertexColor,
                        SharpToNumerics.convertColor vertex.VertexColor2,
                        SharpToNumerics.vec2 vertex.UV1,
                        SharpToNumerics.vec2 vertex.UV2,
                        SharpToNumerics.vec2 vertex.UV3,
                        SharpToNumerics.vec3 vertex.Tangent,
                        SharpToNumerics.vec3 vertex.Binormal,
                        SharpToNumerics.vec3 vertex.FlowDirection,
                        handednessFloat,
                        Vector4(boneIndices.[0], boneIndices.[1], boneIndices.[2], boneIndices.[3]),
                        Vector4(boneWeights.[0], boneWeights.[1], boneWeights.[2], boneWeights.[3])
                    ))
                for index in part.TriangleIndices do
                    let test = int16 (vOffset + index)
                    indList.Add(test)

        // END DUMMY MODEL SECTION


 
        // Lazily create the Veldrid renderer.
        let r =
            match renderer with
            | Some r -> r
            | None ->
                let r = new VeldridRenderer(w, h, Some (vertList.ToArray()), Some (indList.ToArray()), Some (calculateBoneTranforms skeleton))
                renderer <- Some r
                r
 
        // Handle resize.
        r.Resize(w, h) |> ignore
        ensureBitmaps w h
 
        match backBitmap with
        | None -> ()
        | Some bmp ->
            let pixels = r.RenderAndReadback()
 
            // Write pixels into the back bitmap.
            use locked = bmp.Lock()
            let rowPitch = locked.RowBytes
            let pixelWidth = w * 4
            for row in 0 .. h - 1 do
                let dst = nativeint locked.Address + nativeint (row * rowPitch)
                System.Runtime.InteropServices.Marshal.Copy(pixels, row * pixelWidth, dst, pixelWidth)
 
            // Swap front and back.
            let tmp = frontBitmap
            frontBitmap <- backBitmap
            backBitmap <- tmp
 
            this.InvalidateVisual()
 
    let onRenderTick (elapsed: TimeSpan) =
        renderFrame ()
 
    override _.OnAttachedToVisualTree(e) =
        base.OnAttachedToVisualTree(e)
        if not renderCallbackAttached then
            // Hook into the compositor's render tick.
            let topLevel = TopLevel.GetTopLevel(this)
            if topLevel <> null then
                topLevel.RequestAnimationFrame(
                    Action<TimeSpan>(fun ts ->
                        onRenderTick ts
                        // Re-register for the next frame (RequestAnimationFrame is one-shot).
                        if not isDisposed then
                            this.ReRegisterRenderCallback()
                    )
                )
                renderCallbackAttached <- true
 
    member private this.ReRegisterRenderCallback() =
        let topLevel = TopLevel.GetTopLevel(this)
        if topLevel <> null && not isDisposed then
            topLevel.RequestAnimationFrame(
                Action<TimeSpan>(fun ts ->
                    onRenderTick ts
                    if not isDisposed then
                        this.ReRegisterRenderCallback()
                )
            )
 
    override _.Render(context: DrawingContext) =
        match frontBitmap with
        | Some bmp ->
            let dest = Rect(0.0, 0.0, this.Bounds.Width, this.Bounds.Height)
            context.DrawImage(bmp, dest)
        | None -> ()
 
    member _.ClearColor
        with get () = clearColor
        and set v = clearColor <- v
 
    member _.Cleanup() =
        if not isDisposed then
            isDisposed <- true
            renderer |> Option.iter (fun r -> (r :> IDisposable).Dispose())
            renderer <- None
            frontBitmap |> Option.iter (fun b -> b.Dispose())
            backBitmap |> Option.iter (fun b -> b.Dispose())
            frontBitmap <- None
            backBitmap <- None