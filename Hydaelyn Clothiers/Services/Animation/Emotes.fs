namespace Hydaelyn_Clothiers.Services.Animation

open Hydaelyn_Clothiers.Services

open Serilog

open System

open xivModdingFramework.Exd.Enums
open xivModdingFramework.Exd.FileTypes

module Emotes =
    
    type Part =
        | Body
        | UpperBody
        | Face
        
    type Timeline =
        {
            Key     : string
            Loops   : bool
            Part    : Part
        }
        
    type Emote =
        {
            Id          : int
            Name        : string
            Icon        : int
            Category    : int
            Page        : string
            Order       : int
            Timelines   : Timeline option[]
        }
        member this.OpeningSlot =
            match this.Timelines[1], this.Timelines[0] with
            | Some intro, Some main when not intro.Loops && main.Loops -> 1
            | _ -> this.Timelines |> Array.tryFindIndex Option.isSome |> Option.defaultValue 0
            
    let private column (row: Ex.ExdRow) (index: int) =
        try row.GetColumn index with _ -> null
        
    let private flag (value: obj) =
        match value with
        | :? bool as b -> b
        | _ -> false
        
    let private number (value: obj | null) =
        match value with
        | null -> 0
        | v -> try Convert.ToInt32 v with _ -> 0
        
    let private playable (timeline: Timeline) =
        match timeline.Part with
        | Face -> AnimationSources.schedulesAnimation timeline.Key
        | Body | UpperBody ->
            let scheduled =
                match AnimationSources.timeline timeline.Key with
                | Some t -> not t.Animations.IsEmpty
                | None -> true
            scheduled
            && [ "0101"; "0201" ] |> List.exists (fun code ->
                AnimationSources.exists $"chara/human/c{code}/animation/a0001/bt_common/{timeline.Key}.pap"
            )
            
    let private load () : Async<Emote list> =
        async {
            try
                let ex = Ex()
                let! emotes = ex.ReadExData(XivEx.emote) |> Async.AwaitTask
                let! timelines = ex.ReadExData(XivEx.actiontimeline) |> Async.AwaitTask
                let! categories = ex.ReadExData(XivEx.emotecategory) |> Async.AwaitTask
                let pageName (category: int) =
                    match categories.TryGetValue category with
                    | true, row -> string (column row 0)
                    | _ -> String.Empty
                let timelineOf (id: int) =
                    match timelines.TryGetValue id with
                    | true, row when id > 0 ->
                        let key = string (column row 6)
                        if String.IsNullOrEmpty key then None
                        else
                            let part =
                                match number (column row 4) with
                                | 1 -> UpperBody
                                | 2 -> Face
                                | _ -> Body
                            let t =
                                {
                                    Key = key
                                    Loops = flag (column row 2)
                                    Part = part
                                }
                            if playable t then Some t else None
                    | _ -> None
                let list =
                    [
                        for kv in emotes do
                            let row = kv.Value
                            let name = string (column row 0)
                            if not (String.IsNullOrWhiteSpace name) then
                                let slots = Array.init 7 (fun i -> timelineOf (number (column row (i + 1))))
                                if slots |> Array.exists Option.isSome then
                                    let category = number (column row 11)
                                    yield
                                        {
                                            Id = kv.Key
                                            Name = name
                                            Icon = number (column row 20)
                                            Category = category
                                            Page = pageName category
                                            Order = number (column row 18)
                                            Timelines = slots
                                        }
                    ]
                    |> List.sortBy (fun e -> (if e.Category > 0 then e.Category else Int32.MaxValue), e.Order, e.Name)
                return list
            with ex ->
                Log.Error(ex, "The emote list could not be read")
                return []
        }
        
    let private cache = AsyncCache<Emote list>(load)
    
    let all () : Async<Emote list> = cache.Get()