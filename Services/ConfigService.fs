module ConfigService

open System
open System.IO
open System.Text.Json


// Delete this type definition once you create the Crafter Profiler service
// The CrafterProfile type definition will come from there instead, to avoid conflicts
// Consider adding a timestamp for when the profile was last updated
// If the user has any levels lower than the current level cap, and/or has any missing books, periodically check in to see if they'd like to update their crafter profile
type CrafterProfile =
    {
        CrafterLevels           : Map<string, int>
        MasterBooks             : Map<string, bool>
    }

type Config =
    {
        GamePath                : string
        CrafterProfile          : CrafterProfile option
        PatreonId               : string option
        GameLanguage            : string option
    }


type InitializationState =
    | NoConfig
    | InvalidConfig of string
    | InvalidGamePath
    | ValidConfig of Config


let private configPath  : string = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Hydaelyn Clothiers", "config.json")
let private suffix      : string = Path.Combine("game", "sqpack", "ffxiv")


let Create (path : string) (profile : CrafterProfile option) (patreon : string option) (lang : string option) : Config =
    {
        GamePath = path;
        CrafterProfile = profile;
        PatreonId = patreon;
        GameLanguage = lang
    }


let ValidatePath (config : Config) : bool =
    Directory.Exists(config.GamePath) &&
    config.GamePath.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)

let Save (config : Config) : Result<unit, string> =
    let validatedConfig =
        if ValidatePath config then config
        else {config with GamePath = Path.Combine(config.GamePath, suffix)}
    Directory.CreateDirectory(Path.GetDirectoryName(configPath)) |> ignore
    try
        File.WriteAllText(configPath, JsonSerializer.Serialize(validatedConfig))
        Ok ()
    with ex ->
        Error ex.Message


let Load () : Config option =
    if File.Exists(configPath) then
        JsonSerializer.Deserialize<Config>(File.ReadAllText(configPath)) |> Some
    else
        None