namespace Hydaelyn_Clothiers.Services.CharacterItem

open Hydaelyn_Clothiers.Services.EquipSlot

open System
open System.Numerics

open xivModdingFramework.Exd.Enums
open xivModdingFramework.Exd.FileTypes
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
        
    let tribeShortName (tribe: XivSubRace) : string =
        displayNameParts tribe |> snd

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
    let private blockRaceCodes : string list =
        [
            "0101"; "0201" //Hyur Midlander
            "0301"; "0401" //Hyur Highlander
            "0501"; "0601" //Elezen
            "1101"; "1201" //Lallafell
            "0701"; "0801" //Miqo'te
            "0901"; "1001" //Roegadyn            
            "1301"; "1401" //Au Ra
            "1501"; "1601" //Hrothgar
            "1701"; "1801" //Viera
        ]
    
    [<Literal>]
    let private blockSize = 130
    
    let private loadHairIcons () : Async<Map<string, Map<int, int>>> =
        async {
            let! rows = Ex().ReadExData(XivEx.charamakecustomize) |> Async.AwaitTask
            let value (row: Ex.ExdRow) (index: int) =
                try
                    match row.GetColumn(index) with
                    | null -> 0
                    | v -> Convert.ToInt32 v
                with _ -> 0
            
            let block (index: int) =
                let first = 1 + index * blockSize
                [
                    for r in first .. first + blockSize - 1 do
                        match rows.TryGetValue r with
                        | true, row ->
                            let feature, icon = value row 0, value row 1
                            if feature > 0 && icon > 0 then yield feature, icon
                        | _ -> ()
                ]
                |> Map.ofList
            return
                blockRaceCodes
                |> List.mapi (fun index code -> code, block index)
                |> Map.ofList
        }
        
    let private hairCache =
        Hydaelyn_Clothiers.Services.AsyncCache<Map<string, Map<int, int>>>(loadHairIcons)
        
    let hairIconTable () : Async<Map<string, Map<int, int>>> =
        hairCache.Get()
        
    let hairIconsFor (table: Map<string, Map<int, int>>) (race: XivRace) : Map<int, int> =
        table |> Map.tryFind (race.GetRaceCode()) |> Option.defaultValue Map.empty
        
        
    //Face Paint section
    let private loadCustomizeRows () =
        async {
            let! rows = Ex().ReadExData(XivEx.charamakecustomize) |> Async.AwaitTask
            return rows
        }
    
    let private customizeCache = Hydaelyn_Clothiers.Services.AsyncCache<_>(loadCustomizeRows)
    
    let facePaintOptions (menuRows: int list) : Async<(int * int) list> =
        async {
            let! rows = customizeCache.Get()
            let paintAt (r: int) =
                match rows.TryGetValue r with
                | true, row ->
                    let number = try Convert.ToInt32(row.GetColumn(0)) with _ -> 0
                    let icon = try Convert.ToInt32(row.GetColumn(1)) with _ -> 0
                    if number > 0 then Some (number, icon) else None
                | _ -> None
            let listed = menuRows |> List.choose paintAt
            let unlockable =
                match List.tryLast menuRows with
                | Some last when not listed.IsEmpty ->
                    Seq.initInfinite (fun k -> paintAt (last + 1 + k))
                    |> Seq.takeWhile Option.isSome
                    |> Seq.choose id
                    |> List.ofSeq
                | _ -> []
            return (0, 0) :: listed @ unlockable
        }
        
    let private creatorRace : Map<string, int * bool> =
        Map [
            "0101", (1, false); "0201", (1, true)
            "0301", (1, false); "0401", (1, true)
            "0501", (2, false); "0601", (2, true)
            "1101", (5, false); "1201", (5, true)
            "0701", (3, false); "0801", (3, true)
            "0901", (4, false); "1001", (4, true)
            "1301", (6, false); "1401", (6, true)
            "1501", (7, false); "1601", (7, true)
            "1701", (8, false); "1801", (8, true)
        ]
        
    //NPC parts don't usually have icons, so we filter them out here.
    let private isPlayerPart (partNumber: int) =
        partNumber < 200 && partNumber % 100 >= 1 && partNumber % 100 <= 10
        
    let private iconFromId (family: int) (race: XivRace) (partNumber: int) : int =
        if not (isPlayerPart partNumber) then 0
        else
            match creatorRace.TryFind(race.GetRaceCode()) with
            | None -> 0
            | Some (raceIndex, isFemale) ->
                let firstTribe = 130000 + raceIndex * 1000 + (if isFemale then 200 else 0)
                let iconForType = if partNumber >= 101 then firstTribe + 500 else firstTribe
                iconForType + family + (partNumber % 100)
                
    let faceIcon : XivRace -> int -> int = iconFromId 100
    let partIcon : XivRace -> int -> int = iconFromId 190
    

module CharaMakeMenus =
    //Menu indices are not a reliable way of knowing which feature the menu is affecting.
    //This is because the different races have different features that can be adjusted (eg some races have tails)
    //Rather than doing this in a sane way and appending different features to the END of a standardized list of
    //menu options, FFXIV decided to insert the features where they are in the menu, shifting other later features
    //down further in the list. Since that makes it particularly susceptible to a patch reordering things, we don't
    //want to rely on hard-coded offsets or columns, we just search for each individual option manually.
    //The benefit to this is that newly added features don't break currently existing ones (hopefully).
    
    [<Literal>]
    let private firstStruct = 0
    [<Literal>]
    let private structStride = 123
    [<Literal>]
    let private structCount = 28
    
    //Offsets
    [<Literal>]
    let private menuOffset = 0
    [<Literal>]
    let private customizeOffset = 2
    [<Literal>]
    let private firstParamOffset = 3
    [<Literal>]
    let private menuTypeOffset = 110
    [<Literal>]
    let private optionCountOffset = 111
    [<Literal>]
    let private paramCount = 106
    [<Literal>]
    let private firstGraphicOffset = 113
    [<Literal>]
    let private graphicCount = 10
    
    // Features
    [<Literal>]
    let private featureIconCol = 3456
    [<Literal>]
    let private featureFaces = 8
    [<Literal>]
    let private featureOptions = 7
    
    //Actually stable (for now, at least) indices
    [<Literal>]
    let Face = 5
    [<Literal>]
    let Hair = 6
    [<Literal>]
    let Tail = 22
    [<Literal>]
    let Ear = 22
    [<Literal>]
    let FacePaint = 24
    [<Literal>]
    let FacialFeatures = 12
    
    //Tribe and Gender column indices, since these determine which actual row of the charamakecustomize sheet we use.
    [<Literal>]
    let private tribeColumn = 3534
    [<Literal>]
    let private genderColumn = 3535
    
    //What type of control the menu item uses (eg color picker vs icon)
    [<Literal>]
    let PlainList = 0 //Multi-selectors and the like
    [<Literal>]
    let IconList = 1
    [<Literal>]
    let ToggleList = 4 //Things like radio menus
    
    type Menu =
        {
            Customize   : int
            MenuType    : int
            Options     : int list
            Title       : string
            Graphics    : int list
        }
        
    type MenuTable =
        {
            Menus       : Map<int * int, Menu list>
            FeatureIcons: Map<int * int, int[][]>
        }
        
    //The sheets are chaotic, here we conform it to an actually sane schema
    let private logicalOrder (row: Ex.ExdRow) =
        let columns = row.Columns
        [|
            0 .. columns.Count - 1
        |]
        |> Array.sortBy (fun i ->
            let struct (offset, _) = columns[i]
            offset
        )
        
    let private loadMenus () : Async<MenuTable> =
        async {
            let! rows = Ex().ReadExData(XivEx.charamaketype) |> Async.AwaitTask
            let! lobby = Ex().ReadExData(XivEx.lobby) |> Async.AwaitTask
            
            let lobbyText (id: int) =
                match lobby.TryGetValue id with
                | true, row ->
                    [ 0 .. row.Columns.Count - 1 ]
                    |> List.tryPick (fun i ->
                        match (try row.GetColumn(i) with _ -> null) with
                        | :? string as text when text <> String.Empty -> Some text
                        | _ -> None
                    )
                    |> Option.defaultValue String.Empty
                | _ -> String.Empty
                
            let order =
                rows.Values
                |> Seq.tryHead
                |> Option.map logicalOrder
                |> Option.defaultValue [||]
            
            let value (row: Ex.ExdRow) (logical: int) =
                if logical < 0 || logical >= order.Length then 0
                else
                    match row.GetColumn(order[logical]) with
                    | null -> 0
                    | :? string -> 0
                    | v -> try Convert.ToInt32 v with _ -> 0
                    
            let menusOf (row: Ex.ExdRow) =
                [
                    for slot in 0 .. structCount - 1 do
                        let start = firstStruct + slot * structStride
                        if value row (start + menuOffset) > 0 then
                            let count = min(value row (start + optionCountOffset)) paramCount
                            yield
                                {
                                    Customize = value row (start + customizeOffset)
                                    MenuType = value row (start + menuTypeOffset)
                                    Options =
                                        [ for k in 0 .. count - 1 -> value row (start + firstParamOffset + k) ]
                                    Title = lobbyText (value row (start + menuOffset))
                                    Graphics =
                                        [ for k in 0 .. graphicCount - 1 -> value row (start + firstGraphicOffset + k) ]
                                }
                ]
                
            let featureIconOf (row: Ex.ExdRow) =
                [|
                    for face in 0 .. featureFaces - 1 ->
                        [|
                            for option in 0 .. featureOptions - 1 ->
                                value row (featureIconCol + face * featureOptions + option)
                        |]
                |]
            let keyed =
                [
                    for row in rows.Values do
                        let key = value row tribeColumn, value row genderColumn
                        if fst key > 0 then yield key, row
                ]                
            return
                {
                    Menus = keyed |> List.map (fun (key, row) -> key, menusOf row) |> Map.ofList
                    FeatureIcons = keyed |> List.map (fun (key, row) -> key, featureIconOf row) |> Map.ofList
                }
        }
        
    let private menuCache =
        Hydaelyn_Clothiers.Services.AsyncCache<MenuTable>(loadMenus)
        
    let menuTable () : Async<Map<int * int, Menu list>> =
        async {
            let! table = menuCache.Get()
            return table.Menus
        }
        
    let private rowKey (tribe: XivSubRace) (gender: XivGender) =
        int tribe + 1, (if gender = XivGender.Female then 1 else 0)
        
    let findAll (table: Map<int * int, Menu list>) (tribe: XivSubRace) (gender: XivGender) (customize: int) =
        table
        |> Map.tryFind (rowKey tribe gender)
        |> Option.map (List.filter (fun menu -> menu.Customize = customize))
        |> Option.defaultValue []
        
    let featureIcons (tribe: XivSubRace) (gender: XivGender) (faceType: int) : Async<int[]> =
        async {
            let! table = menuCache.Get()
            return
                table.FeatureIcons
                |> Map.tryFind (rowKey tribe gender)
                |> Option.bind (fun faces -> faces |> Array.tryItem (faceType - 1))
                |> Option.defaultValue (Array.zeroCreate featureOptions)
        }
    
    let find (table: Map<int * int, Menu list>) (tribe: XivSubRace) (gender: XivGender) (customize: int) =
        let key = int tribe + 1, (if gender = XivGender.Female then 1 else 0)
        table
        |> Map.tryFind key
        |> Option.bind (List.tryFind (fun menu -> menu.Customize = customize))
        
    let isSecondClan (tribe: XivSubRace) = (int tribe) % 2 = 1
    
    let clanPartOffset (tribe: XivSubRace) =
        if isSecondClan tribe then 100 else 0
        
    let offered (menu: Menu option) (clanOffset: int) (partNumbers: int list) : Map<int, int> =
        match menu with
        | None -> Map.empty
        | Some m when m.MenuType = IconList && m.Customize = Face ->
            m.Options
            |> List.filter (fun icon -> icon > 0)
            |> List.map (fun icon -> clanOffset + (icon % 100), icon)
            |> Map.ofList
        | Some m ->
            let clanParts =
                let mine =
                    partNumbers
                    |> List.filter (fun n ->
                        if clanOffset > 0 then n >= 100 && n < 200 else n >=1 && n < 100    
                    )
                if List.isEmpty mine then partNumbers |> List.filter (fun n -> n >= 1 && n < 200)
                else mine
                |> List.sort
            let icons = m.Options |> List.filter (fun icon -> icon > 0)
            let hasIcons = m.MenuType = IconList && not (List.isEmpty icons)
            clanParts
            |> List.truncate (List.length m.Options)
            |> List.mapi (fun i number ->
                number, (if hasIcons && i < List.length icons then icons[i] else 0)    
            )
            |> Map.ofList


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
            Math.Clamp(input.W / 255.0f, 0.0f, 1.0f)
        )


    //Okay, here's where we hit a bit of artistry:
    // It seems like the skin, hair/hair highlights, and tattoo render palettes are stored as sRGB
    //  But the material pipeline expects linear colors. Everything else is already linear.
    let toRenderColor (kind: PaletteKind) (input: Vector4) : SharpDX.Color =
        match kind with
        | Skin
        | Hair
        | Highlights
        | Tattoo
        | LipDark
        | LipLight -> toLinearDXColor input
        | _ -> toDXColor input

    //Now we just make a list of Avalonia colors for the actual UI
    let toAvaloniaColor (input: Vector4) : Avalonia.Media.Color =
        Avalonia.Media.Color.FromArgb(
            byte (Math.Clamp(input.W, 0.0f, 255.0f)),
            byte (Math.Clamp(input.X, 0.0f, 255.0f)),
            byte (Math.Clamp(input.Y, 0.0f, 255.0f)),
            byte (Math.Clamp(input.Z, 0.0f, 255.0f))
        )