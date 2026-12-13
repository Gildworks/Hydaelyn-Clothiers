module CameraState

open CameraService

open System
open System.Numerics

//This Camera state was simple before, but now we're getting a bit more complex. First of all, everything lives app-wide
//Because I was tired of settings resetting between views. Secondly, we now have customizable tool assignments,
//multiple lighting options, a turntable mode that actually works, and added stage chrome to help give users a
//better idea of what's going on at any given time.
let camera = CameraController()

let mutable sceneBounds : (Vector3 * Vector3) option = None

let fillFraction = 0.88f

let frameScene () =
    match sceneBounds with
    | Some (min, max) ->
        let center = Vector3(0.0f, (min.Y + max.Y) * 0.5f, 0.0f)
        camera.Frame(center, max.Y - min.Y, fillFraction)
    | None -> ()
    
    
//Mouse button tools! Now users can select which button they want to do what.
//Way better, imo, than just having permanent on-screen directions for what button does what.
[<Literal>]
let Orbit = "Orbit"
[<Literal>]
let Pan = "Pan"
[<Literal>]
let Zoom = "Zoom"

let mutable leftTool = Orbit
let mutable rightTool = Zoom

let private changed = Event<unit>()
let Changed = changed.Publish
let notifyChanged () = changed.Trigger()
let setTool (button: string) (tool: string) =
    if button = "Right" then rightTool <- tool else leftTool <- tool
    changed.Trigger()
    
//Nifty little badges to show where tools are currently assigned. This helps because technically users can assign
//the same tool to both the left and right mouse buttons, so this would make that very clear.
let toolBadge (tool: string) =
    (if leftTool = tool then "L" else "") + (if rightTool = tool then "R" else "")
    
    
// Lighting section!
[<Literal>]
let CameraLight = "Camera"
[<Literal>]
let WorldLight = "World"

let cameraLightDirection = Vector3.Normalize(Vector3(-10.5f, -10.8f, 10.6f))
let worldLightDirection = Vector3.Normalize(Vector3(0.35f, 0.86f, 0.37f))
let mutable lightMode = CameraLight

let toggleLightMode () =
    lightMode <- if lightMode = CameraLight then WorldLight else CameraLight
    changed.Trigger()
    
let lightDirection (view: Matrix4x4) =
    if lightMode = CameraLight then cameraLightDirection
    else Vector3.Normalize(Vector3.TransformNormal(worldLightDirection, view))
    

//Turntable section!    
let mutable turntable = false

let setTurnTable (on: bool) =
    turntable <- on
    if on then camera.StartAutoOrbit 0.6f else camera.StopAutoOrbit ()
    changed.Trigger()
    
    
//Stage chrome section!
let facingLabel () =
    let turns = float camera.Yaw / (2.0 * Math.PI)
    let normalized = turns - floor turns
    match int (floor (normalized*8.0 + 0.5)) % 8 with
    | 0 -> "Front"
    | 1 -> "Front Left"
    | 2 -> "Left"
    | 3 -> "Back Left"
    | 4 -> "Back"
    | 5 -> "Back Right"
    | 6 -> "Right"
    | _ -> "Front Right"
    
let zoomPercentText () = $"%.0f{camera.ZoomPercent}%%"