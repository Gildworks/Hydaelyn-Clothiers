namespace Hydaelyn_Clothiers.Services.Animation

open Hydaelyn_Clothiers.Services.Models

module AnimationState =
    
    type Selection =
        | Idle
        | BattleStance
        | Emote of emote: int * slot: int
        
    let mutable selection = Idle
    let mutable disabled = false
    let mutable paused = false
    
    let weaponState () =
        if selection = BattleStance && not disabled && AnimationBaking.available () then WeaponAttach.drawn else WeaponAttach.stowed

