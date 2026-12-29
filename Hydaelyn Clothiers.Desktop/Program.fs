namespace Hydaelyn_Clothiers.Desktop

open System
open System.Reflection

open Avalonia
open ReactiveUI.Avalonia

open Velopack

open Hydaelyn_Clothiers

open ConfigService


module Program =

    // Attempt to load an existing config file
    let computeInitState () =
        let configResult = Load()
        
        configResult
        |> Option.bind _.GameLanguage
        |> GameInstall.applyUICulture
        
        match configResult with
        | Some config when ValidatePath config ->
            match GameInstall.initialize config.GamePath config.GameLanguage |> Async.RunSynchronously with
            | Ok () -> InitializationState.ValidConfig config
            | Error message -> InitializationState.InvalidConfig message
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
