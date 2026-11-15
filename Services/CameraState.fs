module CameraState

open CameraService

open System
open System.Numerics

// Simple camera state so that the camera doesn't reset between view changes.
let camera = CameraController()

let mutable sceneBounds : (Vector3 * Vector3) option = None

let fillFraction = 0.88f

let frameScene () =
    match sceneBounds with
    | Some (min, max) ->
        let center = Vector3(0.0f, (min.Y + max.Y) * 0.5f, 0.0f)
        camera.Frame(center, max.Y - min.Y, fillFraction)
    | None -> ()
    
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
    
let toolBadge (tool: string) =
    (if leftTool = tool then "L" else String.Empty) + (if rightTool = tool then "R" else String.Empty)
    
let mutable turntable = false

let setTurnTable (on: bool) =
    turntable <- on
    if on then camera.StartAutoOrbit 0.6f else camera.StopAutoOrbit ()
    changed.Trigger()
    
//Fun new light stuff
[<Literal>]
let CameraLight = "Camera" //Light emanates from the camera

[<Literal>]
let WorldLight = "World" //Light is fixed in the world

let cameraLightDirection = Vector3.Normalize(Vector3(-0.55f, 0.60f, 0.58f))
let worldLightDirection = Vector3.Normalize(Vector3(0.35f, 0.86f, 0.37f))
let mutable lightMode = CameraLight

let toggleLightMode () =
    lightMode <- if lightMode = CameraLight then WorldLight else CameraLight
    changed.Trigger()
    
let lightDirectionView (view: Matrix4x4) =
    if lightMode = CameraLight then cameraLightDirection
    else Vector3.Normalize(Vector3.TransformNormal(worldLightDirection, view))
    
    
//Stage Chrome labels
let facingLabel () =
    let turns = float camera.Yaw/(2.0*Math.PI)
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