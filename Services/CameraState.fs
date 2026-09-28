module CameraState

open CameraService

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
    
let mutable turntable = false

let setTurnTable (on: bool) =
    turntable <- on
    if on then camera.StartAutoOrbit 0.6f else camera.StopAutoOrbit ()