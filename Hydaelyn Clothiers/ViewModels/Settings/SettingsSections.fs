namespace Hydaelyn_Clothiers.ViewModels

open Avalonia.Media

open ConfigService

open Hydaelyn_Clothiers.Services
open Hydaelyn_Clothiers.Services.CharacterItem


open System
open System.Collections.ObjectModel
open System.Net.Http
open System.Text.Json
open System.Windows.Input

open xivModdingFramework.General.Enums

//Game install and language
type GameSettingsViewModel(config: Config option) as this =
    inherit ViewModelBase()
    let initialFolder =
        match config with
        | Some c when not (String.IsNullOrWhiteSpace c.GamePath) -> GameInstall.installRoot c.GamePath
        | _ -> GameInstall.findInstall () |> Option.defaultValue String.Empty
        
    let initialLanguage =
        config
        |> Option.bind (fun c -> c.GameLanguage)
        |> Option.filter (fun lang -> List.contains lang GameInstall.languages)
        |> Option.defaultValue GameInstall.defaultLanguage
    
    let mutable folder = initialFolder
    let mutable language = initialLanguage
    let mutable resolved = GameInstall.resolve initialFolder
    
    member _.Languages = GameInstall.languages
    
    member this.InstallFolder
        with get() = folder
        and set(v: string | null) =
            let v =
                match v with
                | null -> String.Empty
                | s -> s
            if v <> folder then
                folder <- v
                resolved <- GameInstall.resolve v
                this.RaisePropertyChanged(nameof this.InstallFolder)
                this.RaisePropertyChanged(nameof this.IsValid)
                this.RaisePropertyChanged(nameof this.Message)
                this.RaisePropertyChanged(nameof this.HasMessage)
                this.RaisePropertyChanged(nameof this.IsProblem)
                
    member this.SelectedLanguage
        with get() = language
        and set (v: string | null) =
            let v =
                match v with
                | null -> String.Empty
                | s -> s
            if v <> language then
                language <- v
                this.RaisePropertyChanged(nameof this.SelectedLanguage)
                
    member _.IsValid = resolved.IsSome
    member _.ResolvedPath = resolved
    member _.IsProblem = resolved.IsNone
    member _.Message =
        match resolved with
        | None when String.IsNullOrWhiteSpace folder ->
            "Choose the folder Final Fantasy XIV is installed in. It is usually named 'FINAL FANTASY XIV - A Realm Reborn'."
        | None ->
            "The selected folder does not contain the game. Choose the install folder (Should contain the folders 'game' and 'boot')."
        | Some _ -> String.Empty
    member this.HasMessage = not (String.IsNullOrEmpty this.Message)
    
    member this.BrowseCommand : ICommand =
        SimpleCommand( fun _ ->
            async {
                let startIn =
                    if IO.Directory.Exists folder then Some folder else GameInstall.findInstall ()
                let! picked = AppWindows.pickFolder "Select the Final Fantasy XIV install folder" startIn
                picked |> Option.iter (fun path -> AppWindows.onUi (fun () -> this.InstallFolder <- path))
            } |> Async.StartImmediate
        )
    
    member _.DiffersFrom (config: Config option) =
        match config, resolved with
        | Some c, Some path ->
            not (String.Equals(c.GamePath.TrimEnd('\\', '/'), path.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            || c.GameLanguage <> Some language
        | _ -> true
        
type CrafterLevelViewModel(job: Job, icon: IImage, level: int, cap: int, onChange: unit -> unit) =
    inherit ViewModelBase()
    
    let mutable level = max 1 (min cap level)
    
    member _.Job = job
    member _.Name = Job.ToDisplayName job
    member _.Icon = icon
    member _.MaxLevel = cap
    member this.Level
        with get() = level
        and set (v: int) =
            let v = max 1 (min cap v)
            if v <> level then
                level <- v
                this.RaisePropertyChanged(nameof this.Level)
                onChange ()
    
type MasterBookViewModel(info: CrafterData.MasterBookInfo, owned: bool, onChange: unit -> unit) =
    inherit ViewModelBase()
    
    let mutable owned = owned
    member _.Id = info.Id
    member _.Name = info.Name
    member this.IsOwned
        with get() = owned
        and set(v: bool) =
            if v <> owned then
                owned <- v
                this.RaisePropertyChanged(nameof this.IsOwned)
                onChange ()
                
type CrafterBooksViewModel(job: Job, icon: IImage, books: MasterBookViewModel list) =
    inherit ViewModelBase()
    
    member _.Name = Job.ToDisplayName job
    member _.Icon = icon
    member _.Books = books
    member _.SelectAllCommand : ICommand =
        SimpleCommand(fun _ -> for book in books do book.IsOwned <- true)
    member _.SelectNoneCommand : ICommand =
        SimpleCommand(fun _ -> for book in books do book.IsOwned <- false)
        
type CrafterProfileViewModel(readProfile: unit -> CrafterProfile option, icons: IIconService) as this =
    inherit ViewModelBase()
    
    let levels = ObservableCollection<CrafterLevelViewModel>()
    let crafters = ObservableCollection<CrafterBooksViewModel>()
    let mutable profile : CrafterProfile option = None
    let mutable loaded = false
    let mutable modified = false
    
    let markModified () =
        if not modified then
            modified <- true
            this.RaisePropertyChanged(nameof this.IsModified)
    
    let populate (data: CrafterData.Data) =
        profile <- readProfile ()
        let savedLevels = profile |> Option.map (fun p -> p.CrafterLevels) |> Option.defaultValue Map.empty
        let savedBooks = profile |> Option.map (fun p -> p.MasterBooks) |> Option.defaultValue Set.empty
        for job in CrafterData.crafters do
            let icon = icons.JobIcon job |> Option.toObj
            let level = savedLevels |> Map.tryFind (Job.ToDisplayName job) |> Option.defaultValue 1
            levels.Add(CrafterLevelViewModel(job, icon, level, data.LevelCap, markModified))
            let books =
                CrafterData.booksFor job data
                |> List.map (fun info -> MasterBookViewModel(info, Set.contains info.Id savedBooks, markModified))
            crafters.Add(CrafterBooksViewModel(job, icon, books))
        loaded <- true
        this.RaisePropertyChanged(nameof this.IsLoading)
        
    do
        async {
            let! data = CrafterData.get ()
            AppWindows.onUi (fun () -> populate data)
        } |> Async.StartImmediate
        
    member _.Levels = levels
    member _.Crafters = crafters
    member _.IsLoading = not loaded
    member _.IsModified = modified
    member _.ToProfile () : CrafterProfile option =
        if not loaded then readProfile ()
        elif not modified then profile
        else
            let shown = crafters |> Seq.collect (fun c -> c.Books) |> Seq.map (fun b -> b.Id) |> Set.ofSeq
            let owned =
                crafters
                |> Seq.collect (fun c -> c.Books)
                |> Seq.filter (fun b -> b.IsOwned)
                |> Seq.map (fun b -> b.Id)
                |> Set.ofSeq
            let kept =
                profile
                |> Option.map (fun p -> Set.difference p.MasterBooks shown)
                |> Option.defaultValue Set.empty
            Some
                {
                    CrafterLevels = levels |> Seq.map (fun l -> Job.ToDisplayName l.Job, l.Level) |> Map.ofSeq
                    MasterBooks = Set.union owned kept
                }

type PatreonViewModel(onConnected: string -> unit) as this =
    inherit ViewModelBase()
    
    static let clientId = "KJUu49q1cFtcRG5TUNIuXsBufdbrwnRnahkGvW2l5vaSBwEKAuv1_Ctj9oaaTIfB"
    static let redirectUri = "https://www.hydaelynclothiers.com/confirm"
    static let statusEndpoint = "https://www.hydaelynclothiers.com/api/patreon-auth-status"
    static let attempts = 30
    static let pollDelay = 3000
    let mutable waiting = false
    let mutable hint = ""
    
    let setState (isWaiting: bool) (text: string) =
        AppWindows.onUi (fun () ->
            waiting <- isWaiting
            hint <- text
            this.RaisePropertyChanged(nameof this.IsWaiting)
            this.RaisePropertyChanged(nameof this.CanConnect)
            this.RaisePropertyChanged(nameof this.Hint)
            this.RaisePropertyChanged(nameof this.HasHint)
        )
    let memberIdFrom (json: string) : string option =
        try
            use doc = JsonDocument.Parse json
            match doc.RootElement.TryGetProperty "patreonId" with
            | true, value when value.ValueKind = JsonValueKind.String ->
                value.GetString() |> Option.ofObj |> Option.filter (String.IsNullOrWhiteSpace >> not)
            | _ -> None
        with _ -> None
        
    let rec poll (client: HttpClient) (sessionId: string) (attempt: int) : Async<string option> =
        async {
            if attempt >= attempts then return None else
            let! found =
                async {
                    try
                        let! response =
                            client.GetAsync($"{statusEndpoint}?sessionId={Uri.EscapeDataString sessionId}")
                            |> Async.AwaitTask
                        if response.IsSuccessStatusCode then
                            let! json = response.Content.ReadAsStringAsync() |> Async.AwaitTask
                            return memberIdFrom json
                        else return None
                    with _ -> return None
                }
            match found with
            | Some id -> return Some id
            | None ->
                do! Async.Sleep pollDelay
                return! poll client sessionId (attempt + 1)
        }
        
    let connect () =
        async {
            let sessionId = Guid.NewGuid().ToString()
            let authUrl =
                "https://www.patreon.com/oauth2/authorize?response_type=code"
                + $"&client_id={clientId}"
                + $"&redirect_uri={Uri.EscapeDataString redirectUri}"
                + "&scope=identity"
                + $"&state={sessionId}"
            setState true "Finish connecting in your browser"
            let! opened = AppWindows.openUri (Uri authUrl)
            if not opened then
                setState false "Could not open the browser."
            else
                use client = new HttpClient()
                let! memberId = poll client sessionId 0
                match memberId with
                | Some id ->
                    AppWindows.onUi (fun () -> onConnected id)
                    setState false ""
                | None ->
                    setState false "Patreon connection could not be confirmed. Please try again after completing connection in your browser."
        } |> Async.StartImmediate
        
    member _.IsWaiting = waiting
    member _.CanConnect = not waiting
    member _.Hint = hint
    member _.HasHint = not (String.IsNullOrEmpty hint)
    member _.ConnectCommand : ICommand =
        SimpleCommand(fun _ -> if not waiting then connect ())
        
        
type DefaultsViewModel(identity: DefaultIdentity option) as this =
    inherit ViewModelBase()
    
    static let fallback =
        {
            Race = XivBaseRace.Hyur
            Tribe = XivSubRace.Hyur_Midlander
            Gender = XivGender.Male
        }
    let mutable race = (defaultArg identity fallback).Race
    let mutable tribe = (defaultArg identity fallback).Tribe
    let mutable gender = (defaultArg identity fallback).Gender
    let mutable modified = false
    let mutable locked = false
    
    let tribeOptions = ObservableCollection<CharacterOptions.TribeOption>(CharacterOptions.tribeOptions race)
    
    let refreshTribes () =
        let next = CharacterOptions.tribeOptions race
        if next.Length = tribeOptions.Count then
            next |> List.iteri (fun i option -> tribeOptions[i] <- option)
        else
            tribeOptions.Clear()
            for option in next do tribeOptions.Add option
            
    let raiseAll () =
        this.RaisePropertyChanged(nameof this.SelectedRace)
        this.RaisePropertyChanged(nameof this.SelectedTribe)
        this.RaisePropertyChanged(nameof this.SelectedGender)
        
    member _.RaceOptions = CharacterOptions.raceOptions
    member _.TribeOptions = tribeOptions
    member _.GenderOptions = CharacterOptions.genderOptions
    member _.IsModified = modified
    member this.IsLocked
        with get() = locked
        and set (v: bool) =
            if v <> locked then
                locked <- v
                this.RaisePropertyChanged(nameof this.IsLocked)
                this.RaisePropertyChanged(nameof this.IsEditable)
    member _.IsEditable = not locked
    member this.SelectedRace
        with get() = CharacterOptions.raceOptions |> List.find (fun o -> o.Race = race)
        and set (v: CharacterOptions.RaceOption) =
            if not (obj.ReferenceEquals(v, null)) && v.Race <> race then
                race <- v.Race
                if tribe.GetBaseRace() <> race then
                    tribe <- (CharacterOptions.tribeOptions race |> List.head).Tribe
                refreshTribes ()
                modified <- true
                raiseAll ()
                
    member this.SelectedTribe
        with get() =
            tribeOptions
            |> Seq.tryFind (fun o -> o.Tribe = tribe)
            |> Option.defaultWith (fun () -> Seq.head tribeOptions)
        and set (v: CharacterOptions.TribeOption) =
            if not (obj.ReferenceEquals(v, null)) && v.Tribe <> tribe && v.Tribe.GetBaseRace() = race then
                tribe <- v.Tribe
                modified <- true
                this.RaisePropertyChanged(nameof this.SelectedTribe)
                
    member this.SelectedGender
        with get() = CharacterOptions.genderOptions |> List.find (fun o -> o.Gender = gender)
        and set(v: CharacterOptions.GenderOption) =
            if not (obj.ReferenceEquals(v, null)) && v.Gender <> gender then
                gender <- v.Gender
                modified <- true
                this.RaisePropertyChanged(nameof this.SelectedGender)
                
    member _.IsMasculine = gender = XivGender.Male
    member _.IsFeminine = gender = XivGender.Female
    member this.SetGenderCommand : ICommand =
        SimpleCommand(fun param ->
            let next =
                match param with
                | :? string as value when value = "Female" -> Some XivGender.Female
                | :? string as value when value = "Male" -> Some XivGender.Male
                | _ -> None
            match next with
            | Some value when value <> gender ->
                gender <- value
                modified <- true
                this.RaisePropertyChanged(nameof this.SelectedGender)
                this.RaisePropertyChanged(nameof this.IsMasculine)
                this.RaisePropertyChanged(nameof this.IsFeminine)
            | _ -> ()
        )
                
    member _.ToIdentity () : DefaultIdentity = { Race = race; Tribe = tribe; Gender = gender }
    
    member _.Reset (next: DefaultIdentity option) =
        let next = defaultArg next fallback
        race <- next.Race
        tribe <- next.Tribe
        gender <- next.Gender
        refreshTribes ()
        modified <- false
        raiseAll ()