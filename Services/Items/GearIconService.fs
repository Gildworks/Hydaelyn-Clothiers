module GearIconService

open Avalonia
open Avalonia.Media.Imaging
open Avalonia.Platform

open Serilog

open System.Collections.Concurrent
open System.Runtime.InteropServices
open System.Threading.Tasks

open xivModdingFramework.Textures.FileTypes

//Item icons! Honestly, I should probably rename this to just ItemIconService or something
//Cause it should also, in theory, tackle character parts as well as gear.
//I'm gonna be so for real, I'm trying some caching stuff here because I think the icons are small enough
//that even caching all of them is still a negligible amount of data stored, but who fuckin knows, right?
//If things start slowing down on long lists, maybe I should limit the max icon cache size.
let private cache = ConcurrentDictionary<int, Task<Bitmap | null>>()

let private load (iconId: int) : Async<Bitmap | null> =
    async {
        try
            if iconId <= 0 then return null else
            let! paths = Tex.GetItemIcons(uint32 iconId) |> Async.AwaitTask
            match paths |> Seq.tryHead with
            | None -> return null
            | Some path ->
                let! tex = Tex.GetXivTex(path, false) |> Async.AwaitTask
                let! pixels = tex.GetRawPixels() |> Async.AwaitTask
                let width = int tex.Width
                let height = int tex.Height
                
                let bitmap =
                    new WriteableBitmap(
                        PixelSize(width, height), Vector(96.0, 96.0),
                        PixelFormat.Rgba8888, AlphaFormat.Unpremul
                    )
                do
                    use frame = bitmap.Lock()
                    let stride = frame.RowBytes
                    let rowBytes = width*4
                    for row in 0 .. height - 1 do
                        Marshal.Copy(pixels, row*rowBytes, frame.Address + nativeint (row*stride), rowBytes)
                
                return bitmap :> Bitmap | null
        with ex ->
            Log.Warning("Could not load icon for item {IconId}: {Message}", iconId, ex.Message)
            return null
    }
    
let getIcon (iconId: int) : Task<Bitmap | null> =
    cache.GetOrAdd(iconId, fun id -> Async.StartAsTask(load id))