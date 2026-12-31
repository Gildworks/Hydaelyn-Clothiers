namespace Hydaelyn_Clothiers.Services

open System
open Serilog

open System.Collections.Generic
open System.Resources

open xivModdingFramework.Cache
open xivModdingFramework.Exd.Enums
open xivModdingFramework.Exd.FileTypes
open xivModdingFramework.General.Enums
open xivModdingFramework.Resources

// What the game actually calls things, localized to the set game language.
[<Sealed>]
type GameTerm private () =
    static let mutable sheets : Map<XivEx, Dictionary<int, Ex.ExdRow>> = Map.empty
    
    //Keep this empty until the game data has been read.
    static let term (sheet: XivEx) (column: int) (row: int) : string =
        match Map.tryFind sheet sheets with
        | None -> String.Empty
        | Some rows ->
            match rows.TryGetValue row with
            | true, found -> string (found.GetColumn column)
            | _ ->
                Log.Warning("The game's {Sheet} sheet has no row {Row}", sheet, row)
                String.Empty
                
    static let addon (row: int) : string = term XivEx.addon 0 row
    static let lobby (row: int) : string = term XivEx.lobby 3 row
    static let itemCategory (row: int) : string = term XivEx.itemuicategory 0 row
    static let heading (text: string) : string = text.ToUpperInvariant()
    static let capitalized (text: string) : string =
        if text = String.Empty then String.Empty else text.Substring(0, 1).ToUpperInvariant() + text.Substring 1
    static let sheetRow (frameworkNumber: int) = frameworkNumber + 1 //Framework is 0-indexed, game data is 1-indexed.
    static let genderColumn (gender: XivGender) : int = if gender = XivGender.Female then 1 else 0
    
    static member Load () : Async<unit> =
        async {
            let! read =
                [XivEx.addon; XivEx.lobby; XivEx.itemuicategory; XivEx.race; XivEx.tribe; XivEx.classjob; XivEx.stain ]
                |> List.map (fun sheet ->
                    async {
                        let! rows = Ex().ReadExData sheet |> Async.AwaitTask
                        return sheet, rows
                    }
                )
                |> Async.Parallel
            sheets <- Map.ofArray read
        }
        
        
    //===============================================================
    //  Gear
    //===============================================================
    
    static member MainHand : string = addon 738
    static member OffHand : string = addon 739
    static member Head : string = addon 740
    static member Body : string = addon 741
    static member Hands : string = addon 742
    static member Legs : string = addon 744
    static member Feet : string = addon 745
    static member RightRing : string = addon 749
    static member LeftRing : string = addon 750
    static member Necklace : string = itemCategory 40
    static member Earrings : string = itemCategory 41
    static member Bracelets : string = itemCategory 42
    static member WeaponsHeading : string = heading (addon 4920)
    static member ArmorHeading : string = heading (addon 4921)
    static member AccessoriesHeading : string = heading (addon 4922)
    static member NoDyeColor : string = term XivEx.stain 6 0
    
    
    //===============================================================
    //  Jobs
    //===============================================================
    
    //Keeping the English job name because I (stupidly) hardcoded English names for config files in the past, and this maintains compatibility.
    //Also normalizing the capitalization of the job names in other languages.
    static member EnglishJobName (row: int) : string = term XivEx.classjob 30 row
    static member JobName (row: int) : string =
        if XivCache.GameInfo.GameLanguage = XivLanguage.English then GameTerm.EnglishJobName row
        else capitalized (term XivEx.classjob 0 row)
    
    static member DisciplesOfTheHand : string = addon 802
    static member DisciplesOfTheLand : string = addon 803
    static member Tanks : string = addon 1082
    static member Healers : string = addon 1083
    static member MeleeDps : string = addon 1084
    static member PhysicalRangedDps : string = addon 1085
    static member MagicalRangedDps : string = addon 1086
    
    
    //Character Creator
    
    static member RaceName (race: XivBaseRace, gender: XivGender) : string =
        term XivEx.race (genderColumn gender) (sheetRow (int race))
    static member ClanName (clan: XivSubRace, gender: XivGender) : string =
        term XivEx.tribe (genderColumn gender) (sheetRow (int clan))
        
    static member Male : string = addon 15608
    static member Female : string = addon 15609
    static member RaceHeading : string = heading (lobby 2015)
    static member ClanHeading : string = heading (lobby 2016)
    static member GenderHeading : string = heading (lobby 103)
    static member AppearanceHeading : string = heading (lobby 104)
    static member HeightHeading : string = heading (lobby 201)
    static member SkinColorHeading : string = heading (lobby 202)
    static member MuscleToneHeading : string = heading (lobby 204)
    static member BustSizeHeading : string = heading (lobby 209)
    static member HairstyleHeading : string = heading (lobby 234)
    static member HighlightColorHeading : string = heading (lobby 237)
    static member FaceHeading : string = heading (lobby 238)
    static member EyeColorHeading : string = heading (lobby 245)
    static member LipColorHeading : string = heading (lobby 248)
    static member FacePaintHeading : string = heading (lobby 249)
    static member FacePaintColorHeading : string = heading (lobby 250)
    static member FurPatternHeading : string = heading (lobby 1013)
    static member DarkColor : string = lobby 2122
    static member LightColor : string = lobby 2123
    static member OddEyes : string = lobby 2125
    static member OddEyesHeading : string = heading (lobby 2125)
    static member NoLipColor : string = lobby 2127
    static member Highlights : string = lobby 2129
    static member FacePaintReversed : string = lobby 2135
    static member NoFacePaint : string = addon 4152
    
    
//XIV Modding Framework also has some hard-coded values that we need to account for.
[<Sealed>]
type FrameworkTerm private () =
    static let words : ResourceManager = ResourceManager(typeof<XivStrings>)
    
    static let word (key: string) : string =
        match words.GetString key with
        | null -> invalidOp $"XIV Modding Framework has no word called {key}"
        | found -> found
    
    static member MainHand : string = word "Main_Hand"
    static member OffHand : string = word "Off_Hand"
    static member Right : string = word "Right"
    static member Left : string = word "Left"
    static member Hair : string = word "Hair"
    static member Face : string = word "Face"
    static member Ear : string = word "Ear"
    static member Tail : string = word "Tail"