namespace Hydaelyn_Clothiers.Controls

open ActivityState

open Avalonia
open Avalonia.Controls
open Avalonia.Media
open Avalonia.Media.Imaging
open Avalonia.Platform

open CameraService

open Hydaelyn_Clothiers.Services.Animation
open Hydaelyn_Clothiers.Services.CharacterService
open Hydaelyn_Clothiers.Services.EquipSlot
open Hydaelyn_Clothiers.Services.Materials
open Hydaelyn_Clothiers.Services.Models
open Hydaelyn_Clothiers.Services.Render

open SceneBuilder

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
    
    //Hoo boy, here comes all the animation stuff now.
    let transport = Transport()
    let mutable animationSet : AnimationSet option = None
    let mutable posedBody : Playback.Body option = None
    let mutable boundPose : Playback.Bound option = None
    let mutable cameFrom = Playback.Nowhere
    let mutable startHands : HandPose array = Array.create 2 (WeaponMotion.resting false)
    let mutable currentHands : HandPose array = Array.create 2 (WeaponMotion.resting false)
    let mutable switching : bool = false
    let mutable requestedAnimation : (AnimationSets.Wearer * AnimationState.Selection) option = None
    let mutable resolvedAnimation : (AnimationSets.Wearer * AnimationState.Selection) option = None
    let mutable arrivedAnimation : (int * (AnimationSets.Wearer * AnimationState.Selection) * AnimationSets.Before option * AnimationSet option) option = None
    let mutable animationGeneration : int = 0
    let mutable heightFactor : float32 = 1.0f
    let mutable restPoseUploaded : bool = true
    let mutable holdingSince : DateTime option = None
    let weaponRigs = Dictionary<GearItemSlot, WeaponMotion.Rig>()
    let weaponHands = [ GearItemSlot.MainHand, 0; GearItemSlot.OffHand, 1 ]
    let animationWait : TimeSpan = TimeSpan.FromSeconds 15.0
    
    let playingNow (wearer: AnimationSets.Wearer) : AnimationSets.Before option =
        match resolvedAnimation, boundPose with
        | Some (who, selection), Some bound when who = wearer && not AnimationState.paused && not AnimationState.disabled ->
            Some {
                Selection = selection
                Clip = Playback.loopClip bound
            }
        | _ -> None
        
    let requestAnimation () : unit =
        if AnimationBaking.available () then
            let key = wearer (), AnimationState.selection
            if requestedAnimation <> Some key then
                requestedAnimation <- Some key
                animationGeneration <- animationGeneration + 1
                let generation = animationGeneration
                let wearer, selection = key
                let before = playingNow wearer
                async {
                    let! set =
                        async {
                            try return! AnimationSets.resolve wearer selection before
                            with ex ->
                                Log.Error(ex, "Could not resolve animation for {Selection}", selection)
                                return None
                        }
                    arrivedAnimation <- Some (generation, key, before, set)
                }
                |> Async.Start
                
    let placeWeapons (r: VeldridRenderer) (posed: Playback.Posed) (hands: HandPose[]) : unit =
        currentHands <- hands
        let rigOf (hand: int) =
            match weaponRigs.TryGetValue(fst weaponHands[hand]) with
            | true, rig -> Some rig
            | _ -> None
        let hands = WeaponMotion.apart rigOf hands
        for slot, hand in weaponHands do
            match weaponRigs.TryGetValue slot with
            | true, rig -> r.UpdateWeapon slot (WeaponMotion.palette rig hands[hand] heightFactor posed.BoneAt)
            | _ -> r.UpdateWeapon slot None
            
    let upload (r: VeldridRenderer) (body: Playback.Body) (locals: HCAnim.BoneTransform[]) (hands: HandPose[]) : unit =
        let posed = Playback.pose body locals heightFactor
        r.UpdateBones posed.Palette
        placeWeapons r posed hands
    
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
        buildCts |> Option.iter _.Cancel()
        buildGeneration <- buildGeneration + 1
        pendingResult <- None
        currentSkeleton <- None
        posedBody <- None
        boundPose <- None
        cameFrom <- Playback.Nowhere
        weaponRigs.Clear()
        skeletonInvalidated <- true
        activeFlags <- VisibilityFlags.empty
        dirtyGeometrySlots <- Set.ofList renderableSlots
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
        renderableGearSlots
        |> List.tryFind (fun slot ->
            propName = SlotEvents.gearEvent slot
            || propName = SlotEvents.dyeEvent slot 1
            || propName = SlotEvents.dyeEvent slot 2
        )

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
            renderableSlots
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
                renderableSlots
                |> List.filter (fun s -> (slotItem s).IsSome)
            if not (List.isEmpty equipped) then
                firstLoadPending <- false
                for s in equipped do dirtyGeometrySlots <- Set.add s dirtyGeometrySlots
                
        requestAnimation ()
        match arrivedAnimation with
        | Some (generation, key, before, set) ->
            arrivedAnimation <- None
            if generation = animationGeneration then
                match before, boundPose with
                | Some _, Some bound when playingNow (fst key) = before ->
                    cameFrom <- Playback.leaving bound cameFrom switching transport.Now
                    startHands <- currentHands
                | _ -> cameFrom <- Playback.Nowhere
                let set =
                    match cameFrom with
                    | Playback.Nowhere -> set |> Option.map (fun set -> { set with Leaving = None; Switch = None })
                    | _ -> set
                resolvedAnimation <- Some key
                animationSet <- set
                boundPose <- Option.map2 Playback.bind posedBody set
                switching <- boundPose |> Option.exists (fun bound -> Playback.switches bound startHands)
                transport.Restart AnimationState.paused
        | None -> ()
        
        let awaitingAnimation =
            AnimationBaking.available ()
            && not AnimationState.disabled
            && resolvedAnimation <> requestedAnimation
            && (animationSet.IsNone || (resolvedAnimation |> Option.map fst) <> (requestedAnimation |> Option.map fst))

        match pendingResult with
        | Some _ when awaitingAnimation && (holdingSince.IsNone || DateTime.UtcNow - holdingSince.Value < animationWait) ->
            if holdingSince.IsNone then holdingSince <- Some DateTime.UtcNow
        | Some result ->
            holdingSince <- None
            pendingResult <- None
            this.ApplyResult r result
        | None -> ()
        
        match posedBody, animationSet with
        | Some body, Some set when not AnimationState.disabled ->
            let bound =
                match boundPose with
                | Some b -> b
                | None ->
                    let b = Playback.bind body set
                    boundPose <- Some b
                    b
            let now = transport.Now
            upload r body (Playback.locals bound cameFrom switching now) (Playback.hands bound startHands now)
            restPoseUploaded <- false
        | Some body, _ when not restPoseUploaded ->
            upload r body (Playback.rest body) (Array.create 2 (WeaponMotion.resting false))
            restPoseUploaded <- true
        | _ -> ()

        let anyDirty =
            not (Set.isEmpty dirtyGeometrySlots) || not (Set.isEmpty dirtyMaterialSlots)
        if anyDirty then
            if buildRunning then
                buildCts |> Option.iter _.Cancel()
            elif pendingResult.IsNone then
                this.StartBuild r

        r.Resize(w, h) |> ignore
        ensureBitmaps w h

        match backBitmap with
        | None -> ()
        | Some bmp ->
            r.RenderFrame()
            do
                use locked = bmp.Lock()
                r.CopyFrameTo(locked.Address, locked.RowBytes)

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
        buildCts |> Option.iter _.Cancel()
        renderer |> Option.iter (fun r -> (r :> IDisposable).Dispose())
        renderer <- None
        frontBitmap |> Option.iter _.Dispose()
        backBitmap |> Option.iter _.Dispose()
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
                match r.GetSlotState slot, slotItem slot with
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
            track
                (if rebuildSkeleton then "Building Character" else "Updating Character")
                (async {
                    do! Async.SwitchToThreadPool()
                    return! build request snapshots currentSkeleton activeFlags cts.Token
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
        result.Lighting |> Option.iter r.EnsureLightingTables

        match result.Skeleton with
        | Some skeleton ->
            currentSkeleton <- Some skeleton
            posedBody <- Some (Playback.body skeleton.Skeleton skeleton.BoneWorlds)
            boundPose <- None
            cameFrom <- Playback.Nowhere
            restPoseUploaded <- false
        | None -> ()
        
        if not result.GeometryOutcomes.IsEmpty then
            heightFactor <- result.HeightFactor
            
        for slot, _ in result.GeometryOutcomes do
            weaponRigs.Remove slot |> ignore
        for slot, rig in result.Weapons do
            weaponRigs[slot] <- rig
        restPoseUploaded <- restPoseUploaded && result.Weapons.IsEmpty
        
        let hung =
            posedBody |> Option.map (fun body -> Playback.pose body (Playback.rest body) heightFactor)
        let placed (slot: GearItemSlot) : (HCVertex -> Vector3) option =
            match weaponRigs.TryGetValue slot, hung with
            | (true, rig), Some posed ->
                let hand = weaponHands |> List.pick (fun (other, hand) -> if other = slot then Some hand else None)
                WeaponMotion.palette rig (WeaponMotion.resting currentHands[hand].Drawn) heightFactor posed.BoneAt
                |> Option.map (fun palette ->
                    fun vertex -> Vector3.Transform(vertex.Position, palette[min (int vertex.BoneIndices.X) (palette.Length - 1)])
                )
            | _ -> Some _.Position

        for slot, outcome in result.GeometryOutcomes do
            match outcome with
            | SlotHidden | SlotEmpty ->
                slotBounds.Remove slot |> ignore
                r.ClearSlot slot
            | SlotGeometry meshes ->
                slotBounds.Remove slot |> ignore
                let position = placed slot
                let mutable bmin = Vector3(Single.MaxValue)
                let mutable bmax = Vector3(Single.MinValue)
                for meshData, _, _ in meshes do
                    match position with
                    | None -> ()
                    | Some position ->
                        for vertex in meshData.Vertices do
                            let at = position vertex
                            bmin <- Vector3.Min(bmin, at)
                            bmax <- Vector3.Max(bmax, at)
                    if bmin.X <= bmax.X then
                        slotBounds[slot] <-
                            struct (Vector3.Multiply(bmin, 2.5f), Vector3.Multiply(bmax, 2.5f))
                let baseMats = Dictionary<string, XivMtrl>()
                let batches =
                    meshes
                    |> List.map (fun (meshData, prepared, baseMtrl) ->
                        if not (baseMats.ContainsKey meshData.MaterialPath) then
                            baseMats[meshData.MaterialPath] <- baseMtrl
                        r.CreateBatch meshData.MaterialPath baseMtrl meshData.Vertices meshData.Indices prepared)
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
            | Constants.cAnimationRestart ->
                boundPose <- boundPose |> Option.map Playback.settled
                boundPose |> Option.iter (fun bound -> startHands <- Playback.settledHands bound)
                cameFrom <- Playback.Nowhere
                switching <- false
                transport.Restart AnimationState.paused
            | Constants.cAnimationTransportChanged -> if AnimationState.paused then transport.Pause() else transport.Resume()
            | Constants.cAnimationStepForward -> transport.Step 1
            | Constants.cAnimationStepBackwards -> transport.Step -1
            | Constants.cRendererRebuild -> rebuildRequested <- true
            | Constants.cRendererReinitialize -> reinitRequested <- true
            | name when name.StartsWith("GearChange") ->
                match getSlotFromProp name with
                | Some slot when List.contains slot renderableSlots ->
                    dirtyGeometrySlots <- Set.add slot dirtyGeometrySlots
                    if slot = GearItemSlot.MainHand then
                        dirtyGeometrySlots <- dirtyGeometrySlots |> Set.add GearItemSlot.OffHand |> Set.add GearItemSlot.Hand
                | _ -> ()
            | name when name.StartsWith("DyeChanged_") ->
                match getSlotFromProp name with
                | Some slot when List.contains slot renderableSlots ->
                    dirtyMaterialSlots <- Set.add slot dirtyMaterialSlots
                    if slot = GearItemSlot.MainHand then
                        dirtyMaterialSlots <- dirtyMaterialSlots |> Set.add GearItemSlot.OffHand |> Set.add GearItemSlot.Hand
                | _ -> ()
            | Constants.cCharacterChangedIdentity ->
                initialFramePending <- true
                skeletonInvalidated <- true
                dirtyGeometrySlots <- Set.ofList renderableSlots
                paletteDirty <- true
            | Constants.cCharacterChangedHair
            | Constants.cCharacterChangedFace
            | Constants.cCharacterChangedEar
            | Constants.cCharacterChangedTail ->
                skeletonInvalidated <- true
                dirtyGeometrySlots <- Set.ofList renderableSlots
            | Constants.cCharacterCustomizationsChanged ->
                dirtyGeometrySlots <- Set.ofList renderableSlots
            | Constants.cCharacterChangedMuscleTone
            | Constants.cCharacterChangedFaceLook -> paletteDirty <- true
            | Constants.cCharacterChangedFaceDetail ->
                dirtyGeometrySlots <- Set.add GearItemSlot.Face dirtyGeometrySlots
                dirtyGeometrySlots <- Set.add GearItemSlot.Hair dirtyGeometrySlots
                paletteDirty <- true
            | Constants.cCharacterChangedFurPattern ->
                dirtyGeometrySlots <- Set.ofList renderableSlots
            | Constants.cCharacterChangedColors ->
                paletteDirty <- true
                dirtyMaterialSlots <- Set.ofList renderableSlots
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