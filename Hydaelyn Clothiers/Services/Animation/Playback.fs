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
        
    type Bound =
        private {
            Intro       : Layer option
            Loop        : Layer
            Under       : Layer option
            IntroFaces  : Cue list
            LoopFaces   : Cue list
            Blink       : Layer option
            LocalRest   : Matrix4x4[]
            RestTrs     : BoneTransform[]
            InverseRest : Matrix4x4[]
            Parents     : int[]
        }
        member this.BoneCount = this.Parents.Length

        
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
        
    let bind (skeleton: SkeletonData list) (restWorlds: Matrix4x4[]) (set: AnimationSet) : Bound =
        let bones = Array.ofList skeleton
        let indexOfNumber = Dictionary<int, int>()
        bones |> Array.iteri (fun i b -> indexOfNumber[b.BoneNumber] <- i)
        let parents =
            bones |> Array.mapi (fun i b ->
                match indexOfNumber.TryGetValue b.BoneParent with
                | true, p when p < i -> p
                | _ -> -1
            )
        let localRest =
            bones |> Array.map (fun b ->
                let m = b.PoseMatrix
                Matrix4x4(m[0], m[1], m[2], m[3],
                          m[4], m[5], m[6], m[7],
                          m[8], m[9], m[10], m[11],
                          m[12], m[13], m[14], m[15])
                |> Matrix4x4.Transpose
            )
        let inverseRest =
            Array.init bones.Length (fun i ->
                if i < restWorlds.Length then
                    match Matrix4x4.Invert restWorlds[i] with
                    | true, inverse -> inverse
                    | _ -> Matrix4x4.Identity
                else Matrix4x4.Identity
            )
        let mapOf (baked: BakedAnimation) (exclude: int[] option) =
            let index = Dictionary<string, int>()
            baked.BoneNames |> Array.iteri(fun i n -> index[n] <- i)
            bones |> Array.mapi(fun i b ->
                match exclude with
                | Some taken when taken[i] >= 0 -> -1
                | _ ->
                    match index.TryGetValue b.BoneName with
                    | true, j -> j
                    | _ -> -1
            )
        let loop =
            {
                Baked = set.Loop
                Map = mapOf set.Loop None
            }
        let layer (baked: BakedAnimation option) (exclude: int[] option) =
            baked |> Option.map(fun b ->
                {
                    Baked = b
                    Map = mapOf b exclude
                }
            )
        let cues (faces: FaceCue list) =
            faces |> List.map(fun c ->
                {
                    Cue = c
                    Layer =
                        {
                            Baked = c.Clip
                            Map = mapOf c.Clip (Some loop.Map)
                        }
                }
            )
        {
            Intro = layer set.Intro None
            Loop = loop
            Under = layer set.Under None
            IntroFaces = cues set.IntroFaces
            LoopFaces = cues set.LoopFaces
            Blink = layer set.Blink (Some loop.Map)
            LocalRest = localRest
            RestTrs = localRest |> Array.map decompose
            InverseRest = inverseRest
            Parents = parents
        }
        
    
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