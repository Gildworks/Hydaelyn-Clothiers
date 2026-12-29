namespace Hydaelyn_Clothiers.Services.Animation

open AnimationSources

open HCAnim

open Hydaelyn_Clothiers.Services
open Hydaelyn_Clothiers.Services.Models

open MathNet.Numerics.Providers.LinearAlgebra
open Serilog

open System
open System.Collections.Concurrent
open System.Collections.Generic
open System.Numerics
open System.Threading.Tasks

open xivModdingFramework.Exd.Enums
open xivModdingFramework.Exd.FileTypes
open xivModdingFramework.General.Enums

[<Struct>]
type HandPose =
    {
        Drawn   : bool
        Size    : float32
        Row     : int
        Age     : float32
    }
    
    
module WeaponMotion =
    
    [<Literal>]
    let BattleIdle = 1
    [<Literal>]
    let NormalIdle = 2
    [<Literal>]
    let Active = 6
    [<Literal>]
    let Inactive = 7
    
    let resting (drawn: bool) : HandPose =
        {
            Drawn = drawn
            Size = (if drawn then 1.0f else 0.0f)
            Row = (if drawn then BattleIdle else NormalIdle)
            Age = 0.0f
        }
        
    let private skeletonOf (id: int) = $"chara/weapon/w{id:D4}/skeleton/base/b0001/skl_w{id:D4}b0001.sklb"
    let private papOf (id: int) = $"chara/weapon/w{id:D4}/animation/a0001/wp_common/resident/weapon.pap"
    
    let private rows =
        AsyncCache<Map<int, string * int>>(fun () ->
            async {
                try
                    let! sheet = Ex().ReadExData(XivEx.weapontimeline) |> Async.AwaitTask
                    return
                        sheet
                        |> Seq.choose (fun kv ->
                            match kv.Value.GetColumn 0 with
                            | :? string as key when key <> String.Empty -> Some (kv.Key, (key, max 0 (Convert.ToInt32(kv.Value.GetColumn 1))))
                            | _ -> None
                        )
                        |> Map.ofSeq
                with ex ->
                    Log.Error(ex, "The weapon timeline couldn't be read, don't expect animation for them.")
                    return Map.empty
            }
        )
        
    type private Clip =
        {
            Baked   : BakedAnimation option
            Next    : int
        }
        
    let private clips = ConcurrentDictionary<struct (int * int), Lazy<Task<Clip>>>()
    
    let private load (weaponId: int) (row: int) : Async<Clip> =
        async {
            let! rows = rows.Get()
            match rows.TryFind row with
            | None -> return {
                    Baked = None
                    Next = 0
                }
            | Some (key, next) ->
                let skeleton, pap = skeletonOf weaponId, papOf weaponId
                if not (exists skeleton && exists pap) then return {
                    Baked = None
                    Next = next
                } else
                    let carried = clipsIn pap
                    let scheduled =
                        timeline key |> Option.bind (fun t -> t.Animations |> List.tryFind (fun a -> Array.contains a.ClipName carried))
                    match scheduled with
                    | None -> return {
                            Baked = None
                            Next = next
                        }
                    | Some clip ->
                        let! baked = AnimationBaking.bake {
                            Skeleton = skeleton
                            Pap = pap
                            Clip = Named clip.ClipName
                        }
                        return {
                            Baked = baked |> Option.filter (fun b -> b.FrameCount > 0)
                            Next = next
                        }
        }
        
    let private clip (weaponId: int) (row: int) : Task<Clip> =
        clips.GetOrAdd(struct (weaponId, row), fun _ ->
            lazy (
                async {
                    try return! load weaponId row
                    with ex ->
                        Log.Warning("Weapon w{Id:D4} cannot play row {Row}: {Message}", weaponId, row, ex.Message)
                        return {
                            Baked = None
                            Next = 0
                        }
                }
                |> Async.StartAsTask
            )
        ).Value
        
    let prepare (weaponId: int) (wanted: int list) : Async<unit> =
        let rec along (seen: int list) (row: int) =
            async {
                if row > 0 && not (List.contains row seen) then
                    let! loaded = clip weaponId row |> Async.AwaitTask
                    do! along (row :: seen) loaded.Next
            }
        wanted |> List.distinct |> List.map (along []) |> Async.Parallel |> Async.Ignore
        
    
    type Rig =
        private {
            Weapon      : int
            Bones       : string[]
            Parents     : int16[]
            Undo        : Matrix4x4[]
            Held        : WeaponAttach.Placement option
            Stowed      : WeaponAttach.Placement option
        }
        
    let private worlds (locals: BoneTransform[]) (parents: int16[]) : Matrix4x4[] =
        let world = Array.create locals.Length Matrix4x4.Identity
        let isDone = Array.zeroCreate<bool> locals.Length
        let rec at (i: int) (depth: int) : Matrix4x4 =
            if isDone[i] then world[i]
            else
                let local = locals[i].ToMatrix()
                let parent = int parents[i]
                let m =
                    if parent >= 0 && parent < locals.Length && parent <> i && depth < locals.Length
                    then local * at parent (depth + 1)
                    else local
                world[i] <- m
                isDone[i] <- true
                m
        for i in 0 .. locals.Length - 1 do at i 0 |> ignore
        world
        
    let rig (race: XivRace) (weaponId: int) (hand: int) : Async<Rig option> =
        async {
            let held = WeaponAttach.placement race weaponId hand WeaponAttach.drawn
            let stowed = WeaponAttach.placement race weaponId hand WeaponAttach.stowed
            if held.IsNone && stowed.IsNone then return None else
            do! prepare weaponId [ BattleIdle; NormalIdle; Active; Inactive ]
            let known =
                [ BattleIdle; NormalIdle; Active; Inactive ]
                |> List.tryPick (fun row -> (clip weaponId row).Result.Baked)
            let undo =
                known
                |> Option.map (fun b ->
                    worlds b.ReferenceLocalPose b.ParentIndices
                    |> Array.map (fun m ->
                        match Matrix4x4.Invert m with
                        | true, inverse -> inverse
                        | _ -> Matrix4x4.Identity
                    )
                )
            return
                Some {
                    Weapon = weaponId
                    Bones = known |> Option.map _.BoneNames |> Option.defaultValue [||]
                    Parents = known |> Option.map _.ParentIndices |> Option.defaultValue [||]
                    Undo = undo |> Option.defaultValue [||]
                    Held = held
                    Stowed = stowed
                }
        }
        
    let bones (rig: Rig) : IReadOnlyDictionary<string, int> =
        let index = Dictionary<string, int>()
        rig.Bones |> Array.iteri (fun i name -> index[name] <- i)
        index
        
    let apart (rigOf: int -> Rig option) (hands: HandPose[]) : HandPose[] =
        match rigOf 0 |> Option.bind _.Held, rigOf 1 |> Option.bind _.Held with
        | Some main, Some off when main.Bone = off.Bone && hands[0].Drawn -> [| hands[0]; resting false |]
        | _ -> hands
        
    let private playing (weaponId: int) (row: int) (age: float32) : struct (BakedAnimation * float32) voption =
        let mutable row = row
        let mutable age = age
        let mutable result = ValueNone
        let mutable steps = 0
        while row > 0 && steps < 4 && result.IsNone do
            steps <- steps + 1
            let task = clip weaponId row
            if not task.IsCompletedSuccessfully then row <- 0
            else
                match task.Result with
                | {Baked = Some baked; Next = next} when next = 0 || age <= baked.Duration -> result <- ValueSome (struct (baked, age))
                | {Baked = Some baked; Next = next} ->
                    age <- age - baked.Duration
                    row <- next
                | { Next = next } -> row <- next
        result
        
    let private poseAt (baked: BakedAnimation) (time: float32) : BoneTransform[] =
        let exact = Math.Clamp(time, 0.0f, baked.Duration) / max 1e-6f baked.SecondsPerFrame
        let first = Math.Clamp(int exact, 0, baked.FrameCount - 1)
        let second = min (first + 1) (baked.FrameCount - 1)
        let part = Math.Clamp(exact - float32 first, 0.0f, 1.0f)
        if part = 0.0f || first = second then baked.LocalFrames[first]
        else
            Array.map2 (fun (a: BoneTransform) (b: BoneTransform) ->
                {
                    Translation = Vector3.Lerp(a.Translation, b.Translation, part)
                    Rotation = Quaternion.Slerp(a.Rotation, b.Rotation, part)
                    Scale = Vector3.Lerp(a.Scale, b.Scale, part)
                }
            ) baked.LocalFrames[first] baked.LocalFrames[second]
            
    let hangsFrom (rig: Rig) : string list =
        [
            rig.Held
            rig.Stowed
        ]
        |> List.choose Option.map _.Bone |> List.distinct
                        
    let palette (rig: Rig) (hand: HandPose) (height: float32) (boneAt: string -> Matrix4x4 option) : Matrix4x4[] option =
        match (if hand.Drawn then rig.Held else rig.Stowed) with
        | None -> None
        | Some place ->
            match boneAt place.Bone with
            | None -> None
            | Some bone ->
                let from = rig.Stowed |> Option.map _.Scale |> Option.defaultValue place.Scale
                let until = rig.Held |> Option.map _.Scale |> Option.defaultValue place.Scale
                let scale = (from + (until - from) * hand.Size) * height
                let hung = Matrix4x4.CreateScale scale * place.Turn * Matrix4x4.CreateTranslation(place.Offset * height) * bone
                match playing rig.Weapon hand.Row hand.Age with
                | ValueSome (struct (baked, time)) when rig.Bones.Length > 0 && baked.BoneNames.Length = rig.Bones.Length ->
                    let posed = worlds (poseAt baked time) rig.Parents
                    Some (Array.map2 (fun undo pose -> undo * pose * hung) rig.Undo posed)
                | _ -> Some (Array.create (max 1 rig.Bones.Length) hung)