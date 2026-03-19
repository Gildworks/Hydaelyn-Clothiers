namespace Hydaelyn_Clothiers.Controls

open Avalonia
open Avalonia.Controls
open Avalonia.Media
open Avalonia.Media.Imaging
open Avalonia.Platform
open Avalonia.Threading

open Hydaelyn_Clothiers.Services.Render

open System
open System.Numerics
open System.Runtime.InteropServices

open Veldrid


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
 
        // Lazily create the Veldrid renderer.
        let r =
            match renderer with
            | Some r -> r
            | None ->
                let r = new VeldridRenderer(w, h, None, None)
                renderer <- Some r
                r
 
        // Handle resize.
        r.Resize(w, h) |> ignore
        ensureBitmaps w h
 
        match backBitmap with
        | None -> ()
        | Some bmp ->
            let pixels = r.RenderAndReadback(clearColor)
 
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