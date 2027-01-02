namespace Hydaelyn_Clothiers.Services.Lighting

open System
open Hydaelyn_Clothiers.Converters.XIVConvert

open System.Numerics

//Specifically reading lighting scenes from the game rather than continuing to invent my own.
module SceneFiles =
    let private version700 : int = 0x56373030
    
    type LightingKey =
        {
            Time                : float32
            Sun                 : Vector3
            Moon                : Vector3
            Ambient             : Vector3
            AmbientScaleRoot    : float32
            Saturation          : float32
            Hue                 : float32
            LocalSpecularRoot   : float32
        }
        
    type FakeSpecularKey =
        {
            Time        : float32
            Azimuth     : float32
            Elevations  : float32[]
            Colors      : Vector3[]
        }
        
    type ExposureKey =
        {
            Time            : float32
            Speed           : float32
            TargetRoot      : float32
            Minimum         : float32
            Maximum         : float32
            CurveStrength   : float32
            Blend           : float32
        }
        
    type EnvSet =
        {
            Weather         : int
            SkyId           : int
            SkyTint         : float32
            Lighting        : LightingKey[]
            FakeSpecular    : FakeSpecularKey[]
            Exposure        : ExposureKey[]
        }
        
    let private keysOf (d: byte[]) (blockStart: int) (count: int) : int array =
        Array.init count (fun i -> blockStart + i32 d (blockStart + 4 * i))
        
    let private colorAt (d: byte[]) (key: int) (field: int) : Vector3 =
        let o = key + i32 d (key + field)
        Vector3(float32 d[o], float32 d[o + 1], float32 d[o + 2]) * (f32 d (o + 4) / 255.0f)
        
    let private lightingKey (d: byte[]) (k: int) : LightingKey =
        {
            Time = f32 d k
            Sun = colorAt d k 0x04
            Moon = colorAt d k 0x18
            Ambient = colorAt d k 0x14
            AmbientScaleRoot = f32 d (k + 0x08)
            Saturation = f32 d (k + 0x0C)
            Hue = if i32 d (k + 0x2C) = version700 then f32 d (k + 0x30) else 0.0f
            LocalSpecularRoot = f32 d (k + 0x20)
        }
        
    let private fakeSpecularKey (d: byte[]) (k: int) : FakeSpecularKey =
        {
            Time       = f32 d k
            Azimuth    = f32 d (k + 0x1C)
            Elevations = [| f32 d (k + 0x10); f32 d (k + 0x14); f32 d (k + 0x18) |]
            Colors    = [| colorAt d k 0x04; colorAt d k 0x08; colorAt d k 0x0C |]
        }

    let private exposureKey (d: byte[]) (k: int) : ExposureKey =
        {
            Time          = f32 d k
            Speed         = f32 d (k + 0x04)
            TargetRoot    = f32 d (k + 0x08)
            Minimum       = f32 d (k + 0x0C)
            Maximum       = f32 d (k + 0x10)
            CurveStrength = f32 d (k + 0x14)
            Blend         = f32 d (k + 0x18)
        }
        
    let private envSets (d: byte[]) : (int * int * (int * int array) array) array =
        let count = i32 d 0x1C
        [|
            for s in 0 .. count - 1 ->
                let at = 0x24 + 16 * s
                let table = at + i32 d at
                let entries = i32 d (at + 4)
                let weather = i32 d (at + 8)
                let info = at + i32 d (at + 12)
                let blocks =
                    [|
                        for e in 0 .. entries - 1 ->
                            let entry = table + 12 * e
                            let block = entry + i32 d entry
                            i32 d (entry + 8), keysOf d block (i32 d (entry + 4))
                    |]
                weather, info, blocks
        |]
        
    let parseEnvB (d: byte[]) : EnvSet[] =
        envSets d
        |> Array.map (fun (weather, info, blocks) ->
            let keys ty f =
                blocks
                |> Array.filter (fun (t, _) ->
                    t = ty
                )
                |> Array.collect (fun (_, ks) ->
                    Array.map (f d) ks
                )
            {
                Weather = weather
                SkyId = i32 d (info + 4)
                SkyTint = f32 d (info + 8)
                Lighting = keys 0 lightingKey
                FakeSpecular = keys 1 fakeSpecularKey
                Exposure = keys 9 exposureKey
            }
        )
        
    type ObjectSet = (int * (float32 * bool)[])[]
    
    let parseObjSetB (d: byte[]) : ObjectSet =
        envSets d
        |> Array.map (fun (weather, _, blocks) ->
            weather, blocks
            |> Array.filter (fun (t, _) -> t = 29)
            |> Array.collect(fun (_, ks) ->
                ks
                |> Array.map (fun k -> f32 d k, u16 d (k + 6) <> 0)
            )
        )
        
    type ShKey =
        {
            Time    :float32
            Sh      : float32[]
        }
        
    type LocationAmbient =
        {
            Visibility  : float32[]
            KeysBySlot  : ShKey[][]
        }
        
    let parseLocationAmb (d: byte[]) : LocationAmbient =
        let vis = Array.init 9 (fun i -> f32 d (0x08 + 4 * i))
        let mutable at = 0xAC
        let slots =
            Array.init 32 (fun slot ->
                let n = i32 d (0x2C + 4 * slot)
                Array.init n (fun _ ->
                    let k =
                        {
                            Time = f32 d (at + 0x6C)
                            Sh = Array.init 27 (fun i -> f32 d (at + 4 * i))
                        }
                    at <- at + 0x70
                    k
                )
            )
        {
            Visibility = vis
            KeysBySlot = slots
        }
        
    let parseSkyAmb (d: byte[]) : Map<int, ShKey[]> =
        let count = u16 d 0x0A
        let data = 0x10 + 8 * count
        [
            for e in 0 .. count - 1 ->
                let at = 0x10 + 8 * e
                let id, n, first = u16 d at, u16 d (at + 2), i32 d (at + 4)
                id,
                Array.init n (fun i ->
                    let k = data + 0x6C * (first + i)
                    {
                        Time = float32 i / float32 n * 86400.0f
                        Sh = Array.init 27 (fun j -> f32 d (k + 4 * j))
                    }
                )
        ]
        |> Map.ofList
        
    type SunPath =
        {
            Rotation    : float32
            Exponent    : float32
            Angle       : float32
        }
        
    let parseLvb (d: byte[]) : SunPath option =
        let settings = 0x14 + i32 d 0x14
        if settings + 0x5C > d.Length || i32 d (settings + 0x58) <> version700 then None
        else Some
                {
                    Rotation = float32 (i32 d (settings + 0x10))
                    Exponent = f32 d (settings + 0x1C)
                    Angle = f32 d (settings + 0x20)
                }
                
    type LightShape =
        | Directional
        | Point
        | Spot
        | Plane
        | Other of int
        
    type LayerLight =
        {
            Layer           : string
            InstanceId      : int
            Shape           : LightShape
            Position        : Vector3
            Rotation        : Vector3
            Scale           : Vector3
            Color           : byte[]
            Intensity       : float32
            Attenuation     : float32
            RangeRate       : float32
            ConeCoefficient : float32
            ConeDegrees     : float32
            Specular        : bool
            PlaneRotation   : Vector2
            ObjectSet       : string
        }
        
    type AmbientLocation =
        {
            AmbPath     : string
            ProbePath   : string
            Baked       : bool
        }
    
    type Level =
        {
            Lights      : LayerLight[]
            Locations   : AmbientLocation[]
        }
        
    let parseLgb (d: byte[]) : Level =
        let chunk = 12
        let layersBase = chunk + 8
        let layerTable = layersBase + i32 d (chunk + 16)
        let layerCount = i32 d (chunk + 20)
        let lights = ResizeArray()
        let locations = ResizeArray()
        for li in 0 .. layerCount - 1 do
            let layer = layerTable + i32 d (layerTable + 4 * li)
            let layerName = cstring d (layer + i32 d (layer + 4))
            let instTable = layer + i32 d (layer + 8)
            let instCount = i32 d (layer + 12)
            let obsTable = layer + i32 d (layer + 0x24)
            let obsCount = i32 d (layer + 0x28)
            let objSets =
                [
                    for o in 0 .. obsCount - 1 ->
                        let e = obsTable + 12 * o
                        i32 d (e + 4), cstring d (e + i32 d (e + 8))
                ]
                |> Map.ofList
            for ii in 0 .. instCount - 1 do
                let inst = instTable + i32 d (instTable + 4 * ii)
                let assetType = i32 d inst
                let v3 o = Vector3(f32 d (inst + o), f32 d (inst + o + 4), f32 d (inst + o + 8))
                match assetType with
                | 3 ->
                    let id = i32 d (inst + 4)
                    let color = inst + 0x4C
                    let shape =
                        match i32 d (inst + 0x30) with
                        | 1 -> Directional
                        | 2 -> Point
                        | 3 -> Spot
                        | 4 -> Plane
                        | n -> Other n
                    lights.Add
                        {
                            Layer = layerName
                            InstanceId = id
                            Shape = shape
                            Position = v3 0x0C
                            Rotation = v3 0x18
                            Scale = v3 0x24
                            Color = d[color .. color + 1]
                            Intensity = f32 d (inst + 0x50)
                            Attenuation = f32 d (inst + 0x34)
                            RangeRate = f32 d (inst + 0x38)
                            ConeCoefficient = f32 d (inst + 0x40)
                            ConeDegrees = f32 d (inst + 0x44)
                            Specular = d[inst + 0x58] <> 0uy
                            PlaneRotation = Vector2(f32 d (inst + 0x60), f32 d (inst + 0x64))
                            ObjectSet = defaultArg (Map.tryFind id objSets) String.Empty
                        }
                | 47 ->
                    locations.Add
                        {
                            AmbPath = cstring d (inst + i32 d (inst + 0x30))
                            ProbePath = cstring d (inst + i32 d (inst + 0x34))
                            Baked = i32 d (inst + 0x40) = version700 && d[inst + 0x38] <> 0uy
                        }
                | _ -> ()
        {
            Lights = lights.ToArray()
            Locations = locations.ToArray()
        }