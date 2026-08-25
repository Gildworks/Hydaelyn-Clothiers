module CameraState

open CameraService

// Simple camera state so that the camera doesn't reset between view changes.
let camera = CameraController()