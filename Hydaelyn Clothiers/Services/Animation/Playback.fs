namespace Hydaelyn_Clothiers.Services.Animation

open HCAnim

open System
open System.Collections.Generic
open System.Diagnostics
open System.Numerics

open xivModdingFramework.Models.DataContainers

module Playback =
    
    type private Layer =
        {
            Baked : BakedAnimation
            Map   : int[]
        }
        
    type private Cue =
        {
            Cue     : FaceCue
            Layer   : Layer
        }
        
    type private Segment =
        {
            Body    : Layer
            Faces   : Cue list
            BlendIn : float32
            Start   : float32
        }
        
    type Body =
        private {
            RestTrs     : BoneTransform[]
            InverseRest : Matrix4x4[]
            Parents     : int[]
            Index       : Dictionary<string, int>
        }
        
    type Bound =
        private {
            Skeleton    : Body
            Set         : AnimationSet
            Segments    : Segment[]
            Under       : Layer option
            Blink       : Layer option
            Arms        : Layer option
        }
        
    type From =
        | Nowhere
        | Pose of BoneTransform[]
        | Playing of Bound * float32
        
    let private decompose (m: Matrix4x4) : BoneTransform =
        let mutable s = Vector3.One
        let mutable r = Quaternion.Identity
        let mutable t = Vector3.Zero
        if Matrix4x4.Decompose(m, &s, &r, &t) then
            {
                Translation = t
                Rotation = r
                Scale = s
            }
        else
            {
                Translation = Vector3(m.M41, m.M42, m.M43)
                Rotation = Quaternion.Identity
                Scale = Vector3.One
            }
            
    let body (skeleton: SkeletonData list) (restWorlds: Matrix4x4[]) : Body =
        let bones = Array.ofList skeleton
        let indexOfNumber = Dictionary<int, int>()
        bones |> Array.iteri (fun i  b -> indexOfNumber[b.BoneNumber] <- i)
        let index = Dictionary<string, int>()
        bones |> Array.iteri(fun i b -> index.TryAdd(b.BoneName, i) |> ignore)
        {
            RestTrs =
                bones |> Array.map (fun b ->
                    let m = b.PoseMatrix
                    Matrix4x4(
                        m[0], m[1], m[2], m[3],
                        m[4], m[5], m[6], m[7],
                        m[8], m[9], m[10], m[11],
                        m[12], m[13], m[14], m[15]
                    )
                    |> Matrix4x4.Transpose
                    |> decompose
                )
            InverseRest =
                Array.init bones.Length (fun i ->
                    if i < restWorlds.Length then
                        match Matrix4x4.Invert restWorlds[i] with
                        | true, inverse -> inverse
                        | _ -> Matrix4x4.Identity
                    else Matrix4x4.Identity
                )
            Parents =
                bones |> Array.mapi (fun i b ->
                    match indexOfNumber.TryGetValue b.BoneParent with
                    | true, p when p < i -> p
                    | _ -> -1
                )
            Index = index
        }
        
    let bind (skeleton: Body) (set: AnimationSet) : Bound =
        let mapOf (baked: BakedAnimation) (exclude: int[] option) =
            let map = Array.create skeleton.Parents.Length -1
            baked.BoneNames |> Array.iteri (fun j name ->
                match skeleton.Index.TryGetValue name with
                | true, i when exclude |> Option.forall (fun taken -> taken[i] < 0) -> map[i] <- j
                | _ -> ()
            )
            map
        let layer (exclude: int[] option) (baked: BakedAnimation) =
            {
                Baked = baked
                Map = mapOf baked exclude
            }
        let loop = layer None set.Loop.Clip
        let segment (start: float32) (part: Part) (body: Layer) =
            {
                Body = body
                Faces = part.Faces |> List.map (fun c ->
                    {
                        Cue = c
                        Layer = layer (Some loop.Map) c.Clip
                    }
                )
                BlendIn = part.BlendIn
                Start = start
            }
        let leads = List.choose id [ set.Leaving; set.Intro ]
        let starts = leads |> List.scan (fun at part -> at + part.Clip.Duration) 0.0f
        {
            Skeleton = skeleton
            Set = set
            Segments =
                [|
                    for part, start in Seq.zip leads starts do yield segment start part (layer None part.Clip)
                    yield segment (List.last starts) set.Loop loop
                |]
            Under = set.Under |> Option.map (layer None)
            Blink = set.Blink |> Option.map (layer (Some loop.Map))
            Arms = set.Switch |> Option.bind _.Body |> Option.map (layer None)
        }
        
    let loopStart (bound: Bound) = bound.Segments[bound.Segments.Length - 1].Start
    let loopClip (bound: Bound) = bound.Set.Loop.Clip.ClipName
    let loopLength (bound: Bound) = bound.Set.Loop.Clip.Duration
    let settled (bound: Bound) : Bound =
        let set =
            {
                bound.Set with
                    Leaving = None
                    Switch = None
            }
        bind bound.Skeleton set
    
    let private sample (baked: BakedAnimation) (time: float32) (loops: bool) : BoneTransform[] =
        let d = baked.Duration
        let t =
            if d <= 0.0f then 0.0f
            elif loops then (let m = time % d in if m < 0.0f then m + d else m)
            else Math.Clamp(time, 0.0f, d)
        let exact = t / baked.SecondsPerFrame
        let f0 = Math.Clamp(int exact, 0, max 0 (baked.FrameCount - 2))
        let f1 = min (f0 + 1) (baked.FrameCount - 1)
        let alpha = Math.Clamp(exact - float32 f0, 0.0f, 1.0f)
        let a = baked.LocalFrames[f0]
        let b = baked.LocalFrames[f1]
        Array.init a.Length (fun i ->
            {
                Translation = Vector3.Lerp(a[i].Translation, b[i].Translation, alpha)
                Rotation = Quaternion.Slerp(a[i].Rotation, b[i].Rotation, alpha)
                Scale = Vector3.Lerp(a[i].Scale, b[i].Scale, alpha)
            }
        )
        
    // Blink handling
    let mutable blinkGapMin = 2.0f
    let mutable blinkGapMax = 5.0f
    
    let private hash01 (n: int) : float32 =
        let mutable x = uint32 n * 2654435761u
        x <- x ^^^ (x >>> 15)
        x <- x * 2246822519u
        x <- x ^^^ (x >>> 13)
        x <- x * 3266489917u
        x <- x ^^^ ( x >>> 16)
        float32 (x % 100000u) / 100000.0f
        
    let private blinkPhase (time: float32) (duration: float32) : float32 option =
        if duration <= 0.0f || time < 0.0f then None else
        let mutable start = 0.0f
        let mutable index = 0
        let mutable result = None
        let mutable searching = true
        while searching do
            let next = start + blinkGapMin + (blinkGapMax - blinkGapMin) * hash01 index
            if time < next then
                let phase = time - start
                result <- if phase < duration then Some phase else None
                searching <- false
            else
                start <- next
                index <- index + 1
                if index > 1000000 then searching <- false
        result
        
    
    // Faces, since those have SEPARATE animations nowadays
    let private weightOf (cue: FaceCue) (all: FaceCue list) (t: float32) (pass: int) (duration: float32) (loops: bool) : float32 =
        let frame = 1.0f/30.0f
        let into (x: float32) = if cue.EaseIn <= 0.0f then 1.0f else min 1.0f (x/cue.EaseIn)
        let fade (x: float32) =
            if x < 0.0f then 0.0f
            elif x < cue.Length then into x
            elif cue.EaseOut <= 0.0f then 0.0f
            else into cue.Length * max 0.0f (1.0f - (x - cue.Length)/cue.EaseOut)
        let carried =
            loops && pass > 0 && cue.Start <= frame && all |> List.exists (fun other ->
                obj.ReferenceEquals(other.Clip, cue.Clip) && other.Start + other.Length >= duration - frame
            )
        if carried then (if t - cue.Start < cue.Length then 1.0f else fade (t - cue.Start))
        else
            let now = fade (t - cue.Start)
            let spill = if loops && pass > 0 then fade (t + duration - cue.Start) else 0.0f
            max now spill
            
    
    // Poses
    let private eased (x: float32) : float32 =
        let x = Math.Clamp(x, 0.0f, 1.0f)
        x*x*(3.0f - 2.0f * x)
        
    let private between (a: BoneTransform) (b: BoneTransform) (weight: float32) : BoneTransform =
        {
            Translation = Vector3.Lerp(a.Translation, b.Translation, weight)
            Rotation = Quaternion.Slerp(a.Rotation, b.Rotation, weight)
            Scale = Vector3.Lerp(a.Scale, b.Scale, weight)
        }
        
    let private fromLayer (rest: BoneTransform[]) (layer: Layer) (pose: BoneTransform[]) (i: int) : BoneTransform voption =
        let j = layer.Map[i]
        if j >= 0 && j < pose.Length && j < layer.Baked.ReferenceLocalPose.Length then
            let source, anim, target = layer.Baked.ReferenceLocalPose[j], pose[j], rest[i]
            ValueSome
                {
                    Rotation = target.Rotation * (Quaternion.Inverse source.Rotation * anim.Rotation) |> Quaternion.Normalize
                    Translation = target.Translation + (anim.Translation - source.Translation)
                    Scale = anim.Scale
                }
        else ValueNone
        
    let private moves (layer: Layer) (i: int) : bool =
        let j = layer.Map[i]
        j >= 0 && (j >= layer.Baked.AnimatedBones.Length || layer.Baked.AnimatedBones[j])
        
    let private segmentPose (bound: Bound) (segment: Segment) (t: float32) (pass: int) (loops: bool) (time: float32) : BoneTransform[] =
        let rest = bound.Skeleton.RestTrs
        let duration = segment.Body.Baked.Duration
        let bodyPose = sample segment.Body.Baked t false
        let underPose = bound.Under |> Option.map (fun l -> struct (l, sample l.Baked time true))
        let all = segment.Faces |> List.map _.Cue
        let faces =
            segment.Faces |> List.choose(fun c ->
                let w = weightOf c.Cue all t pass duration loops
                if w > 0.0f then Some (c, w, sample c.Layer.Baked (t - c.Cue.Start) false) else None
            )
        let blinkPose =
            if faces |> List.exists (fun (c, _, _) -> not c.Cue.BlinkEnabled) then None else
            bound.Blink |> Option.bind (fun l ->
                blinkPhase time l.Baked.Duration |> Option.map (fun phase -> struct (l, sample l.Baked phase false))
            )
        let addOnto (under: BoneTransform) (layer: Layer) (pose: BoneTransform[]) (i: int) (weight: float32) : BoneTransform =
            let j = layer.Map[i]
            if j >= 0 && j < pose.Length && j < layer.Baked.ReferenceLocalPose.Length then
                let reference = layer.Baked.ReferenceLocalPose[j]
                let anim = pose[j]
                let turn = Quaternion.Inverse reference.Rotation * anim.Rotation |> Quaternion.Normalize
                let ratio (a: float32) (b: float32) = if abs b > 1e-6f then a/b else 1.0f
                let stretch =
                    Vector3(ratio anim.Scale.X reference.Scale.X, ratio anim.Scale.Y reference.Scale.Y, ratio anim.Scale.Z reference.Scale.Z)
                {
                    Rotation = under.Rotation * Quaternion.Slerp(Quaternion.Identity, turn, weight) |> Quaternion.Normalize
                    Translation = under.Translation + (anim.Translation - reference.Translation) * weight
                    Scale = under.Scale * Vector3.Lerp(Vector3.One, stretch, weight)
                }
            else under
            
        Array.init rest.Length (fun i ->
            let byBody =
                match underPose with
                | Some (struct (under, pose)) when segment.Body.Map[i] >= 0 && not (moves segment.Body i) -> fromLayer rest under pose i
                | _ -> fromLayer rest segment.Body bodyPose i
            match byBody with
            | ValueSome trs -> trs
            | ValueNone ->
                let mutable trs = rest[i]
                for c, w, pose in faces do trs <- addOnto trs c.Layer pose i w
                match blinkPose with
                | Some (struct (l, pose)) -> addOnto trs l pose i 1.0f
                | None -> trs
        )
        
    let private placeAt (bound: Bound) (time: float32) : struct (int * float32 * int) =
        let last = bound.Segments.Length - 1
        let mutable k = last
        while k > 0 && time < bound.Segments[k].Start do k <- k - 1
        let into = time - bound.Segments[k].Start
        let duration = bound.Segments[k].Body.Baked.Duration
        if k = last && duration > 0.0f then
            let pass = max 0 (int (floor (into/duration)))
            struct (k, into - float32 pass * duration, pass)
        else struct (k, into, 0)
        
    let private underWay (bound: Bound) (time: float32) : bool =
        time >= bound.Segments[0].BlendIn
        && (match bound.Set.Switch with
            | Some s -> time >= s.Length + s.Ease
            | None -> true
        )
        
    let rec locals (bound: Bound) (from: From) (switching: bool) (time: float32) : BoneTransform[] =
        let struct (k, t, pass) = placeAt bound time
        let last = bound.Segments.Length - 1
        let segment = bound.Segments[k]
        let own = segmentPose bound segment t pass (k = last) time
        let blendIn = if pass > 0 then bound.Set.Again else segment.BlendIn
        let under =
            if t >= blendIn then None
            elif pass > 0 then Some (segmentPose bound segment segment.Body.Baked.Duration (pass - 1) true time)
            elif k > 0 then
                let previous = bound.Segments[k - 1]
                Some (segmentPose bound previous previous.Body.Baked.Duration 0 false time)
            else
                match from with
                | Nowhere -> None
                | Pose pose when pose.Length = own.Length -> Some pose
                | Pose _ -> None
                | Playing (before, at) -> Some (locals before Nowhere false (at + time))
        let pose =
            match under with
            | Some under -> Array.map2 (fun a b -> between a b (eased (t/blendIn))) under own
            | None -> own
        match bound.Arms, bound.Set.Switch with
        | Some arms, Some switch when switching && time < switch.Length + switch.Ease ->
            let weight =  min (eased (if switch.Ease > 0.0f then time/switch.Ease else 1.0f)) (1.0f - eased (if switch.Ease > 0.0f then (time - switch.Length)/switch.Ease else 0.0f))
            let armsPose = sample arms.Baked time false
            Array.mapi (fun i trs ->
                if not (moves arms i) then trs else
                match fromLayer bound.Skeleton.RestTrs arms armsPose i with
                | ValueSome over -> between trs over weight
                | ValueNone -> trs
            ) pose
        | _ -> pose
        
    let leaving (bound: Bound) (from: From) (switching: bool) (time: float32) : From =
        if underWay bound time then Playing (bound, time) else Pose (locals bound from switching time)
        
    
    // A single frame
    type Posed =
        {
            Palette     : Matrix4x4[]
            Worlds      : Matrix4x4[]
            Names       : IReadOnlyDictionary<string, int>
        }
        member this.BoneAt (name: string) : Matrix4x4 option =
            match this.Names.TryGetValue name with
            | true, i -> Some this.Worlds[i]
            | _ -> None
            
    let rest (body: Body) : BoneTransform[] = body.RestTrs
    
    let pose (body: Body) (locals: BoneTransform[]) (height: float32) : Posed =
        let count = body.Parents.Length
        let world = Array.zeroCreate<Matrix4x4> count
        for i in 0 .. count - 1 do
            let trs = locals[i]
            let local =
                Matrix4x4.CreateScale trs.Scale * Matrix4x4.CreateFromQuaternion trs.Rotation * Matrix4x4.CreateTranslation(trs.Translation*height)
            let parent = body.Parents[i]
            world[i] <- if parent >= 0 then local * world[parent] else local
        {
            Palette =
                Array.init count (fun i ->
                    let mutable inverse = body.InverseRest[i]
                    inverse.M41 <- inverse.M41 * height
                    inverse.M42 <- inverse.M42 * height
                    inverse.M43 <- inverse.M43 * height
                    inverse * world[i]
                )
            Worlds = world
            Names = body.Index
        }
        
    // Now for the weapons
    let private unfolding : float32 = 2.0f
    
    let private follow (start: HandPose) (events: WeaponEvent list) (time: float32) : HandPose =
        let mutable drawn = start.Drawn
        let mutable row = start.Row
        let mutable since = -start.Age
        let mutable first, size, began, takes = start.Size, start.Size, 0.0f, 0.0f
        let on (first: float32) (size: float32) (began: float32) (takes: float32) (t: float32) =
            if takes <= 0.0f then size else first + (size - first) * Math.Clamp((t - began)/takes, 0.0f, 1.0f)
        for e in events do
            if e.At <= time then
                match e.Change with
                | TmbFormat.Moves inHand -> drawn <- inHand
                | TmbFormat.Resizes (inHand, frames) ->
                    first <- on first size began takes e.At
                    size <- if inHand then 1.0f else 0.0f
                    began <- e.At
                    takes <- float32 frames/30.0f
                | TmbFormat.Plays next ->
                    row <- next
                    since <- e.At
        {
            Drawn = drawn
            Size = on first size began takes time
            Row = row
            Age = time - since
        }
        
    let hands (bound: Bound) (start: HandPose[]) (time: float32) : HandPose[] =
        let set = bound.Set
        let struct (k, t, pass) = placeAt bound time
        let looping = k = bound.Segments.Length - 1
        Array.init 2 (fun hand ->
            let events = set.Events |> List.filter (fun e -> e.Hand = hand)
            let firstMove = events |> List.tryPick (fun e ->
                match e.Change with
                | TmbFormat.Moves drawn -> Some drawn
                | _ -> None
            )
            match firstMove, set.Switch with
            | Some drawn, _ -> follow (WeaponMotion.resting (not drawn)) (if looping then events else []) t
            | None, Some switch when start[hand].Drawn <> set.Drawn && time < switch.Length + unfolding ->
                let own = if pass > 0 then [] else events |> List.map (fun e ->
                            { e with
                                At = e.At + loopStart bound
                            }
                )
                follow start[hand] (own @ List.filter (fun e -> e.Hand = hand) switch.Events |> List.sortBy _.At) time
            | _ -> follow (WeaponMotion.resting set.Drawn) (if looping then events else []) t
        )
        
    let settledHands (bound: Bound) : HandPose[] = Array.create 2 (WeaponMotion.resting bound.Set.Drawn)
    let switches (bound: Bound) (start: HandPose[]) : bool =
        bound.Set.Switch.IsSome && start |> Array.exists (fun hand -> hand.Drawn <> bound.Set.Drawn)
        

// Playback clock
type Transport() =
    let clock : Stopwatch = Stopwatch()
    let mutable baseTime : float32 = 0.0f
    
    member _.Now : float32 = baseTime + float32 clock.Elapsed.TotalSeconds
    member this.IsPaused : bool = not clock.IsRunning
    member _.Restart(paused: bool) : unit =
        baseTime <- 0.0f
        if paused then clock.Reset() else clock.Restart()
    member this.Pause() : unit =
        if clock.IsRunning then
            baseTime <- this.Now
            clock.Reset()
    member _.Resume() : unit =
        if not clock.IsRunning then clock.Start()
    member this.Step(frames: int) : unit =
        this.Pause()
        baseTime <- max 0.0f (baseTime + float32 frames/30.0f)