namespace Hydaelyn_Clothiers.Services.Animation

module AnimationState =
    
    type Selection =
        | Idle
        | BattleStance
        | EmoteSlot of emote: int * slot: int
        
    let mutable selection = Idle
    let mutable disabled = false
    let mutable paused = false