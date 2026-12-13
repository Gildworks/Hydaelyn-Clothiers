module CameraService

open System
open System.Diagnostics
open System.Numerics

type CameraController(?initialDistance: float32, ?initialYaw: float32, ?initialPitch: float32, ?initialYPercentageFromBottom: float32) as this =
    //===============================================================
    // Core Orbit Parameters 
    //===============================================================
    let mutable target = Vector3.Zero
    let mutable orbitAngles = Vector2(Option.defaultValue 0.0f initialYaw, Option.defaultValue 0.0f initialPitch)
    let mutable distance = Option.defaultValue 20.0f initialDistance


    //===============================================================
    // Calculated Camera State
    //===============================================================
    let mutable position = Vector3.Zero
    let mutable up = Vector3.UnitY

    let mutable isOrbiting = false
    let mutable isPanning = false
    let mutable isDollying = false
    let mutable lastMouse = Vector2.Zero


    //===============================================================
    // Auto Orbit
    //===============================================================
    let autoOrbitClock = Stopwatch()
    let mutable autoOrbitSpeed = 0.0
    let mutable autoOrbitTurned = 0.0
    let mutable framedDistance = Option.defaultValue 20.0f initialDistance
    
    
    //===============================================================
    // Zoom Speed
    //===============================================================
    let mutable wheelSensitivity = 1.0f
    let mutable dollySensitivity = 1.0f
    

    //===============================================================
    // Main Logic
    //===============================================================
    do
        let fovY = MathF.PI/6.0f
        let p = Option.defaultValue 0.5f initialYPercentageFromBottom

        if p < 0.0f || p > 1.0f then
            raise (ArgumentOutOfRangeException("Initial Y Percentage From Bottom must be between 0.0 and 1.0"))

        let H_world = 2.0f*distance*MathF.Tan(fovY/2.0f)
        let calculatedTargetY = H_world*(0.5f - p)
        target <- Vector3(0.0f, calculatedTargetY, 0.0f)

        this.RecalculateCameraState()


    //===============================================================
    // Member Methods
    //===============================================================

    //============================
    // Start Auto Orbit
    //============================
    member _.StartAutoOrbit (speed: float) =
        autoOrbitSpeed <- speed
        autoOrbitTurned <- 0.0
        autoOrbitClock.Restart()


    //============================
    // Stop Auto Orbit
    //============================
    member _.StopAutoOrbit() =
        autoOrbitSpeed <- 0.0
        autoOrbitClock.Stop()


    //============================
    // Advance
    //============================
    member _.Advance() =
        if autoOrbitSpeed > 0.0 then
            let due = autoOrbitClock.Elapsed.TotalSeconds / autoOrbitSpeed * 2.0 * Math.PI
            let step = float32 (due - autoOrbitTurned)
            autoOrbitTurned <- due
            let yaw = MathF.IEEERemainder(orbitAngles.X + step, 2.0f*MathF.PI)
            orbitAngles <- Vector2(yaw, orbitAngles.Y)
            this.RecalculateCameraState()
            
    
    //============================
    // Framing
    //============================
    
    member this.Frame (center: Vector3, height: float32, fill: float32) =
        target <- center
        let fovY = MathF.PI/6.0f
        let fitted = MathF.Max(height, 0.01f)/MathF.Max(fill, 0.05f)
        distance <- MathF.Max(0.1f, fitted/(2.0f*MathF.Tan(fovY/2.0f)))
        framedDistance <- distance
        this.RecalculateCameraState()
        
    member _.ResetOrientation() =
        orbitAngles <- Vector2.Zero


    //============================
    // Getters
    //============================
    member this.GetPosition() = position
    member this.GetTarget() = target
    member this.GetDistance() = distance
    member _.Yaw = orbitAngles.X
    member _.Pitch = orbitAngles.Y
    member _.ZoomPercent =
        if distance > 0.0001f then framedDistance/distance*100.0f else 100.0f


    //============================
    // Setters
    //============================
    member this.SetTarget(newTarget: Vector3) =
        target <- newTarget

    member this.SetPosition(newPosition: Vector3) =
        position <- newPosition

    member this.SetDistance(newDistance: float32) =
        distance <- newDistance


    //============================
    // Recalculate Camera State
    //============================
    member this.RecalculateCameraState() =
        let R = distance
        let yaw = orbitAngles.X
        let pitch = orbitAngles.Y

        let cosPitch = MathF.Cos(pitch)
        let sinPitch = MathF.Sin(pitch)
        let cosYaw = MathF.Cos(yaw)
        let sinYaw = MathF.Sin(yaw)

        let dirToCamera = Vector3(R*cosPitch*sinYaw, R*sinPitch, R*cosPitch*cosYaw)
        position <- target + dirToCamera

        let naturalSphereUpRaw = Vector3(-R*sinPitch*sinYaw, R*cosPitch, -R*sinPitch*cosYaw)
        let correctedUpVectorRaw = naturalSphereUpRaw

        //Fallback to ensure up is valid and consistent
        if correctedUpVectorRaw.LengthSquared() < 0.0000001f then
            let viewDirNorm = if (target - position).LengthSquared() > 0.000001f then Vector3.Normalize(target - position) else -Vector3.UnitZ
            let tempRight = Vector3.Cross(viewDirNorm, Vector3.UnitY)
            let fallbackC =
                if tempRight.LengthSquared() < 0.000001f then
                    Vector3.Cross(viewDirNorm, Vector3.UnitX)
                else
                    Vector3.Cross(Vector3.Normalize(tempRight), viewDirNorm)
            up <- if fallbackC.LengthSquared() < 0.000001f then -Vector3.UnitY else Vector3.Normalize(fallbackC)

            if Vector3.Dot(up, -Vector3.UnitY) < 0.0f && (pitch > -MathF.PI/2.0f && pitch < MathF.PI/2.0f) then
                up <- -up
            if up.LengthSquared() < 0.000001f then up <- -Vector3.UnitY

        else
            up <- Vector3.Normalize(correctedUpVectorRaw)


    //===============================================================
    // Initialize
    //===============================================================

    member _.Position with get() = position
    member _.Target with get() = target
    member _.Up with get() = up
    member _.ViewMatrix = Matrix4x4.CreateLookAt(position, target, up)


    //===============================================================
    // Controls
    //===============================================================

    member _.StartOrbit(mouse: Vector2) = isOrbiting <- true; lastMouse <- mouse
    member _.StartPan(mouse: Vector2) = isPanning <- true; lastMouse <- mouse
    member _.StartDolly(mouse: Vector2) = isDollying <- true; lastMouse <- mouse

    member _.Stop() = isOrbiting <- false; isPanning <- false; isDollying <- false
    
    member _.WheelSensitivity
        with get() = wheelSensitivity
        and set (v: float32) = wheelSensitivity <- v
        
    member _.DollySensitivity
        with get() = dollySensitivity
        and set (v: float32) = dollySensitivity <- v

    member _.Zoom(delta: float32) =
        distance <- max 0.1f (distance - delta*wheelSensitivity)
        this.RecalculateCameraState()

    member _.MouseMove(current: Vector2) =
        let delta = current - lastMouse
        let sensitivity = 0.008f

        if isOrbiting then
            orbitAngles <- Vector2(orbitAngles.X - delta.X*sensitivity, orbitAngles.Y + delta.Y*sensitivity)
            this.RecalculateCameraState()
        elif isPanning then
            let panSpeed = distance*0.001f
            let zAxisLocal = if (position - target).LengthSquared() > 0.000001f then Vector3.Normalize(position - target) else Vector3.UnitZ
            let actualCameraRight = if Vector3.Cross(this.Up, zAxisLocal).LengthSquared() > 0.000001f then Vector3.Normalize(Vector3.Cross(this.Up, zAxisLocal)) else Vector3.UnitX
            let actualCameraUp = if Vector3.Cross(zAxisLocal, actualCameraRight).LengthSquared() > 0.000001f then Vector3.Normalize(Vector3.Cross(zAxisLocal, actualCameraRight)) else Vector3.UnitY

            target <- target - (delta.X*panSpeed*actualCameraRight) + (delta.Y*panSpeed*actualCameraUp)
            this.RecalculateCameraState()
        elif isDollying then
            let dollySpeed = 0.05f*dollySensitivity
            distance <- max 0.1f (distance + delta.Y*dollySpeed*distance)
            this.RecalculateCameraState()

        if isOrbiting || isPanning || isDollying then
            lastMouse <- current

    member _.GetViewMatrix() : Matrix4x4 = Matrix4x4.CreateLookAt(position, target, up)
    
    member _.GetProjectionMatrix(aspectRatio: float32) : Matrix4x4 =
        Matrix4x4.CreatePerspectiveFieldOfView(
            MathF.PI/6.0f,
            aspectRatio,
            0.1f,
            1000.0f
        )