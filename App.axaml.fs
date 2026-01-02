namespace Hydaelyn_Clothiers

open Avalonia
open Avalonia.Controls.ApplicationLifetimes
open Avalonia.Markup.Xaml

open ConfigService

open Hydaelyn_Clothiers.ViewModels.Navigation
open Hydaelyn_Clothiers.ViewModels
open Hydaelyn_Clothiers.Views

open Serilog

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
                                "Hydaelytn Clothiers", "logs", "hc-.log"),
                rollingInterval = RollingInterval.Day,
                retainedFileCountLimit = 7,
                shared = true)
            .Enrich.WithProperty("Application", "Hydaelyn Clothiers")
            .CreateLogger()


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
    let homeVm = HomeViewModel(tryFFInit, nav)

    override this.Initialize() =
            AvaloniaXamlLoader.Load(this)

    override this.OnFrameworkInitializationCompleted() =
        match this.ApplicationLifetime with
        | :? IClassicDesktopStyleApplicationLifetime as desktopLifetime ->   
            nav.Navigate(homeVm)
            desktopLifetime.MainWindow <- MainWindow(DataContext = MainViewModel(tryFFInit, nav))
        | :? ISingleViewApplicationLifetime as singleViewLifetime ->
            singleViewLifetime.MainView <- MainView(DataContext = MainViewModel(tryFFInit, nav))
        | _ -> ()

        base.OnFrameworkInitializationCompleted()
