namespace Hydaelyn_Clothiers.ViewModels

open System.Windows.Input
open Avalonia.Media

open Constants

open GearItemService

open Hydaelyn_Clothiers
open Hydaelyn_Clothiers.Services
open Hydaelyn_Clothiers.Services.CharacterItem
open Hydaelyn_Clothiers.Services.CharacterService
open Hydaelyn_Clothiers.Services.EquipSlot

open Serilog

open System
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
    
    
type FaceOption() =
    let changed = Event<ComponentModel.PropertyChangedEventHandler, ComponentModel.PropertyChangedEventArgs>()
    interface ComponentModel.INotifyPropertyChanged with
        [<CLIEvent>]
        member _.PropertyChanged = changed.Publish
    member this.Notify (name: string) =
        changed.Trigger(this, ComponentModel.PropertyChangedEventArgs(name))
        
        
type PaneTab(name: string) =
    inherit FaceOption()
    let mutable isSelected : bool = false
    member _.Name = name
    member this.IsSelected
        with get () = isSelected
        and set (v: bool) =
            if v <> isSelected then
                isSelected <- v
                this.Notify "IsSelected"
        
        
type FeatureToggle(bit: int, iconId: int, isOn: int -> bool, setOn: int -> bool -> unit) =
    inherit FaceOption()
    member _.Number = bit + 1
    member _.HasIcon = iconId > 0
    member _.Icon = GearIconService.getIcon iconId
    member this.IsOn
        with get () = isOn bit
        and set (v: bool) =
            if v <> isOn bit then
                setOn bit v
                this.Notify "IsOn"
                

type ShapeMenu(title: string, count: int, get: unit -> int, set: int -> unit) =
    inherit FaceOption()
    member _.Title = title.ToUpperInvariant()
    member _.Options = [ 1 .. count ]
    member this.Selected
        with get () = get ()
        and set (v: int) =
            if v >= 0 && v < count && v <> get () then
                set v
                this.Notify "Selected"
                
                
type IconOption(value: int, iconId: int, label: string) =
    member _.Value = value
    member _.Label = label
    member _.HasIcon = iconId > 0
    member _.Icon = GearIconService.getIcon iconId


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
            
    let rewriteAll (target: ObservableCollection<'T>) (items: 'T list) =
        items
        |> List.iteri (fun index item ->
            if index < target.Count then target[index] <- item
            else target.Add item
        )
        while target.Count > List.length items do
            target.RemoveAt(target.Count - 1)
            
    let _featureToggles = ObservableCollection<FeatureToggle>()
    let _markingToggles = ObservableCollection<FeatureToggle>()
    let _faceShapeMenus = ObservableCollection<ShapeMenu>()
    let _eyeShapeMenus = ObservableCollection<ShapeMenu>()
    let _partShapeMenus = ObservableCollection<ShapeMenu>()
    let _furPatterns = ObservableCollection<IconOption>()
    let _facePaints = ObservableCollection<IconOption>()
    let mutable _featureTitle = String.Empty
    let mutable _markingTitle = String.Empty
    let mutable _markingColorTitle = String.Empty
    let mutable _partTitle = String.Empty
    let mutable _partLengthTitle = String.Empty
    let mutable _hairColorTitle = String.Empty
    let mutable _hasLipColor = true    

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
    let mutable _selectedFacePaintColorIndex : int = -1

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
            
            let chosen = pickDefault visible current
            character.SetCharacterPart slot chosen
            if (chosen |> Option.map (fun p -> p.ModelInfo.SecondaryID)) <> currentID then this.RaisePropertyChanged(changeName)
                
                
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
        this.RaisePropertyChanged(nameof this.HasBustSlider)
        this.RaisePropertyChanged(nameof this.HasMuscleSlider)
        this.RaisePropertyChanged(nameof this.OptionColorLabel)
        this.RaisePropertyChanged(nameof this.SelectedHair)
        this.RaisePropertyChanged(nameof this.SelectedFace)
        this.RaisePropertyChanged(nameof this.SelectedEar)
        this.RaisePropertyChanged(nameof this.SelectedTail)
        this.RefreshFaceMenus()
        
    // New Face Options, yay!
    member private _.Face = character.GetCharacterCustomizations.Face
    
    member private this.UpdateFace (changeName: string) (update: CharacterService.FaceCustomizations -> CharacterService.FaceCustomizations) =
        let customizations = character.GetCharacterCustomizations
        character.SetCharacterCustomizations { customizations with Face = update customizations.Face }
        this.RaisePropertyChanged(changeName)
        
    member private _.FaceType =
        match character.GetCharacterPart GearItemSlot.Face with
        | Some part ->
            let partId = part.ModelInfo.SecondaryID
            let own = if partId > 100 then partId - 100 else partId
            let listed =
                CharaMakeMenus.find _menus character.GetCharacterTribe character.GetCharacterGender CharaMakeMenus.Face
                |> Option.map (fun menu -> menu.Options |> List.map (fun icon -> icon % 100))
                |> Option.defaultValue []
            if List.isEmpty listed then own
            else
                match List.tryFindIndex ((=) own) listed with
                | Some index -> index + 1
                | None -> 0
        | None -> 1
        
        
    member private this.RefreshFaceMenus() =
        let tribe = character.GetCharacterTribe
        let gender = character.GetCharacterGender
        let menusFor customize = CharaMakeMenus.findAll _menus tribe gender customize
        let titleOf (menu: CharaMakeMenus.Menu option) =
            menu |> Option.map (fun m -> m.Title) |> Option.defaultValue String.Empty
            
        let featureMenus = menusFor CharaMakeMenus.FacialFeatures
        let fiveToggles = featureMenus |> List.tryFind (fun m -> m.Options.Length = 5)
        let twoToggles = featureMenus |> List.tryFind (fun m -> m.Options.Length = 2)
        let icons = CharaMakeMenus.featureIcons tribe gender this.FaceType |> Async.RunSynchronously
        let isOn bit = (this.Face.Features >>> bit) &&& 1 = 1
        let isRing bit = bit >= 5 && CharacterColors.supportsLimbalRing character.GetCharacterRace
        let setOn bit on =
            this.UpdateFace (if isRing bit then cCharacterChangedFaceLook else cCharacterChangedFaceDetail) (fun face ->
                let mask = 1 <<< bit
                { face with Features = if on then face.Features ||| mask else face.Features &&& ~~~mask }
            )
        let toggles (bits: int list) =
            [
                for bit in bits ->
                    FeatureToggle(bit, Array.tryItem bit icons |> Option.defaultValue 0, isOn, setOn)
            ]
        rewriteAll _featureToggles (if fiveToggles.IsSome then toggles [ 0 .. 4 ] else [])
        rewriteAll _markingToggles (if twoToggles.IsSome then toggles [5; 6] else [])
        _featureTitle <- titleOf fiveToggles
        _markingTitle <- titleOf twoToggles
        _markingColorTitle <- titleOf (menusFor 13 |> List.tryHead)
        
        let shapeMenu customize (read: CharacterService.FaceCustomizations -> int) (write: int -> CharacterService.FaceCustomizations -> CharacterService.FaceCustomizations) =
            menusFor customize
            |> List.tryFind (fun m -> customize <> CharaMakeMenus.Tail && customize <> CharaMakeMenus.Ear || m.MenuType = CharaMakeMenus.PlainList)
            |> Option.filter (fun m -> m.Options.Length > 1)
            |> Option.map (fun m ->
                let count = m.Options.Length
                if read this.Face >= count then
                    let customizations = character.GetCharacterCustomizations
                    character.SetCharacterCustomizations
                        { customizations with Face = write 0 customizations.Face }
                ShapeMenu(m.Title, count,
                          (fun () -> read this.Face),
                          (fun v -> this.UpdateFace cCharacterChangedFaceDetail (write v))
                          )
            )
        rewriteAll _eyeShapeMenus (
            [
                shapeMenu 14 _.Eyebrows (fun v f -> { f with Eyebrows = v })
                shapeMenu 16 _.EyeShape (fun v f -> { f with EyeShape = v })
                shapeMenu 15 _.IrisSize (fun v f -> { f with IrisSize = v })
            ]
            |> List.choose id
        )
        rewriteAll _faceShapeMenus (
            [
                shapeMenu 17 _.Nose (fun v f -> { f with Nose = v })
                shapeMenu 18 _.Jaw (fun v f -> { f with Jaw = v })
                shapeMenu 19 _.Mouth (fun v f -> { f with Mouth = v })
            ]
            |> List.choose id
        )
        rewriteAll _partShapeMenus (
            [
                shapeMenu CharaMakeMenus.Tail _.EarShape (fun v f -> {f with EarShape = v}) //Ear and tail shapes share a menu, it seems?
                //shapeMenu CharaMakeMenus.Ear _.EarShape (fun v f -> {f with EarShape = v}) // Commented out, but if tails and ears ever get split properly, this will be useful
            ]
            |> List.choose id
        )
        _partTitle <- titleOf (menusFor (if this.HasEarOptions then CharaMakeMenus.Ear else CharaMakeMenus.Tail) |> List.tryHead)
        _partLengthTitle <-
            match RaceFeature.ofRace character.GetCharacterRace with
            | RaceFeature.MuscleTone -> String.Empty
            | _ -> titleOf (menusFor 21 |> List.tryHead)
        _hairColorTitle <- titleOf (menusFor 10 |> List.tryHead)
        _hasLipColor <-
            Map.isEmpty _menus
            || menusFor 20 |> List.exists (fun m -> m.MenuType = 2 || m.MenuType = 3)
        let fur = menusFor 20 |> List.tryFind (fun m -> m.MenuType = CharaMakeMenus.IconList)
        rewriteAll _furPatterns (
            match fur with
            | Some m ->
                [
                    for i, icon in List.indexed m.Options ->
                        let value = List.tryItem i m.Graphics |> Option.filter (fun g -> g > 0) |> Option.defaultValue (i + 1)
                        IconOption(value, icon, string value)
                ]
            | None -> []
        )
        
        let paints =
            match menusFor CharaMakeMenus.FacePaint |> List.tryHead with
            | Some m -> CharaMakeIcons.facePaintOptions m.Options |> Async.RunSynchronously
            | None -> []
        rewriteAll _facePaints
            [
                for number, icon in paints ->
                    IconOption(number, icon, if number = 0 then GameTerm.NoFacePaint else string number)
            ]
            
        for name in
            [
                nameof this.HasFeatureToggles; nameof this.FeatureMenuTitle
                nameof this.HasMarkingToggles; nameof this.MarkingMenuTitle
                nameof this.OptionColorLabel; nameof this.PartTitle
                nameof this.HasPartLength; nameof this.PartLengthTitle
                nameof this.PartLength; nameof this.HairColorTitle
                nameof this.HasLipColor; nameof this.HasFurPattern
                nameof this.SelectedFurPatternIndex; nameof this.HasFacePaint
                nameof this.SelectedFacePaintIndex;
            ] do
            this.RaisePropertyChanged(name)



    // Skin and hair palettes are race specific, so a new identity means new palettes
    member private this.LoadPalettesAsync() : Async<unit> =
        async {
            try
                let raceId = CharacterOptions.charaMakeRaceId character.GetCharacterTribe character.GetCharacterGender
                let kinds =
                    [ ColorPalette.Skin; ColorPalette.Hair; ColorPalette.Highlights
                      ColorPalette.EyeColor; ColorPalette.LipDark; ColorPalette.LipLight
                      ColorPalette.Tattoo; ColorPalette.FacePaintDark; ColorPalette.FacePaintLight ]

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
                this.RaisePropertyChanged(nameof this.FacePaintSwatches)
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
        let facePaint = resolve this.FacePaintPaletteKind selections.FacePaint
        
        this.SetSelection (fun _ ->
            {
                Skin = skin
                Hair = hair
                Highlights = highlights
                Eye = eye
                OddEye = oddEye
                Lip = lip
                Tattoo = tattoo
                FacePaint = facePaint
            }    
        )
        _selectedSkinIndex <- skin
        _selectedHairIndex <- hair
        _selectedHighlightIndex <- highlights
        _selectedEyeIndex <- eye
        _selectedOddEyeIndex <- oddEye
        _selectedLipIndex <- lip
        _selectedTattooIndex <- tattoo
        _selectedFacePaintColorIndex <- facePaint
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
                Facepaint = colorFor this.FacePaintPaletteKind facePaint |> Option.defaultValue colors.Facepaint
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
                nameof this.SelectedFacePaintColorIndex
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
                nameof this.ShowHair; nameof this.ShowEyes; nameof this.ShowFacePaint
            ] do
            this.RaisePropertyChanged(name)
            
    member _.ShowBody = selectedFeature = "Body"
    member _.ShowSkin = selectedFeature = "Skin"
    member _.ShowFace = selectedFeature = "Face"
    member _.ShowHair = selectedFeature = "Hair"
    member _.ShowEyes = selectedFeature = "Eyes"
    member _.ShowFacePaint = selectedFeature = "FacePaint"
    member _.FeatureTitle =
        match selectedFeature with
        | "FacePaint" -> "Face Paint"
        | other -> other
    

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
        and set(v: PartOption) =
            this.SetPart GearItemSlot.Face cCharacterChangedFace (nameof this.SelectedFace) v
            this.RefreshFaceMenus()

    member this.SelectedEar
        with get() = this.GetPart GearItemSlot.Ear this.EarOptions
        and set(v: PartOption) = this.SetPart GearItemSlot.Ear cCharacterChangedEar (nameof this.SelectedEar) v

    member this.SelectedTail
        with get() = this.GetPart GearItemSlot.Tail this.TailOptions
        and set(v: PartOption) = this.SetPart GearItemSlot.Tail cCharacterChangedTail (nameof this.SelectedTail) v
        
        
    //===============================================================
    //  Facial Features
    //===============================================================
    
    member this.FeatureToggles = _featureToggles
    member this.HasFeatureToggles = _featureToggles.Count > 0
    member this.FeatureMenuTitle = _featureTitle.ToUpperInvariant()
    member this.MarkingToggles = _markingToggles
    member this.HasMarkingToggles = _markingToggles.Count > 0
    member this.MarkingMenuTitle = _markingTitle.ToUpperInvariant()
    member this.FaceShapeMenus = _faceShapeMenus
    member this.EyeShapeMenus = _eyeShapeMenus
    member this.PartShapeMenus = _partShapeMenus
    
    member this.PartTitle = _partTitle.ToUpperInvariant()
    member this.HairColorTitle = _hairColorTitle.ToUpperInvariant()
    member this.HasLipColor = _hasLipColor
    member this.FurPatterns = _furPatterns
    member this.HasFurPattern = _furPatterns.Count > 0
    member this.SelectedFurPatternIndex
        with get() =
            _furPatterns |> Seq.tryFindIndex (fun o -> o.Value = this.Face.FurPattern) |> Option.defaultValue -1
        and set (index: int) =
            if index >= 0 && index < _furPatterns.Count then
                let v = _furPatterns[index].Value
                if v <> this.Face.FurPattern then
                    this.UpdateFace cCharacterChangedFurPattern (fun f -> { f with FurPattern = v })
                    this.RaisePropertyChanged(nameof this.SelectedFurPatternIndex)
                    
    member this.FacePaints = _facePaints
    member this.HasFacePaint = _facePaints.Count > 0
    member this.SelectedFacePaintIndex
        with get() =
            _facePaints |> Seq.tryFindIndex (fun o -> o.Value = this.Face.FacePaint) |> Option.defaultValue -1
        and set (index: int) =
            if index >= 0 && index < _facePaints.Count then
                let v = _facePaints[index].Value
                if v <> this.Face.FacePaint then
                    this.UpdateFace cCharacterChangedFaceDetail (fun f -> {f with FacePaint = v})
                    this.RaisePropertyChanged(nameof this.SelectedFacePaintIndex)
    member this.FacePaintFlipped
        with get() = this.Face.FacePaintFlipped
        and set(v: bool) =
            if v <> this.Face.FacePaintFlipped then
                this.UpdateFace cCharacterChangedFaceLook (fun f -> { f with FacePaintFlipped = v })
                this.RaisePropertyChanged(nameof this.FacePaintFlipped)
    member private this.FacePaintPaletteKind =
        if this.Face.FacePaintLight then ColorPalette.FacePaintLight else ColorPalette.FacePaintDark
    member this.FacePaintSwatches = this.SwatchesFor this.FacePaintPaletteKind
    
    member private this.SetFacePaintLight (light: bool) (isSet: bool) =
        if isSet && this.Face.FacePaintLight <> light then
            this.UpdateFace cCharacterChangedFaceLook (fun f -> { f with FacePaintLight = light })
            this.SetValue(&_selectedFacePaintColorIndex, -1, nameof this.SelectedFacePaintColorIndex)
            this.RaisePropertyChanged(nameof this.FacePaintSwatches)
            this.RaisePropertyChanged(nameof this.IsFacePaintDark)
            this.RaisePropertyChanged(nameof this.IsFacePaintLight)
            
    member this.IsFacePaintDark
        with get() = not this.Face.FacePaintLight
        and set(v: bool) = this.SetFacePaintLight false v
    member this.IsFacePaintLight
        with get() = this.Face.FacePaintLight
        and set(v: bool) = this.SetFacePaintLight true v
    member this.SelectedFacePaintColorIndex
        with get() = _selectedFacePaintColorIndex
        and set v =
            if v >= 0 && v <> this.Selections.FacePaint then
                this.SetSelection(fun sel -> {sel with FacePaint = v})
                this.SetValue(&_selectedFacePaintColorIndex, v)
                this.RenderColorAt this.FacePaintPaletteKind v
                |> Option.iter (fun color -> this.ApplyColorChange cCharacterChangedFaceLook (fun c -> {c with Facepaint = color}))
    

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

    member this.OptionColorLabel = _markingColorTitle
                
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
    
    member this.HasPartLength =
        match RaceFeature.ofRace character.GetCharacterRace with
        | RaceFeature.TailLength | RaceFeature.EarLength | RaceFeature.EarSize -> true
        | RaceFeature.MuscleTone -> false
        
    member this.PartLengthTitle = _partLengthTitle.ToUpperInvariant()
    member private this.PartIsTail = RaceFeature.ofRace character.GetCharacterRace = RaceFeature.TailLength
    member this.PartLength
        with get() =
            let customizations = character.GetCharacterCustomizations
            (if this.PartIsTail then customizations.TailLength else customizations.EarLength)
            |> Option.defaultValue 50
            |> float
        and set(v: float) =
            let customizations = character.GetCharacterCustomizations
            let current = if this.PartIsTail then customizations.TailLength else customizations.EarLength
            if Some (int v) <> current then
                if this.PartIsTail then
                    this.UpdateCustomizations (fun c -> { c with TailLength = Some (int v) })
                else
                    this.UpdateCustomizations (fun c -> { c with EarLength = Some (int v) })
                this.RaisePropertyChanged(nameof this.PartLength)

    // Bust only applies to bodies that have one
    member this.HasBustSlider = character.GetCharacterGender = XivGender.Female
    
    member this.HasMuscleSlider = RaceFeature.ofRace character.GetCharacterRace = RaceFeature.MuscleTone
    member this.MuscleTone
        with get() =
            character.GetCharacterCustomizations.MuscleTone
            |> Option.defaultValue 50
            |> float
        and set(v: float) =
            if Some (int v) <> character.GetCharacterCustomizations.MuscleTone then
                character.SetCharacterCustomizations
                    { character.GetCharacterCustomizations with MuscleTone = Some (int v) }
                this.RaisePropertyChanged(nameof this.MuscleTone)
                this.RaisePropertyChanged(cCharacterChangedMuscleTone)
    
    member this.ReloadFromState() =
        if not _allParts.IsEmpty then
            this.RewriteTribeOptions (CharacterOptions.tribeOptions character.GetCharacterRace)
            for name in
                [
                    nameof this.SelectedRace; nameof this.SelectedTribe; nameof this.SelectedGender
                    nameof this.IsMasculine; nameof this.IsFeminine
                    nameof this.Height; nameof this.Bust; nameof this.MuscleTone; nameof this.HasPartLength
                    nameof this.Heterochromia; nameof this.ApplyHighlights; nameof this.PartLength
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
        
        