namespace Hydaelyn_Clothiers.Services.Lighting

open SceneFiles

open System
open System.Numerics

module SceneLighting =
    let private deg : float32 = MathF.PI/180.0f
    let private day : float32 = 86400.0f
    
    let sampleKeys (times: float32[]) (t: float32) : int * int * float32 =
        let n = times.Length
        if n <= 1 then 0, 0, 0.0f else
        let i =
            match Array.tryFindIndexBack (fun k -> k <= t) times with
            | Some i -> i
            | None -> n - 1
        let j = (i + 1) % n
        let t0 = if times[i] > t then times[i] - day else times[i]
        let t1 = if times[j] <= t0 then times[j] + day else times[j]
        let tt = if t < t0 then t + day else t
        i, j, (if t1 > t0 then (tt - t0) / (t1 - t0) else 0.0f)
        
    let private mix (a: float32) (b: float32) (f: float32) : float32 = a + (b - a) * f
    
    let lighting (keys: LightingKey[]) (t: float32) : LightingKey =
        let i, j, f = sampleKeys (keys |> Array.map _.Time) t
        let a, b = keys[i], keys[j]
        {
            Time = t
            Sun = Vector3.Lerp(a.Sun, b.Sun, f)
            Moon = Vector3.Lerp(a.Moon, b.Moon, f)
            Ambient = Vector3.Lerp(a.Ambient, b.Ambient, f)
            AmbientScaleRoot = mix a.AmbientScaleRoot b.AmbientScaleRoot f
            Saturation = mix a.Saturation b.Saturation f
            Hue = mix a.Hue b.Hue f
            LocalSpecularRoot = mix a.LocalSpecularRoot b.LocalSpecularRoot f
        }
        
    let fakeSpecular (keys: FakeSpecularKey[]) (t: float32) : FakeSpecularKey option =
        if keys.Length <= 0 then None else
        let i, j, f = sampleKeys (keys |> Array.map _.Time) t
        let a, b = keys[i], keys[j]
        Some
            {
                Time = t
                Azimuth = mix a.Azimuth b.Azimuth f
                Elevations = Array.map2 (fun x y -> mix x y f) a.Elevations b.Elevations
                Colors = Array.map2 (fun x y -> Vector3.Lerp(x, y, f)) a.Colors b.Colors
            }
            
    let isDay (t: float32) : bool = t >= 21600.0f && t <= 64800.0f
    
    let sunDirection (path: SunPath) (t: float32) : Vector3 =
        let mutable p = 4.0f * t / day
        if isDay t then
            p <- p - 2.0f
        elif
            p > 1.0f then p <- p - 4.0f
        let sign = if p < 0.0f then -1.0f else 1.0f
        let theta = sign * MathF.Pow(abs p, path.Exponent) * (1.0f - path.Angle / 90.0f) * (MathF.PI / 2.0f)
        let r = path.Rotation * deg
        let x, y, z = MathF.Sin theta, -MathF.Cos theta * MathF.Cos r, -MathF.Cos theta * MathF.Sin r
        let c = MathF.Cos r
        let sB = MathF.Sin(10.0f * deg)
        let lifted = (1.0f - MathF.Pow(max 0.0f (y / max x 0.001f + 1.0f), 2.0f)) * c * (1.0f - sB) + sB
        let flat = MathF.Sqrt(max 0.0f (1.0f - lifted * lifted)) / max (MathF.Sqrt(x * x + z * z)) 0.001f
        Vector3(x * flat, -lifted, z * flat)
        
    let sunColor (keys: LightingKey) (t: float32) : Vector3 =
        let c = if isDay t then keys.Sun else keys.Moon
        c * c
        
    type Falloff =
        | Linear
        | Quadratic
        | Cubic
        
    type LocalLight =
        {
            Source          : LayerLight
            Color           : Vector3
            Falloff         : Falloff
            FalloffFactor   : float32
            Range           : float32
            ConeInner       : float32
            ConeOuter       : float32
            SoftCone        : bool
        }
        
    let localLight (l: LayerLight) : LocalLight =
        let scaled i = float32 l.Color[i] / 255.0f * l.Intensity
        let color = Vector3(scaled 0, scaled 1, scaled 2)
        let color = color * color
        let falloff =
            if l.Attenuation <= 1.2f then Linear
            elif l.Attenuation <= 2.2f then Quadratic
            else Cubic
        let factor = max l.RangeRate 1.0f
        let reach = max color.X (max color.Y color.Z) * 51.0f / factor
        let range =
            match falloff with
            | Linear -> reach
            | Quadratic -> MathF.Sqrt reach
            | Cubic -> MathF.Pow(reach, 1.0f / 3.0f)
        let inner = min l.ConeDegrees 170f * 0.5f * deg
        let outer = min (l.ConeDegrees + l.ConeCoefficient) 175.0f * 0.5f * deg
        {
            Source = l
            Color = color
            Falloff = falloff
            FalloffFactor = factor
            Range = range
            ConeInner = MathF.Cos inner
            ConeOuter = MathF.Cos outer
            SoftCone = l.ConeCoefficient > 1.0f
        }
        
    let visible (set: ObjectSet) (weather: int) (t: float32) : bool =
        match set |> Array.tryFind (fun (w, _) -> w = weather) with
        | None -> true
        | Some (_, [||]) -> true
        | Some (_, steps) ->
            match steps |> Array.filter (fun (time, _) -> time <= t) |> Array.tryLast with
            | Some (_, on) -> on
            | None -> snd steps[steps.Length - 1]
        
    let irradiance (sh: float32[]) (o: int) (n: Vector3) : float32 =
        let c1, c2, c3, c4, c5 = 0.429043f, 0.511664f, 0.743125f, 0.886227f, 0.247708f
        let l00, l1m1, l10, l11 = sh[o], sh[o + 1], sh[o + 2], sh[o + 3]
        let l2m2, l2m1, l20, l21, l22 = sh[o + 4], sh[o + 5], sh[o + 6], sh[o + 7], sh[o + 8]
        let x, y, z = n.X, n.Y, n.Z
        c1 * l22 * (x * x - y * y) + c3 * l20 * z * z + c4 * l00 - c5 * l20
        + 2.0f * c1 * (l2m2 * x * y + l21 * x * z + l2m1 * y * z)
        + 2.0f * c2 * (l11 * x + l1m1 * y + l10 * z)
        
    let addLight (sh: float32[]) (o: int) (dir: Vector3) (amount: float32) : unit =
        let x, y, z = dir.X, dir.Y, dir.Z
        sh[o] <- sh[o] + amount * 1.12838f
        sh[o + 1] <- sh[o + 1] + amount * 1.95441f * y
        sh[o + 2] <- sh[o + 2] + amount * 1.95441f * z
        sh[o + 3] <- sh[o + 3] + amount * 1.95441f * x
        sh[o + 4] <- sh[o + 4] + amount * 4.37019f * x * y
        sh[o + 5] <- sh[o + 5] + amount * 4.37019f * y * z
        sh[o + 6] <- sh[o + 6] + amount * 1.26157f * (3.0f * z * z - 1.0f)
        sh[o + 7] <- sh[o + 7] + amount * 4.37019f * x * z
        sh[o + 8] <- sh[o + 8] + amount * 2.1851f * (x * x - y * y)
        
    let shAt (keys: ShKey[]) (t: float32) : float32[] =
        if keys.Length = 0 then Array.zeroCreate 27 else
        let i, j, f = sampleKeys (keys |> Array.map _.Time) t
        Array.map2 (fun a b -> mix a b f) keys[i].Sh keys[j].Sh
        
    let private luma : Vector3 = Vector3(0.29891f, 0.58661f, 0.11448f)
    let cubeAxes : Vector3 array = [| Vector3.UnitX; -Vector3.UnitX; Vector3.UnitY; -Vector3.UnitY; Vector3.UnitZ; -Vector3.UnitZ |]
    
    let skyCube (skySh: float32[]) (keys: LightingKey) (towardViewer: Vector3) : Vector3[] =
        let scale = keys.AmbientScaleRoot * keys.AmbientScaleRoot
        let faces =
            cubeAxes |> Array.mapi (fun i axis ->
                let weight =
                    match i with
                    | 2 -> 0.5f
                    | 3 -> 0.0f
                    | _ -> 0.125f
                let c = Vector3(irradiance skySh 0 axis, irradiance skySh 9 axis, irradiance skySh 18 axis) * weight
                let l = Vector3.Dot(c, luma)
                Vector3.Max(Vector3.Zero, Vector3(l) + (c - Vector3(l)) * keys.Saturation) * scale
            )
        let floor = 0.005f
        let mean = (faces |> Array.sumBy (fun c -> (c.X + c.Y + c.Z) / 3.0f)) / 6.0f
        let faces =
            if mean >= floor then faces else
            let t = mean / floor
            let below = 1.0f - t
            let lift = 0.5f * below * below
            let gain = 1.0f + (below - lift) / max t 0.001f
            faces
            |> Array.map (fun c ->
                c * gain + Vector3(lift * floor)
            )
        faces
        |> Array.mapi (fun i c ->
            c * (1.0f - (1.0f - Vector3.Dot(cubeAxes[i], towardViewer)) * 0.25f)
        )
        
    let locationSh (loc: LocationAmbient) (weather: int) (t: float32)
                   (cube: Vector3[]) (keys: LightingKey) (towardViewer: Vector3) : float32[] =
        let slot = weather - 1
        let sh = if slot >= 0 && slot < loc.KeysBySlot.Length then shAt loc.KeysBySlot[slot] t else Array.zeroCreate 27
        let floor = 0.005f
        let skyVisible = loc.Visibility[0] / 1.12838f
        let strength =
            [ 0; 9; 18 ]
            |> List.averageBy (fun o ->
                sh[o] / 1.12838f + (sh[o + 1] + sh[o + 2] + sh[o + 3]) / 1.95441f
            )
        let v = strength / max (1.0f - skyVisible) 0.001f
        if v > 0.0f && v < floor then
            let t = v / floor
            let below = 1.0f - t
            let lift = 0.5f * below * below
            let gain = 1.0f + (below - lift) / max t 0.001f
            for i in 0 .. 26 do
                sh[i] <- sh[i] * gain
            for o in [ 0; 9; 18 ] do
                addLight sh o towardViewer (floor * lift)
        for i in 0 .. 5 do
            let seen = Math.Clamp(irradiance loc.Visibility 0 cubeAxes[i], 0.0f, 1.0f)
            addLight sh 0 cubeAxes[i] (cube[i].X * seen)
            addLight sh 9 cubeAxes[i] (cube[i].Y * seen)
            addLight sh 18 cubeAxes[i] (cube[i].Z * seen)
        let scale = keys.AmbientScaleRoot * keys.AmbientScaleRoot
        sh |> Array.map (fun c -> c * scale)