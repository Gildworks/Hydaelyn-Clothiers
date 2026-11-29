namespace Hydaelyn_Clothiers.ViewModels

open System.Windows.Input

//Animation Transport. Animations aren't integrated yet, so this is mostly just superfluous.
//Mostly putting it in so I can reserve the space in the UI.
type AnimationBarViewModel() =
    inherit ViewModelBase()
    
    let noop = SimpleCommand((fun _ -> ()), (fun _ -> false)) :> ICommand
    
    member _.AnimationsAvailable = false
    member _.EmoteList : string list = List.empty
    member val SelectedEmote : string | null = null with get, set
    member _.AnimationsEnabled = false
    member val AnimationsDisabled = true with get, set
    member val PhysicsDisabled = true with get, set
    member val IsAnimationPaused = false with get, set
    
    member _.SelectTimelineCommand : ICommand = noop
    member _.FrameForwardCommand : ICommand = noop
    member _.FrameBackwardsCommand : ICommand = noop
    
    member _.Timeline0Enabled = false
    member _.Timeline1Enabled = false
    member _.Timeline2Enabled = false
    member _.Timeline3Enabled = false
    member _.Timeline4Enabled = false
    member _.Timeline5Enabled = false
    member _.Timeline6Enabled = false
    
    member _.Timeline0Selected = false
    member _.Timeline1Selected = false
    member _.Timeline2Selected = false
    member _.Timeline3Selected = false
    member _.Timeline4Selected = false
    member _.Timeline5Selected = false
    member _.Timeline6Selected = false
    