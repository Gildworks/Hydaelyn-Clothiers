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
        
    type TmbFile =
        {
            FacialKey       : string option
            Animations      : TmbAnimation list
            OwnClip         : string option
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
                                    let entryIds = idList bytes track.Start (i32 bytes (track.Start + 12)) (i32 bytes (track.Start + 16))
                                    for entryId in entryIds do
                                        match byId.TryGetValue entryId with
                                        | true, entry ->
                                            match animationAt entry trackTime with
                                            | Some anim -> yield anim
                                            | None -> ()
                                        | _ -> ()
                                | _ -> ()
                        | _ -> ()
            ]
        {
            FacialKey = facialKey
            Animations = animations
            OwnClip = ownClip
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