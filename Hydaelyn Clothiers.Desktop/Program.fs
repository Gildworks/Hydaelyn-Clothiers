namespace Hydaelyn_Clothiers.Desktop

open System
open System.IO
open System.Reflection

open Avalonia
open ReactiveUI.Avalonia

open xivModdingFramework
open xivModdingFramework.Cache
open xivModdingFramework.General.Enums

open Velopack

open Hydaelyn_Clothiers

open ConfigService


module Program =

    // Attempt to load an existing config file
    let computeInitState () =
        let configResult = ConfigService.Load()
        
        configResult
        |> Option.bind (fun config -> config.GameLanguage)
        |> GameInstall.applyUICulture
        
        match configResult with
        | Some config when ConfigService.ValidatePath config ->
            try
                let gamePath = DirectoryInfo(config.GamePath)
                let language =
                    match config.GameLanguage with
                    | Some "German"                     -> XivLanguage.German
                    | Some "French"                     -> XivLanguage.French
                    | Some "Japanese"                   -> XivLanguage.Japanese
                    | Some "Korean"                     -> XivLanguage.Korean
                    | Some "Chinese"                    -> XivLanguage.Chinese
                    | Some "Chinese (Traditional)"      -> XivLanguage.TraditionalChinese
                    | _                                 -> XivLanguage.English
                let info = GameInfo(gamePath, language)
                let cacheDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Hydaelyn Clothiers", "cache")
                let tempCacheDir = Path.Combine(cacheDir, "temp")
                Directory.CreateDirectory(cacheDir) |> ignore
                XivCache.LocalCacheDirectory <- cacheDir
                XivCache.FrameworkSettings.TempDirectory <- tempCacheDir
                XivCache.SetGameInfo(info) |> Async.AwaitTask |> Async.RunSynchronously
                InitializationState.ValidConfig config
            with ex ->
                InitializationState.InvalidConfig ex.Message
        | Some _ ->
            InitializationState.InvalidGamePath
        | None ->
            InitializationState.NoConfig


    [<CompiledName "BuildAvaloniaApp">] 
    let buildAvaloniaApp () = 
        AppBuilder
            .Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace(areas = Array.empty)
            .UseReactiveUI(fun rxui ->
                rxui.WithViewsFromAssembly(Assembly.GetExecutingAssembly()) |> ignore
            )
            .RegisterReactiveUIViewsFromEntryAssembly()


    [<EntryPoint; STAThread>]
    let main argv =
        VelopackApp.Build().Run()
        
        InitService.initResult <-
            try
                let ctx = computeInitState ()
                Some (Ok ctx)
            with ex ->
                Some (Error ex)

        buildAvaloniaApp().StartWithClassicDesktopLifetime(argv)
