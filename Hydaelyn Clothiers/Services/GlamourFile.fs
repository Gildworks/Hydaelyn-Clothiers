module GlamourFile

open GearItemService

open Hydaelyn_Clothiers.Services.CharacterService
open Hydaelyn_Clothiers.Services.CharacterService.CharacterService
open Hydaelyn_Clothiers.Services.EquipSlot

open Serilog

open System
open System.IO
open System.Text.Json
open System.Text.Json.Nodes
open System.Text.RegularExpressions

//.glamf filetype. A full character including customizations and gear
[<Literal>]
let Extension = "glamf"

[<Literal>]
let private FormatName = "Hydaelyn Clothiers Full Glamour"

[<Literal>]
let private CurrentVersion = 1

type private SlotScheme =
    {
        Slot    : GearItemSlot
        Key     : string
        Belongs : GearItem -> bool
        IsArmor : bool
    }
    
let private inSlot (slot: GearItemSlot) (item: GearItem) = Set.contains slot (GearItemService.slotsOccupiedBy item)
let private named (text: string) (item: GearItem) = item.Item.Name.Contains text
let private slots : SlotScheme list =
    [
        { Slot = GearItemSlot.Head; Key = "Head"; Belongs = inSlot GearItemSlot.Head; IsArmor = true }
        { Slot = GearItemSlot.Body; Key = "Body"; Belongs = inSlot GearItemSlot.Body; IsArmor = true }
        { Slot = GearItemSlot.Hand; Key = "Hands"; Belongs = inSlot GearItemSlot.Hand; IsArmor = true }
        { Slot = GearItemSlot.Legs; Key = "Legs"; Belongs = inSlot GearItemSlot.Legs; IsArmor = true }
        { Slot = GearItemSlot.Feet; Key = "Feet"; Belongs = inSlot GearItemSlot.Feet; IsArmor = true }
        
        { Slot = GearItemSlot.MainHand; Key = "MainHand"; IsArmor = false; Belongs = fun i -> inSlot GearItemSlot.MainHand i && not (named "Off Hand" i) }
        { Slot = GearItemSlot.OffHand; Key = "OffHand"; IsArmor = false; Belongs = fun i -> inSlot GearItemSlot.OffHand i && not (named "Main Hand" i) }
        { Slot = GearItemSlot.Ears; Key = "Earrings"; IsArmor = false; Belongs = inSlot GearItemSlot.Ears }
        { Slot = GearItemSlot.Neck; Key = "Necklace"; IsArmor = false; Belongs = inSlot GearItemSlot.Neck }
        { Slot = GearItemSlot.Wrists; Key = "Bracelets"; IsArmor = false; Belongs = inSlot GearItemSlot.Wrists }
        { Slot = GearItemSlot.FingerL; Key = "LeftRing"; IsArmor = false; Belongs = fun i -> inSlot GearItemSlot.FingerL i && named "Left" i }
        { Slot = GearItemSlot.FingerR; Key = "RightRing"; IsArmor = false; Belongs = fun i -> inSlot GearItemSlot.FingerR i && named "Right" i }
    ]

let mutable private currentPath : string option = None

let currentFile () = currentPath

let private replaced = Event<unit>()
let Replaced = replaced.Publish
let private fileChanged = Event<unit>()
let FileChanged = fileChanged.Publish

let private setCurrentFile (path: string option) =
    currentPath <- path
    path |> Option.iter RecentFiles.remember
    AppWindows.onUi (fun () ->
        DocumentState.setBaseline ()
        fileChanged.Trigger()
    )

let forget () = setCurrentFile None

//Writing glamf file
let private text (v: string) : JsonNode = JsonValue.Create(v) :> JsonNode
let private number (v: int) : JsonNode = JsonValue.Create(v) :> JsonNode
let private stainRow (dye: int option) =
    match dye with
    | Some index when index >= 0 -> Some (index + 1)
    | _ -> None
let private gearNode (gear: DyedGear) : JsonObject option =
    let item = gear.Item.Item
    if item.ExdID <= 0 then None else
    let node = JsonObject()
    node.["Item"] <- number item.ExdID
    node.["Name"] <- text item.Name
    let model = JsonArray()
    model.Add(number item.ModelInfo.PrimaryID)
    model.Add(number item.ModelInfo.SecondaryID)
    model.Add(number item.ModelInfo.ImcSubsetID)
    node.["Model"] <- model
    stainRow gear.DyeSlot1 |> Option.iter (fun row -> node.["Dye1"] <- number row)
    stainRow gear.DyeSlot2 |> Option.iter (fun row -> node.["Dye2"] <- number row)
    Some node
    
//Store the current character and glamour as JSON
let private capture () : JsonObject =
    let root = JsonObject()
    root.["Format"] <- text FormatName
    root.["Version"] <- number CurrentVersion
    root.["Character"] <- CharacterDocument.toJson (CharacterDocument.capture ())
    let glamour = JsonObject()
    for spec in slots do
        CharacterState.character.GetGearSlot spec.Slot
        |> Option.bind gearNode
        |> Option.iter (fun node -> glamour.[spec.Key] <- node)
    root.["Glamour"] <- glamour
    root
    
let save (path: string) : Result<unit, string> =
    try
        let options = JsonSerializerOptions(WriteIndented = true)
        File.WriteAllText(path, (capture ()).ToJsonString options)
        setCurrentFile (Some path)
        Ok ()
    with ex ->
        Log.Error("Could not save {Path}: {Exception}", path, ex)
        Error ex.Message
        
        
//Reading glamf file
let private child (node: JsonNode) (key: string) : JsonNode =
    match node with
    | :? JsonObject as o ->
        let mutable value : JsonNode = null
        if o.TryGetPropertyValue(key, &value) then value else null
    | _ -> null

let private intOf (node: JsonNode) : int option =
    match node with
    | :? JsonValue as v ->
        match v.TryGetValue<int>() with
        | true, i -> Some i
        | _ -> None
    | _ -> None

let private stringOf (node: JsonNode) : string option =
    match node with
    | :? JsonValue as v ->
        match v.TryGetValue<string>() with
        | true, s -> Some s
        | _ -> None
    | _ -> None
    
let private readGear (gear: GearItem list) (scheme: SlotScheme) (node: JsonNode) : Result<DyedGear, string> option =
    match intOf (child node "Item") with
    | None -> None
    | Some itemId ->
        let model =
            match child node "Model" with
            | :? JsonArray as a when a.Count = 3 ->
                match intOf a.[0], intOf a.[1], intOf a.[2] with
                | Some p, Some s, Some v -> Some (p, s, v)
                | _ -> None
            | _ -> None
        
        let candidates =
            match gear |> List.filter (fun g -> g.Item.ExdID = itemId && scheme.Belongs g) with
            | [] -> gear |> List.filter (fun g -> g.Item.ExdID = itemId)
            | inSlot -> inSlot
        let chosen =
            model
            |> Option.bind (fun (p, s, v) ->
                candidates
                |> List.tryFind (fun g ->
                    g.Item.ModelInfo.PrimaryID = p && g.Item.ModelInfo.SecondaryID = s && g.Item.ModelInfo.ImcSubsetID = v
                )
            )
            |> Option.orElse (List.tryHead candidates)
        match chosen with
        | None ->
            let name = stringOf (child node "Name") |> Option.defaultValue $"item {itemId}"
            Some (Error name)
        | Some item ->
            let dye channel (key: string) =
                match intOf (child node key) with
                | Some row when row >= 1 && item.DyeSlots >= channel -> Some (row - 1)
                | _ -> None
            Some (Ok { Item = item; DyeSlot1 = dye 1 "Dye1"; DyeSlot2 = dye 2 "Dye2" })
            
type OpenResult =
    {
        Missing : string list
    }
    
//Open a file. Character parts first, then glamour for rendering reasons.
let openFile (path: string) : Async<Result<OpenResult, string>> =
    async {
        try
            let root = JsonNode.Parse(File.ReadAllText path)
            let format = stringOf (child root "Format")
            match format, CharacterDocument.fromJson (child root "Character") with
            | Some other, _ when other <> FormatName ->
                return Error "Not a valid Hydaelyn Clothiers Full Glamour file."
            | _, None -> return Error "Character data was missing or could not be read."
            | _, Some character ->
                let! gear = GetCachedEquipment()
                let glamour = child root "Glamour"
                let read =
                    slots
                    |> List.map (fun scheme ->
                        match child glamour scheme.Key with
                        | null -> scheme, None
                        | node -> scheme, readGear gear scheme node
                    )
                let missing = read |> List.choose (fun (_, r) -> match r with Some (Error name) -> Some name | _ -> None)
                let worn =
                    read
                    |> List.map (fun (scheme, r) ->
                        let saved = match r with Some (Ok g) -> Some g | _ -> None
                        match saved with
                        | Some g -> scheme.Slot, Some g
                        | None when scheme.IsArmor ->
                            scheme.Slot,
                            GearFilterService.GetDefaultItem gear scheme.Slot
                            |> Option.map (fun item -> { Item = item; DyeSlot1 = None; DyeSlot2 = None })
                        | None -> scheme.Slot, None
                    )
                
                do! CharacterDocument.apply character
                do! AppWindows.onUiAsync (fun () ->
                    for (slot, g) in worn do CharacterState.character.SetGearSlot slot g
                    UIEvents.publish Constants.cCharacterChangedIdentity
                    replaced.Trigger()
                )
                setCurrentFile (Some path)
                return Ok { Missing = missing }
        with ex ->
            Log.Error("Could not open {Path}: {Exception}", path, ex)
            return Error ex.Message
    }
    
//Clear out gear items when starting a new file (of any kind)
let startNew (character: CharacterDocument.CharacterDocument) : Async<unit> =
    async {
        let! gear = GetCachedEquipment()
        do! CharacterDocument.apply character
        do! AppWindows.onUiAsync (fun () ->
            for scheme in slots do
                let worn =
                    if scheme.IsArmor then
                        GearFilterService.GetDefaultItem gear scheme.Slot
                        |> Option.map (fun item -> { Item = item; DyeSlot1 = None; DyeSlot2 = None })
                    else None
                CharacterState.character.SetGearSlot scheme.Slot worn
            UIEvents.publish Constants.cCharacterChangedIdentity
            replaced.Trigger()
        )
        setCurrentFile None
    }
    
let newInteractive (character: CharacterDocument.CharacterDocument) : Async<bool> =
    async {
        let! go =
            if DocumentState.isDirty () then
                AppWindows.confirm "New Glamour" "You have unsaved changes. Discard?" "Discard" "Cancel"
            else async.Return true
        if go then do! startNew character
        return go
    }
    
    
//File Pickers
[<Literal>]
let private FolderKey = "glamourFolder"
let private startFolder () =
    UiPreferences.get FolderKey
    |> Option.filter Directory.Exists
    |> Option.orElse (Some (Environment.GetFolderPath Environment.SpecialFolder.MyDocuments))
let private remember (path: string) =
    UiPreferences.set FolderKey (Some (Path.GetDirectoryName path))
    
    
let openInteractive () : Async<bool> =
    async {
        let! picked = AppWindows.openFile "Open Glamour" "Hydaelyn Clothiers Full Glamour" Extension (startFolder ())
        match picked with
        | None -> return false
        | Some path ->
            remember path
            let! outcome = openFile path
            match outcome with
            | Ok result when result.Missing.IsEmpty -> return true
            | Ok result ->
                do! AppWindows.inform
                        "Open Glamour"
                        ("Some items in this file could not be found and were skipped: " + String.Join(", ", result.Missing) + ".")
                return true
            | Error message ->
                do! AppWindows.inform "Open Glamour" $"This file could not be opened. {message}"
                return false
    }
    
let private writeTo (path: string) : Async<unit> =
    async {
        remember path
        match save path with
        | Ok () -> ()
        | Error message -> do! AppWindows.inform "Save Glamour" $"The glamour could not be saved. {message}"
    }
    
let private ask () =
    let suggested =
        currentPath
        |> Option.map Path.GetFileName
        |> Option.defaultValue $"Glamour.{Extension}"
    AppWindows.saveFile "Save Glamour" "Hydaelyn Clothiers Full Glamour" Extension suggested (startFolder ())
    
    
let saveInteractive () : Async<unit> =
    async {
        match currentPath with
        | Some path -> do! writeTo path
        | None ->
            match! ask () with
            | Some path -> do! writeTo path
            | None -> ()
    }
    
let saveAsInteractive () : Async<unit> =
    async {
        match! ask () with
        | Some path -> do! writeTo path
        | None -> ()
    }
    
//Incremental Saves
let private numbered = Regex(@"^(?<stem>.+?)_(?<number>\d{3,})$")
let canSaveIncremental () = currentPath.IsSome

let saveIncremental () : Async<unit> =
    async {
        match currentPath with
        | None ->
            do! AppWindows.inform
                    "Save Incremental"
                    "Incremental saves have to start from an existing saved glamour. Save normally first."
        | Some path ->
            let folder = Path.GetDirectoryName path
            let stem =
                let name = Path.GetFileNameWithoutExtension path
                let matched = numbered.Match name
                if matched.Success then matched.Groups.["stem"].Value else name
                
            let highest =
                try
                    Directory.GetFiles(folder, $"{stem}_*.{Extension}")
                    |> Array.choose (fun existing ->
                        let matched = numbered.Match(Path.GetFileNameWithoutExtension existing)
                        if matched.Success && matched.Groups.["stem"].Value = stem then
                            match Int32.TryParse matched.Groups.["number"].Value with
                            | true, value -> Some value
                            | _ -> None
                        else None
                    )
                    |> Array.fold max 0
                with ex ->
                    Log.Warning("Could not list any other incremental saves beside {Path}: {Message}", path, ex.Message)
                    0
            let next = Path.Combine(folder, $"{stem}_%03d{highest + 1}.{Extension}")
            do! writeTo next
    }