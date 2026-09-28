namespace Hydaelyn_Clothiers.Services.CharacterItem

open Hydaelyn_Clothiers.Services.EquipSlot

open System
open System.Numerics

open xivModdingFramework.General.DataContainers
open xivModdingFramework.General.Enums
open xivModdingFramework.Items.Categories
open xivModdingFramework.Items.DataContainers
open xivModdingFramework.Resources
open xivModdingFramework.SqPack.FileTypes


module CharacterOptions =
    
    //Get the actual display names of the various race/tribe options instead of their data type name.
    type RaceOption =
        { Race : XivBaseRace; Display : string }
        override this.ToString() = this.Display

    type TribeOption =
        { Tribe : XivSubRace; Display : string }
        override this.ToString() = this.Display

    type GenderOption =
        { Gender: XivGender; Display : string }
        override this.ToString() = this.Display


    //Split the tribe name off of the fully qualified name (ie Midlander instead of Hyur - Midlander)
    let private displayNameParts (tribe: XivSubRace) : string * string =
        let display = tribe.GetDisplayName()
        match display.Split([| " - " |], StringSplitOptions.None) with
        | [| race; clan |] -> race, clan
        | _ -> display, display


    //Get the lists of available options for the race, tribes and genders.
    let baseRaces : XivBaseRace list =
        Enum.GetValues(typeof<XivBaseRace>)
        :?> XivBaseRace[]
        |> List.ofArray

    let allTribes : XivSubRace list =
        Enum.GetValues(typeof<XivSubRace>)
        :?> XivSubRace[]
        |> List.ofArray

    let tribesForRace (race: XivBaseRace) : XivSubRace list =
        allTribes
        |> List.filter (fun tribe -> tribe.GetBaseRace() = race)
        //Filters the tribe list to just the valid ones for the selected race

    let tribeDisplayName (tribe: XivSubRace) : string =
        let frameworkName = displayNameParts tribe |> snd
        match tribe with
        | XivSubRace.Hrothgar_Lost -> "The Lost"
        | XivSubRace.Miqote_Keeper -> "Keepers of the Moon"
        | XivSubRace.Miqote_Seeker -> "Seekers of the Sun"
        | XivSubRace.Roegadyn_SeaWolf -> "Sea Wolf"
        | _ -> frameworkName

    let raceDisplayName (race: XivBaseRace) : string =
        match tribesForRace race with
        | tribe :: _ -> displayNameParts tribe |> fst
        | [] -> race.ToString()

    let genders : XivGender list =
        Enum.GetValues(typeof<XivGender>)
        :?> XivGender[]
        |> List.ofArray

    let genderDisplayName (gender: XivGender) : string =
        gender.ToString()

    let charaMakeRaceId (tribe: XivSubRace) (gender: XivGender) : int =
        (int tribe) * 2 + (int gender)


    //Selector Options

    let raceOptions : RaceOption list =
        baseRaces
        |> List.map (fun race -> { Race = race; Display = raceDisplayName race })

    let tribeOptions (race: XivBaseRace) : TribeOption list =
        tribesForRace race
        |> List.map (fun tribe -> { Tribe = tribe; Display = tribeDisplayName tribe })

    let genderOptions : GenderOption list =
        genders
        |> List.map (fun gender -> { Gender = gender; Display = genderDisplayName gender })


module CharacterParts =
    
    //Get the full list of character parts, not sorted by slot yet
    let loadCharacterParts () : Async<XivCharacter list> =
        async {
            let character = Character()
            let! parts = character.GetCharacterList() |> Async.AwaitTask
            return parts |> List.ofSeq
        }

    //Cache the parts so that it only has to load once on app run
    let private partsCache = Hydaelyn_Clothiers.Services.AsyncCache<XivCharacter list>(loadCharacterParts)

    let getCharacterParts () : Async<XivCharacter list> =
        partsCache.Get()

    //Private methods to get slot name from the SecondaryCategory via translations
    let private xivString =
        let rm = System.Resources.ResourceManager(typeof<XivStrings>)
        fun (key: string) -> rm.GetString(key)

    let private categoryForSlot (slot: GearItemSlot) : string option =
        match slot with
        | GearItemSlot.Hair -> Some (xivString "Hair")
        | GearItemSlot.Face -> Some (xivString "Face")
        | GearItemSlot.Ear  -> Some (xivString "Ear")
        | GearItemSlot.Tail -> Some (xivString "Tail")
        | _ -> None

    //Private method to get the race specific variant of the character parts
    let private raceSpecificParts (allParts: XivCharacter list) (race: XivRace) (category: string) : XivCharacter list =
        let raceName = race.GetDisplayName()
        allParts
        |> List.filter (fun part ->
            part.TertiaryCategory = raceName
            && part.SecondaryCategory = category
        )
        |> List.sortBy (fun part -> part.ModelInfo.SecondaryID)

    //Some parts may or may not borrow parts from another race.
    //I actually don't think this is the case, but it's good to have the fallback just in case.
    let rec private partsWithFallback (allParts: XivCharacter list) (race: XivRace) (category: string) : XivCharacter list =
        match raceSpecificParts allParts race category with
        | [] ->
            let node = XivRaceTree.GetNode(race)
            if node <> null && node.Parent <> null && node.Parent.Race <> XivRace.All_Races then
                partsWithFallback allParts node.Parent.Race category
            else
                []
        | parts -> parts

    //The actual public method to get the list from the chosen race.
    //If the list is empty, the race doesn't have that feature (like tails or ears for Hyur)
    let partsForRace (allParts: XivCharacter list) (race: XivRace) (slot: GearItemSlot) : XivCharacter list =
        match categoryForSlot slot with
        | Some category -> partsWithFallback allParts race category
        | None -> []


module CharaMakeIcons =
    //TODO: Integrate hairstyle icons first, they're the easiest
    //      Follow with tails and ears, as they should be similarly easy (double check they exist)
    //      The last one should be things like facial features and facepaint and tattoos and all
    //          These ones are different because they modify a model rather than selecting a different one
    //          So I imagine the path to them might be similarly weird.
    ()


module ColorPalette =
    
    type PaletteKind =
        | Skin
        | Hair
        | Highlights
        | EyeColor
        | LipDark
        | LipLight
        | Tattoo
        | FacePaintDark
        | FacePaintLight

    type PaletteType =
        | Render
        | Swatch

    type Palette =
        {
            Colors      : Vector4 list
            Strands     : Vector4 list //The main hair palette is structured weird with a lighter strand color that isn't shown in the UI.
        }

    module Defaults =
        let skin            = 3
        let hair            = 103
        let highlights      = 0
        let eyeColor        = 30
        let lipDark         = 35
        let lipLight        = 35
        let tattoo          = 0
        let facePaintDark   = 0
        let facePaintLight  = 0

        let forPaletteKind (kind: PaletteKind)=
            match kind with
            | Skin -> skin
            | Hair -> hair
            | Highlights -> highlights
            | EyeColor -> eyeColor
            | LipDark -> lipDark
            | LipLight -> lipLight
            | Tattoo -> tattoo
            | FacePaintDark -> facePaintDark
            | FacePaintLight -> facePaintLight      


    [<Literal>]
    let private cmpPath = "chara/xls/charamake/human.cmp"

    //Color "block" layout, 4 byte stride
    let private sharedBlockSize     = 192*8
    let private racialBlockSize     = 160*8
    let private sharedBlockCount    = 3
    let private uiPalettesOffset    = 288*8
    let private racialBlocksStart   = sharedBlockSize*sharedBlockCount

    //Offsets (in colors) and the lengths for each palette
    let private paletteLocation (raceId: int) (kind: PaletteKind) (target: PaletteType) : int * int =
        let raceBlockStart = racialBlocksStart + racialBlockSize*raceId
        let uiOffset =
            match target with
            | Render -> 0
            | Swatch -> uiPalettesOffset
        match kind with
        | Skin              ->
            match target with
            | Render -> raceBlockStart, 192
            | Swatch -> raceBlockStart + 768, 192
        | Hair              ->
            match target with
            | Render -> raceBlockStart + 256, 192
            | Swatch -> raceBlockStart + 1024, 192
        | Highlights        -> 0 + uiOffset, 192
        | EyeColor          -> 256 + uiOffset, 192
        | LipDark           -> 512 + uiOffset, 96
        | LipLight          -> 640 + uiOffset, 96
        | Tattoo            -> 768 + uiOffset, 192
        | FacePaintDark     -> 1024 + uiOffset, 96
        | FacePaintLight    -> 1152 + uiOffset, 96


    //Take the raw bytes, chunk into Vector4
    let private toVector4 (rgba: byte[]) : Vector4 =
        Vector4(float32 rgba.[0], float32 rgba.[1], float32 rgba.[2], float32 rgba.[3])

    
    //Since the CMP data is static, only load it once, cache it, and just read it, rather than reloading every time.
    let private loadColorChunks () : Async<byte[][]> =
        async {
            let! cmpData = Dat.ReadFile(cmpPath, true) |> Async.AwaitTask
            let cmpSet = CharaMakeParameterSet(cmpData)

            //Only grab the parts before the irrelevant metadata
            return
                cmpSet.GetBytes()
                |> Seq.truncate cmpSet.MetaDataStart
                |> Seq.chunkBySize 4
                |> Seq.filter (fun chunk -> chunk.Length = 4)
                |> Array.ofSeq
        }

    let private colorChunksCache =
        Hydaelyn_Clothiers.Services.AsyncCache<byte[][]>(loadColorChunks)
        
    //Final method to actually grab the appropriate palette
    let getPalette (raceId: int) (kind: PaletteKind) (target: PaletteType) : Async<Palette> =
        async {
            let startIndex, length = paletteLocation raceId kind target
            let! allChunks = colorChunksCache.Get()
            let colorChunks =
                allChunks
                |> Seq.skip startIndex

            //Because the render hair palette interleaves the strand data in the data, account for that
            let isInterleaved = (kind = Hair && target = Render)

            let colors =
                colorChunks
                |> fun chunks ->
                    if isInterleaved then
                        chunks
                        |> Seq.indexed
                        |> Seq.filter (fun (i, _) -> i%2 = 0)
                        |> Seq.map snd
                    else chunks
                |> Seq.truncate length
                |> Seq.map toVector4
                |> List.ofSeq

            let strandColors =
                if isInterleaved then
                    colorChunks
                    |> Seq.indexed
                    |> Seq.filter (fun (i, _) -> i%2 = 1)
                    |> Seq.map snd
                    |> Seq.truncate length
                    |> Seq.map toVector4
                    |> List.ofSeq
                else
                    List.empty

            return { Colors = colors; Strands = strandColors}
        }


    //Helper Color Conversion Methods
    let private srgbToLinear (srgb: float32) : float32 =
        if srgb <= 0.04045f then
            srgb/12.92f
        else
            float32 (Math.Pow(float (srgb + 0.055f)/1.055, 2.4))

    let toDXColor (input: Vector4) : SharpDX.Color =
        SharpDX.Color(
            byte (Math.Clamp(input.X, 0.0f, 255.0f)),
            byte (Math.Clamp(input.Y, 0.0f, 255.0f)),
            byte (Math.Clamp(input.Z, 0.0f, 255.0f)),
            byte (Math.Clamp(input.W, 0.0f, 255.0f))
        )

    let toLinearDXColor (input: Vector4) : SharpDX.Color =
        SharpDX.Color(
            srgbToLinear (input.X / 255.0f),
            srgbToLinear (input.Y / 255.0f),
            srgbToLinear (input.Z / 255.0f),
            srgbToLinear (input.W / 255.0f)
        )


    //Okay, here's where we hit a bit of artistry:
    // It seems like the skin, hair/hair highlights, and tattoo render palettes are stored as sRGB
    //  But the material pipeline expects linear colors. Everything else is already linear.
    let toRenderColor (kind: PaletteKind) (input: Vector4) : SharpDX.Color =
        match kind with
        | Skin
        | Hair
        | Highlights
        | Tattoo -> toLinearDXColor input
        | _ -> toDXColor input

    //Now we just make a list of Avalonia colors for the actual UI
    let toAvaloniaColor (input: Vector4) : Avalonia.Media.Color =
        Avalonia.Media.Color.FromArgb(
            byte (Math.Clamp(input.W, 0.0f, 255.0f)),
            byte (Math.Clamp(input.X, 0.0f, 255.0f)),
            byte (Math.Clamp(input.Y, 0.0f, 255.0f)),
            byte (Math.Clamp(input.Z, 0.0f, 255.0f))
        )