namespace Hydaelyn_Clothiers.Services.Models

open Serilog

open System
open System.Collections.Concurrent
open System.Numerics
open System.Text

open xivModdingFramework.General.Enums
open xivModdingFramework.SqPack.FileTypes


module WeaponAttach =
    let drawn = 0
    let stowed = 1
    
    type AttachPoint =
        {
            Bone    : string
            Scale   : float32
            Offset  : Vector3
            Rotation: Vector3
        }
        
    type AttachOffsets =
        {
            Index   : Map<uint32, int>
            Handed  : bool[]
            Points  : AttachPoint[][]
        }
        
    let private u16 (d: byte[]) (o: int) = int (BitConverter.ToUInt16(d, o))
    let private u32 (d: byte[]) (o: int) = BitConverter.ToUInt32(d, o)
    let private f32 (d: byte[]) (o: int) = BitConverter.ToSingle(d ,o)
    let private cstr (d: byte[]) (o: int) =
        let e = Array.IndexOf(d, 0uy, o)
        Encoding.ASCII.GetString(d, o, (if e < 0 then d.Length else e) - o)
        
    let parseKinds (d: byte[]) : (uint32 * uint32)[] =
        Array.init (u16 d 2) (fun i -> u32 d (4 + 8 * i), u32 d (8 + 8 * i))
        
    let kindOf (kinds: (uint32 * uint32)[]) (modelId: int) : uint32 option =
        if modelId <= 0 then None
        else kinds |> Array.tryFindBack (fun (first, _) -> first <= uint32 modelId) |> Option.map snd
        
    let parseOffsets (d: byte[]) : AttachOffsets =
        let kinds = u16 d 0
        let states = u16 d 2
        let flags = 4 + 4 * kinds
        let records = flags + 32
        {
            Index = Map.ofArray(Array.init kinds (fun i -> u32 d (4 + 4 * i), i))
            Handed = Array.init kinds (fun i -> (d[flags + i/8] >>> (i % 8)) &&& 1uy = 1uy)
            Points =
                Array.init kinds (fun i ->
                    Array.init states (fun s ->
                        let o = records + (i * states + s) * 32
                        {
                            Bone = cstr d (int (u32 d o))
                            Scale = f32 d (o + 4)
                            Offset = Vector3(f32 d (o + 8), f32 d (o + 12), f32 d (o + 16))
                            Rotation = Vector3(f32 d (o + 20), f32 d (o + 24), f32 d (o + 28))
                        }
                    )
                )
        }
        
    let private read (path: string) : byte[] option =
        try
            Some (Dat.ReadFile(path, true) |> Async.AwaitTask |> Async.RunSynchronously)
        with ex ->
            Log.Debug("Path didn't exist: {Message}", ex.Message)
            None
            
    let private kinds =
        lazy (read "chara/xls/weapontype/attach.wtd" |> Option.map parseKinds |> Option.defaultValue [||])
    
    let private offsetsCache = ConcurrentDictionary<string, AttachOffsets option>()
    
    let private offsetsFor (race: XivRace) : AttachOffsets option =
        race :: (XivRaces.GetModelPriorityList(race) |> List.ofSeq)
        |> List.distinct
        |> List.tryPick (fun r ->
            offsetsCache.GetOrAdd(r.GetRaceCode(), fun code ->
                read $"chara/xls/attachoffset/c{code}.atch" |> Option.map parseOffsets
            )
        )
        
    let private mirrored (bone: string) =
        if bone.EndsWith "_l" then bone.Substring(0, bone.Length - 1) + "r"
        elif bone.EndsWith "_r" then bone.Substring(0, bone.Length - 1) + "l"
        else bone
        
    let placement (race: XivRace) (modelId: int) (slot: int) (state: int) : (string * Matrix4x4) option =
        match kindOf kinds.Value modelId, offsetsFor race with
        | Some kind, Some offsets ->
            match Map.tryFind kind offsets.Index with
            | Some row when state < offsets.Points[row].Length ->
                let p = offsets.Points[row][state]
                let mirror = offsets.Handed[row] <> (slot = 1)
                let rotation, offset =
                    if mirror then Vector3(-p.Rotation.X, -p.Rotation.Y, p.Rotation.Z), Vector3(p.Offset.X, p.Offset.Y, -p.Offset.Z)
                    else p.Rotation, p.Offset
                let scale = if abs p.Scale < 1.1920929e-7f then 1.0f else p.Scale
                let about (axis: Vector3) (angle: float32) = Quaternion.CreateFromAxisAngle(axis, angle)
                let turn = about Vector3.UnitZ rotation.Z * about Vector3.UnitY rotation.Y * about Vector3.UnitX rotation.X
                Some (
                    (if mirror then mirrored p.Bone else p.Bone),
                    Matrix4x4.CreateScale scale * Matrix4x4.CreateFromQuaternion turn * Matrix4x4.CreateTranslation offset
                )
            | _ ->
                Log.Warning("Weapon attach data loaded incorrectly, perhaps a data update, mods, or corrupted files?")
                None
        | None, _ ->
            Log.Warning("Weapon had no attach kind, how?")
            None
        | _, None ->
            Log.Warning("Race had no attach offsets in its entire tree, something is broken.")
            None