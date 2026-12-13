namespace Hydaelyn_Clothiers.Controls

open ActivityState
open Avalonia
open Avalonia.Controls
open Avalonia.Media
open Avalonia.Media.Imaging
open Avalonia.Platform

open GearItemService
open Hydaelyn_Clothiers.Services.CharacterService
open Hydaelyn_Clothiers.Services.EquipSlot
open Hydaelyn_Clothiers.Services.Materials
open Hydaelyn_Clothiers.Services.Models
open Hydaelyn_Clothiers.Services.Render

open CameraService

open Hydaelyn_Clothiers.Services.Render.SceneBuilder
open Serilog

open System
open System.Collections.Generic
open System.Numerics
open System.Threading

open Veldrid

open xivModdingFramework.Materials.DataContainers


type RenderSurfaceHost() as this =
    inherit Panel()

    let publish () =
        if not this.IsEffectivelyVisible then () else
        match RenderPane.referenceVisual with
        | Some reference when reference.Bounds.Width > 0.0 ->
            let translated = this.TranslatePoint(Point(0.0, 0.0), reference)
            if translated.HasValue then
                let origin = translated.Value
                let size = this.Bounds.Size
                let available = reference.Bounds.Size
                RenderPane.setMargin (
                    Thickness(
                        origin.X,
                        origin.Y,
                        max 0.0 (available.Width - (origin.X + size.Width)),
                        max 0.0 (available.Height - (origin.Y + size.Height))))
        | _ -> ()

    do
        this.IsHitTestVisible <- false
        this.LayoutUpdated.Add(fun _ -> publish ())

    override this.OnAttachedToVisualTree(e) =
        base.OnAttachedToVisualTree(e)
        RenderPane.addHost ()
        publish ()

    override this.OnDetachedFromVisualTree(e) =
        base.OnDetachedFromVisualTree(e)
        RenderPane.removeHost ()


type VeldridControl() as this =
    inherit Control()

    let mutable renderer : VeldridRenderer option = None
    let mutable frontBitmap : WriteableBitmap option = None
    let mutable backBitmap : WriteableBitmap option = None
    let mutable renderCallbackAttached = false
    let mutable isDisposed = false
    let mutable isAttached = false

    let mutable dirtyGeometrySlots  : Set<GearItemSlot> = Set.empty
    let mutable dirtyMaterialSlots  : Set<GearItemSlot> = Set.empty
    let mutable skeletonInvalidated = false
    let mutable firstLoadPending = true
    let mutable currentSkeleton : SkeletonState option = None
    let mutable activeFlags : VisibilityFlags.ActiveFlags = VisibilityFlags.empty

    let mutable paletteDirty = true
    let mutable buildRunning = false
    let mutable buildCts : CancellationTokenSource option = None
    let mutable pendingResult : BuildResult option = None
    
    let slotBounds = Dictionary<GearItemSlot, struct (Vector3 * Vector3)>()
    let mutable initialFramePending = true
    
    let mutable lastFacing = String.Empty
    
    //Gonna try allowing for retries on a failed character build. This might take some tuning, but we'll see.
    [<Literal>]
    let maxRetries = 5
    let mutable currentFailureCount = 0
    let mutable frameFailures = 0
    //Adding a "Panic" button to reload the render view
    let mutable rebuildRequested = false
    let mutable reinitRequested = false
    let mutable buildGeneration = 0
    //Also adding a grid floor pane
    let stageBackdrop (dark: bool) =
        if dark then RgbaFloat(0.067f, 0.057f, 0.029f, 1.0f)
        else RgbaFloat(0.726f, 0.704f, 0.669f, 1.0f)
    let stageGridColor (dark: bool) =
        if dark then Vector4(1.0f, 0.97f, 0.90f, 0.16f)
        else Vector4(0.0f, 0.0f, 0.0f, 0.20f)
    let mutable stageDark : bool option = None
    
    let requeue (request: BuildRequest) =
        dirtyGeometrySlots <- Set.union dirtyGeometrySlots request.GeometrySlots
        dirtyMaterialSlots <- Set.union dirtyMaterialSlots request.MaterialSlots
        if request.RebuildSkeleton then skeletonInvalidated <- true
        
    let isCancellation (ex: exn) =
        match ex with
        | :? OperationCanceledException -> true
        | :? AggregateException as aggregate ->
            aggregate.Flatten().InnerExceptions
            |> Seq.forall (fun inner -> inner :? OperationCanceledException)
        | _ -> false
        
    let resetScene () =
        buildCts |> Option.iter (fun cts -> cts.Cancel())
        buildGeneration <- buildGeneration + 1
        pendingResult <- None
        currentSkeleton <- None
        skeletonInvalidated <- true
        activeFlags <- VisibilityFlags.empty
        dirtyGeometrySlots <- Set.ofList SceneBuilder.renderableSlots
        dirtyMaterialSlots <- Set.empty
        paletteDirty <- true
        currentFailureCount <- 0
    
    let publishSceneBounds () =
        if slotBounds.Count = 0 then CameraState.sceneBounds <- None
        else
            let mutable min = Vector3(Single.MaxValue)
            let mutable max = Vector3(Single.MinValue)
            for kv in slotBounds do
                let struct (bmin, bmax) = kv.Value
                min <- Vector3.Min(min, bmin)
                max <- Vector3.Max(max, bmax)
            CameraState.sceneBounds <- Some (min, max)

    let camera : CameraController = CameraState.camera
    let mutable uiEventsAttached = false
    let mutable isDragging : bool = false

    let getSlotFromProp (propName: string) : GearItemSlot option =
        match propName with
        | Constants.cGearChangeHeadSlot
        | Constants.cDyeChangeHeadSlot1
        | Constants.cDyeChangeHeadSlot2 -> Some GearItemSlot.Head

        | Constants.cGearChangeBodySlot
        | Constants.cDyeChangeBodySlot1
        | Constants.cDyeChangeBodySlot2 -> Some GearItemSlot.Body

        | Constants.cGearChangeHandSlot
        | Constants.cDyeChangeHandSlot1
        | Constants.cDyeChangeHandSlot2 -> Some GearItemSlot.Hand

        | Constants.cGearChangeLegsSlot
        | Constants.cDyeChangeLegsSlot1
        | Constants.cDyeChangeLegsSlot2 -> Some GearItemSlot.Legs

        | Constants.cGearChangeFeetSlot
        | Constants.cDyeChangeFeetSlot1
        | Constants.cDyeChangeFeetSlot2 -> Some GearItemSlot.Feet

        | _ -> None

    let colorAffectedPacks (propName: string) : ShaderHelpers.EShaderPack list option =
        match propName with
        | Constants.cCharacterColorChangedSkin -> Some [ ShaderHelpers.EShaderPack.Skin ]
        | Constants.cCharacterColorChangedHair
        | Constants.cCharacterColorChangedHighlight -> Some [ ShaderHelpers.EShaderPack.Hair ]
        | Constants.cCharacterColorChangedEye -> Some [ ShaderHelpers.EShaderPack.Iris ]
        | Constants.cCharacterColorChangedLip -> Some [ ShaderHelpers.EShaderPack.Skin ]
        | Constants.cCharacterColorChangedTattoo ->
            Some [ ShaderHelpers.EShaderPack.Skin; ShaderHelpers.EShaderPack.CharacterTattoo ]
        | _ -> None

    let slotsWithPacks (packs: ShaderHelpers.EShaderPack list) : Set<GearItemSlot> =
        match renderer with
        | None -> Set.empty
        | Some r ->
            SceneBuilder.renderableSlots
            |> List.filter (fun slot ->
                match r.GetSlotState slot with
                | Some state -> state.Batches |> List.exists (fun b -> List.contains b.ShaderPack packs)
                | None -> false)
            |> Set.ofList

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
        if isDisposed || not isAttached then () else

        let bounds = this.Bounds
        let w = int bounds.Width
        let h = int bounds.Height
        if w <= 0 || h <= 0 then () else
        
        if reinitRequested then
            reinitRequested <- false
            match renderer with
            | Some old ->
                try (old :> IDisposable).Dispose()
                with ex -> Log.Error(ex, "The old renderer did not dispose cleanly. Still replacing it though.")
            | None -> ()
            renderer <- None
            frameFailures <- 0
            stageDark <- None
            rebuildRequested <- true
            
        if rebuildRequested then
            rebuildRequested <- false
            resetScene ()

        let r =
            match renderer with
            | Some r -> r
            | None ->
                let r = new VeldridRenderer(w, h, None, camera)
                renderer <- Some r
                r
        let dark = ThemeService.isDark ()
        if stageDark <> Some dark then
            r.ClearColor <- stageBackdrop dark
            r.GridLineColor <- stageGridColor dark
            stageDark <- Some dark
                
        //Turntable functionality
        camera.Advance()
        if CameraState.turntable then
            let facing = CameraState.facingLabel ()
            if facing <> lastFacing then
                lastFacing <- facing
                CameraState.notifyChanged ()

        if paletteDirty then
            paletteDirty <- false
            let customizations = CharacterState.character.GetCharacterCustomizations
            let colors = customizations.Colors
            let character = CharacterState.character
            let muscle =
                BodyScaling.muscleDepth
                    character.GetCharacterTribe character.GetCharacterGender customizations.MuscleTone
                    |> Async.RunSynchronously
            r.UpdateCharacterPalette(
                CharacterColors.toPalette
                    (CharacterColors.toCustomModelColors colors)
                    (if colors.Heterochromia then colors.OddEye else None)
                    (CharacterColors.limbalRings character.GetCharacterRace customizations.Face.Features)
                    muscle
                    (if customizations.Face.FacePaint > 0 then Some colors.Facepaint else None)
                    customizations.Face.FacePaintFlipped)

        if firstLoadPending then
            let equipped =
                SceneBuilder.renderableSlots
                |> List.filter (fun s -> (SceneBuilder.slotItem s).IsSome)
            if not (List.isEmpty equipped) then
                firstLoadPending <- false
                for s in equipped do dirtyGeometrySlots <- Set.add s dirtyGeometrySlots

        match pendingResult with
        | Some result ->
            pendingResult <- None
            this.ApplyResult r result
        | None -> ()

        let anyDirty =
            not (Set.isEmpty dirtyGeometrySlots) || not (Set.isEmpty dirtyMaterialSlots)
        if anyDirty then
            if buildRunning then
                buildCts |> Option.iter (fun cts -> cts.Cancel())
            else
                this.StartBuild r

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

    let onRenderTick (_: TimeSpan) =
        try
            renderFrame ()
        with ex ->
            frameFailures <- frameFailures + 1
            if frameFailures <= 5 then
                Log.Error(ex, "Frame render failed ({Count})", box frameFailures)
            elif frameFailures = 6 then
                Log.Error("Failed 5 consecutive frames, not gonna log any further failures until that count resets.")

    override this.OnAttachedToVisualTree(e) =
        base.OnAttachedToVisualTree(e)
        isAttached <- true

        if not uiEventsAttached then
            uiEventsAttached <- true
            UIEvents.Raised.Add(this.HandleUiEvent)
            RenderPane.cleanup <- Some (fun () -> this.Cleanup())

        if not renderCallbackAttached then
            let topLevel =
                TopLevel.GetTopLevel(this)
                |> Option.ofObj
            match topLevel with
            | Some topLevel ->               
                topLevel.RequestAnimationFrame(
                    Action<TimeSpan>(fun ts ->
                        onRenderTick ts
                        // Re-register for the next frame (RequestAnimationFrame is one-shot).
                        if not isDisposed then
                            this.ReRegisterRenderCallback()
                    )
                )
                renderCallbackAttached <- true
            | _ -> ()

    member private this.ReleaseGpuResources() =
        buildCts |> Option.iter (fun cts -> cts.Cancel())
        renderer |> Option.iter (fun r -> (r :> IDisposable).Dispose())
        renderer <- None
        frontBitmap |> Option.iter (fun b -> b.Dispose())
        backBitmap |> Option.iter (fun b -> b.Dispose())
        frontBitmap <- None
        backBitmap <- None
        renderCallbackAttached <- false
        frameFailures <- 0
        currentFailureCount <- 0

    override this.OnDetachedFromVisualTree(e) =
        base.OnDetachedFromVisualTree(e)
        isAttached <- false
        
    member private this.ReRegisterRenderCallback() =
        let topLevel =
            TopLevel.GetTopLevel(this)
            |> Option.ofObj
        match topLevel with
        | Some topLevel when not isDisposed ->
            topLevel.RequestAnimationFrame(
                Action<TimeSpan>(fun ts ->
                    onRenderTick ts
                    if not isDisposed then
                        this.ReRegisterRenderCallback()
                )    
            )
        | _ -> ()


    override _.Render(context: DrawingContext) =
        match frontBitmap with
        | Some bmp ->
            let dest = Rect(0.0, 0.0, this.Bounds.Width, this.Bounds.Height)
            context.DrawImage(bmp, dest)
        | None -> ()


    member private this.StartBuild (r: VeldridRenderer) =
        let geometry = dirtyGeometrySlots
        let materials = dirtyMaterialSlots - geometry
        dirtyGeometrySlots <- Set.empty
        dirtyMaterialSlots <- Set.empty

        let rebuildSkeleton = skeletonInvalidated || currentSkeleton.IsNone
        skeletonInvalidated <- false
        let snapshots =
            materials
            |> Set.toList
            |> List.choose (fun slot ->
                match r.GetSlotState slot, SceneBuilder.slotItem slot with
                | Some state, Some (_, dye1, dye2) ->
                    Some {
                        Slot = slot
                        LivePaths =
                            state.Batches
                            |> List.choose (fun b ->
                                match b.Material with
                                | Live _ -> Some b.MaterialPath
                                | Colored _ -> None)
                            |> List.distinct
                        BaseMaterials = state.BaseMaterials
                        Dye1 = dye1
                        Dye2 = dye2
                    }
                | _ -> None)

        let request : BuildRequest =
            { GeometrySlots = geometry; MaterialSlots = materials; RebuildSkeleton = rebuildSkeleton }

        let cts = new CancellationTokenSource()
        buildCts <- Some cts
        buildRunning <- true
        
        //Adding activity trackers so users know what's actually happening while things are loading.
        let buildOffThread =
            ActivityState.track
                (if rebuildSkeleton then "Building Character" else "Updating Character")
                (async {
                    do! Async.SwitchToThreadPool()
                    return! SceneBuilder.build request snapshots currentSkeleton activeFlags cts.Token
                })
                
        let generation = buildGeneration

        Async.StartWithContinuations(
            buildOffThread,
            (fun result ->
                Avalonia.Threading.Dispatcher.UIThread.Post(fun () ->
                    buildRunning <- false
                    if generation = buildGeneration then
                        currentFailureCount <- 0
                        pendingResult <- Some result)),
            (fun ex ->
                Avalonia.Threading.Dispatcher.UIThread.Post(fun () ->
                    buildRunning <- false
                    if isCancellation ex then
                        requeue request
                    elif generation <> buildGeneration then
                        Log.Error(ex, "A superseded scene build failed")
                    else
                        currentFailureCount <- currentFailureCount + 1
                        Log.Error(
                            ex,
                            "Scene build failed ({Count} in a row). Skeleton: {Skeleton}. Slots: {Slots}",
                            box currentFailureCount,
                            box request.RebuildSkeleton,
                            box (request.GeometrySlots |> Set.toList |> List.map string |> String.concat ", ")
                        )
                        if currentFailureCount <= maxRetries then requeue request else Log.Error("Giving up. Holding the last frame until a new request comes in."))),
            (fun _ ->
                Avalonia.Threading.Dispatcher.UIThread.Post(fun () ->
                    buildRunning <- false
                    requeue request)),
            cts.Token)

    member private this.ApplyResult (r: VeldridRenderer) (result: BuildResult) =
        activeFlags <- result.Flags
            
        result.Tiles |> Option.iter r.EnsureTileArrays       

        match result.Skeleton with
        | Some skeleton ->
            currentSkeleton <- Some skeleton
            r.UpdateBones skeleton.BoneTransforms
        | None -> ()

        for slot, outcome in result.GeometryOutcomes do
            match outcome with
            | SlotHidden | SlotEmpty ->
                slotBounds.Remove slot |> ignore
                r.ClearSlot slot
            | SlotGeometry meshes ->
                let mutable bmin = Vector3(Single.MaxValue)
                let mutable bmax = Vector3(Single.MinValue)
                for meshData, _, _ in meshes do
                    let verts = meshData.Vertices
                    for i in 0 .. verts.Length - 1 do
                        bmin <- Vector3.Min(bmin, verts[i].Position)
                        bmax <- Vector3.Max(bmax, verts[i].Position)
                    if bmin.X <= bmax.X then
                        slotBounds[slot] <-
                            struct (Vector3.Multiply(bmin, 2.5f),
                                    Vector3.Multiply(bmax, 2.5f))
                let baseMats = Dictionary<string, XivMtrl>()
                let batches =
                    meshes
                    |> List.map (fun (meshData, prepared, baseMtrl) ->
                        let vBuf = r.Factory.CreateBuffer(BufferDescription(uint32 (meshData.Vertices.Length * sizeof<HCVertex>), BufferUsage.VertexBuffer))
                        r.Device.UpdateBuffer(vBuf, 0u, meshData.Vertices)

                        let iBuf = r.Factory.CreateBuffer(BufferDescription(uint32 (meshData.Indices.Length * sizeof<uint16>), BufferUsage.IndexBuffer))
                        r.Device.UpdateBuffer(iBuf, 0u, meshData.Indices)

                        if not (baseMats.ContainsKey meshData.MaterialPath) then
                            baseMats[meshData.MaterialPath] <- baseMtrl
                        {
                            MaterialPath = meshData.MaterialPath
                            ShaderPack = baseMtrl.ShaderPack
                            VertexBuffer = vBuf
                            IndexBuffer = iBuf
                            IndexCount = meshData.Indices.Length
                            Material = r.RealizeMaterial prepared
                        })
                r.SetSlotBatches slot batches (baseMats :> IDictionary<_,_>)

        for update in result.MaterialUpdates do
            if not (List.isEmpty update.LiveColorSets) then
                let lookup = dict update.LiveColorSets
                r.UpdateLiveColorSets update.Slot (fun path ->
                    match lookup.TryGetValue path with
                    | true, floats -> Some floats
                    | _ -> None)
        publishSceneBounds ()
        let sceneSettled =
            Set.isEmpty dirtyGeometrySlots && Set.isEmpty dirtyMaterialSlots && not buildRunning
        if initialFramePending && sceneSettled && CameraState.sceneBounds.IsSome then
            initialFramePending <- false
            CameraState.frameScene ()


    member private this.HandleUiEvent (eventName: string) =
            match eventName with
            | Constants.cRendererRebuild -> rebuildRequested <- true
            | Constants.cRendererReinitialize -> reinitRequested <- true
            | name when name.StartsWith("GearChange") ->
                match getSlotFromProp name with
                | Some slot when List.contains slot SceneBuilder.renderableSlots ->
                    dirtyGeometrySlots <- Set.add slot dirtyGeometrySlots
                | _ -> ()
            | name when name.StartsWith("DyeChanged_") ->
                match getSlotFromProp name with
                | Some slot when List.contains slot SceneBuilder.renderableSlots ->
                    dirtyMaterialSlots <- Set.add slot dirtyMaterialSlots
                | _ -> ()
            | Constants.cCharacterChangedIdentity ->
                initialFramePending <- true
                skeletonInvalidated <- true
                dirtyGeometrySlots <- Set.ofList SceneBuilder.renderableSlots
                paletteDirty <- true
            | Constants.cCharacterChangedHair
            | Constants.cCharacterChangedFace
            | Constants.cCharacterChangedEar
            | Constants.cCharacterChangedTail ->
                skeletonInvalidated <- true
                dirtyGeometrySlots <- Set.ofList SceneBuilder.renderableSlots
            | Constants.cCharacterCustomizationsChanged ->
                dirtyGeometrySlots <- Set.ofList SceneBuilder.renderableSlots
            | Constants.cCharacterChangedMuscleTone
            | Constants.cCharacterChangedFaceLook -> paletteDirty <- true
            | Constants.cCharacterChangedFaceDetail ->
                dirtyGeometrySlots <- Set.add GearItemSlot.Face dirtyGeometrySlots
                paletteDirty <- true
            | Constants.cCharacterChangedFurPattern ->
                dirtyGeometrySlots <- Set.ofList SceneBuilder.renderableSlots
            | Constants.cCharacterChangedColors ->
                paletteDirty <- true
                dirtyMaterialSlots <- Set.ofList SceneBuilder.renderableSlots
            | name ->
                match colorAffectedPacks name with
                | Some packs ->
                    paletteDirty <- true
                    let needRebuild =
                        packs |> List.filter (fun p -> not (MaterialParams.isColoredPack p))
                    if not (List.isEmpty needRebuild) then
                        dirtyMaterialSlots <- Set.union dirtyMaterialSlots (slotsWithPacks needRebuild)
                | None -> ()


    member this.Cleanup() =
        if not isDisposed then
            isDisposed <- true
            this.ReleaseGpuResources()

    //===============================================================
    // Input Handlers/Camera Controls
    //===============================================================

    override this.OnPointerPressed (e: Input.PointerPressedEventArgs): unit = 
        base.OnPointerPressed(e: Input.PointerPressedEventArgs)
        let posPoint = e.GetPosition(this)
        let pos = Vector2(float32 posPoint.X, float32 posPoint.Y)
        let point = e.GetCurrentPoint(this)
        
        let startTool tool =
            match tool with
            | CameraState.Pan -> camera.StartPan(pos)
            | CameraState.Zoom -> camera.StartDolly(pos)
            | _ -> camera.StartOrbit(pos)
            
        if point.Properties.IsLeftButtonPressed then startTool CameraState.leftTool
        elif point.Properties.IsRightButtonPressed then startTool CameraState.rightTool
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
            CameraState.notifyChanged ()


    override this.OnPointerWheelChanged(e: Input.PointerWheelEventArgs): unit =
        base.OnPointerWheelChanged(e: Input.PointerWheelEventArgs)
        let scroll = float32 e.Delta.Y
        camera.Zoom(scroll*0.25f)
        CameraState.notifyChanged ()