namespace Hydaelyn_Clothiers.Converters

open Avalonia
open Avalonia.Data.Converters

open System
open System.Globalization
open System.Text

type MultiplyConverter() =
    interface IValueConverter with
        member _.Convert(value, _, parameter, _culture) =
            let v =
                match value with
                | :? double as d -> d
                | :? int    as i -> float i
                | _              -> 0.0
                |> float

            let factor =
                match parameter with
                | :? string as s -> Double.Parse(s, CultureInfo.InvariantCulture)
                | :? double as d -> d
                | :? int    as i -> float i
                | _              -> 1.0

            box (v * factor)

        member _.ConvertBack(_,_,_,_) = null


//Quick ratio converter because my web dev history wants responsive UI in my desktop app, and I'll be damned if I don't get it >:{
type RatioConverter() =
    interface IValueConverter with
        member _.Convert(value, _targetType, parameter, _culture) =
            match value, parameter with
            | :? float as w, (:? string as p) ->
                match Double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture) with
                | true, r -> box (w * r)
                | _ -> AvaloniaProperty.UnsetValue
            | _ -> AvaloniaProperty.UnsetValue

        member _.ConvertBack(_,_,_,_) = AvaloniaProperty.UnsetValue
        
        
//Convert a rarity level to a brush
type RarityBrushConverter() =
    interface IValueConverter with
        member _.Convert(value, _targetType, _parameter, _culture) =
            let key =
                match value with
                | null -> "HcRarityNormal"
                | v ->
                    match v.ToString() with
                    | "Uncommon" -> "HcRarityUncommon"
                    | "Rare" -> "HcRarityRare"
                    | "Epic" -> "HcRarityEpic"
                    | "Relic" -> "HcRarityRelic"
                    | _ -> "HcRarityNormal"
            match Application.Current with
            | NonNull app ->
                match app.TryGetResource(key, app.ActualThemeVariant) with
                | true, NonNull brush -> brush
                | _ -> AvaloniaProperty.UnsetValue
            | _ -> AvaloniaProperty.UnsetValue
        member _.ConvertBack(_,_,_,_) = AvaloniaProperty.UnsetValue
        

type IsNullConverter() =
    interface IValueConverter with
        member _.Convert(value, _targetType, _parameter, _culture) =
            box (isNull value)
        member _.ConvertBack(_,_,_,_) = AvaloniaProperty.UnsetValue


module SharpToNumerics =
    let vec2 (input: SharpDX.Vector2) = Numerics.Vector2(input.X, input.Y)
    let vec3 (input: SharpDX.Vector3) = Numerics.Vector3(input.X, input.Y, input.Z)
    let vec4 (input: SharpDX.Vector4) = Numerics.Vector4(input.X, input.Y, input.Z, input.W)

    let vec4Color (input: SharpDX.Color) = Numerics.Vector4(float32 input.R, float32 input.G, float32 input.B, float32 input.A)

    let convertColor (rgba: byte[]) =
        Numerics.Vector4(
            float32 rgba[0] / 255.0f,
            float32 rgba[1] / 255.0f,
            float32 rgba[2] / 255.0f,
            float32 rgba[3] / 255.0f
        )
        
module XIVConvert =
    //Helpful methods to convert game data into usable values
    let i16 (data: byte[]) (offset: int) : int = int (BitConverter.ToInt16(data, offset))
    let i32 (data: byte[]) (offset: int) : int = BitConverter.ToInt32(data, offset)
    let u16 (data: byte[]) (offset: int) : int = int (BitConverter.ToUInt16(data, offset))
    let u32 (data: byte[]) (offset: int) : uint32= BitConverter.ToUInt32(data, offset)
    let f32 (data: byte[]) (offset: int) : float32 = BitConverter.ToSingle(data, offset)
    let cstring (data: byte[]) (offset: int) : string =
        if offset <= 0 || offset >= data.Length then String.Empty else
        let e = Array.IndexOf(data, 0uy, offset)
        Encoding.UTF8.GetString(data, offset, (if e < 0 then data.Length else e) - offset)