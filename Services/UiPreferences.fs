module UiPreferences

open Serilog

open System
open System.Collections.Generic
open System.IO
open System.Text
open System.Text.Json

//Simple UI preferences JSON file.
//Will likely expand in the future for full user-customizable themeing.
let private preferencesPath =
    Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Hydaelyn Clothiers",
        "ui_prefs.json"
    )
    
let private values = Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
let mutable private loaded = false

let private load () =
    if not loaded then
        loaded <- true
        try
            if File.Exists preferencesPath then
                use doc = JsonDocument.Parse(File.ReadAllText preferencesPath)
                if doc.RootElement.ValueKind = JsonValueKind.Object then
                    for property in doc.RootElement.EnumerateObject() do
                        if property.Value.ValueKind = JsonValueKind.String then
                            match property.Value.GetString() with
                            | null -> ()
                            | value -> values.[property.Name] <- value
        with ex ->
            Log.Debug("No UI preferences found or readable: {Message}", ex.Message)
            
let private flush () =
    try
        Directory.CreateDirectory(Path.GetDirectoryName preferencesPath) |> ignore
        let quoted (s: string) = JsonSerializer.Serialize s
        let json = StringBuilder()
        json.Append "{" |> ignore
        values
        |> Seq.sortBy (fun kv -> kv.Key)
        |> Seq.iteri (fun i kv ->
            if i > 0 then json.Append "," |> ignore
            json.Append("\n ").Append(quoted kv.Key).Append(": ").Append(quoted kv.Value) |> ignore
        )
        json.Append "\n}" |> ignore
        File.WriteAllText(preferencesPath, json.ToString())
    with ex ->
        Log.Warning("Could not save UI preferences: {Message}", ex)
        
        
let get (key: string) : string option =
    load ()
    match values.TryGetValue key with
    | true, value -> Some value
    | _ -> None
    
let set (key: string) (value: string option) : unit =
    load ()
    match value with
    | Some v -> values.[key] <- v
    | None -> values.Remove key |> ignore
    flush ()