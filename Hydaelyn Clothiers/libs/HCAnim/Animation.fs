namespace HCAnim

open System
open System.Text

exception AnimToolsError of message: string

[<AutoOpen>]
module private NativeHelpers =
    let fail context =
        let detail = Native.lastError ()
        raise (AnimToolsError $"{context}: {detail}")

    let check context value =
        if value < 0 then fail context
        value

module Runtime =
    let mutable private initialized = false

    let initialize () =
        if not initialized then
            if Native.hcat_initialize () <> 0 then fail "hcat_initialize"
            initialized <- true

    let shutdown () =
        if initialized then
            Native.hcat_shutdown ()
            initialized <- false

type AnimContainer internal (handle: nativeint) =
    let mutable handle = handle

    member internal _.Handle =
        if handle = 0n then raise (AnimToolsError "Container has been disposed.")
        handle

    member this.SkeletonCount = Native.hcat_get_skeleton_count this.Handle |> check "skeleton count"
    member this.AnimationCount = Native.hcat_get_animation_count this.Handle |> check "animation count"
    member this.BindingCount = Native.hcat_get_binding_count this.Handle |> check "binding count"

    static member LoadPayload(data: byte[]) =
        Runtime.initialize ()
        let h = Native.hcat_load_container (data, data.Length)
        if h = 0n then fail "hcat_load_container"
        new AnimContainer(h)

    interface IDisposable with
        member _.Dispose() =
            if handle <> 0n then
                Native.hcat_destroy_container handle
                handle <- 0n

type Skeleton internal (container: AnimContainer, skeletonIndex: int) =
    let boneCount = Native.hcat_get_bone_count (container.Handle, skeletonIndex) |> check "bone count"

    let boneNames =
        Array.init boneCount (fun i ->
            let sb = StringBuilder 256
            Native.hcat_get_bone_name (container.Handle, skeletonIndex, i, sb, sb.Capacity)
            |> check "bone name" |> ignore
            sb.ToString()
        )

    let parentIndices =
        let arr = Array.zeroCreate<int16> boneCount
        Native.hcat_get_parent_indices (container.Handle, skeletonIndex, arr, boneCount)
        |> check "parent indices" |> ignore
        arr

    let referencePose =
        let arr = Array.zeroCreate<BoneTransform> boneCount
        Native.hcat_get_reference_pose (container.Handle, skeletonIndex, arr, boneCount * 10)
        |> check "reference pose" |> ignore
        arr

    member _.Container = container
    member internal _.Index = skeletonIndex
    member _.BoneCount = boneCount
    member _.BoneNames: string[] = boneNames
    member _.ParentIndices: int16[] = parentIndices
    member _.ReferencePose: BoneTransform[] = referencePose

    member _.Dispose() = (container :> IDisposable).Dispose()
    interface IDisposable with
        member this.Dispose() = this.Dispose()

type AnimationClip internal (container: AnimContainer, name: string, bindingIndex: int, animationIndex: int) =
    member _.Container = container
    member _.Name = name
    member internal _.BindingIndex = bindingIndex
    member internal _.AnimationIndex = animationIndex
    member _.Duration =
        let d = Native.hcat_get_duration (container.Handle, animationIndex)
        if d < 0.0f then fail "duration"
        d
    member _.OriginalFrameCount =
        Native.hcat_get_original_frame_count (container.Handle, animationIndex) |> check "frame count"
    member _.TransformTrackCount =
        Native.hcat_get_transform_track_count (container.Handle, animationIndex) |> check "track count"
    member _.TrackToBoneIndices =
        let n = Native.hcat_get_track_to_bone_indices (container.Handle, bindingIndex, null, 0) |> check "track map size"
        let arr = Array.zeroCreate<int16> n
        if n > 0 then
            Native.hcat_get_track_to_bone_indices (container.Handle, bindingIndex, arr, n) |> check "track map" |> ignore
        arr
    member _.BlendHint =
        Native.hcat_get_blend_hint (container.Handle, bindingIndex) |> check "blend hint"

type Pose =
    {
        Local: BoneTransform[]
        Model: BoneTransform[]
    }

type BakedAnimation =
    {
        ClipName: string
        BoneNames: string[]
        ParentIndices: int16[]
        ReferenceLocalPose: BoneTransform[]
        FrameCount: int
        SecondsPerFrame: float32
        Duration: float32
        LocalFrames: BoneTransform[][]
        ModelFrames: BoneTransform[][]
        AnimatedBones: bool[]
        BlendHint: int
    }

type PapAnimationSet internal (container: AnimContainer, pap: Formats.PapFile) =
    let clips =
        pap.Animations
        |> Array.map (fun a -> AnimationClip(container, a.Name, a.ContainerIndex, a.ContainerIndex))

    member _.Container = container
    member _.ModelId = pap.ModelId
    member _.Clips: AnimationClip[] = clips
    member this.Item with get (i: int) = clips[i]

    member _.Dispose() = (container :> IDisposable).Dispose()
    interface IDisposable with
        member this.Dispose() = this.Dispose()

module FFXIV =

    let loadSkeleton (sklbBytes: byte[]) : Skeleton =
        let sklb = Formats.parseSklb sklbBytes
        let container = AnimContainer.LoadPayload sklb.Payload
        if container.SkeletonCount < 1 then
            (container :> IDisposable).Dispose()
            raise (AnimToolsError "No skeleton found in .sklb payload."
            )
        new Skeleton(container, 0)

    let loadSkeletonFile (path: string) = loadSkeleton (IO.File.ReadAllBytes path)

    let loadPap (papBytes: byte[]) : PapAnimationSet =
        let pap = Formats.parsePap papBytes
        let container = AnimContainer.LoadPayload pap.Payload
        new PapAnimationSet(container, pap)

    let loadPapFile (path: string) = loadPap (IO.File.ReadAllBytes path)

    let samplePose (skeleton: Skeleton) (clip: AnimationClip) (time: float32) : Pose =
        let n = skeleton.BoneCount
        let localArr = Array.zeroCreate<BoneTransform> n
        let modelArr = Array.zeroCreate<BoneTransform> n
        Native.hcat_sample_pose (
            skeleton.Container.Handle, skeleton.Index,
            clip.Container.Handle, clip.BindingIndex,
            time, localArr, modelArr, n * 10
        )
        |> check "hcat_sample_pose" |> ignore
        {
            Local = localArr
            Model = modelArr
        }

    let bake (skeleton: Skeleton) (clip: AnimationClip) (fps: float32 option) : BakedAnimation =
        let n = skeleton.BoneCount
        let duration = clip.Duration
        let frameCount, spf =
            match fps with
            | Some f when f > 0.0f ->
                let count = max 2 (int (round (duration * f)) + 1)
                count, duration / float32 (count - 1)
            | _ ->
                let count = max 2 clip.OriginalFrameCount
                count, duration / float32 (count - 1)

        let flatLocal = Array.zeroCreate<BoneTransform> (frameCount * n)
        let flatModel = Array.zeroCreate<BoneTransform> (frameCount * n)
        Native.hcat_bake_pose (
            skeleton.Container.Handle, skeleton.Index,
            clip.Container.Handle, clip.BindingIndex,
            frameCount, spf, flatLocal, flatModel,
            int64 frameCount * int64 n * 10L
        )
        |> check "hcat_bake_pose" |> ignore

        let split (flat: BoneTransform[]) =
            Array.init frameCount (fun f -> Array.sub flat (f * n) n)

        let animated = Array.zeroCreate<bool> n
        match clip.TrackToBoneIndices with
        | [||] ->
            for b in 0 .. (min clip.TransformTrackCount n) - 1 do animated.[b] <- true
        | map ->
            for b in map do
                if b >= 0s && int b < n then animated.[int b] <- true

        {
            ClipName = clip.Name
            BoneNames = skeleton.BoneNames
            ParentIndices = skeleton.ParentIndices
            ReferenceLocalPose = skeleton.ReferencePose
            FrameCount = frameCount
            SecondsPerFrame = spf
            Duration = duration
            LocalFrames = split flatLocal
            ModelFrames = split flatModel
            AnimatedBones = animated
            BlendHint = clip.BlendHint
        }

    let sampleTracks (clip: AnimationClip) (time: float32) : BoneTransform[] =
        let n = clip.TransformTrackCount
        let arr = Array.zeroCreate<BoneTransform> n
        Native.hcat_sample_tracks (clip.Container.Handle, clip.AnimationIndex, time, arr, n * 10)
        |> check "hcat_sample_tracks" |> ignore
        arr
