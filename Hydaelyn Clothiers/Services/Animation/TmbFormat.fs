namespace Hydaelyn_Clothiers.Services.Animation

open System
open System.Text

//Reader for the animation timelines
module TmbFormat =
    type TmbAnimation =
        {
            EntryTime       : int
            TrackTime       : int
            Duration        : int
            StartFrame      : float32
            EndFrame        : float32
            ClipName        : string
            Flags           : int
        }
        
        member this.IsFacial = this.Flags &&& 1 = 1
        member this.Start = this.TrackTime + this.EntryTime
        
    [<Struct>]
    type private Token =
        {
            Operation   : int
            Value       : uint32
        }
        
    type WeaponChange =
        | Moves of drawn: bool
        | Resizes of drawn: bool * frames: int
        | Plays of row: int
        
    type WeaponCue =
        {
            Frame       : int
            Hand        : int
            Change      : WeaponChange
            Applies     : int -> bool
        }
        
    type TmbFile =
        {
            FacialKey       : string option
            Animations      : TmbAnimation list
            OwnClip         : string option
            Weapons         : WeaponCue list
        }
        
        member this.BodyAnimations = this.Animations |> List.filter (fun a -> not a.IsFacial)
        member this.FacialAnimations = this.Animations |> List.filter _.IsFacial
        
    
    let private i32 (b: byte[]) o = BitConverter.ToInt32(b, o)
    let private i16 (b: byte[]) o = int (BitConverter.ToInt16(b, o))
    let private f32 (b: byte[]) o = BitConverter.ToSingle(b, o)
    
    let private cstr (b: byte[]) (o: int) =
        if o < 0 || o >= b.Length then String.Empty
        else
            let mutable e = o
            while e < b.Length && b[e] <> 0uy do e <- e + 1
            Encoding.UTF8.GetString(b, o, e - o)
            
    let private idList (b: byte[]) (entryStart: int) (offset: int) (count: int) =
        let target = entryStart + 8 + offset
        [
            for i in 0 .. count - 1 do
                let p = target + i * 2
                if p + 2 <= b.Length then yield i16 b p
        ]
        
    [<Literal>]
    let private JobVariable = 0x10000029u
    
    let private meets (tokens: Token[]) (job: int) : bool =
        let mutable at = 0
        let mutable opened = 0
        let mutable closed = 0
        let peek () = if at < tokens.Length then tokens[at].Operation else -1
        let rec either () =
            let mutable left = both ()
            while closed = 0 && peek () = 0xF do
                at <- at + 1
                let right = both ()
                left <- if left <> 0 || right <> 0 then 1 else 0
            left
        and both () =
            let mutable left = compared ()
            while closed = 0 && peek () = 0xE do
                at <- at + 1
                let right = compared ()
                left <- if left <> 0 && right <> 0 then 1 else 0
            left
        and compared () =
            let mutable left = value ()
            while closed = 0 && peek () >= 0x8 && peek () <= 0xD do
                let operation = peek ()
                at <- at + 1
                let right = value ()
                let holds =
                    match operation with
                    | 0x8 -> left > right
                    | 0x9 -> left >= right
                    | 0xA -> left < right
                    | 0xB -> left <= right
                    | 0xC -> left <> right
                    | _ -> left = right
                left <- if holds then 1 else 0
            left
        and value () =
            if opened = 0 && peek () = 0x1 then
                opened <- int tokens[at].Value
                at <- at + 1
            if opened > 0 then
                opened <- opened - 1
                let inside = either ()
                if closed = 0 && peek () = 0x2 then
                    closed <- int tokens[at].Value
                    at <- at + 1
                if closed = 0 then failwith "A bracket is left open"
                closed <- closed - 1
                inside
            else
                let token = tokens[at]
                at <- at + 1
                match token.Operation with
                | 0x10 -> if value () = 0 then 1 else 0
                | 0x11 -> int token.Value
                | 0x13 -> if token.Value = JobVariable then job else 0
                | 0x14 -> 1
                | 0x15 -> 0
                | other -> failwith $"Operation {other}"
        try either () <> 0 && at = tokens.Length
        with _ -> false
        
    let private conditionAt (b: byte[]) (trackStart: int) : int -> bool =
        match i32 b (trackStart + 20) with
        | 0 -> fun _ -> true
        | offset ->
            let start = trackStart + 8 + offset
            let count = i32 b (start + 4)
            let tokens = Array.init count (fun i ->
                {
                    Operation = i32 b (start + 8 + 12 * i)
                    Value = BitConverter.ToUInt32(b, start + 12 + 12 * i)
                }
            )
            meets tokens
            
        
    type private RawEntry =
        {
            Magic   : string
            Start   : int
            Size    : int
            Id      : int
        }
        
    let parseAt (bytes: byte[]) (start: int) : TmbFile =
        if start < 0 || bytes.Length < start + 12 || Encoding.ASCII.GetString(bytes, start, 4) <> "TMLB" then
            invalidArg (nameof bytes) "Not a valid TMLB timeline."
        let stop = min bytes.Length (start + max 12 (i32 bytes (start + 4)))
        
        let entries =
            let mutable pos = start + 12
            [
                while pos + 8 <= stop && Char.IsLetterOrDigit(char bytes[pos]) && i32 bytes (pos + 4) >= 8 && pos + i32 bytes (pos + 4) <= stop do
                    let size = i32 bytes (pos + 4)
                    yield
                        {
                            Magic = Encoding.ASCII.GetString(bytes, pos, 4)
                            Start = pos
                            Size = size
                            Id = if size >= 10 then i16 bytes (pos + 8) else -1
                        }
                    pos <- pos + size
            ]
        let byId =
            entries
            |> List.filter (fun e -> e.Id >= 0)
            |> List.map (fun e -> e.Id, e)
            |> dict
            
        let facialKey =
            entries
            |> List.tryFind (fun e -> e.Magic = "TMPP" && e.Size >= 12)
            |> Option.map (fun e -> cstr bytes (e.Start + 8 + i32 bytes (e.Start + 8)))
            |> Option.filter (fun s -> s <> String.Empty)
            
        let animationAt (e: RawEntry) (trackTime: int) =
            if e.Magic = "C010" && e.Size >= 0x28 then
                Some
                    {
                        EntryTime = i16 bytes (e.Start + 10)
                        TrackTime = trackTime
                        Duration = i32 bytes (e.Start + 12)
                        StartFrame = f32 bytes (e.Start + 24)
                        EndFrame = f32 bytes (e.Start + 28)
                        ClipName = cstr bytes (e.Start + 8 + i32 bytes (e.Start + 32))
                        Flags = i32 bytes (e.Start + 20)
                    }
            else None
            
        let weaponAt (e: RawEntry) (trackTime: int) (applies: int -> bool) =
            let cue hand change =
                Some {
                    Frame = trackTime + i16 bytes (e.Start + 10)
                    Hand = hand
                    Change = change
                    Applies = applies
                }
            match e.Magic with
            | "C014" when e.Size >= 28 && i32 bytes (e.Start + 20) <= 1 ->
                cue (i32 bytes (e.Start + 24)) (Moves (i32 bytes (e.Start + 20) = 1))
            | "C015" when e.Size >= 28 && i32 bytes (e.Start + 20) <= 1 ->
                cue (i32 bytes (e.Start + 24)) (Resizes (i32 bytes (e.Start + 20) = 1, i32 bytes (e.Start + 12)))
            | "C031" when e.Size >= 24 ->
                cue (i16 bytes (e.Start + 22)) (Plays (i16 bytes (e.Start + 20)))
            | _ -> None
            
        let ownClip =
            entries
            |> List.tryFind (fun e -> e.Magic = "C009" && e.Size >= 24)
            |> Option.map (fun e -> cstr bytes (e.Start + 8 + i32 bytes (e.Start + 20)))
            |> Option.filter (fun s -> s <> String.Empty)
            
        let animations =
            [
                for tmal in entries |> List.filter (fun e -> e.Magic = "TMAL") do
                    let actorIds = idList bytes tmal.Start (i32 bytes (tmal.Start + 8)) (i32 bytes (tmal.Start + 12))
                    for actorId in actorIds do
                        match byId.TryGetValue actorId with
                        | true, actor when actor.Magic = "TMAC" && actor.Size >= 28 ->
                            let trackIds = idList bytes actor.Start (i32 bytes (actor.Start + 20)) (i32 bytes (actor.Start + 24))
                            for trackId in trackIds do
                                match byId.TryGetValue trackId with
                                | true, track when track.Magic = "TMTR" && track.Size >= 20 ->
                                    let trackTime = i16 bytes (track.Start + 10)
                                    let applies = if track.Size >= 24 then conditionAt bytes track.Start else fun _ -> true
                                    let entryIds = idList bytes track.Start (i32 bytes (track.Start + 12)) (i32 bytes (track.Start + 16))
                                    for entryId in entryIds do
                                        match byId.TryGetValue entryId with
                                        | true, entry -> yield animationAt entry trackTime, weaponAt entry trackTime applies
                                        | _ -> ()
                                | _ -> ()
                        | _ -> ()
            ]
        {
            FacialKey = facialKey
            Animations = List.choose fst animations
            OwnClip = ownClip
            Weapons = List.choose snd animations
        }
        
    let parse (bytes: byte[]) : TmbFile = parseAt bytes 0
    
    let embedded (footer: byte[]) : TmbFile list =
        let starts = ResizeArray<int>()
        let mutable i = 0
        while i + 12 <= footer.Length do
            if footer[i] = byte 'T' && footer[i + 1] = byte 'M' && footer[i + 2] = byte 'L' && footer[i + 3] = byte 'B' then
                starts.Add i
                i <- i + max 12 (i32 footer (i + 4))
            else i <- i + 1
        [
            for s in starts do
                match (try Some (parseAt footer s) with _ -> None) with
                | Some t -> yield t
                | None -> ()
        ]