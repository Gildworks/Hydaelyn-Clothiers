module ResourceLoader

open Avalonia
open Avalonia.Platform

open System
open System.IO


let private assemblyName =
    Reflection.Assembly.GetExecutingAssembly().GetName().Name

let LoadResourceBytes (path: string) : byte[] =
    let uri = Uri($"avares://{assemblyName}/Assets/{path}")
    use stream = AssetLoader.Open(uri)
    use ms = new MemoryStream()
    stream.CopyTo(ms)
    ms.ToArray()