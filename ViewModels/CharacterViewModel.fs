namespace Hydaelyn_Clothiers.ViewModels

open Avalonia.Media

open Constants

open GearItemService

open Hydaelyn_Clothiers
open Hydaelyn_Clothiers.Services.CharacterItem
open Hydaelyn_Clothiers.Services.CharacterService
open Hydaelyn_Clothiers.Services.EquipSlot

open Serilog

open System

open xivModdingFramework.General.Enums
open xivModdingFramework.Items.DataContainers


// A single selectable palette color; Index maps back to the game palette entry
type ColorSwatch =
    {
        Color   : Color
        Index   : int
    }

//Part Option so we can get names for the different parts
type PartOption(part: XivCharacter, iconId: int) =
    member _.Part = part
    member _.Name = part.Name
    member _.Number = part.ModelInfo.SecondaryID
    member _.HasIcon = iconId > 0
    //member val Icon = IconLoader(iconId)
    override _.ToString() = part.Name


type CharacterViewModel() as this =
    inherit ViewModelBase()

    // Current character state
    let character = CharacterState.character

    // Cached game data
    let mutable _allParts           : XivCharacter list = List.empty
    let mutable _fullGearList       : GearItem list = List.empty

    // Selector options
    let mutable _tribeOptions       : CharacterOptions.TribeOption list =
        CharacterOptions.tribeOptions character.GetCharacterRace

    // Part options per slot
    let mutable _hairOptions        : XivCharacter list = List.empty
    let mutable _faceOptions        : XivCharacter list = List.empty
    let mutable _earOptions         : XivCharacter list = List.empty
    let mutable _tailOptions        : XivCharacter list = List.empty

    // Color palettes: raw render values for the materials, swatches for the UI
    let mutable _renderPalettes     : Map<ColorPalette.PaletteKind, ColorPalette.Palette> = Map.empty
    let mutable _swatches           : Map<ColorPalette.PaletteKind, ColorSwatch list> = Map.empty

    // Swatch selections (-1 = nothing picked yet, keeps the game defaults)
    let mutable _selectedSkinIndex      : int = -1
    let mutable _selectedHairIndex      : int = -1
    let mutable _selectedHighlightIndex : int = -1
    let mutable _selectedEyeIndex       : int = -1
    let mutable _selectedOddEyeIndex    : int = -1
    let mutable _selectedLipIndex       : int = -1
    let mutable _selectedTattooIndex    : int = -1

    // Sliders fire continuously while dragging; coalesce the expensive geometry
    // rebuild until the value has settled
    let customizationDebounce =
        let timer = new Timers.Timer(300.0)
        timer.AutoReset <- false
        timer

    do
        customizationDebounce.Elapsed.Add(fun _ ->
            Avalonia.Threading.Dispatcher.UIThread.Post(fun () ->
                this.RaisePropertyChanged(cCharacterCustomizationsChanged)
            )
        )


    //===============================================================
    //  Internal Helpers
    //===============================================================

    member private this.SwatchesFor (kind: ColorPalette.PaletteKind) : ColorSwatch list =
        _swatches
        |> Map.tryFind kind
        |> Option.defaultValue List.empty


    // Update one color on the character; the fine-grained change name lets the
    // renderer rebuild only the materials that consume that color
    member private this.ApplyColorChange (changeName: string) (update: CharacterService.CharacterColorCustomizations -> CharacterService.CharacterColorCustomizations) =
        let customizations = character.GetCharacterCustomizations
        character.SetCharacterCustomizations { customizations with Colors = update customizations.Colors }
        this.RaisePropertyChanged(changeName)


    // Look up the render color a swatch index points at
    member private this.RenderColorAt (kind: ColorPalette.PaletteKind) (index: int) : SharpDX.Color option =
        _renderPalettes
        |> Map.tryFind kind
        |> Option.bind (fun palette -> palette.Colors |> List.tryItem index)
        |> Option.map (ColorPalette.toRenderColor kind)


    member private this.QueueCustomizationRefresh() =
        customizationDebounce.Stop()
        customizationDebounce.Start()


    member private this.UpdateCustomizations (update: CharacterService.CharacterCustomizations -> CharacterService.CharacterCustomizations) =
        character.SetCharacterCustomizations (update character.GetCharacterCustomizations)
        this.QueueCustomizationRefresh()


    // Re-derive the part lists for the current race, keeping the player's picks when
    // an equivalent part (same number) exists for the new race
    member private this.RefreshPartOptions() =
        let fullRace = character.GetCharacterFullRace

        let pickDefault (options: XivCharacter list) (current: XivCharacter option) : XivCharacter option =
            current
            |> Option.bind (fun part ->
                options |> List.tryFind (fun p -> p.ModelInfo.SecondaryID = part.ModelInfo.SecondaryID))
            |> Option.orElse (List.tryHead options)

        let refreshSlot (slot: GearItemSlot) (setOptions: XivCharacter list -> unit) =
            let options = CharacterParts.partsForRace _allParts fullRace slot
            setOptions options
            character.SetCharacterPart slot (pickDefault options (character.GetCharacterPart slot))

        refreshSlot GearItemSlot.Hair (fun v -> _hairOptions <- v)
        refreshSlot GearItemSlot.Face (fun v -> _faceOptions <- v)
        refreshSlot GearItemSlot.Ear  (fun v -> _earOptions <- v)
        refreshSlot GearItemSlot.Tail (fun v -> _tailOptions <- v)

        this.RaisePropertyChanged(nameof this.HairOptions)
        this.RaisePropertyChanged(nameof this.FaceOptions)
        this.RaisePropertyChanged(nameof this.EarOptions)
        this.RaisePropertyChanged(nameof this.TailOptions)
        this.RaisePropertyChanged(nameof this.HasEarOptions)
        this.RaisePropertyChanged(nameof this.HasTailOptions)
        this.RaisePropertyChanged(nameof this.HasTailSlider)
        this.RaisePropertyChanged(nameof this.HasEarSlider)
        this.RaisePropertyChanged(nameof this.HasBustSlider)
        this.RaisePropertyChanged(nameof this.SupportsLimbalRing)
        this.RaisePropertyChanged(nameof this.OptionColorLabel)
        this.RaisePropertyChanged(nameof this.SelectedHair)
        this.RaisePropertyChanged(nameof this.SelectedFace)
        this.RaisePropertyChanged(nameof this.SelectedEar)
        this.RaisePropertyChanged(nameof this.SelectedTail)


    // Skin and hair palettes are race specific, so a new identity means new palettes
    member private this.LoadPalettesAsync() : Async<unit> =
        async {
            try
                let raceId = CharacterOptions.charaMakeRaceId character.GetCharacterTribe character.GetCharacterGender
                let kinds =
                    [ ColorPalette.Skin; ColorPalette.Hair; ColorPalette.Highlights
                      ColorPalette.EyeColor; ColorPalette.LipDark; ColorPalette.LipLight
                      ColorPalette.Tattoo ]

                for kind in kinds do
                    let! render = ColorPalette.getPalette raceId kind ColorPalette.Render
                    // The hair UI block renders poorly as swatches; the render palette
                    // doubles as the swatch source, matching the live app's behavior
                    let! ui =
                        if kind = ColorPalette.Hair then async.Return render
                        else ColorPalette.getPalette raceId kind ColorPalette.Swatch

                    _renderPalettes <- _renderPalettes.Add(kind, render)
                    _swatches <-
                        _swatches.Add(
                            kind,
                            ui.Colors |> List.mapi (fun i color -> { Color = ColorPalette.toAvaloniaColor color; Index = i })
                        )

                this.RaisePropertyChanged(nameof this.SkinSwatches)
                this.RaisePropertyChanged(nameof this.HairSwatches)
                this.RaisePropertyChanged(nameof this.HighlightSwatches)
                this.RaisePropertyChanged(nameof this.EyeSwatches)
                this.RaisePropertyChanged(nameof this.OddEyeSwatches)
                this.RaisePropertyChanged(nameof this.LipSwatches)
                this.RaisePropertyChanged(nameof this.TattooSwatches)
            with ex ->
                Log.Error("Failed to load charamake color palettes: {Message}", ex.Message)
        }


    // Race, tribe, or gender changed: every model, palette, and part list is stale
    member private this.OnIdentityChanged() =
        async {
            this.RefreshPartOptions()
            do! this.LoadPalettesAsync()
            this.RaisePropertyChanged(cCharacterChangedIdentity)
        } |> Async.StartImmediate


    //===============================================================
    //  Initialization
    //===============================================================

    // Loads the data caches, dresses empty slots in default gear so there is a body
    // to render, and derives the part lists and palettes for the current identity
    member this.InitializeDataAsync : Async<unit> =
        async {
            try
                let! gearList = GetCachedEquipment()
                _fullGearList <- gearList

                let bodySlots = [ GearItemSlot.Head; GearItemSlot.Body; GearItemSlot.Hand; GearItemSlot.Legs; GearItemSlot.Feet ]
                for slot in bodySlots do
                    if (character.GetGearSlot slot).IsNone then
                        GearFilterService.GetDefaultItem gearList slot
                        |> Option.iter (fun item ->
                            character.SetGearSlot slot (Some { Item = item; DyeSlot1 = None; DyeSlot2 = None }))

                let! parts = CharacterParts.getCharacterParts()
                _allParts <- parts

                this.RefreshPartOptions()
                do! this.LoadPalettesAsync()
                this.RaisePropertyChanged(cCharacterChangedIdentity)
            with ex ->
                Log.Fatal("Could not initialize character builder data! {Message}", ex.Message)
        }


    //===============================================================
    //  Identity (race / tribe / gender)
    //===============================================================

    member val RaceOptions = CharacterOptions.raceOptions
    member val GenderOptions = CharacterOptions.genderOptions

    member this.TribeOptions
        with get() = _tribeOptions
        and private set(v) = this.SetValue(&_tribeOptions, v)


    member this.SelectedRace
        with get() =
            CharacterOptions.raceOptions
            |> List.find (fun option -> option.Race = character.GetCharacterRace)
        and set(v: CharacterOptions.RaceOption) =
            if v.Race <> character.GetCharacterRace then
                character.SetCharacterRace v.Race
                this.TribeOptions <- CharacterOptions.tribeOptions v.Race

                // The old tribe belongs to the old race; swap to the new race's first tribe
                if character.GetCharacterTribe.GetBaseRace() <> v.Race then
                    this.TribeOptions
                    |> List.tryHead
                    |> Option.iter (fun tribe -> character.SetCharacterTribe tribe.Tribe)

                this.RaisePropertyChanged(nameof this.SelectedRace)
                this.RaisePropertyChanged(nameof this.SelectedTribe)
                this.OnIdentityChanged()


    member this.SelectedTribe
        with get() =
            _tribeOptions
            |> List.tryFind (fun option -> option.Tribe = character.GetCharacterTribe)
            |> Option.defaultValue (List.head _tribeOptions)
        and set(v: CharacterOptions.TribeOption) =
            if v.Tribe <> character.GetCharacterTribe then
                character.SetCharacterTribe v.Tribe
                this.RaisePropertyChanged(nameof this.SelectedTribe)
                this.OnIdentityChanged()


    member this.SelectedGender
        with get() =
            CharacterOptions.genderOptions
            |> List.find (fun option -> option.Gender = character.GetCharacterGender)
        and set(v: CharacterOptions.GenderOption) =
            if v.Gender <> character.GetCharacterGender then
                character.SetCharacterGender v.Gender
                this.RaisePropertyChanged(nameof this.SelectedGender)
                this.OnIdentityChanged()


    //===============================================================
    //  Character Parts
    //===============================================================

    member private _.ToOptions (parts: XivCharacter list) (icons: Map<int, int>) =
        parts
        |> List.map (fun part ->
            let icon = icons |> Map.tryFind part.ModelInfo.SecondaryID |> Option.defaultValue 0
            PartOption(part, icon)
        )

    member this.HairOptions = this.ToOptions _hairOptions Map.empty
    member this.FaceOptions = this.ToOptions _faceOptions Map.empty
    member this.EarOptions  = this.ToOptions _earOptions Map.empty
    member this.TailOptions = this.ToOptions _tailOptions Map.empty

    // Races without the feature get no picker at all
    member this.HasEarOptions  = not _earOptions.IsEmpty
    member this.HasTailOptions = not _tailOptions.IsEmpty


    member private this.GetPart (slot: GearItemSlot) (options: PartOption list) =
        character.GetCharacterPart slot 
        |> Option.bind (fun part ->
            options |> List.tryFind (fun o -> o.Number = part.ModelInfo.SecondaryID)
        )
        |> Option.toObj

    // Ignores null: selectors briefly push null while their ItemsSource swaps during a
    // race change, and a character never truly has "no face" â€” clearing a part that no
    // longer applies is RefreshPartOptions' job, not the view's
    member private this.SetPart (slot: GearItemSlot) (changeName: string) (selectedName: string) (v: PartOption) =
        if not (obj.ReferenceEquals(v, null)) then
            let current = character.GetCharacterPart slot |> Option.map (fun p -> p.ModelInfo.SecondaryID)
            if current <> Some v.Number then
                character.SetCharacterPart slot (Some v.Part)
                this.RaisePropertyChanged(changeName)
                this.RaisePropertyChanged(selectedName)


    member this.SelectedHair
        with get() = this.GetPart GearItemSlot.Hair this.HairOptions
        and set(v: PartOption) = this.SetPart GearItemSlot.Hair cCharacterChangedHair (nameof this.SelectedHair) v

    member this.SelectedFace
        with get() = this.GetPart GearItemSlot.Face this.FaceOptions
        and set(v: PartOption) = this.SetPart GearItemSlot.Face cCharacterChangedFace (nameof this.SelectedFace) v

    member this.SelectedEar
        with get() = this.GetPart GearItemSlot.Ear this.EarOptions
        and set(v: PartOption) = this.SetPart GearItemSlot.Ear cCharacterChangedEar (nameof this.SelectedEar) v

    member this.SelectedTail
        with get() = this.GetPart GearItemSlot.Tail this.TailOptions
        and set(v: PartOption) = this.SetPart GearItemSlot.Tail cCharacterChangedTail (nameof this.SelectedTail) v


    //===============================================================
    //  Colors
    //===============================================================

    member this.SkinSwatches      = this.SwatchesFor ColorPalette.Skin
    member this.HairSwatches      = this.SwatchesFor ColorPalette.Hair
    member this.HighlightSwatches = this.SwatchesFor ColorPalette.Highlights
    member this.EyeSwatches       = this.SwatchesFor ColorPalette.EyeColor
    // The odd eye has no palette of its own in the charamake file, so it
    // borrows the eye palette.
    member this.OddEyeSwatches    = this.SwatchesFor ColorPalette.EyeColor
    member this.TattooSwatches    = this.SwatchesFor ColorPalette.Tattoo

    // The lip swatches follow the dark/light choice; "no color" shows none
    member this.LipSwatches =
        match character.GetCharacterCustomizations.Colors.LipIntensity with
        | CharacterService.LipIntensity.Dark    -> this.SwatchesFor ColorPalette.LipDark
        | CharacterService.LipIntensity.Light   -> this.SwatchesFor ColorPalette.LipLight
        | CharacterService.LipIntensity.NoColor -> List.empty


    member this.SelectedSkinIndex
        with get() = _selectedSkinIndex
        and set(v) =
            this.SetValue(&_selectedSkinIndex, v)
            this.RenderColorAt ColorPalette.Skin v
            |> Option.iter (fun color -> this.ApplyColorChange cCharacterColorChangedSkin (fun c -> { c with Skin = color }))

    member this.SelectedHairIndex
        with get() = _selectedHairIndex
        and set(v) =
            this.SetValue(&_selectedHairIndex, v)
            this.RenderColorAt ColorPalette.Hair v
            |> Option.iter (fun color -> this.ApplyColorChange cCharacterColorChangedHair (fun c -> { c with Hair = color }))

    member this.SelectedHighlightIndex
        with get() = _selectedHighlightIndex
        and set(v) =
            this.SetValue(&_selectedHighlightIndex, v)
            this.RenderColorAt ColorPalette.Highlights v
            |> Option.iter (fun color -> this.ApplyColorChange cCharacterColorChangedHighlight (fun c -> { c with HairHighlight = Some color }))

    member this.SelectedEyeIndex
        with get() = _selectedEyeIndex
        and set(v) =
            this.SetValue(&_selectedEyeIndex, v)
            this.RenderColorAt ColorPalette.EyeColor v
            |> Option.iter (fun color -> this.ApplyColorChange cCharacterColorChangedEye (fun c -> { c with MainEye = color }))

    // iris.shpk blends m_LeftColor and m_RightColor by the eye mesh's own vertex
    // colour, which is what makes two eye colours expressible at all. With
    // heterochromia off both slots take the main eye colour and the blend
    // collapses to it.
    member this.Heterochromia
        with get() = character.GetCharacterCustomizations.Colors.Heterochromia
        and set(v: bool) =
            if v <> character.GetCharacterCustomizations.Colors.Heterochromia then
                this.ApplyColorChange cCharacterColorChangedEye (fun c -> { c with Heterochromia = v })
                this.RaisePropertyChanged(nameof this.Heterochromia)

    member this.SelectedOddEyeIndex
        with get() = _selectedOddEyeIndex
        and set(v) =
            this.SetValue(&_selectedOddEyeIndex, v)
            this.RenderColorAt ColorPalette.EyeColor v
            |> Option.iter (fun color ->
                this.ApplyColorChange cCharacterColorChangedEye (fun c -> { c with OddEye = Some color }))

    // m_OptionColor0. The ring is always evaluated -- the eye palette's alpha,
    // which is the ring strength, is 255 in every entry -- so leaving this unset
    // means the ring takes the eye colour and is simply invisible.
    // m_OptionColor0 is one customize value the game presents under different
    // names per race. iris.shpk and charactertattoo.shpk read the same slot, so
    // the app carries one colour for it too -- the tattoo colour -- and only the
    // label changes.
    member this.OptionColorLabel =
        match character.GetCharacterRace with
        | XivBaseRace.AuRa   -> "Limbal Ring Color"
        | XivBaseRace.Elezen -> "Ear Clasp Color"
        | _ -> "Tattoo Color"

    // Only the limbal ring is something the iris shader draws, so it is the
    // only presentation of that colour with anything to switch off.
    member this.SupportsLimbalRing =
        CharacterColors.supportsLimbalRing character.GetCharacterRace

    member this.HasLimbalRing
        with get() = character.GetCharacterCustomizations.Colors.HasLimbalRing
        and set(v: bool) =
            if v <> character.GetCharacterCustomizations.Colors.HasLimbalRing then
                this.ApplyColorChange cCharacterColorChangedEye (fun c -> { c with HasLimbalRing = v })
                this.RaisePropertyChanged(nameof this.HasLimbalRing)
    member this.SelectedLipIndex
        with get() = _selectedLipIndex
        and set(v) =
            this.SetValue(&_selectedLipIndex, v)
            let palette =
                match character.GetCharacterCustomizations.Colors.LipIntensity with
                | CharacterService.LipIntensity.Light -> ColorPalette.LipLight
                | _ -> ColorPalette.LipDark
            this.RenderColorAt palette v
            |> Option.iter (fun color -> this.ApplyColorChange cCharacterColorChangedLip (fun c -> { c with Lips = color }))

    member this.SelectedTattooIndex
        with get() = _selectedTattooIndex
        and set(v) =
            this.SetValue(&_selectedTattooIndex, v)
            this.RenderColorAt ColorPalette.Tattoo v
            |> Option.iter (fun color -> this.ApplyColorChange cCharacterColorChangedTattoo (fun c -> { c with Tattoo = color }))


    member this.ApplyHighlights
        with get() = character.GetCharacterCustomizations.Colors.ApplyHighlights
        and set(v: bool) =
            if v <> character.GetCharacterCustomizations.Colors.ApplyHighlights then
                this.ApplyColorChange cCharacterColorChangedHighlight (fun c -> { c with ApplyHighlights = v })
                this.RaisePropertyChanged(nameof this.ApplyHighlights)


    member private this.SetLipIntensity (intensity: CharacterService.LipIntensity) (isSet: bool) =
        if isSet && character.GetCharacterCustomizations.Colors.LipIntensity <> intensity then
            this.ApplyColorChange cCharacterColorChangedLip (fun c -> { c with LipIntensity = intensity })
            this.SetValue(&_selectedLipIndex, -1, nameof this.SelectedLipIndex)
            this.RaisePropertyChanged(nameof this.LipSwatches)
            this.RaisePropertyChanged(nameof this.IsLipDark)
            this.RaisePropertyChanged(nameof this.IsLipLight)
            this.RaisePropertyChanged(nameof this.IsLipNone)

    member this.IsLipDark
        with get() = character.GetCharacterCustomizations.Colors.LipIntensity = CharacterService.LipIntensity.Dark
        and set(v: bool) = this.SetLipIntensity CharacterService.LipIntensity.Dark v

    member this.IsLipLight
        with get() = character.GetCharacterCustomizations.Colors.LipIntensity = CharacterService.LipIntensity.Light
        and set(v: bool) = this.SetLipIntensity CharacterService.LipIntensity.Light v

    member this.IsLipNone
        with get() = character.GetCharacterCustomizations.Colors.LipIntensity = CharacterService.LipIntensity.NoColor
        and set(v: bool) = this.SetLipIntensity CharacterService.LipIntensity.NoColor v


    //===============================================================
    //  Body Customizations
    //===============================================================

    member this.Height
        with get() = float character.GetCharacterCustomizations.Height
        and set(v: float) =
            if int v <> character.GetCharacterCustomizations.Height then
                this.UpdateCustomizations (fun c -> { c with Height = int v })
                this.RaisePropertyChanged(nameof this.Height)


    member this.Bust
        with get() =
            character.GetCharacterCustomizations.Bust
            |> Option.defaultValue 50
            |> float
        and set(v: float) =
            if Some (int v) <> character.GetCharacterCustomizations.Bust then
                this.UpdateCustomizations (fun c -> { c with Bust = Some (int v) })
                this.RaisePropertyChanged(nameof this.Bust)


    // Tail length and Viera ear length are the same scaling parameter in the
    // game's data -- every race carries a tail range, and races without a tail
    // spend it on their ears -- so they are two sliders over one number, and a
    // race exposes at most one of them.
    // CharacterCustomizations carries HasTailSlider, HasEarSlider and IsFemale,
    // and nothing has ever assigned them -- they sit at their defaults, with
    // IsFemale false on a character that defaults to female. So which sliders
    // apply is derived from what the race actually has: a tail slider where the
    // race offers tail models, an ear slider where it offers ear models.
    member this.HasTailSlider = not _tailOptions.IsEmpty

    member this.TailLength
        with get() =
            character.GetCharacterCustomizations.TailLength
            |> Option.defaultValue 50
            |> float
        and set(v: float) =
            if Some (int v) <> character.GetCharacterCustomizations.TailLength then
                this.UpdateCustomizations (fun c -> { c with TailLength = Some (int v) })
                this.RaisePropertyChanged(nameof this.TailLength)

    member this.HasEarSlider = not _earOptions.IsEmpty

    member this.EarLength
        with get() =
            character.GetCharacterCustomizations.EarLength
            |> Option.defaultValue 50
            |> float
        and set(v: float) =
            if Some (int v) <> character.GetCharacterCustomizations.EarLength then
                this.UpdateCustomizations (fun c -> { c with EarLength = Some (int v) })
                this.RaisePropertyChanged(nameof this.EarLength)

    // Bust only applies to bodies that have one
    member this.HasBustSlider = character.GetCharacterGender = XivGender.Female


    // Make initializable
    interface IInitializableViewModel with
        member _.InitializeAsync () : Async<unit> =
            this.InitializeDataAsync

