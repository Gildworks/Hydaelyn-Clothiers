namespace HCAnim

open System.Numerics
open System.Runtime.InteropServices

[<Struct; StructLayout(LayoutKind.Sequential)>]
type BoneTransform =
    {
        Translation: Vector3
        Rotation: Quaternion
        Scale: Vector3
    }

    member this.ToMatrix() =
        Matrix4x4.CreateScale this.Scale
        * Matrix4x4.CreateFromQuaternion this.Rotation
        * Matrix4x4.CreateTranslation this.Translation

module internal Native =

    [<Literal>]
    let Dll = "HCAnimTools"

    [<DllImport(Dll, CallingConvention = CallingConvention.Cdecl)>]
    extern int32 hcat_initialize()

    [<DllImport(Dll, CallingConvention = CallingConvention.Cdecl)>]
    extern void hcat_shutdown()

    [<DllImport(Dll, CallingConvention = CallingConvention.Cdecl)>]
    extern nativeint hcat_get_last_error()

    [<DllImport(Dll, CallingConvention = CallingConvention.Cdecl)>]
    extern nativeint hcat_load_container(byte[] data, int32 size)

    [<DllImport(Dll, CallingConvention = CallingConvention.Cdecl)>]
    extern void hcat_destroy_container(nativeint container)

    [<DllImport(Dll, CallingConvention = CallingConvention.Cdecl)>]
    extern int32 hcat_get_skeleton_count(nativeint container)

    [<DllImport(Dll, CallingConvention = CallingConvention.Cdecl)>]
    extern int32 hcat_get_animation_count(nativeint container)

    [<DllImport(Dll, CallingConvention = CallingConvention.Cdecl)>]
    extern int32 hcat_get_binding_count(nativeint container)

    [<DllImport(Dll, CallingConvention = CallingConvention.Cdecl)>]
    extern int32 hcat_get_bone_count(nativeint container, int32 skeletonIndex)

    [<DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)>]
    extern int32 hcat_get_bone_name(
        nativeint container, int32 skeletonIndex, int32 boneIndex,
        System.Text.StringBuilder buffer, int32 bufferSize
    )

    [<DllImport(Dll, CallingConvention = CallingConvention.Cdecl)>]
    extern int32 hcat_get_parent_indices(
        nativeint container, int32 skeletonIndex, [<In; Out>] int16[] out, int32 capacity
    )

    [<DllImport(Dll, CallingConvention = CallingConvention.Cdecl)>]
    extern int32 hcat_get_reference_pose(
        nativeint container, int32 skeletonIndex, [<In; Out>] BoneTransform[] out, int32 capacityFloats
    )

    [<DllImport(Dll, CallingConvention = CallingConvention.Cdecl)>]
    extern float32 hcat_get_duration(nativeint container, int32 animationIndex)

    [<DllImport(Dll, CallingConvention = CallingConvention.Cdecl)>]
    extern int32 hcat_get_original_frame_count(nativeint container, int32 animationIndex)

    [<DllImport(Dll, CallingConvention = CallingConvention.Cdecl)>]
    extern int32 hcat_get_transform_track_count(nativeint container, int32 animationIndex)

    [<DllImport(Dll, CallingConvention = CallingConvention.Cdecl)>]
    extern int32 hcat_get_track_to_bone_indices(
        nativeint container, int32 bindingIndex, [<In; Out>] int16[] out, int32 capacity
    )

    [<DllImport(Dll, CallingConvention = CallingConvention.Cdecl)>]
    extern int32 hcat_get_blend_hint(nativeint container, int32 bindingIndex)

    [<DllImport(Dll, CallingConvention = CallingConvention.Cdecl)>]
    extern int32 hcat_sample_pose(
        nativeint skeletonContainer, int32 skeletonIndex,
        nativeint animationContainer, int32 bindingIndex,
        float32 time,
        [<In; Out>] BoneTransform[] outLocal, [<In; Out>] BoneTransform[] outModel, int32 capacityFloatsEach
    )

    [<DllImport(Dll, CallingConvention = CallingConvention.Cdecl)>]
    extern int32 hcat_bake_pose(
        nativeint skeletonContainer, int32 skeletonIndex,
        nativeint animationContainer, int32 bindingIndex,
        int32 frameCount, float32 secondsPerFrame,
        [<In; Out>] BoneTransform[] outLocal, [<In; Out>] BoneTransform[] outModel, int64 capacityFloatsEach
    )

    [<DllImport(Dll, CallingConvention = CallingConvention.Cdecl)>]
    extern int32 hcat_sample_tracks(
        nativeint animationContainer, int32 animationIndex,
        float32 time, [<In; Out>] BoneTransform[] out, int32 capacityFloats
    )

    let lastError () =
        let ptr = hcat_get_last_error ()
        if ptr = 0n then "" else Marshal.PtrToStringAnsi ptr
