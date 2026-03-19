namespace Hydaelyn_Clothiers.Services.Render

open Veldrid

open System
open System.Numerics
open System.Runtime.InteropServices

[<Struct; StructLayout(LayoutKind.Sequential)>]
type HCVertex =
    val Position        : Vector3
    val Normal          : Vector3
    val Color           : Vector4
    val Color2          : Vector4
    val UV1             : Vector2
    val UV2             : Vector2
    val UV3             : Vector2
    val Tangent         : Vector3
    val Bitangent       : Vector3
    val FlowDirection   : Vector3
    val Handedness      : float32
    val BoneIndices     : Vector4
    val BoneWeights     : Vector4

    new (pos, norm, col, col2, uv1, uv2, uv3, tan, bitan, flow, hand, boneI, boneW) =
        {
            Position = pos
            Normal = norm
            Color = col
            Color2 = col2
            UV1 = uv1
            UV2 = uv2
            UV3 = uv3
            Tangent = tan
            Bitangent = bitan
            FlowDirection = flow
            Handedness = hand
            BoneIndices = boneI
            BoneWeights = boneW
        }

type VeldridRenderer (initWidth: int, initHeight: int, vertices: HCVertex[] option, indices: int16[] option) =
    let mutable width = uint32 (max 1 initWidth)
    let mutable height = uint32 (max 1 initHeight)

    let device = GraphicsDevice.CreateVulkan(GraphicsDeviceOptions(PreferStandardClipSpaceYDirection = true, Debug = true))
    let factory = device.ResourceFactory


    //Dummy Vertices (Temporary)
    let verts =
        match vertices with
        | Some vert -> vertices
        | None -> 
            let vert = ResizeArray<HCVertex>()
            vert.Add(HCVertex(Vector3.Zero, Vector3.Zero, Vector4.Zero, Vector4.Zero, Vector2.Zero, Vector2.Zero, Vector2.Zero, Vector3.Zero, Vector3.Zero, Vector3.Zero, 0.0f, Vector4.Zero, Vector4.Zero))
            Some (vert.ToArray())


    //Dummy Indices (Temporary)
    let inds =
        match indices with
        | Some ind -> indices
        | None ->
            let res = ResizeArray<int16>()
            res.Add(int16 0)
            Some (res.ToArray())
    

    let mutable colorTarget : Texture = null
    let mutable framebuffer : Framebuffer = null
    let mutable staging : Texture = null
    let mutable fence : Fence = factory.CreateFence(true)
    let mutable commandList : CommandList = factory.CreateCommandList()


    let createResources () =
        //Dispose previous resources if they exist
        if colorTarget <> null then colorTarget.Dispose()
        if framebuffer <> null then framebuffer.Dispose()
        if staging <> null then staging.Dispose()

        let texDesc =
            TextureDescription(
                Width = width,
                Height = height,
                Depth = 1u,
                MipLevels = 1u,
                ArrayLayers = 1u,
                Format = PixelFormat.R8_G8_B8_A8_UNorm,
                Usage = TextureUsage.RenderTarget,
                Type = TextureType.Texture2D,
                SampleCount = TextureSampleCount.Count1
            )
        colorTarget <- factory.CreateTexture(texDesc)

        framebuffer <- factory.CreateFramebuffer(
            FramebufferDescription(Nullable(), [| FramebufferAttachmentDescription(colorTarget, 0u) |])
        )

        let stagingDesc =
            TextureDescription(
                Width = width,
                Height = height,
                Depth = 1u,
                MipLevels = 1u,
                ArrayLayers = 1u,
                Format = PixelFormat.R8_G8_B8_A8_UNorm,
                Usage = TextureUsage.Staging,
                Type = TextureType.Texture2D,
                SampleCount = TextureSampleCount.Count1
            )
        staging <- factory.CreateTexture(stagingDesc)

    do createResources ()


    member _.Width = int width
    member _.Height = int height

    member _.Resize(w: int, h: int) =
        let w' = uint32 (max 1 w)
        let h' = uint32 (max 1 h)
        if w' <> width || h' <> height then
            width <- w'
            height <- h'
            createResources ()
            true
        else
            false


    //Render one frame (just a clear for now) and read back the pixels
    member _.RenderAndReadback (clearColor: RgbaFloat) : byte[] =
        device.WaitForFence(fence)
        device.ResetFence(fence)

        commandList.Begin()
        commandList.SetFramebuffer(framebuffer)
        commandList.ClearColorTarget(0u, clearColor)

        //Copy the color target into the staging texture
        commandList.CopyTexture(
            colorTarget, 0u, 0u, 0u, 0u, 0u,
            staging, 0u, 0u, 0u, 0u, 0u,
            width, height, 1u, 1u
        )

        commandList.End()
        device.SubmitCommands(commandList, fence)
        device.WaitForFence(fence)

        //Map the staging texture and copy pixels out
        let map = device.Map(staging, MapMode.Read)
        let rowPitch = int map.RowPitch
        let pixelWidth = int width * 4
        let totalBytes = int height * pixelWidth
        let pixels = Array.zeroCreate<byte> totalBytes

        //Copy row-by-row to handle row pitch padding
        for row in 0 .. int height - 1 do
            let src = nativeint map.Data + nativeint (row * rowPitch)
            Marshal.Copy(src, pixels, row * pixelWidth, pixelWidth)

        device.Unmap(staging)
        pixels

    interface IDisposable with
        member _.Dispose() =
            commandList.Dispose()
            fence.Dispose()
            staging.Dispose()
            framebuffer.Dispose()
            colorTarget.Dispose()
            device.Dispose()