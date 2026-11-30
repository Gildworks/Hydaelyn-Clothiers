namespace Hydaelyn_Clothiers.Services

open System.Collections.Generic
open Serilog

open System

open xivModdingFramework.Exd.Enums
open xivModdingFramework.Exd.FileTypes


module CrafterData =
    type MasterBookInfo =
        {
            Id      : int
            Name    : string
            Crafter : Job
        }
        
    type Data  =
        {
            Books       :MasterBookInfo list
            LevelCap    : int
        }
        
    let crafters : Job list = [ CRP; BSM; ARM; GSM; LTW; WVR; ALC; CUL; ]
    let private fallbackLevelCap = 100
    
    let private load () : Async<Data> =
        async {
            try
                let ex = Ex()
                let! books = ex.ReadExData(XivEx.secretrecipebook) |> Async.AwaitTask
                let! recipes = ex.ReadExData(XivEx.recipe) |> Async.AwaitTask
                let! levels = ex.ReadExData(XivEx.recipeleveltable) |> Async.AwaitTask
                
                let names =
                    books
                    |> Seq.choose (fun kv ->
                        match kv.Value.GetColumn 1 with
                        | :? string as name when not (String.IsNullOrWhiteSpace name) -> Some (kv.Key, name)
                        | _ -> None
                    )
                    |> Map.ofSeq
                    
                let bookCrafter =
                    recipes.Values
                    |> Seq.choose (fun recipe ->
                        let book = Convert.ToInt32(recipe.GetColumn 34)
                        let craftType = Convert.ToInt32(recipe.GetColumn 1)
                        if book > 0 && craftType >= 0 && craftType < crafters.Length then
                            Some (book, crafters.[craftType])
                        else None
                    )
                    |> Seq.distinctBy fst
                    |> Map.ofSeq
                    
                let bookList =
                    names
                    |> Seq.choose (fun (KeyValue (id, name)) ->
                        Map.tryFind id bookCrafter
                        |> Option.map (fun crafter -> { Id = id; Name = name; Crafter = crafter })
                    )
                    |> Seq.sortBy (fun b -> b.Id)
                    |> List.ofSeq
                
                let levelCap =
                    if levels.Count = 0 then fallbackLevelCap else
                    levels.Values |> Seq.map (fun row -> Convert.ToInt32(row.GetColumn 0)) |> Seq.max
                    
                ConfigService.SetMasterBookNames names
                
                return { Books = bookList; LevelCap = levelCap }
            with ex ->
                Log.Error("Could not read the master recipe books: {Exception}", ex)
                return { Books = []; LevelCap = fallbackLevelCap }
        }
        
    let mutable private cache = AsyncCache<Data>(load)
    
    let get () : Async<Data> = cache.Get()
    
    let reset () = cache <- AsyncCache<Data>(load)
    
    let booksFor (crafter: Job) (data: Data) : MasterBookInfo list =
        data.Books |> List.filter (fun b -> b.Crafter = crafter)