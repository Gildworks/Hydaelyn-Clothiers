namespace Hydaelyn_Clothiers.Controls

open Avalonia
open Avalonia.Controls
open Avalonia.Media
open Avalonia.Media.Imaging
open Avalonia.Platform

open Hydaelyn_Clothiers.Services.CharacterService
open Hydaelyn_Clothiers.Services.EquipSlot
open Hydaelyn_Clothiers.Services.Materials
open Hydaelyn_Clothiers.Services.Models
open Hydaelyn_Clothiers.Services.Render

open CameraService

open System
open System.Collections.Generic
open System.Numerics

open Veldrid

open xivModdingFramework.Materials.DataContainers


type VeldridControl() as this =
    inherit Control()
 
    let mutable renderer : VeldridRenderer option = None
    let mutable frontBitmap : WriteableBitmap option = None
    let mutable backBitmap : WriteableBitmap option = None
    let mutable renderCallbackAttached = false
    let mutable isDisposed = false
    let mutable skeletonState : SkeletonState option = None

    let mutable dirtyGeometrySlots  : Set<GearItemSlot> = Set.empty
    let mutable dirtyMaterialSlots  : Set<GearItemSlot> = Set.empty
    let mutable firstLoadPending = true

    let mutable camera : CameraController = CameraController()
    let mutable isDragging : bool = false

    let mutable clearColor = RgbaFloat.Grey

    let renderableSlots =
        [GearItemSlot.Head; GearItemSlot.Body; GearItemSlot.Hand; GearItemSlot.Legs; GearItemSlot.Feet ]


    //***
    // Get Slot From Property name
    //
    // Takes a property changed event arg name and returns the appropriate slot.
    //***
    let getSlotFromProp (propName: string) : GearItemSlot =
        match propName with
        | Constants.cGearChangeHeadSlot
        | Constants.cDyeChangeHeadSlot1
        | Constants.cDyeChangeHeadSlot2 -> GearItemSlot.Head
        
        | Constants.cGearChangeBodySlot
        | Constants.cDyeChangeBodySlot1
        | Constants.cDyeChangeBodySlot2 -> GearItemSlot.Body

        | Constants.cGearChangeHandSlot
        | Constants.cDyeChangeHandSlot1
        | Constants.cDyeChangeHandSlot2 -> GearItemSlot.Hand

        | Constants.cGearChangeLegsSlot
        | Constants.cDyeChangeLegsSlot1
        | Constants.cDyeChangeLegsSlot2 -> GearItemSlot.Legs

        | Constants.cGearChangeFeetSlot
        | Constants.cDyeChangeFeetSlot1
        | Constants.cDyeChangeFeetSlot2 -> GearItemSlot.Feet

        | _ -> GearItemSlot.Head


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

        let r =
            match renderer with
            | Some r -> r
            | None ->
                let r = new VeldridRenderer(w, h, None, camera)
                renderer <- Some r
                r

        if firstLoadPending then
            let equipped = renderableSlots |> List.filter (fun s -> CharacterState.character.GetGearSlot(s).IsSome)
            if not (List.isEmpty equipped) then
                firstLoadPending <- false
                for s in equipped do dirtyGeometrySlots <- Set.add s dirtyGeometrySlots

        let geometryToProcess = dirtyGeometrySlots
        let materialsToProcess = dirtyMaterialSlots - dirtyGeometrySlots
        dirtyGeometrySlots <- Set.empty
        dirtyMaterialSlots <- Set.empty

        for slot in geometryToProcess do this.RebuildSlotGeometry slot
        for slot in materialsToProcess do this.RebuildSlotMaterials slot
 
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

    member private this.EnsureSkeleton (r: VeldridRenderer) : SkeletonState =
        match skeletonState with
        | Some s -> s
        | None ->
            let s = 
                System.Threading.Tasks.Task.Run(fun () ->
                    GetGeometry.buildSkeletonState ()
                ).Result
            skeletonState <- Some s
            r.UpdateBones(s.BoneTransforms)
            s

    member private this.RebuildSlotGeometry (slot: GearItemSlot) =
        match renderer, CharacterState.character.GetGearSlot(slot) with
        | Some r, Some gear ->
            let skel = this.EnsureSkeleton r
            let race = CharacterState.character.GetCharacterFullRace
            let tribe = CharacterState.character.GetCharacterTribe
            let meshes = 
                System.Threading.Tasks.Task.Run(fun () ->
                    GetGeometry.buildSlotGeometry slot gear race tribe skel.BoneLookup
                ).Result

            let baseMats = Dictionary<string, XivMtrl>()
            let batches =
                meshes |> List.map (fun (meshData, textures, baseMtrl) ->
                    let vBuf = r.Factory.CreateBuffer(BufferDescription(uint32 (meshData.Vertices.Length * sizeof<HCVertex>), BufferUsage.VertexBuffer))
                    r.Device.UpdateBuffer(vBuf, 0u, meshData.Vertices)

                    let iBuf = r.Factory.CreateBuffer(BufferDescription(uint32 (meshData.Indices.Length * sizeof<uint16>), BufferUsage.IndexBuffer))
                    r.Device.UpdateBuffer(iBuf, 0u, meshData.Indices)

                    let mat = VeldridMaterialBuilder.build r.Factory r.Device r.TextureLayout textures
                    if not (baseMats.ContainsKey meshData.MaterialPath) then
                        baseMats.[meshData.MaterialPath] <- baseMtrl
                    {
                        MaterialPath = meshData.MaterialPath
                        VertexBuffer = vBuf
                        IndexBuffer = iBuf
                        IndexCount = meshData.Indices.Length
                        Material = mat
                    }
                )
            r.SetSlotBatches slot batches (baseMats :> IDictionary<_,_>)
        | _ -> ()


    member private this.RebuildSlotMaterials (slot: GearItemSlot) =
        match renderer with
        | None -> ()
        | Some r ->
            match r.GetSlotState slot, CharacterState.character.GetGearSlot(slot) with
            | Some st, Some dg ->
                let dye1 = dg.DyeSlot1 |> Option.defaultValue -1
                let dye2 = dg.DyeSlot2 |> Option.defaultValue -1
                let textures = 
                    System.Threading.Tasks.Task.Run(fun () -> 
                        GetMaterials.buildSlotMaterials dye1 dye2 st.BaseMaterials st.MaterialPaths
                    ).Result
                let newSets = textures |> List.map (VeldridMaterialBuilder.build r.Factory r.Device r.TextureLayout)
                r.UpdateSlotMaterials slot newSets
            | _ -> ()


    override this.OnDataContextChanged (e: EventArgs): unit = 
        base.OnDataContextChanged(e: EventArgs)
        match this.DataContext with
        | :? System.ComponentModel.INotifyPropertyChanged as vm ->
            vm.PropertyChanged.Add(fun args ->
                match args.PropertyName with
                | name when name.StartsWith("GearChange") ->
                    match getSlotFromProp name with
                    | slot when List.contains slot renderableSlots ->
                        dirtyGeometrySlots <- Set.add slot dirtyGeometrySlots
                    | _ -> ()
                | name when name.StartsWith("DyeChanged_") ->
                    match getSlotFromProp name with
                    | slot when List.contains slot renderableSlots ->
                        dirtyMaterialSlots <- Set.add slot dirtyMaterialSlots
                    | _ -> ()
                | _ -> ()
            )
        | _ -> ()
 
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


    //===============================================================
    // Input Handlers/Camera Controls
    //===============================================================

    override this.OnPointerPressed (e: Input.PointerPressedEventArgs): unit = 
        base.OnPointerPressed(e: Input.PointerPressedEventArgs)
        let posPoint = e.GetPosition(this)
        let pos = Vector2(float32 posPoint.X, float32 posPoint.Y)
        let point = e.GetCurrentPoint(this)
        if point.Properties.IsLeftButtonPressed then camera.StartOrbit(pos)
        elif point.Properties.IsRightButtonPressed then camera.StartDolly(pos)
        elif point.Properties.IsMiddleButtonPressed then camera.StartPan(pos)
        isDragging <- true


    override this.OnPointerReleased (e: Input.PointerReleasedEventArgs): unit =
        base.OnPointerReleased(e: Input.PointerReleasedEventArgs)
        isDragging <- false
        camera.Stop()


    override this.OnPointerMoved (e: Input.PointerEventArgs): unit =
        base.OnPointerMoved(e: Input.PointerEventArgs)
        if isDragging then
            let posPoint = e.GetPosition(this)
            let pos = Vector2(float32 posPoint.X, float32 posPoint.Y)
            camera.MouseMove(pos)


    override this.OnPointerWheelChanged(e: Input.PointerWheelEventArgs): unit =
        base.OnPointerWheelChanged(e: Input.PointerWheelEventArgs)
        let scroll = float32 e.Delta.Y
        camera.Zoom(scroll*0.25f)