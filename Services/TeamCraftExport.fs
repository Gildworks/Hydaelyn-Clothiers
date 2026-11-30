module TeamCraftExport

open ConfigService
open GearItemService

open Hydaelyn_Clothiers.Services
open Hydaelyn_Clothiers.Services.CharacterService
open Hydaelyn_Clothiers.Services.CharacterService.CharacterService

open System
open System.Collections.Generic
open System.Text

open xivModdingFramework.Exd.Enums
open xivModdingFramework.Exd.FileTypes

//Exporting a glamour into a TeamCraft crafting list.
type ExportLine =
    {
        ItemId      : int
        Name        : string
        Quantity    : int
        Recipes     : CraftingInfo list
        IsDye       : bool
    }
    
type private GameText =
    {
        ItemNames   : Map<int, string>
        DyeItems    : Map<int, int>
        DyeRecipes  : Map<int, CraftingInfo list>
    }
    
let private recipesFor
        (lookup: Dictionary<int, Ex.ExdRow>)
        (recipes: Dictionary<int, Ex.ExdRow>)
        (levels: Dictionary<int, Ex.ExdRow>)
        (books: Dictionary<int, Ex.ExdRow>)
        (itemId: int) : CraftingInfo list =
    match lookup.TryGetValue itemId with
    | true, row ->
        CrafterData.crafters
        |> List.mapi (fun craftType job -> craftType, job)
        |> List.choose (fun (craftType, job) ->
            let recipeId = Convert.ToInt32(row.GetColumn craftType)
            match recipes.TryGetValue recipeId with
            | true, recipe when recipeId > 0 ->
                let level, stars =
                    match levels.TryGetValue(Convert.ToInt32(recipe.GetColumn 2)) with
                    | true, l -> Convert.ToInt32(l.GetColumn 0), Convert.ToInt32(l.GetColumn 1)
                    | _ -> 0, 0
                let bookId = Convert.ToInt32(recipe.GetColumn 34)
                let book =
                    match books.TryGetValue bookId with
                    | true, b when bookId > 0 -> { Book = enum<MasterBook> bookId; DisplayName = string (b.GetColumn 1) }
                    | _ -> { Book = MasterBook.noBook; DisplayName = "" }
                Some { RecipeId = recipeId; Job = Job.ToDisplayName job; RecipeLevel = level; RecipeStars = stars; MasterBook = book }
            | _ -> None
        )
    | _ -> []
    
let private loadText () : Async<GameText> =
    async {
        let ex = Ex()
        let! stains = ex.ReadExData(XivEx.stain) |> Async.AwaitTask
        let! items = ex.ReadExData(XivEx.item) |> Async.AwaitTask
        let! lookup = ex.ReadExData(XivEx.recipelookup) |> Async.AwaitTask
        let! recipes = ex.ReadExData(XivEx.recipe) |> Async.AwaitTask
        let! levels = ex.ReadExData(XivEx.recipeleveltable) |> Async.AwaitTask
        let! books = ex.ReadExData(XivEx.secretrecipebook) |> Async.AwaitTask
        let dyeItems =
            stains
            |> Seq.choose (fun kv ->
                let item = Convert.ToInt32(kv.Value.GetColumn 3)
                if kv.Key > 0 && item > 0 then Some (kv.Key, item) else None)
            |> Map.ofSeq
        return
            {
                ItemNames =
                    items
                    |> Seq.choose (fun kv ->
                        match kv.Value.GetColumn 9 with
                        | :? string as name when not (String.IsNullOrWhiteSpace name) -> Some (kv.Key, name)
                        | _ -> None)
                    |> Map.ofSeq
                DyeItems = dyeItems
                DyeRecipes =
                    dyeItems
                    |> Seq.map (fun (KeyValue (_, item)) -> item)
                    |> Seq.distinct
                    |> Seq.map (fun item -> item, recipesFor lookup recipes levels books item)
                    |> Map.ofSeq
            }
    }
    
let private text = AsyncCache<GameText>(loadText)

let private slots (glamour: GlamourModel) : DyedGear option list =
    let offHand =
        match glamour.PrimaryTool, glamour.SecondaryTool with
        | Some main, Some off when main.Item.Item.ExdID = off.Item.Item.ExdID -> None
        | _, off -> off
    [
        glamour.Head; glamour.Body; glamour.Hands; glamour.Legs; glamour.Feet
        glamour.PrimaryTool; offHand
        glamour.Earrings; glamour.Necklace; glamour.Bracelets; glamour.LeftRing; glamour.RightRing
    ]
    
let collect () : Async<ExportLine list> =
    async {
        let! game = text.Get()
        let worn =
            slots CharacterState.character.GetGlamourModel
            |> List.choose id
            |> List.filter (fun gear -> gear.Item.Item.ExdID > 0)
        let nameOf (itemId: int) (fallback: string) =
            Map.tryFind itemId game.ItemNames |> Option.defaultValue fallback
        let gearLines =
            worn
            |> List.groupBy (fun gear -> gear.Item.Item.ExdID)
            |> List.map (fun (itemId, uses) ->
                let first = List.head uses
                {
                    ItemId = itemId
                    Name = nameOf itemId first.Item.Item.Name
                    Quantity = uses.Length
                    Recipes = first.Item.CraftingDetails
                    IsDye = false
                }
            )
        let dyeUses =
            worn
            |> List.collect(fun gear ->
                [ 1, gear.DyeSlot1; 2, gear.DyeSlot2 ]
                |> List.choose (fun (channel, dye) ->
                    match dye with
                    | Some index when index >= 0 && gear.Item.DyeSlots >= channel ->
                        Map.tryFind (index + 1) game.DyeItems
                    | _ -> None
                )
            )
        let dyeLines =
            dyeUses
            |> List.countBy id
            |> List.map (fun (itemId, count) ->
                {
                    ItemId = itemId
                    Name = nameOf itemId $"Item {itemId}"
                    Quantity = count
                    Recipes = Map.tryFind itemId game.DyeRecipes |> Option.defaultValue []
                    IsDye = true
                }    
            )
        return gearLines @ dyeLines
    }
    
let defaultRecipe (profile: CrafterProfile option) (recipes: CraftingInfo list) : CraftingInfo option =
    match recipes with
    | [] -> None
    | [ only ] -> Some only
    | several ->
        profile |> Option.bind (fun p -> several |> List.tryFind (GearFilterService.canCraft p))
        
let importString (entries: (int * int option * int) list) : string =
    entries
    |> List.map (fun (itemId, recipe, quantity) ->
        let recipeText =
            match recipe with
            | Some id -> string id
            | None -> "null"
        $"{itemId},{recipeText},{quantity}"
    )
    |> String.concat ";"
    
let private encode (payload: string) = Convert.ToBase64String(Encoding.UTF8.GetBytes payload)
let webLink (payload: string) : Uri = Uri($"https://ffxivteamcraft.com/import/{encode payload}")
let desktopLink (payload: string) : Uri = Uri($"teamcraft://import/{encode payload}")