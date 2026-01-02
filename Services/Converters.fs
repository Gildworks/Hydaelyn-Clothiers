namespace Hydaelyn_Clothiers.Converters

open Avalonia.Data.Converters

open System
open System.Globalization

type MultiplyConverter() =
    interface IValueConverter with
        member _.Convert(value, _, parameter, _culture) =
            let v =
                match value with
                | :? double as d -> d
                | :? float  as f -> float f
                | :? int    as i -> float i
                | _              -> 0.0
                |> float

            let factor =
                match parameter with
                | :? string as s -> Double.Parse(s, CultureInfo.InvariantCulture)
                | :? double as d -> d
                | :? float  as f -> float f
                | :? int    as i -> float i
                | _              -> 1.0

            box (v * factor)

        member _.ConvertBack(_,_,_,_) = null