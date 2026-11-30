namespace Hydaelyn_Clothiers.Controls

open Avalonia.Controls.Primitives

type CommandToggle() =
    inherit ToggleButton()
    
    //Setting it up so the binding controls whether a toggle button is lit or not, cause otherwise it's confusing.
    override _.StyleKeyOverride = typeof<ToggleButton>
    
    override _.Toggle() = ()