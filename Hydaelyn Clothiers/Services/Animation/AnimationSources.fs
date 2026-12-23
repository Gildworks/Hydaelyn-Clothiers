namespace Hydaelyn_Clothiers.Services.Animation

open HCAnim

open Hydaelyn_Clothiers.Services.Models

open System
open System.Collections.Concurrent

open Serilog

open xivModdingFramework.General.Enums
open xivModdingFramework.Models.FileTypes
open xivModdingFramework.Mods
open xivModdingFramework.SqPack.FileTypes

module AnimationSources =
    
    type ClipSource =
        {
            Skeleton    : string
            Pap         : string
            Clip        : ClipName
        }
    and ClipName =
        | Named of string
        | Prefixed of string
        | First
        
    let private existsCache = ConcurrentDictionary<string, bool>()
    
    let exists (path: string) : bool =
        existsCache.GetOrAdd(path, fun p ->
            try
                let tx = ModTransaction.BeginReadonlyTransaction()
                tx.FileExists(p, true) |> Async.AwaitTask |> Async.RunSynchronously
            with _ -> false
        )
        
    let read (path: string) : byte[] option =
        try
            match Dat.ReadFile(path, true) |> Async.AwaitTask |> Async.RunSynchronously with
            | null -> None
            | d when d.Length = 0 -> None
            | d -> Some d
        with ex ->
            Log.Debug("No {Path}: {Message}", path, ex.Message)
            None
            
    let raceCodes (race: XivRace) : string list =
        race.GetRaceCode() :: (XivRaces.GetModelPriorityList(race) |> Seq.map _.GetRaceCode() |> List.ofSeq)
        |> List.distinct
        
    let private bodySkeleton (code: string) = $"chara/human/c{code}/skeleton/base/b0001/skl_c{code}b0001.sklb"
    let private bodyPap (code: string) (folder: string) (relative: string) = $"chara/human/c{code}/animation/a0001/{folder}/{relative}.pap"
    
    let private body (race: XivRace) (folder: string) (relative: string) (clip: ClipName) : ClipSource option =
        raceCodes race
        |> List.tryPick (fun code ->
            let pap = bodyPap code folder relative
            if exists pap && exists (bodySkeleton code) then
                Some {
                    Skeleton = bodySkeleton code
                    Pap = pap
                    Clip = clip
                }
            else None
        )
        
    let private timelines = ConcurrentDictionary<string, TmbFormat.TmbFile option>()
    
    let timeline (key: string) : TmbFormat.TmbFile option =
        timelines.GetOrAdd(key, fun k ->
            read $"chara/action/{k}.tmb"
            |> Option.bind (fun d ->
                try Some (TmbFormat.parse d)
                with ex ->
                    Log.Warning("Unreadable timeline {Key}: {Message}", k, ex.Message)
                    None
            )
        )
    
    let schedulesAnimation (key: string) =
        match timeline key with
        | Some t -> not t.Animations.IsEmpty
        | None -> false
        
    let bodyClip (race: XivRace) (folder: string) (key: string) : ClipSource option =
        match timeline key with
        | Some t when t.BodyAnimations.IsEmpty -> None
        | t ->
            let clip =
                t
                |> Option.bind (fun t ->
                    t.BodyAnimations
                    |> List.tryHead
                )
                |> Option.map (fun a -> Named a.ClipName)
                |> Option.defaultValue First
            match key.Split('/') with
            | [| ("normal" | "battle"); name |] -> body race folder ("resident/" + name) clip
            | _ -> body race "bt_common" key clip
            
    let idle (race: XivRace) = bodyClip race "bt_common" "normal/idle"
    
    let private motionKinds =
        lazy (
            read "chara/xls/weapontype/motion.wtd"
            |> Option.map WeaponAttach.parseKinds
            |> Option.defaultValue [||]
        )
    
    //Yay little-endian, the folder key is backwards.....
    let private letters (kind: uint32) =
        String([| char ((kind >>> 16) &&& 0xFFu); char ((kind >>> 8) &&& 0xFFu); char (kind &&& 0xFFu) |])
        
    let battleFolder (mainId: int) (offId: int option) : string option =
        WeaponAttach.kindOf motionKinds.Value mainId
        |> Option.map (fun main ->
            let off =
                offId
                |> Option.bind (WeaponAttach.kindOf motionKinds.Value)
                |> Option.map letters
                |> Option.defaultValue "emp"
            $"bt_{letters main}_{off}"
        )
        
    let battleIdle (race: XivRace) (mainId: int) (offId: int option) =
        battleFolder mainId offId
        |> Option.bind (fun folder ->
            bodyClip race folder "battle/idle"
        )
        
    //Faces have their own whole section, because of course they do
    let faceSkeleton (race: XivRace) (face: int) : (string * int) option =
        let rec walk (r: XivRace) =
            let entry =
                try Some (Est.GetExtraSkeletonEntry(Est.EstType.Face, r, uint16 face, false, null) |> Async.AwaitTask |> Async.RunSynchronously)
                with _ -> None
            match entry with
            | Some e when e.SkelId <> 0us -> Some (r.GetRaceCode(), int e.SkelId)
            | _ ->
                match XivRaceTree.GetNode(r) with
                | null -> None
                | node when isNull node.Parent -> None
                | node -> walk node.Parent.Race
        walk race
        
    let private faceClip (race: XivRace) (face: int) (relative: string) (clip: ClipName) : ClipSource option =
        faceSkeleton race face
        |> Option.bind (fun (code, id) ->
            let skeleton = $"chara/human/c{code}/skeleton/face/f{id:D4}/skl_c{code}f{id:D4}.sklb"
            let pap = $"chara/human/c{code}/animation/f{id:D4}/{relative}.pap"
            if exists skeleton && exists pap then
                Some
                    {
                        Skeleton = skeleton
                        Pap = pap
                        Clip = clip
                    }
            else
                None
        )
        
    //Blinking isn't part of the animation somehow, bringing that in manually so we can just randomly blink.
    //Gotta remember to make sure that eyelid movements in the animation override blinks so we don't blink, for example
    //In the middle of a wink.
    let blink (race: XivRace) (face: int) = faceClip race face "resident/face" (Prefixed "cfxb_blink")
    
    let private lastSegment (key: string) =
        match key.LastIndexOf '/' with
        | -1 -> key
        | i -> key.Substring(i + 1)
        
    let private papClips = ConcurrentDictionary<string, string[]>()
    
    let clipsIn (pap: string) : string[] =
        papClips.GetOrAdd(pap, fun path ->
            match read path with
            | Some bytes ->
                (Formats.parsePap bytes).Animations
                |> Array.map _.Name
            | None -> [||]
        )
        
    let clipNameOf (source: ClipSource) : string option =
        let names = clipsIn source.Pap
        match source.Clip with
        | Named name -> if Array.contains name names then Some name else None
        | Prefixed prefix -> names |> Array.tryFind (fun n -> n.StartsWith prefix)
        | First -> Array.tryHead names
        
    let ownTimeline (source: ClipSource) : TmbFormat.TmbFile option =
        match clipNameOf source, read source.Pap with
        | Some name, Some bytes ->
            let timelines = TmbFormat.embedded (Formats.parsePap bytes).Footer
            timelines
            |> List.tryFind (fun t -> t.OwnClip = Some name)
            |> Option.orElse (List.tryItem (Array.IndexOf(clipsIn source.Pap, name)) timelines)
        | _ -> None
        
    let namedFace (race: XivRace) (face: int) (clip: string) (preload: string option) : ClipSource option =
        let stem = if clip.StartsWith "cfxf_" then clip.Substring 5 else clip
        [
            yield "resident/face"
            match preload with
            | Some p -> yield $"nonresident/{lastSegment p}"
            | None -> ()
            yield $"nonresident/{stem}"
        ]
        |> List.distinct
        |> List.tryPick (fun relative ->
            faceClip race face relative (Named clip)
            |> Option.filter (fun source -> Array.contains clip (clipsIn source.Pap))
        )