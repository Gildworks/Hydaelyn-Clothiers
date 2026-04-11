namespace Hydaelyn_Clothiers.Controls

open Avalonia
open Avalonia.Controls
open Avalonia.Media
open Avalonia.Media.Imaging
open Avalonia.Platform

open Hydaelyn_Clothiers.Services.Models
open Hydaelyn_Clothiers.Services.Render

open CameraService

open System
open System.Numerics

open Veldrid


type VeldridControl() as this =
    inherit Control()
 
    let mutable renderer : VeldridRenderer option = None
    let mutable frontBitmap : WriteableBitmap option = None
    let mutable backBitmap : WriteableBitmap option = None
    let mutable renderCallbackAttached = false
    let mutable isDisposed = false
    let mutable isGeometryDirty = true
    let mutable isGeometryReady = false

    let mutable vertList = ResizeArray<HCVertex>()
    let mutable indList = ResizeArray<int16>()
    let mutable boneTransforms : Matrix4x4[] = [| |]

    let mutable camera : CameraController = CameraController()
    let mutable isDragging : bool = false

 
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


        if isGeometryDirty then
            isGeometryDirty <- false
            this.RefreshGeometry(w, h)
            isGeometryReady <- true

        if not isGeometryReady then () else
 
        // Lazily create the Veldrid renderer.
        let r =
            match renderer with
            | Some r -> 
                r
            | None ->
                printfn "Render doesn't exist yet, creating it but empty."
                let r = new VeldridRenderer(w, h, None, None, None, camera)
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
            printfn "RenderCallbackAttached is false"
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
                printfn "But it should now be true"
 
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

    member private this.RefreshGeometry(w: int, h: int) = 
        printfn "Refresh called."
        let (verts, inds, bones) = 
            System.Threading.Tasks.Task.Run(fun () ->
                GetGeometry.getGeometryFromCharacter()
            ).Result
        printfn "We should have the lists now."
        vertList <- verts
        indList <- inds
        boneTransforms <- bones
        match renderer with
        | Some r -> 
            printfn "We should be updating the geometry correctly now."
            do r.UpdateGeometry(vertList.ToArray(), indList.ToArray(), boneTransforms)
        | None -> 
            printfn "Somehow it got to the Refresh method but render was none?"
            let r = new VeldridRenderer(w, h, None, None, None, camera)
            renderer <- Some r
            ()

    override this.OnDataContextChanged (e: EventArgs): unit = 
        base.OnDataContextChanged(e: EventArgs)
        match this.DataContext with
        | :? System.ComponentModel.INotifyPropertyChanged as vm ->
            vm.PropertyChanged.Add(fun args ->
                if args.PropertyName.StartsWith("GearChange") then
                    isGeometryDirty <- true
                    isGeometryReady <- false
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