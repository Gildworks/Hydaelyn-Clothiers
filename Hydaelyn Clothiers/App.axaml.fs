namespace Hydaelyn_Clothiers

open Avalonia
open Avalonia.Controls.ApplicationLifetimes
open Avalonia.Markup.Xaml

open ConfigService

open Hydaelyn_Clothiers.Services
open Hydaelyn_Clothiers.ViewModels.Navigation
open Hydaelyn_Clothiers.ViewModels
open Hydaelyn_Clothiers.Views

open Serilog
open Serilog.Events

open System
open System.IO
open System.Net.Http
open System.Text.Json

open xivModdingFramework

type App() =
    inherit Application()


    // Set up Serilog for Logging
    let logger =
        LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.Console()
            .WriteTo.File(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                "Hydaelyn Clothiers", "logs", "hc-.log"),
                restrictedToMinimumLevel = LogEventLevel.Error,
                rollingInterval = RollingInterval.Day,
                retainedFileCountLimit = 7,
                shared = true)
            .Enrich.WithProperty("Application", "Hydaelyn Clothiers")
            .CreateLogger()
            
    do
        Log.Logger <- logger

    // Get the XIVModdingFramework Initialization state
    let tryFFInit =
            match InitService.initResult with
            | Some (Ok initState) -> 
                Log.Information("XIVModdingFramework initialized successfully.")
                initState
            | Some (Error exn) -> 
                // Log a warning rather than an error, since this could be first time setup and a config hasn't been created yet.
                Log.Warning("Could not initialize from config file: {Exception}", exn)
                InitializationState.NoConfig
            | _ ->
                // In theory, this should never be reached, but who knows? People have some messed up operating environments these days.
                Log.Error("If you're seeing this, the Init logic didn't run. Try reinstalling.")
                InitializationState.NoConfig

    // Set up the base navigator
    let nav = Navigator(obj()) :> INavigator
    let icons = IconService() :> IIconService
    let editors : Editors = Editors(icons)
    let homeVm : obj =
        match tryFFInit with
        | InitializationState.ValidConfig _ -> HomeViewModel(tryFFInit, nav, editors)
        | _ -> FirstRunViewModel(tryFFInit, nav, icons, editors)

    override this.Initialize() =
            AvaloniaXamlLoader.Load(this)

    override this.OnFrameworkInitializationCompleted() =
        ThemeService.initialize ()
        DocumentState.initialize ()
               
        Startup.run tryFFInit
        
        match this.ApplicationLifetime with
        | :? IClassicDesktopStyleApplicationLifetime as desktopLifetime ->   
            nav.Navigate(homeVm)
            let window = MainWindow(DataContext = MainViewModel(tryFFInit, nav, icons, editors))
            //Check for updates once the window is open
            window.Opened.Add(fun _ -> Async.Start(UpdateService.checkForUpdates ()))
            desktopLifetime.MainWindow <- window
        | :? ISingleViewApplicationLifetime as singleViewLifetime ->
            singleViewLifetime.MainView <- MainView(DataContext = MainViewModel(tryFFInit, nav, icons, editors))
        | _ -> ()

        base.OnFrameworkInitializationCompleted()