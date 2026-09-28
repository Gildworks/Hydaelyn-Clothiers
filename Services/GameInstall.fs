module GameInstall

open System
open System.IO

open xivModdingFramework
open xivModdingFramework.Cache
open xivModdingFramework.General.Enums

let private relativePath = Path.Combine("sqpack", "ffxiv")
let private fromRoot = Path.Combine("game", "sqpack", "ffxiv")
let languages : string list =
    [ "English"; "Japanese"; "German"; "French"; "Korean"; "Chinese"; "Chinese (Traditional)" ]
let defaultLanguage = "English"

let resolve (input: string) : string option =
    if String.IsNullOrWhiteSpace input then None else
    
    let input = input.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
    [
        input
        Path.Combine(input, relativePath)
        Path.Combine(input, fromRoot)
    ]
    |> List.tryFind (fun candidate ->
        candidate.EndsWith(fromRoot, StringComparison.OrdinalIgnoreCase) && Directory.Exists candidate
    )
    
let installRoot (sqpackPath: string) : string =
    if String.IsNullOrWhiteSpace sqpackPath then "" else
    let trimmed = sqpackPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
    if trimmed.EndsWith(fromRoot, StringComparison.OrdinalIgnoreCase) then
        trimmed.Substring(0, trimmed.Length - fromRoot.Length).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
    else trimmed
    
    
let isProtectedLocation (path: string) : bool =
    let under (folder: Environment.SpecialFolder) =
        let root = Environment.GetFolderPath folder
        not (String.IsNullOrEmpty root) && path.StartsWith(root, StringComparison.OrdinalIgnoreCase)
    under Environment.SpecialFolder.ProgramFiles || under Environment.SpecialFolder.ProgramFilesX86
    
    
let findInstall () : string option =
    [ Path.Combine(Environment.GetFolderPath Environment.SpecialFolder.ProgramFilesX86, "SquareEnix", "FINAL FANTASY XIV - A Realm Reborn")
      Path.Combine(Environment.GetFolderPath Environment.SpecialFolder.ProgramFilesX86, "Steam", "steamapps", "common", "FINAL FANTASY XIV Online")
      Path.Combine(Environment.GetFolderPath Environment.SpecialFolder.ProgramFiles, "SquareEnix", "FINAL FANTASY XIV - A Realm Reborn") ]
    |> List.tryPick resolve
    |> Option.map installRoot
    
    
    
let cacheDirectory =
    Path.Combine(Environment.GetFolderPath Environment.SpecialFolder.ApplicationData, "Hydaelyn Clothiers", "cache")
    
let stringToXivLanguage (language: string option) : XivLanguage =
    match language with
    | Some "Chinese"                -> XivLanguage.Chinese
    | Some "Chinese (Traditional)"  -> XivLanguage.TraditionalChinese
    | Some "French"                 -> XivLanguage.French
    | Some "German"                 -> XivLanguage.German
    | Some "Japanese"               -> XivLanguage.Japanese
    | Some "Korean"                 -> XivLanguage.Korean
    | _                             -> XivLanguage.English
    
    
let initialize (sqpackPath: string) (language: string option) : Async<Result<unit, string>> =
    async {
        do! Async.SwitchToThreadPool()
        try
            Directory.CreateDirectory cacheDirectory |> ignore
            XivCache.LocalCacheDirectory <- cacheDirectory
            XivCache.FrameworkSettings.TempDirectory <- Path.Combine(cacheDirectory, "temp")
            let info = GameInfo(DirectoryInfo sqpackPath, stringToXivLanguage language)
            do! XivCache.SetGameInfo(info) |> Async.AwaitTask
            return Ok ()
        with ex ->
            return Error ex.Message
    }