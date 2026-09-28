module UpdateService

open Avalonia
open Avalonia.Controls.ApplicationLifetimes
open Avalonia.Threading

open Serilog

open System
open System.Net.Http
open System.Text.Json
open System.Threading.Tasks

open Velopack
open Velopack.Sources

//Automatic updates. Running after launch now so that there's not a crazy pause while HC checks for updates
//Also giving the user the option to delay updates, cause that's just a nice thing to do, I think.
let private onUiThread (work: unit -> Async<unit>) : Async<unit> =
    async {
        let! nested =
            Dispatcher.UIThread
                .InvokeAsync<Task<unit>>(fun () -> work () |> Async.StartImmediateAsTask)
                .GetTask()
            |> Async.AwaitTask
        return! nested |> Async.AwaitTask
    }
    
//Public release origin
let private publicRelease = "https://github.com/Gildworks/Hydaelyn-Clothiers"
//License check to get dev build access
let private licenseCheck = "https://www.hydaelynclothiers.com/api/license-check"
//Have we already checked for updates this session?
let mutable private updatesChecked = false

//Which release feed to use
let private feed () : Async<string * string option> =
    async {
        let patreonId =
            ConfigService.Load()
            |> Option.bind (fun config -> config.PatreonId)
            |> Option.filter (String.IsNullOrWhiteSpace >> not)
            
        match patreonId with
        | None -> return publicRelease, None
        | Some id ->
            try
                use client = new HttpClient()
                let! response =
                    client.GetAsync($"{licenseCheck}?patreonId={Uri.EscapeDataString id}")
                    |> Async.AwaitTask
                if not response.IsSuccessStatusCode then
                    Log.Information("The license check returned {Status}; Using public release.", response.StatusCode)
                    return publicRelease, None
                else
                    let! json = response.Content.ReadAsStringAsync() |> Async.AwaitTask
                    use doc = JsonDocument.Parse json
                    let text (name: string) =
                        match doc.RootElement.TryGetProperty name with
                        | true, value when value.ValueKind = JsonValueKind.String ->
                            value.GetString()
                            |> Option.ofObj
                            |> Option.filter (String.IsNullOrWhiteSpace >> not)
                        | _ -> None
                    match text "releaseURL", text "accessToken" with
                    | Some url, Some token -> return url, Some token
                    | _ -> return publicRelease, None
            with ex ->
                Log.Warning("Could not reach license server: {Message}", ex.Message)
                return publicRelease, None
    }
    
//Apply an update on close so that the next launch is already updated.
let private applyWhenClosed (manager: UpdateManager) (asset: VelopackAsset) =
    AppWindows.onUi (fun () ->
        match Application.Current with
        | null -> ()
        | app ->
            match app.ApplicationLifetime with
            | :? IClassicDesktopStyleApplicationLifetime as desktop ->
                desktop.Exit.Add(fun _ ->
                    try
                        manager.WaitExitThenApplyUpdates(asset, true, false)
                        Log.Information("Update {Version} will be applied.", asset.Version)
                    with ex ->
                        Log.Warning("Could not update on exit: {Message}", ex.Message)
                )
            | _ -> ()
    )
    
    
//Update prompt
let private offer (manager: UpdateManager) (info: UpdateInfo) : Async<unit> =
    async {
        let asset = info.TargetFullRelease
        let version = string asset.Version
        let! now =
            AppWindows.confirm
                "Update Available!"
                $"Hydaelyn Clothiers {version} is available. \n\nUpdating now restarts the app"
                "Update Now"
                "Update On Exit"
        if now then
            do! AppWindows.withProgress
                    "Updating"
                    $"Downloading {version}..."
                    (fun report ->
                        manager.DownloadUpdatesAsync(info, Action<int>(report)) |> Async.AwaitTask    
                    )
            Log.Information("Applying update version {Version} and restarting.", version)
            manager.ApplyUpdatesAndRestart asset
        else
            do! manager.DownloadUpdatesAsync(info) |> Async.AwaitTask
            Log.Information("Version {Version} downloaded, will update on next launch.", version)
            applyWhenClosed manager asset
    }
    
//If the user killed an update process before it could finish, this will start it back up
let private offerPending (manager: UpdateManager) (asset: VelopackAsset) : Async<unit> =
    async {
        let version = string asset.Version
        let! now =
            AppWindows.confirm
                "Update Available"
                $"Hydaelyn Clothiers version {version} has been downloaded and is ready to install."
                "Restart Now"
                "Restart Later"
        if now then manager.ApplyUpdatesAndRestart asset
        else applyWhenClosed manager asset
    }
    
let checkForUpdates () : Async<unit> =
    async {
        if updatesChecked then () else
        updatesChecked <- true
        try
            let! url, token = feed ()
            let manager = UpdateManager(GithubSource(url, Option.toObj token, true))
            if not manager.IsInstalled then
                Log.Information("Build is not installed, cannot check for updates.")
            else
                match manager.UpdatePendingRestart with
                | null ->
                    let! found = manager.CheckForUpdatesAsync() |> Async.AwaitTask
                    match Option.ofObj found with
                    | None -> Log.Information("App already up to date.")
                    | Some info -> do! onUiThread (fun () -> offer manager info)
                | pending -> do! onUiThread (fun () -> offerPending manager pending)
        with ex ->
            Log.Warning("Could not check for updates: {Message}", ex.Message)
    }