namespace Hydaelyn_Clothiers.Services.Animation

open AnimationSources

open HCAnim

open Serilog

open System
open System.Collections.Concurrent
open System.IO
open System.Runtime.InteropServices
open System.Threading.Tasks

module AnimationBaking =
    
    let private libraryPresent =
        lazy (
            let folder =
                match Path.GetDirectoryName(typeof<AnimationClip>.Assembly.Location) with
                | null -> String.Empty
                | dir -> dir
            let path = Path.Combine(folder, "HCAnimTools.dll")
            let mutable handle = 0n
            let present = File.Exists path && NativeLibrary.TryLoad(path, &handle)
            if not present then
                Log.Error("Animation library wasn't present, expect the A-pose")
            present
        )
        
    let mutable private broken = false
    
    let available () = libraryPresent.Value && not broken
    
    let private cache = ConcurrentDictionary<string, Task<BakedAnimation option>>()
    
    let clipIndex (clips: Formats.PapAnimation[]) (clip: ClipName) =
        match clip with
        | Named name -> clips |> Array.tryFindIndex (fun c -> c.Name = name)
        | Prefixed prefix -> clips |> Array.tryFindIndex (fun c -> c.Name.StartsWith prefix)
        | First -> if clips.Length > 0 then Some 0 else None
        
    let private bakeNow (source: ClipSource) : Async<BakedAnimation option> =
        async {
            match read source.Skeleton, read source.Pap with
            | Some skeleton, Some pap ->
                let clips = (Formats.parsePap pap).Animations
                match clipIndex clips source.Clip with
                | None ->
                    Log.Warning("{Pap} has no clip {Clip}", source.Pap, source.Clip)
                    return None
                | Some index ->
                    try
                        let! baked = AnimationBaker.bake skeleton pap index None
                        return Some baked
                    with ex ->
                        match ex with
                        | :? DllNotFoundException
                        | :? EntryPointNotFoundException
                        | :? BadImageFormatException ->
                            broken <- true
                            Log.Error(ex, "The animation library would not start. Expect A-pose")
                        | _ ->
                            Log.Error(ex, "Could not bake {Clip} from {Pap}", source.Clip, source.Pap)
                        return None
            | _ -> return None
        }
        
    let bake (source: ClipSource) : Async<BakedAnimation option> =
        if not (available ()) then async.Return None
        else
            cache.GetOrAdd($"{source.Pap}|{source.Clip}", fun _ -> Async.StartAsTask(bakeNow source))
            |> Async.AwaitTask