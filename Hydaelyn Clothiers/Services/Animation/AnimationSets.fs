namespace Hydaelyn_Clothiers.Services.Animation

open System
open AnimationSources
open AnimationState

open HCAnim

open xivModdingFramework.General.Enums

type FaceCue =
    {
        Clip        : BakedAnimation
        Start       : float32
        Length      : float32
        EaseIn      : float32
        EaseOut     : float32
        BlinkEnabled: bool
    }
    
type Part =
    {
        Clip    : BakedAnimation
        Faces   : FaceCue list
        BlendIn : float32
    }
    
type WeaponEvent =
    {
        At      : float32
        Hand    : int
        Change  : TmbFormat.WeaponChange
    }
    
type WeaponSwitch =
    {
        Body    : BakedAnimation option
        Length  : float32
        Ease    : float32
        Events  : WeaponEvent list
    }
    
type AnimationSet =
    {
        Leaving     : Part option
        Intro       : Part option
        Loop        : Part
        Again       : float32
        Under       : BakedAnimation option
        Blink       : BakedAnimation option
        Drawn       : bool
        Events      : WeaponEvent list
        Switch      : WeaponSwitch option
    }
    
    
module AnimationSets =
    
    type Wearer =
        {
            Race        : XivRace
            Face        : int
            MainHand    : int option
            OffHand     : int option
            Job         : int
        }
        
    type Before =
        {
            Selection   : Selection
            Clip        : string
        }
        
    type private Body =
        {
            Source  : ClipSource
            Key     : string option
        }
        
    type private Plan =
        {
            Leaving     : Body option
            Intro       : Body option
            Loop        : Body option
            LoopsItself : bool
            Under       : ClipSource option
            Expression  : string option
            Drawn       : bool
        }
        
    let private framesPerSecond = 30.0f
    let private seconds (frames: int) = float32 frames / framesPerSecond
    let private foldersOf (wearer: Wearer) = foldersFor wearer.MainHand wearer.OffHand wearer.Job
    
    let private emoteClip (wearer: Wearer) (timeline: Emotes.Timeline) : Body option =
        bodyClip wearer.Race (if timeline.Armed then foldersOf wearer else []) timeline.Key
        |> Option.map (fun source ->
            {
                Source = source
                Key = Some timeline.Key
            }
        )
    
    let canPlay (wearer: Wearer) (emote: Emotes.Emote) (slot: int) : bool =
        match Array.tryItem slot emote.Timelines |> Option.flatten with
        | Some timeline when timeline.Armed -> (emoteClip wearer timeline).IsSome
        | Some _ -> true
        | None -> false
        
    let private wayOut (wearer: Wearer) (emotes: Emotes.Emote list) (before: Before) (next: Selection) : Body option =
        match before.Selection, next with
        | EmoteSlot (id, _), EmoteSlot (other, _) when id = other -> None
        | EmoteSlot (id, slot), _ ->
            emotes
            |> List.tryFind (fun e -> e.Id = id)
            |> Option.bind (fun e ->
                Array.tryItem slot e.WayOut |> Option.flatten
                |> Option.orElseWith (fun () -> Array.tryHead e.WayOut |> Option.flatten)
            )
            |> Option.bind (emoteClip wearer)
        | _ -> None

    let private plan (wearer: Wearer) (selection: Selection) (before: Before option) : Async<Plan option> =
        async {
            let race = wearer.Race
            let! emotes =
                match selection, before with
                | EmoteSlot _, _ | _, Some { Selection = EmoteSlot _ } -> Emotes.all ()
                | _ -> async.Return []
            let only (drawn: bool) (loop: Body option) =
                {
                    Leaving = before |> Option.bind (fun b -> wayOut wearer emotes b selection)
                    Intro = None
                    Loop = loop
                    LoopsItself = true
                    Under = None
                    Expression = None
                    Drawn = drawn
                }
            let idle = idle race |> Option.map (fun source ->
                {
                    Source = source
                    Key = None
                }
            )
            let battle () =
                bodyClip race (foldersOf wearer) "battle/idle"
                |> Option.map (fun source ->
                    {
                        Source = source
                        Key = None
                    }
                )
                |> Option.orElse idle
            match selection with
            | Idle -> return Some (only false idle)
            | BattleStance -> return Some (only true (battle ()))
            | EmoteSlot (id, slot) ->
                match emotes |> List.tryFind(fun e ->
                    e.Id = id) |> Option.bind (fun e -> Array.tryItem slot e.Timelines |> Option.flatten |> Option.map (fun t -> e, t)
                ) with
                | None -> return None
                | Some (emote, timeline) ->
                    let emotePlan = { only emote.Draws (emoteClip wearer timeline) with LoopsItself = timeline.Loops }
                    match timeline.Part with
                    | _ when emotePlan.Loop.IsNone && timeline.Armed -> return Some (only true (battle ()))
                    | Emotes.Face -> return Some { only false idle with Expression = Some timeline.Key }
                    | Emotes.UpperBody -> return Some {emotePlan with Under = AnimationSources.idle race }
                    | Emotes.Body ->
                        match slot, emote.Timelines[0] with
                        | 1, Some main when not timeline.Loops && main.Loops ->
                            return Some { emotePlan with
                                            Intro = emotePlan.Loop
                                            Loop = emoteClip wearer main
                                            LoopsItself = true
                                        }
                        | _ -> return Some emotePlan
        }
        
    let private bakeOption (source: ClipSource option) : Async<BakedAnimation option> =
        match source with
        | Some s -> AnimationBaking.bake s
        | None -> async.Return None
        
    let private cuesOf (wearer: Wearer) (timeline: TmbFormat.TmbFile option) (preload: string option) (hold: bool) : Async<FaceCue list> =
        async {
            let entries =
                timeline
                |> Option.map (fun t -> t.FacialAnimations |> List.sortBy _.Start)
                |> Option.defaultValue []
            let mutable outgoing = 0
            let cues = ResizeArray<FaceCue>()
            for entry in entries do
                match namedFace wearer.Race wearer.Face entry.ClipName preload with
                | None -> ()
                | Some source ->
                    match! AnimationBaking.bake source with
                    | None -> ()
                    | Some baked ->
                        let! motion = MotionTimelines.motion entry.ClipName
                        let group = motion |> Option.map _.BlendGroup |> Option.defaultValue 0
                        let! frames = MotionTimelines.blendFrames group outgoing
                        outgoing <- group
                        cues.Add {
                            Clip = baked
                            Start = seconds entry.Start
                            Length = if hold then infinityf else seconds entry.Duration
                            EaseIn = seconds frames
                            EaseOut = seconds frames
                            BlinkEnabled = motion |> Option.map _.BlinkEnabled |> Option.defaultValue true
                        }
            return List.ofSeq cues
        }

    let private blend (incoming: string) (outgoing: string) : Async<float32> =
        async {
            let groupOf (name: string) =
                async {
                    let! motion = MotionTimelines.motion name
                    return motion |> Option.map _.BlendGroup |> Option.defaultValue 0
                }
            let! incoming = groupOf incoming
            let! outgoing = groupOf outgoing
            let! frames = MotionTimelines.blendFrames incoming outgoing
            return seconds frames
        }
        
    let private part (wearer: Wearer) (after: string) (body: Body option) : Async<Part option> =
        async {
            match body with
            | None -> return None
            | Some b ->
                match! AnimationBaking.bake b.Source with
                | None -> return None
                | Some baked ->
                    let preload = b.Key |> Option.bind timeline |> Option.bind _.FacialKey
                    let! faces = cuesOf wearer (ownTimeline b.Source) preload false
                    let! blendIn = blend baked.ClipName after
                    return Some {
                        Clip = baked
                        Faces = faces
                        BlendIn = blendIn
                    }
        }
        
    let private eventsOf (wearer: Wearer) (timeline: TmbFormat.TmbFile option) : WeaponEvent list =
        timeline
        |> Option.map _.Weapons
        |> Option.defaultValue []
        |> List.filter (fun cue -> (cue.Hand = 0 || cue.Hand = 1) && cue.Applies wearer.Job)
        |> List.map (fun cue ->
            {
                At = seconds cue.Frame
                Hand = cue.Hand
                Change = cue.Change
            }
        )
        |> List.sortBy _.At
        
    let movesWeapons (events: WeaponEvent list) : bool =
        events |> List.exists (fun e ->
            match e.Change with
            | TmbFormat.Moves _ -> true
            | _ -> false
        )
        
    let private switchTo (wearer: Wearer) (drawn: bool) : Async<WeaponSwitch> =
        async {
            let key = if drawn then "battle/battle_start" else "battle/battle_end"
            let! body = bodyClip wearer.Race (foldersOf wearer) key |> bakeOption
            let schedule = timeline key
            let! ease =
                match body with
                | Some clip -> blend clip.ClipName String.Empty
                | None -> async.Return 0.0f
            return {
                Body = body
                Length =
                    schedule
                    |> Option.bind (fun t -> List.tryHead t.BodyAnimations)
                    |> Option.map (fun a -> seconds a.Duration)
                    |> Option.defaultValue 0.0f
                Ease = ease
                Events = eventsOf wearer schedule
            }
        }
        
    let resolve (wearer: Wearer) (selection: Selection) (before: Before option) : Async<AnimationSet option> =
        async {
            match! plan wearer selection before with
            | None -> return None
            | Some p ->
                let nameOf (part: Part option) (otherwise: string) =
                    part |> Option.map _.Clip.ClipName |> Option.defaultValue otherwise
                let came = before |> Option.map _.Clip |> Option.defaultValue String.Empty
                let! leaving = part wearer came p.Leaving
                let! intro = part wearer (nameOf leaving came) p.Intro
                let! loop = part wearer (nameOf intro (nameOf leaving came)) p.Loop
                match loop with
                | None -> return None
                | Some loop ->
                    let! under = bakeOption p.Under
                    let! blink = bakeOption (blink wearer.Race wearer.Face)
                    let! expression =
                        match p.Expression with
                        | Some key ->
                            let t = timeline key
                            cuesOf wearer t (t |> Option.bind _.FacialKey) true
                        | None -> async.Return []
                    let! again = if p.LoopsItself then async.Return 0.0f else blend loop.Clip.ClipName loop.Clip.ClipName
                    let events =
                        match p.Loop with
                        | Some body -> eventsOf wearer (body.Key |> Option.bind timeline) @ eventsOf wearer (ownTimeline body.Source)
                        | None -> []
                        |> List.sortBy _.At
                    let! switch =
                        async {
                            if before.IsNone || movesWeapons events then return None
                            else
                                let! switch = switchTo wearer p.Drawn
                                return Some switch
                        }
                    let rows (hand: int) =
                        events @ (switch |> Option.map _.Events |> Option.defaultValue [])
                        |> List.choose (fun e ->
                            match e.Change with
                            | TmbFormat.Plays row when e.Hand = hand -> Some row
                            | _ -> None
                        )
                    for hand, weapon in [ 0, wearer.MainHand; 1, wearer.OffHand ] do
                        match weapon with
                        | Some id -> do! WeaponMotion.prepare id (WeaponMotion.BattleIdle :: WeaponMotion.NormalIdle :: rows hand)
                        | None -> ()
                    return Some {
                        Leaving = leaving
                        Intro = intro
                        Loop = { loop with Faces = loop.Faces @ expression }
                        Again = again
                        Under = under
                        Blink = blink
                        Drawn = p.Drawn
                        Events = events
                        Switch = switch
                    }
        }