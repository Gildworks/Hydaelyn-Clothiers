module ConfigService

open Serilog

open System
open System.IO
open System.Text.Json
open System.Text.Json.Nodes

open xivModdingFramework.General.Enums


// Delete this type definition once you create the Crafter Profiler service
// The CrafterProfile type definition will come from there instead, to avoid conflicts
// Consider adding a timestamp for when the profile was last updated
// If the user has any levels lower than the current level cap, and/or has any missing books, periodically check in to see if they'd like to update their crafter profile
type CrafterProfile =
    {
        CrafterLevels           : Map<string, int>
        MasterBooks             : Set<int>
    }
    
type DefaultIdentity =
    {
        Race                    : XivBaseRace
        Tribe                   : XivSubRace
        Gender                  : XivGender
    }

type Config =
    {
        GamePath                : string
        GameLanguage            : string option
        CrafterProfile          : CrafterProfile option
        PatreonId               : string option
        DefaultIdentity         : DefaultIdentity option
        Plates                  : Map<int, string>
    }


type InitializationState =
    | NoConfig
    | InvalidConfig of string
    | InvalidGamePath
    | ValidConfig of Config
    
type LoadStatus =
    | NotRead
    | Missing
    | Corrupt of string
    | Loaded


let private configDirectory : string = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Hydaelyn Clothiers")
let private configPath      : string = Path.Combine(configDirectory, "config.json")
let private backupPath      : string = Path.Combine(configDirectory, "config.json.bak")
let private suffix          : string = Path.Combine("game", "sqpack", "ffxiv")

let mutable private current : Config option = None
let mutable private loaded = false
let mutable private status = NotRead
let mutable private needsRewrite = false //Does the config file use an older layout?
let mutable private pendingBookNames : Map<string, bool> = Map.empty //Old book name layout, repopulate
let mutable private bookNames : Map<int, string> option = None //New book layout, keyed by ID rather than name, easier for localization

[<Literal>]
let private ConfigVersion = 2


let ValidatePath (config : Config) : bool =
    Directory.Exists(config.GamePath) &&
    config.GamePath.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
    
let loadStatus () = status


//Config File Reading
let private child (node: JsonNode) (key: string) : JsonNode =
    match node with
    | :? JsonObject as o ->
        let mutable value : JsonNode = null
        if o.TryGetPropertyValue(key, &value) then value else null
    | _ -> null
    
let private str (node: JsonNode) : string option =
    match node with
    | :? JsonValue as v ->
        match v.TryGetValue<string>() with
        | true, s when not (String.IsNullOrWhiteSpace s) -> Some s
        | _ -> None
    | _ -> None
    
let private int32 (node: JsonNode) : int option =
    match node with
    | :? JsonValue as v ->
        match v.TryGetValue<int>() with
        | true, i -> Some i
        | _ -> None
    | _ -> None
    
let private boolean (node: JsonNode) : bool option =
    match node with
    | :? JsonValue as v ->
        match v.TryGetValue<bool>() with
        | true, b -> Some b
        | _ -> None
    | _ -> None
    
let private members (node: JsonNode) : (string * JsonNode) list =
    match node with
    | :? JsonObject as o -> [ for kv in o -> kv.Key, kv.Value ]
    | _ -> []
    
    
let private enumValue<'E when 'E : struct and 'E : (new : unit -> 'E) and 'E :> ValueType> (node: JsonNode) : 'E option =
    str node
    |> Option.bind (fun name ->
        match Enum.TryParse<'E>(name, true) with
        | true, value -> Some value
        | _ -> None
    )
    
let private readLevels (node: JsonNode) : Map<string, int> =
    members node
    |> List.choose (fun (job, level) -> int32 level |> Option.map (fun l -> job, l))
    |> Map.ofList
    
//Read the new layout
let private readCurrent (root: JsonNode) : Config =
    let game = child root "Game"
    let crafter = child root "Crafter"
    let defaults = child root "Defaults"
    {
        GamePath = str (child game "Path") |> Option.defaultValue ""
        GameLanguage = str (child game "Language")
        PatreonId = str (child (child root "Patreon") "MemberId")
        CrafterProfile =
            match crafter with
            | null -> None
            | _ ->
                let books =
                    match child crafter "MasterBooks" with
                    | :? JsonArray as a -> a |> Seq.choose int32 |> Set.ofSeq
                    | _ -> Set.empty
                Some { CrafterLevels = readLevels (child crafter "Levels"); MasterBooks = books }
        DefaultIdentity =
            match enumValue<XivBaseRace> (child defaults "Race"),
                  enumValue<XivSubRace> (child defaults "Tribe"),
                  enumValue<XivGender> (child defaults "Gender") with
            | Some race, Some tribe, Some gender -> Some { Race = race; Tribe = tribe; Gender = gender }
            | _ -> None
        Plates =
            match child defaults "Plates", child defaults "Character" with
            | :? JsonObject as plates, _ ->
                members plates
                |> List.choose (fun (key, node) ->
                    match Int32.TryParse key, node with
                    | (true, slot), (:? JsonObject as character) -> Some (slot, character.ToJsonString())
                    | _ -> None
                )
                |> Map.ofList
            | _, (:? JsonObject as character) -> Map.ofList [ 1, character.ToJsonString() ]
            | _ -> Map.empty
    }
    
    
//Read the old layout
//The rewrite fundamentally changes how the config works, and so old ones will need converting
//I'm also adding a config version number to make this easier in the future.
let private readOld (root: JsonNode) : Config =
    let profile = child root "CrafterProfile"
    pendingBookNames <-
        members (child profile "MasterBooks")
        |> List.choose (fun (name, owned) -> boolean owned |> Option.map (fun o -> name, o))
        |> Map.ofList
    {
        GamePath = str (child root "GamePath") |> Option.defaultValue ""
        GameLanguage = str (child root "GameLanguage")
        PatreonId =
            str (child root "PatreonID")
            |> Option.orElse (str (child root "PatreonId"))
        CrafterProfile =
            match profile with
            | :? JsonObject -> Some { CrafterLevels = readLevels (child profile "CrafterLevels"); MasterBooks = Set.empty }
            | _ -> None
        DefaultIdentity = None
        Plates = Map.empty
    }


//Reads the config, storing the status of the read. Backs up unreadable configs so they can be hand-restored.
let Load () : Config option =
    if not (File.Exists configPath) then
        status <- Missing
        None
    else
        try
            match JsonNode.Parse(File.ReadAllText configPath) with
            | :? JsonObject as root ->
                let config =
                    match int32 (child root "Version") with
                    | Some _ ->
                        needsRewrite <- false
                        pendingBookNames <- Map.empty
                        readCurrent root
                    | None ->
                        needsRewrite <- true
                        readOld root
                status <- Loaded
                Some config
            | _ -> failwith "The file is not structured as JSON."
        with ex ->
            status <- Corrupt ex.Message
            Log.Warning("Config file could not be read: {Message}", ex.Message)
            try File.Copy(configPath, backupPath, true)
            with copyEx -> Log.Warning("Could not back up config file: {Message}", copyEx.Message)
            None


let Current () : Config option =
    if not loaded then
        current <- Load()
        loaded <- true
    current
    
    
//File Writing
let private text (v: string) : JsonNode = JsonValue.Create(v) :> JsonNode
let private number (v: int) : JsonNode = JsonValue.Create(v) :> JsonNode
let private flag (v: bool) : JsonNode = JsonValue.Create(v) :> JsonNode
let private levelsNode (levels: Map<string, int>) : JsonNode =
    let o = JsonObject()
    for KeyValue (job, level) in levels do o.[job] <- number level
    o :> JsonNode
    
    
//Write the current layout to a file.
//Temporarily also need to write the old version, but this will be phased out once the app is actually live
let private writeCurrent (root: JsonObject) (config: Config) =
    root.["Version"] <- number ConfigVersion

    let game = JsonObject()
    game.["Path"] <- text config.GamePath
    config.GameLanguage |> Option.iter (fun l -> game.["Language"] <- text l)
    root.["Game"] <- game

    config.CrafterProfile
    |> Option.iter (fun profile ->
        let crafter = JsonObject()
        crafter.["Levels"] <- levelsNode profile.CrafterLevels
        let books = JsonArray()
        for id in profile.MasterBooks do books.Add(number id)
        crafter.["MasterBooks"] <- books
        root.["Crafter"] <- crafter)

    config.PatreonId
    |> Option.iter (fun id ->
        let patreon = JsonObject()
        patreon.["MemberId"] <- text id
        root.["Patreon"] <- patreon)

    if config.DefaultIdentity.IsSome || not config.Plates.IsEmpty then
        let defaults = JsonObject()
        config.DefaultIdentity
        |> Option.iter (fun identity ->
            defaults.["Race"] <- text (string identity.Race)
            defaults.["Tribe"] <- text (string identity.Tribe)
            defaults.["Gender"] <- text (string identity.Gender))
        if not config.Plates.IsEmpty then
            let plates = JsonObject()
            for KeyValue (slot, character) in config.Plates do
                try plates[string slot] <- JsonNode.Parse character
                with ex -> Log.Warning("Plate {Slot} could not be written: {Message}", slot, ex.Message)
            defaults["Plates"] <- plates
        root.["Defaults"] <- defaults
        
        
//Write the old config layout to a file.
//Technically, this is only for me, since I need to be able to troubleshoot errors with the old config file until the new version is totally live.
let private writeOld (root: JsonObject) (config: Config) =
    root.["GamePath"] <- text config.GamePath
    root.["GameLanguage"] <-
        match config.GameLanguage with
        | Some lang -> text lang
        | None -> null
    root.["PatreonID"] <-
        match config.PatreonId with
        | Some id -> text id
        | None -> null
    
    let bookMap =
        match bookNames with
        | Some names ->
            let profileBooks =
                config.CrafterProfile |> Option.map (fun p -> p.MasterBooks) |> Option.defaultValue Set.empty
            Some [ for KeyValue (id, name) in names -> name, Set.contains id profileBooks ]
        | None when not pendingBookNames.IsEmpty ->
            Some (Map.toList pendingBookNames)
        | None -> None
    root.["CrafterProfile"] <-
        match config.CrafterProfile, bookMap with
        | Some profile, Some books ->
            let o = JsonObject()
            o.["CrafterLevels"] <- levelsNode profile.CrafterLevels
            let m = JsonObject()
            for (name, owned) in books do m.[name] <- flag owned
            o.["MasterBooks"] <- m
            o :> JsonNode
        | _ -> null
        
        
//Normalize the path so the user can pick the parent FF folder for ease
let private normalize (config: Config) =
    let path = config.GamePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
    if String.IsNullOrWhiteSpace path || path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) then config
    else { config with GamePath = Path.Combine(path, suffix) }
        
    
    
let Save (config : Config) : Result<unit, string> =
    let config = normalize config
    try
        Directory.CreateDirectory configDirectory |> ignore
        let root = JsonObject()
        writeCurrent root config
#if DEBUG
        writeOld root config
#endif
        let options = JsonSerializerOptions(WriteIndented = true)
        File.WriteAllText(configPath, root.ToJsonString options)
        current <- Some config
        loaded <- true
        status <- Loaded
        needsRewrite <- false
        Ok ()
    with ex ->
        Log.Error("Could not save config file: {Exception}", ex)
        Error ex.Message
        
        
//Update the current config. Does nothing if no config exists
let Update (change : Config -> Config) : Result<unit, string> =
    match Current () with
    | Some config -> Save (change config)
    | None -> Error "No config file to update"
    

//Translate the book names to IDs once the data has loaded, so the names aren't dependant on language.
let SetMasterBookNames (names: Map<int, string>) =
    bookNames <- Some names
    match Current () with
    | None -> ()
    | Some config ->
        let resolved =
            if pendingBookNames.IsEmpty then config
            else
                let rowByName =
                    names |> Seq.map (fun (KeyValue (id, name)) -> name, id) |> Map.ofSeq
                let owned =
                    pendingBookNames
                    |> Seq.choose (fun (KeyValue (name, isOwned)) ->
                        if isOwned then Map.tryFind name rowByName else None    
                    )
                    |> Set.ofSeq
                let unmatched =
                    pendingBookNames
                    |> Seq.filter (fun (KeyValue (name, isOwned)) -> isOwned && not (rowByName.ContainsKey name))
                    |> Seq.length
                if unmatched > 0 then
                    Log.Warning("{Owned} owned master recipe books listed in config file could not be found in game data by name.", unmatched)
                pendingBookNames <- Map.empty
                let profile =
                    config.CrafterProfile
                    |> Option.defaultValue { CrafterLevels = Map.empty; MasterBooks = Set.empty }
                { config with CrafterProfile = Some { profile with MasterBooks = Set.union profile.MasterBooks owned } }
        if needsRewrite || resolved <> config then
            match Save resolved with
            | Ok () -> ()
            | Error _ -> current <- Some resolved