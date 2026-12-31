namespace Hydaelyn_Clothiers.Services.Stains

open Avalonia.Media

open Hydaelyn_Clothiers.Services

open Serilog

open System

open xivModdingFramework.Exd.Enums
open xivModdingFramework.Exd.FileTypes

//Reading the dyes from the stain sheets to get game-accurate color swatches and names
//Makes dyeing gear way nicer since you can see the same preview color the game shows.

//A single dye color
type Stain =
    {
        Id      : int
        Name    : string
        Color   : Color
        Shade   : int
        Order   : int
    }
    override this.ToString() : string = this.Name
    member this.Brush : IBrush =
        if this.Id = -1 then Brushes.Transparent :> IBrush
        else SolidColorBrush(this.Color) :> IBrush

//A group of similar colors
type StainGroup =
    {
        Shade   : int
        Stains  : Stain list
    }
    member this.Name =
        match this.Shade with
        | 2 -> "Neutrals"
        | 4 -> "Reds"
        | 5 -> "Oranges"
        | 6 -> "Yellows"
        | 7 -> "Greens"
        | 8 -> "Blues"
        | 9 -> "Purples"
        | 10 -> "Special"
        | other -> $"{other}"
    member this.Count = List.length this.Stains
    

module StainService =
    [<Literal>]
    let NoDye = -1
    
    let private unpack (packed: uint32) =
        Color.FromRgb(
            byte ((packed >>> 16) &&& 0xFFu),
            byte ((packed >>> 8) &&& 0xFFu),
            byte (packed &&& 0xFFu)
        )
    
    let private readInt (row: Ex.ExdRow) col =
        try
            match row.GetColumn(col) with
            | null -> 0
            | value -> Convert.ToInt32 value
        with _ -> 0
        
    let private readString (row: Ex.ExdRow) col =
        try
            match row.GetColumn(col) with
            | null -> String.Empty
            | value -> string value
        with _ -> String.Empty
        
    let private load () : Async<Stain list> =
        async {
            try
                let! rows = Ex().ReadExData(XivEx.stain) |> Async.AwaitTask
                return
                    rows
                    |> Seq.map (fun kv ->
                        {
                            Id = kv.Key - 1
                            Name = readString kv.Value 6
                            Color = unpack (uint32 (readInt kv.Value 0))
                            Shade = readInt kv.Value 1
                            Order = readInt kv.Value 2
                        }    
                    )
                    |> Seq.filter (fun stain -> not (String.IsNullOrWhiteSpace stain.Name))
                    |> List.ofSeq
            with ex ->
                Log.Error("Couldn't read the stain sheet: {Message}", ex.Message)
                return List.Empty
        }
        
    let private cache = Hydaelyn_Clothiers.Services.AsyncCache<Stain list>(load)
    let getAll () : Async<Stain list> = cache.Get()
    
    //Group the stains the same way the game does for ease
    let getGroups () : Async<StainGroup list> =
        async {
            let! stains = getAll ()
            return
                stains
                |> List.groupBy (fun stain -> stain.Shade)
                |> List.sortBy fst
                |> List.map (fun (shade, entries) ->
                    {
                        Shade = shade
                        Stains =
                            entries
                            |> List.sortBy (fun s -> s.Order)
                    }
                )
        }
        
    let mutable private byId : Map<int, Stain> = Map.empty
    
    let prime () : Async<unit> =
        async {
            let! stains = getAll ()
            byId <-
                stains
                |> List.map (fun stain -> stain.Id, stain)
                |> Map.ofList
        }
        
    let tryFind (dyeIndex: int) =
        byId
        |> Map.tryFind dyeIndex
        
    let nameOf (dyeIndex: int) =
        tryFind dyeIndex
        |> Option.map _.Name
        |> Option.defaultValue GameTerm.NoDyeColor
            
    let brushOf (dyeIndex: int) : IBrush =
        match tryFind dyeIndex with
        | Some stain when stain.Id <> NoDye -> SolidColorBrush(stain.Color) :> IBrush
        | _ -> Brushes.Transparent :> IBrush