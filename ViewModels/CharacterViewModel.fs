namespace Hydaelyn_Clothiers.ViewModels

open System.Linq
open Avalonia.Media

open Constants

open GearItemService

open Hydaelyn_Clothiers
open Hydaelyn_Clothiers.Services.CharacterItem
open Hydaelyn_Clothiers.Services.CharacterService
open Hydaelyn_Clothiers.Services.EquipSlot

open Serilog

open System
open System.Windows.Input
open System.Collections.ObjectModel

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
    member _.Icon = GearIconService.getIcon iconId
    override _.ToString() = part.Name
    override this.Equals (o: obj) =
        match o with
        | :? PartOption as other -> other.Number = this.Number
        | _ -> false
    override this.GetHashCode() = this.Number.GetHashCode()


type CharacterViewModel() as this =
    inherit ViewModelBase()

    // Current character state
    let character = CharacterState.character

    // Cached game data
    let mutable _allParts           : XivCharacter list = List.empty
    let mutable _hairIcons          : Map<string, Map<int, int>> = Map.empty
    let mutable _menus              : Map<int * int, CharaMakeMenus.Menu list> = Map.empty
    let mutable _showNPCParts       : bool = UiState.showNPCParts ()
    let mutable _fullGearList       : GearItem list = List.empty

    // Selector options
    let mutable _tribeOptions       : ObservableCollection<CharacterOptions.TribeOption> =
        ObservableCollection<CharacterOptions.TribeOption>()
    do
        for tribe in CharacterOptions.tribeOptions character.GetCharacterRace do
            _tribeOptions.Add tribe
            

    // Part options per slot
    let mutable _hairOptions        : ObservableCollection<PartOption> = ObservableCollection<PartOption>()
    let mutable _faceOptions        : ObservableCollection<PartOption> = ObservableCollection<PartOption>()
    let mutable _earOptions         : ObservableCollection<PartOption> = ObservableCollection<PartOption>()
    let mutable _tailOptions        : ObservableCollection<PartOption> = ObservableCollection<PartOption>()
    
    //Rewrite the part options (since these change with races)
    let rewrite (target: ObservableCollection<PartOption>) (items: PartOption list) =
        items
        |> List.iteri (fun index item ->
            if index < target.Count then target[index] <- item
            else target.Add item
        )
        while target.Count > List.length items do
            target.RemoveAt(target.Count - 1)

    // Color palettes: raw render values for the materials, swatches for the UI
    let mutable _renderPalettes     : Map<ColorPalette.PaletteKind, ColorPalette.Palette> = Map.empty
    let mutable _swatches           : Map<ColorPalette.PaletteKind, ColorSwatch list> = Map.empty
    
    //Prevent color/part selections from resetting on every load
    let mutable _initialized = false
    let mutable selectedFeature = "Body"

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
        let self = WeakReference<CharacterViewModel>(this)
        CharacterDocument.Replaced.Add(fun () ->
            match self.TryGetTarget() with
            | true, vm -> vm.ReloadFromState()
            | _ -> ()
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
            
        let tribe = character.GetCharacterTribe
        let gender = character.GetCharacterGender
        let clanOffset = CharaMakeMenus.clanPartOffset tribe

        let refreshSlot
                (slot: GearItemSlot)
                (changeName: string)
                (offeredFor: int list -> Map<int, int>)
                (setOptions: PartOption list -> unit) =
            let parts = CharacterParts.partsForRace _allParts fullRace slot
            let offered = offeredFor (parts |> List.map (fun p -> p.ModelInfo.SecondaryID))
            let current = character.GetCharacterPart slot
            let currentID = current |> Option.map (fun p -> p.ModelInfo.SecondaryID)
            let visible =
                if _showNPCParts || Map.isEmpty offered then parts
                else parts |> List.filter (fun part -> offered.ContainsKey part.ModelInfo.SecondaryID)
            setOptions (this.ToOptions visible offered)
            
            let selected = pickDefault visible current
            character.SetCharacterPart slot selected
            if (selected |> Option.map (fun p -> p.ModelInfo.SecondaryID)) <> currentID then
                this.RaisePropertyChanged(changeName)
                
                
        let hairIcons = CharaMakeIcons.hairIconsFor _hairIcons fullRace
        let menuOffered customize (numbers: int list) =
            CharaMakeMenus.offered
                (CharaMakeMenus.find _menus tribe gender customize) clanOffset numbers

        refreshSlot GearItemSlot.Hair cCharacterChangedHair
            (fun _ -> hairIcons) (rewrite _hairOptions)
        refreshSlot GearItemSlot.Face cCharacterChangedFace
            (menuOffered CharaMakeMenus.Face) (rewrite _faceOptions)
        refreshSlot GearItemSlot.Ear cCharacterChangedEar
            (menuOffered CharaMakeMenus.Ear) (rewrite _earOptions)
        refreshSlot GearItemSlot.Tail cCharacterChangedTail
            (menuOffered CharaMakeMenus.Tail) (rewrite _tailOptions)

        this.RaisePropertyChanged(nameof this.HairOptions)
        this.RaisePropertyChanged(nameof this.FaceOptions)
        this.RaisePropertyChanged(nameof this.EarOptions)
        this.RaisePropertyChanged(nameof this.TailOptions)
        this.RaisePropertyChanged(nameof this.HasEarOptions)
        this.RaisePropertyChanged(nameof this.HasTailOptions)
        this.RaisePropertyChanged(nameof this.HasTailSlider)
        this.RaisePropertyChanged(nameof this.HasEarSlider)
        this.ConfirmAvailableFeatures()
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
                    let! ui =
                        if kind = ColorPalette.Hair then async.Return render
                        else ColorPalette.getPalette raceId kind ColorPalette.Swatch

                    _renderPalettes <- _renderPalettes.Add(kind, render)
                    _swatches <-
                        _swatches.Add(
                            kind,
                            ui.Colors |> List.mapi (fun i color -> { Color = ColorPalette.toAvaloniaColor color; Index = i })
                        )
                        
                // Apply default colors so that we don't get weird clowns every time we load a fresh character
                this.ApplyPaletteDefaults()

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
        
    // Quick private members to actually apply default colors
    member private _.Selections = character.GetCharacterCustomizations.ColorSelections
    
    member private this.SetSelection (update: CharacterService.CharacterColorSelections -> CharacterService.CharacterColorSelections) =
        let customizations = character.GetCharacterCustomizations
        character.SetCharacterCustomizations
            { customizations with ColorSelections = update customizations.ColorSelections }
    
    member private this.ApplyPaletteDefaults() =
        let resolve (kind: ColorPalette.PaletteKind) (stored: int) =
            let available =
                _renderPalettes |> Map.tryFind kind
                |> Option.map (fun palette -> List.length palette.Colors)
                |> Option.defaultValue 0
            if stored >= 0 && stored < available then stored
            else ColorPalette.Defaults.forPaletteKind kind
        
        let selections = this.Selections
        let lipKind =
            match character.GetCharacterCustomizations.Colors.LipIntensity with
            | CharacterService.LipIntensity.Light -> ColorPalette.LipLight
            | _ -> ColorPalette.LipDark
        let skin = resolve ColorPalette.Skin selections.Skin
        let hair = resolve ColorPalette.Hair selections.Hair
        let highlights = resolve ColorPalette.Highlights selections.Highlights
        let eye = resolve ColorPalette.EyeColor selections.Eye
        let oddEye = if selections.OddEye >= 0 then resolve ColorPalette.EyeColor selections.OddEye else -1
        let lip = resolve lipKind selections.Lip
        let tattoo = resolve ColorPalette.Tattoo selections.Tattoo
        
        this.SetSelection (fun _ ->
            {
                Skin = skin
                Hair = hair
                Highlights = highlights
                Eye = eye
                OddEye = oddEye
                Lip = lip
                Tattoo = tattoo
            }    
        )
        _selectedSkinIndex <- skin
        _selectedHairIndex <- hair
        _selectedHighlightIndex <- highlights
        _selectedEyeIndex <- eye
        _selectedLipIndex <- lip
        _selectedTattooIndex <- tattoo
        _selectedOddEyeIndex <- oddEye
        let customizations = character.GetCharacterCustomizations
        let colors = customizations.Colors
        let colorFor kind index = this.RenderColorAt kind index
        let updated =
            { colors with
                Skin = colorFor ColorPalette.Skin skin |> Option.defaultValue colors.Skin
                Hair = colorFor ColorPalette.Hair hair |> Option.defaultValue colors.Hair
                HairHighlight = colorFor ColorPalette.Highlights highlights
                MainEye = colorFor ColorPalette.EyeColor eye |> Option.defaultValue colors.MainEye
                OddEye = if oddEye >= 0 then colorFor ColorPalette.EyeColor oddEye else colors.OddEye
                Lips = colorFor lipKind lip |> Option.defaultValue colors.Lips
                Tattoo = colorFor ColorPalette.Tattoo tattoo |> Option.defaultValue colors.Tattoo
            }
        character.SetCharacterCustomizations { customizations with Colors = updated }
        
        for name in
            [
                nameof this.SelectedSkinIndex
                nameof this.SelectedHairIndex
                nameof this.SelectedHighlightIndex
                nameof this.SelectedEyeIndex
                nameof this.SelectedOddEyeIndex
                nameof this.SelectedLipIndex
                nameof this.SelectedTattooIndex
            ] do
            this.RaisePropertyChanged(name)
        this.RaisePropertyChanged(cCharacterChangedColors)
        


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
            if _initialized then () else
            _initialized <- true
            try
                do! CharacterDocument.settled ()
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
                
                let! hairIcons = CharaMakeIcons.hairIconTable()
                _hairIcons <- hairIcons
                
                let! menus = CharaMakeMenus.menuTable()
                _menus <- menus

                this.RefreshPartOptions()
                do! this.LoadPalettesAsync()
                this.RaisePropertyChanged(cCharacterChangedIdentity)
            with ex ->
                Log.Fatal("Could not initialize character builder data! {Message}", ex.Message)
        }


    //===============================================================
    //  Identity (race / tribe / gender)
    //===============================================================
    
    member this.SelectedFeature
        with get () = selectedFeature
        and set (value: string) =
            if value <> selectedFeature then
                selectedFeature <- value
                this.RaiseFeatureChanged()
                
    member private this.RaiseFeatureChanged() =
        for name in
            [
                nameof this.SelectedFeature; nameof this.FeatureTitle
                nameof this.ShowBody; nameof this.ShowSkin; nameof this.ShowFace
                nameof this.ShowHair; nameof this.ShowEyes; nameof this.ShowMarkings
                nameof this.ShowEars; nameof this.ShowTail
            ] do
            this.RaisePropertyChanged(name)
            
    member _.ShowBody = selectedFeature = "Body"
    member _.ShowSkin = selectedFeature = "Skin"
    member _.ShowFace = selectedFeature = "Face"
    member _.ShowHair = selectedFeature = "Hair"
    member _.ShowEyes = selectedFeature = "Eyes"
    member _.ShowMarkings = selectedFeature = "Markings"
    member _.ShowEars = selectedFeature = "Ears"
    member _.ShowTail = selectedFeature = "Tail"
    member _.FeatureTitle = selectedFeature
    
    
    member private this.ConfirmAvailableFeatures() =
        let stillThere =
            match selectedFeature with
            | "Ears" -> this.HasEarOptions
            | "Tail" -> this.HasTailOptions
            | _ -> true
        if not stillThere then
            selectedFeature <- "Body"
            this.RaiseFeatureChanged()

    member val RaceOptions = CharacterOptions.raceOptions
    member val GenderOptions = CharacterOptions.genderOptions

    member this.TribeOptions = _tribeOptions
    
    member private this.RewriteTribeOptions (tribes: CharacterOptions.TribeOption list) =
        tribes
        |> List.iteri (fun index tribe ->
            if index < _tribeOptions.Count then _tribeOptions[index] <- tribe
            else _tribeOptions.Add tribe
        )
        while _tribeOptions.Count > List.length tribes do
            _tribeOptions.RemoveAt(_tribeOptions.Count - 1)
    
    member this.SelectedRace
        with get() =
            CharacterOptions.raceOptions
            |> List.find (fun option -> option.Race = character.GetCharacterRace)
        and set(v: CharacterOptions.RaceOption) =
            if not (obj.ReferenceEquals(v, null)) && v.Race <> character.GetCharacterRace then
                character.SetCharacterRace v.Race
                let tribes = CharacterOptions.tribeOptions v.Race
                if character.GetCharacterTribe.GetBaseRace() <> v.Race then
                    tribes
                    |> List.tryHead
                    |> Option.iter (fun tribe -> character.SetCharacterTribe tribe.Tribe)
                this.RewriteTribeOptions tribes
                this.RaisePropertyChanged(nameof this.SelectedRace)
                this.RaisePropertyChanged(nameof this.SelectedTribe)
                this.OnIdentityChanged()


    member this.SelectedTribe
        with get() =
            _tribeOptions
            |> Seq.tryFind (fun o -> o.Tribe = character.GetCharacterTribe)
            |> Option.defaultValue (Seq.head _tribeOptions)
        and set(v: CharacterOptions.TribeOption) =
            let valid =
                not (obj.ReferenceEquals(v, null))
                && v.Tribe.GetBaseRace() = character.GetCharacterRace
            if valid && v.Tribe <> character.GetCharacterTribe then
                character.SetCharacterTribe v.Tribe
                this.RaisePropertyChanged(nameof this.SelectedTribe)
                this.OnIdentityChanged()


    member this.SelectedGender
        with get() =
            CharacterOptions.genderOptions
            |> List.find (fun option -> option.Gender = character.GetCharacterGender)
        and set(v: CharacterOptions.GenderOption) =
            if not (obj.ReferenceEquals(v, null)) && v.Gender <> character.GetCharacterGender then
                character.SetCharacterGender v.Gender
                this.RaisePropertyChanged(nameof this.SelectedGender)
                this.RaisePropertyChanged(nameof this.IsMasculine)
                this.RaisePropertyChanged(nameof this.IsFeminine)
                this.OnIdentityChanged()
                
    member this.IsMasculine = character.GetCharacterGender = XivGender.Male
    member this.IsFeminine = character.GetCharacterGender = XivGender.Female
    member this.SetGenderCommand : ICommand =
        SimpleCommand(fun p ->
            match p with
            | :? string as name ->
                let gender = if name = "Male" then XivGender.Male else XivGender.Female
                CharacterOptions.genderOptions
                |> List.tryFind (fun option -> option.Gender = gender)
                |> Option.iter (fun option -> this.SelectedGender <- option)
            | _ -> ()
            )


    //===============================================================
    //  Character Parts
    //===============================================================

    member private _.ToOptions (parts: XivCharacter list) (icons: Map<int, int>) =
        parts
        |> List.map (fun part ->
            let icon = icons |> Map.tryFind part.ModelInfo.SecondaryID |> Option.defaultValue 0
            PartOption(part, icon)
        )
        
    member this.ShowNPCParts
        with get() = _showNPCParts
        and set (v: bool) =
            if v <> _showNPCParts then
                _showNPCParts <- v
                UiState.setShowNPCParts v
                this.RefreshPartOptions()
                this.RaisePropertyChanged(nameof this.ShowNPCParts)
                
    member this.HairOptions = _hairOptions
    member this.FaceOptions = _faceOptions
    member this.EarOptions  = _earOptions
    member this.TailOptions = _tailOptions

    // Races without the feature get no picker at all
    member this.HasEarOptions  = _earOptions.Count > 0
    member this.HasTailOptions = _tailOptions.Count > 0


    member private this.GetPart (slot: GearItemSlot) (options: PartOption seq) =
        character.GetCharacterPart slot 
        |> Option.bind (fun part ->
            options |> Seq.tryFind (fun o -> o.Number = part.ModelInfo.SecondaryID)
        )
        |> Option.toObj

    // Ignores null: selectors briefly push null while their ItemsSource swaps during a
    // race change, and a character never truly has "no face" clearing a part that no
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
        and set v =
            if v >= 0 && v <> this.Selections.Skin then
                this.SetSelection(fun sel -> {sel with Skin = v })
                this.SetValue(&_selectedSkinIndex, v)
                this.RenderColorAt ColorPalette.Skin v
                |> Option.iter (fun color -> this.ApplyColorChange cCharacterColorChangedSkin (fun c -> { c with Skin = color }))

    member this.SelectedHairIndex
        with get() = _selectedHairIndex
        and set v =
            if v >= 0 && v <> this.Selections.Hair then
                this.SetSelection(fun sel -> {sel with Hair = v })
                this.SetValue(&_selectedHairIndex, v)
                this.RenderColorAt ColorPalette.Hair v
                |> Option.iter (fun color -> this.ApplyColorChange cCharacterColorChangedHair (fun c -> { c with Hair = color }))

    member this.SelectedHighlightIndex
        with get() = _selectedHighlightIndex
        and set v =
                if v >= 0 && v <> this.Selections.Highlights then
                    this.SetSelection(fun sel -> {sel with Highlights = v })
                this.SetValue(&_selectedHighlightIndex, v)
                this.RenderColorAt ColorPalette.Highlights v
                |> Option.iter (fun color -> this.ApplyColorChange cCharacterColorChangedHighlight (fun c -> { c with HairHighlight = Some color }))

    member this.SelectedEyeIndex
        with get() = _selectedEyeIndex
        and set v =
            if v >= 0 && v <> this.Selections.Eye then
                this.SetSelection(fun sel -> {sel with Eye = v })
                this.SetValue(&_selectedEyeIndex, v)
                this.RenderColorAt ColorPalette.EyeColor v
                |> Option.iter (fun color -> this.ApplyColorChange cCharacterColorChangedEye (fun c -> { c with MainEye = color }))

    member this.Heterochromia
        with get() = character.GetCharacterCustomizations.Colors.Heterochromia
        and set(v: bool) =
            if v <> character.GetCharacterCustomizations.Colors.Heterochromia then
                this.ApplyColorChange cCharacterColorChangedEye (fun c -> { c with Heterochromia = v })
                this.RaisePropertyChanged(nameof this.Heterochromia)

    member this.SelectedOddEyeIndex
        with get() = _selectedOddEyeIndex
        and set v =
            if v >= 0 then
                this.SetSelection(fun sel -> { sel with OddEye = v })
                this.SetValue(&_selectedOddEyeIndex, v)
                this.RenderColorAt ColorPalette.EyeColor v
                |> Option.iter (fun color ->
                    this.ApplyColorChange cCharacterColorChangedEye (fun c -> { c with OddEye = Some color }))

    member this.OptionColorLabel =
        match character.GetCharacterRace with
        | XivBaseRace.AuRa   -> "Limbal Ring Color"
        | XivBaseRace.Elezen -> "Ear Clasp Color"
        | _ -> "Tattoo Color"

    // Only Au Ra gets Limbal Ring options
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
        and set v =
            if v >= 0 && v <> this.Selections.Lip then
                this.SetSelection(fun sel -> {sel with Lip = v })
                this.SetValue(&_selectedLipIndex, v)
                let palette =
                    match character.GetCharacterCustomizations.Colors.LipIntensity with
                    | CharacterService.LipIntensity.Light -> ColorPalette.LipLight
                    | _ -> ColorPalette.LipDark
                this.RenderColorAt palette v
                |> Option.iter (fun color -> this.ApplyColorChange cCharacterColorChangedLip (fun c -> { c with Lips = color }))

    member this.SelectedTattooIndex
        with get() = _selectedTattooIndex
        and set v =
            if v >= 0 && v <> this.Selections.Tattoo then
                this.SetSelection(fun sel -> {sel with Tattoo = v })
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

    member this.HasTailSlider = _tailOptions.Count > 0

    member this.TailLength
        with get() =
            character.GetCharacterCustomizations.TailLength
            |> Option.defaultValue 50
            |> float
        and set(v: float) =
            if Some (int v) <> character.GetCharacterCustomizations.TailLength then
                this.UpdateCustomizations (fun c -> { c with TailLength = Some (int v) })
                this.RaisePropertyChanged(nameof this.TailLength)

    member this.HasEarSlider = _earOptions.Count > 0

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
    
    member this.ReloadFromState() =
        if not _allParts.IsEmpty then
            this.RewriteTribeOptions (CharacterOptions.tribeOptions character.GetCharacterRace)
            for name in
                [
                    nameof this.SelectedRace; nameof this.SelectedTribe; nameof this.SelectedGender
                    nameof this.IsMasculine; nameof this.IsFeminine
                    nameof this.Height; nameof this.Bust; nameof this.TailLength; nameof this.EarLength
                    nameof this.Heterochromia; nameof this.ApplyHighlights; nameof this.HasLimbalRing
                    nameof this.IsLipDark; nameof this.IsLipLight; nameof this.IsLipNone; nameof this.LipSwatches
                ] do
                this.RaisePropertyChanged(name)
            this.OnIdentityChanged()


    // Make initializable
    interface IInitializableViewModel with
        member _.InitializeAsync () : Async<unit> =
            this.InitializeDataAsync
            
            
    //Commands
    member this.SelectFeatureCommand : ICommand =
        SimpleCommand(fun p ->
            match p with
            | :? string as value -> this.SelectedFeature <- value
            | _ -> ()
        )
        
        