namespace Hydaelyn_Clothiers.Services.Animation

open Hydaelyn_Clothiers.Services

open Serilog

open System
open System.Collections.Generic

open xivModdingFramework.Exd.Enums
open xivModdingFramework.Exd.FileTypes

module MotionTimelines =
    
    type Motion =
        {
            BlendGroup      : int
            Loops           : bool
            BlinkEnabled    : bool
            LipEnabled      : bool
        }
        
    type private Tables =
        {
            Motions     : Dictionary<string, Motion>
            Blends      : Dictionary<struct (int * int), int>
        }
        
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
        
    let private load () : Async<Tables> =
        async {
            let motions = Dictionary<string, Motion>()
            let blends = Dictionary<struct (int * int), int>()
            try
                let ex = Ex()
                let! timelines = ex.ReadExData(XivEx.motiontimeline) |> Async.AwaitTask
                for kv in timelines do
                    let row = kv.Value
                    match column row 0 with
                    | :? string as name when name <> String.Empty && not (motions.ContainsKey name) ->
                        motions[name] <-
                            {
                                BlendGroup = number (column row 1)
                                Loops = flag (column row 2)
                                BlinkEnabled = flag (column row 3)
                                LipEnabled = flag (column row 4)
                            }
                    | _ -> ()
                let! table = ex.ReadExData(XivEx.motiontimelineblendtable) |> Async.AwaitTask
                for kv in table do
                    let row = kv.Value
                    let values = [ for i in 0 .. 5 -> number (column row i) ]
                    if values |> List.exists (fun v -> v <> 0) then
                        blends[struct (values[0], values[1])] <- values[2]
            with ex ->
                Log.Error(ex, "The motion timeline sheets could not be read")
            return
                {
                    Motions = motions
                    Blends = blends
                }
        }
        
    let private tables = AsyncCache<Tables>(load)
    
    let motion (clip: string) : Async<Motion option> =
        async {
            let! t = tables.Get()
            match t.Motions.TryGetValue clip with
            | true, m -> return Some m
            | _ -> return None
        }
        
    let blendFrames (incoming: int) (outgoing: int) : Async<int> =
        async {
            let! t = tables.Get()
            let find a b =
                match t.Blends.TryGetValue(struct (a, b)) with
                | true, frames -> Some frames
                | _ -> None
            return
                find incoming outgoing
                |> Option.orElse (find incoming 0)
                |> Option.orElse (find 0 outgoing)
                |> Option.orElse (find 0 0)
                |> Option.defaultValue 0
        }