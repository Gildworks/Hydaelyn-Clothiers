namespace Hydaelyn_Clothiers.Services

open Avalonia.Media
open Avalonia.Svg.Skia

open System.Collections.Concurrent
open System.Reflection


type IIconService =
    abstract member JobIcon         : Job -> IImage option
    abstract member JobIconInactive : Job -> IImage option
    
type IconService() =
    let assemblyName = Assembly.GetExecutingAssembly().GetName().Name
    let cache = ConcurrentDictionary<string, IImage option>()
    
    let load (path: string) =
        cache.GetOrAdd(path, fun p ->
            try Some (SvgImage(Source = SvgSource.Load(p, null)) :> IImage)
            with _ -> None
        )
        
    let iconPath folder (job: Job) =
        $"avares://{assemblyName}/Assets/Icons/{folder}/{job.ToString().ToUpperInvariant()}.svg"
        
    interface IIconService with
        member _.JobIcon         job = load (iconPath "Jobs-Active" job)
        member _.JobIconInactive job = load (iconPath "Jobs-Inactive" job)