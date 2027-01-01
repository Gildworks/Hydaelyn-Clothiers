namespace Hydaelyn_Clothiers.ViewModels

open ConfigService
open Hydaelyn_Clothiers.Services

type Editors(icons: IIconService) =
    let crafterLevels () : Map<string, int> =
        Current()
        |> Option.bind _.CrafterProfile
        |> Option.map _.CrafterLevels
        |> Option.defaultValue Map.empty
        
    let filters : Lazy<FilterPaneViewModel> = lazy FilterPaneViewModel(icons, crafterLevels ())
    let glamour : Lazy<GlamourViewModel> = lazy GlamourViewModel(filters.Value)
    let character : Lazy<CharacterViewModel> = lazy CharacterViewModel()
    let animation : Lazy<AnimationPaneViewModel> = lazy AnimationPaneViewModel()
    
    member _.Filters : FilterPaneViewModel = filters.Value
    member _.Glamour : GlamourViewModel = glamour.Value
    member _.Character : CharacterViewModel = character.Value
    member _.Animation : AnimationPaneViewModel = animation.Value