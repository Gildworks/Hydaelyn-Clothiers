module GameInstall

open Hydaelyn_Clothiers.Services

open System
open System.Globalization
open System.IO
open System.Threading

open xivModdingFramework
open xivModdingFramework.Cache
open xivModdingFramework.General.Enums

let private relativePath = Path.Combine("sqpack", "ffxiv")
let private fromRoot = Path.Combine("game", "sqpack", "ffxiv")
let languages : string list =
    [ "English"; "Japanese"; "German"; "French"; "Korean"; "Chinese (Simplified)"; "Chinese (Traditional)" ]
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
    if String.IsNullOrWhiteSpace sqpackPath then String.Empty else
    let trimmed = sqpackPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
    if trimmed.EndsWith(fromRoot, StringComparison.OrdinalIgnoreCase) then
        trimmed.Substring(0, trimmed.Length - fromRoot.Length).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
    else trimmed
    
    
let findInstall () : string option =
    [
      Path.Combine(Environment.GetFolderPath Environment.SpecialFolder.ProgramFilesX86, "SquareEnix", "FINAL FANTASY XIV - A Realm Reborn")
      Path.Combine(Environment.GetFolderPath Environment.SpecialFolder.ProgramFilesX86, "Steam", "steamapps", "common", "FINAL FANTASY XIV Online")
      Path.Combine(Environment.GetFolderPath Environment.SpecialFolder.ProgramFiles, "SquareEnix", "FINAL FANTASY XIV - A Realm Reborn")
    ]
    |> List.tryPick resolve
    |> Option.map installRoot    
    
    
let cacheDirectory =
    Path.Combine(Environment.GetFolderPath Environment.SpecialFolder.ApplicationData, "Hydaelyn Clothiers", "cache")
    
let stringToXivLanguage (language: string option) : XivLanguage =
    match language with
    | Some "Chinese (Simplified)"   -> XivLanguage.Chinese
    | Some "Chinese"                -> XivLanguage.Chinese
    | Some "Chinese (Traditional)"  -> XivLanguage.TraditionalChinese
    | Some "French"                 -> XivLanguage.French
    | Some "German"                 -> XivLanguage.German
    | Some "Japanese"               -> XivLanguage.Japanese
    | Some "Korean"                 -> XivLanguage.Korean
    | _                             -> XivLanguage.English
    
let toCulture (language: XivLanguage) : CultureInfo =
    match language with
    | XivLanguage.Japanese           -> "ja-JP"
    | XivLanguage.German             -> "de-DE"
    | XivLanguage.French             -> "fr-FR"
    | XivLanguage.Korean             -> "ko-KR"
    | XivLanguage.Chinese            -> "zh-CN"
    | XivLanguage.TraditionalChinese -> "zh-TW"
    | _                              -> "en-US"
    |> CultureInfo.GetCultureInfo
    

let applyUICulture (language: string option) =
    let culture = toCulture (stringToXivLanguage language)
    CultureInfo.DefaultThreadCurrentUICulture <- culture
    Thread.CurrentThread.CurrentUICulture <- culture
    
    
let initialize (sqpackPath: string) (language: string option) : Async<Result<unit, string>> =
    async {
        do! Async.SwitchToThreadPool()
        try
            Directory.CreateDirectory cacheDirectory |> ignore
            XivCache.LocalCacheDirectory <- cacheDirectory
            XivCache.FrameworkSettings.TempDirectory <- Path.Combine(cacheDirectory, "temp")
            XivCache.FrameworkSettings.ReadOnlyModList <- true
            let info = GameInfo(DirectoryInfo sqpackPath, stringToXivLanguage language)
            do! XivCache.SetGameInfo(info) |> Async.AwaitTask
            do! GameTerm.Load()
            return Ok ()
        with ex ->
            return Error ex.Message
    }