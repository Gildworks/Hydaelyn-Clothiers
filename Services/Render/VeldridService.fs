namespace Hydaelyn_Clothiers.Services.Render

open Veldrid
open Veldrid.SPIRV

open ResourceLoader
open CameraService

open System
open System.IO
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


// If I'm thinking about this correctly, this is where I need to set up logic to take a material/material list and turn it into a buffer for Veldrid.
// It should probably be its own thing here, with methods that the renderer can call to update the texture buffer, right?
type VeldridTextureBuffer (inputMaterial) =
    let test = "Hey there, I'm just writing this so the build errors go away. Thanks for chatting!"

//Okay, so this is the basic render pipeline. Eventually, I'm going to break this up into even more modules, most likely, becauise this file is a bit long.
// Still, it's a damn sight better than it was before, so cleanup can kinda take a back seat to feature reintegration.
type VeldridRenderer (initWidth: int, initHeight: int, vertices: HCVertex[] option, indices: int16[] option, boneTransformations: Matrix4x4[] option, camera: CameraController) =
    let mutable width = uint32 (max 1 initWidth)
    let mutable height = uint32 (max 1 initHeight)

    let device = GraphicsDevice.CreateVulkan(GraphicsDeviceOptions(PreferStandardClipSpaceYDirection = true, PreferDepthRangeZeroToOne = true, Debug = true))
    let factory = device.ResourceFactory


    //Grab vertices, default to array of empty verts if none in input.
    let verts =
        vertices
        |> Option.defaultValue [| Unchecked.defaultof<HCVertex> |]


    //Grab indices, default to a single value of 0 if not given any.
    let inds =
        indices
        |> Option.defaultValue [| int16 0 |]


    //Grab bone transforms, default to identity matrix if none is provided.
    let boneTransforms =
        boneTransformations
        |> Option.defaultValue [| Matrix4x4.Identity |]
    

    let mutable colorTarget : Texture = Unchecked.defaultof<Texture>
    let mutable depthTarget : Texture = Unchecked.defaultof<Texture>
    let mutable framebuffer : Framebuffer = Unchecked.defaultof<Framebuffer>
    let mutable staging : Texture = Unchecked.defaultof<Texture>
    let fence : Fence = factory.CreateFence(true)
    let commandList : CommandList = factory.CreateCommandList()


    let createSizeDependantResources () =
        //Dispose previous resources if they exist
        if colorTarget <> Unchecked.defaultof<Texture> then colorTarget.Dispose()
        if depthTarget <> Unchecked.defaultof<Texture> then depthTarget.Dispose()
        if framebuffer <> Unchecked.defaultof<Framebuffer> then framebuffer.Dispose()
        if staging <> Unchecked.defaultof<Texture> then staging.Dispose()
            
        colorTarget <- factory.CreateTexture(TextureDescription(
            Width = width,
            Height = height,
            Depth = 1u,
            MipLevels = 1u,
            ArrayLayers = 1u,
            Format = PixelFormat.R8_G8_B8_A8_UNorm,
            Usage = TextureUsage.RenderTarget,
            Type = TextureType.Texture2D,
            SampleCount = TextureSampleCount.Count1
        ))

        depthTarget <- factory.CreateTexture(TextureDescription(
            Width = width, Height = height, Depth = 1u,
            MipLevels = 1u, ArrayLayers = 1u,
            Format = PixelFormat.D32_Float_S8_UInt,
            Usage = TextureUsage.DepthStencil,
            Type = TextureType.Texture2D,
            SampleCount = TextureSampleCount.Count1
        ))

        framebuffer <- factory.CreateFramebuffer(
            FramebufferDescription(
                FramebufferAttachmentDescription(depthTarget, 0u), 
                [| FramebufferAttachmentDescription(colorTarget, 0u) |]
            ))
  
        staging <- factory.CreateTexture(TextureDescription(
            Width = width, Height = height, Depth = 1u,
            MipLevels = 1u, ArrayLayers = 1u,
            Format = PixelFormat.R8_G8_B8_A8_UNorm,
            Usage = TextureUsage.Staging,
            Type = TextureType.Texture2D,
            SampleCount = TextureSampleCount.Count1
        ))


    //Vertex Buffer
    let mutable vBuff =
        let buf = factory.CreateBuffer(BufferDescription(uint32 (verts.Length * sizeof<HCVertex>), BufferUsage.VertexBuffer))
        device.UpdateBuffer(buf, 0u, verts)
        buf

    //Index Buffer
    let mutable iBuff =
        let buf = factory.CreateBuffer(BufferDescription(uint32 (inds.Length * sizeof<uint16>), BufferUsage.IndexBuffer))
        device.UpdateBuffer(buf, 0u, inds)
        buf

    let mutable currentIndexCount = inds.Length

    //Uniform Buffer
    let uBuff =
        factory.CreateBuffer(BufferDescription(uint32 (sizeof<Matrix4x4> * 2), BufferUsage.UniformBuffer ||| BufferUsage.Dynamic))

    //MVP layout and set
    let mvpLayout =
        factory.CreateResourceLayout(ResourceLayoutDescription(
            ResourceLayoutElementDescription("MVP", ResourceKind.UniformBuffer, ShaderStages.Vertex)
        ))

    let mvpSet =
        factory.CreateResourceSet(ResourceSetDescription(mvpLayout, uBuff))

    //Texture layout and set (dummy)
    let texLayout =
        factory.CreateResourceLayout(ResourceLayoutDescription(
            ResourceLayoutElementDescription("tex_Diffuse", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            ResourceLayoutElementDescription("tex_Normal", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            ResourceLayoutElementDescription("tex_Specular", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            ResourceLayoutElementDescription("tex_Emissive", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            ResourceLayoutElementDescription("tex_Alpha", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            ResourceLayoutElementDescription("tex_Roughness", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            ResourceLayoutElementDescription("tex_Metalness", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            ResourceLayoutElementDescription("tex_Occlusion", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            ResourceLayoutElementDescription("tex_Subsurface", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            ResourceLayoutElementDescription("SharedSampler", ResourceKind.Sampler, ShaderStages.Fragment),
            ResourceLayoutElementDescription("MaterialParams", ResourceKind.UniformBuffer, ShaderStages.Fragment)
        ))

    let dummyTexture =
        let tex = factory.CreateTexture(TextureDescription(
            1u, 1u, 1u,
            1u, 1u,
            PixelFormat.R8_G8_B8_A8_UNorm,
            TextureUsage.Sampled,
            TextureType.Texture2D,
            TextureSampleCount.Count1
        ))
        let pixel : byte[] = [| 255uy; 255uy; 255uy; 255uy |]
        device.UpdateTexture(tex, pixel, 0u, 0u, 0u, 1u, 1u, 1u, 0u, 0u)
        tex

    let dummySampler = factory.CreateSampler(SamplerDescription.Point)

    let dummyMatBuf = factory.CreateBuffer(BufferDescription(256u, BufferUsage.UniformBuffer))

    let texSet =
        factory.CreateResourceSet(ResourceSetDescription(
            texLayout,
            dummyTexture, //Diffuse
            dummyTexture, //Normal
            dummyTexture, //Spec
            dummyTexture, //Emissive
            dummyTexture, //Alpha
            dummyTexture, //Roughness
            dummyTexture, //Metalness
            dummyTexture, //Occlusion
            dummyTexture, //SSS
            dummySampler, //Sampler
            dummyMatBuf //Buffer
        ))

    //Bone Buffer, Layout, and Set
    let mutable bBuff = 
        let buf = factory.CreateBuffer(BufferDescription(uint32 (256 * sizeof<Matrix4x4>), BufferUsage.UniformBuffer ||| BufferUsage.Dynamic))
        device.UpdateBuffer(buf, 0u, boneTransforms)
        buf
    let boneLayout = factory.CreateResourceLayout(ResourceLayoutDescription(
        ResourceLayoutElementDescription("BoneTransforms", ResourceKind.UniformBuffer, ShaderStages.Vertex)
    ))
    let boneSet = factory.CreateResourceSet(ResourceSetDescription(boneLayout, bBuff))

       
    //Shader file loader (Technically backend agnostic, in case I want to support others later)
    let shaders : Shader[] =
        let vertSpv = LoadResourceBytes "Shaders/vertex.spv"
        let fragSpv = LoadResourceBytes "Shaders/fragment.spv"
        let xOutput = CrossCompileOptions(false, true)
        factory.CreateFromSpirv(
            ShaderDescription(ShaderStages.Vertex, vertSpv, "main"),
            ShaderDescription(ShaderStages.Fragment, fragSpv, "main"),
            xOutput
        )
    
    //Pipeline generation. Frambuffer *must* exist first.
    let mutable pipeline : Pipeline = Unchecked.defaultof<Pipeline>
    
    let createPipeline () =
        if pipeline <> Unchecked.defaultof<Pipeline> then pipeline.Dispose()

        //First, let's set up all the descriptions we'll need. Eventually, it might be worth it to break these out into their own modules.
        //Especially if I'm going to reuse the multiple pipelines (Opaque, Cutout, and Transparent) from the original code.
        //But for now, it's fine to just do it all in one here.
        //Anyway, first the vertex layout
        let vertexLayout =
            VertexLayoutDescription(
                [|
                    VertexElementDescription("Position", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3)
                    VertexElementDescription("Normal", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3)
                    VertexElementDescription("Color", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float4)
                    VertexElementDescription("Color2", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float4)
                    VertexElementDescription("UV", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float2)
                    VertexElementDescription("UV2", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float2)
                    VertexElementDescription("UV3", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float2)
                    VertexElementDescription("Tangent", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3)
                    VertexElementDescription("Bitangent", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3)
                    VertexElementDescription("FlowDir", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3)
                    VertexElementDescription("Handedness", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float1)
                    VertexElementDescription("BoneIndices", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float4)
                    VertexElementDescription("BoneWeights", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float4)
                |]
            )
        
        //Now all the various pipeline descriptors, starting with blend state
        let blendStateDesc = BlendStateDescription(
            RgbaFloat(0.0f, 0.0f, 0.0f, 0.0f),
            true,
            BlendAttachmentDescription(
                true,
                BlendFactor.SourceAlpha,
                BlendFactor.InverseSourceAlpha,
                BlendFunction.Add,
                BlendFactor.One,
                BlendFactor.InverseSourceAlpha,
                BlendFunction.Add
            )
        )

        //Now the shader set
        let shaderSetDesc = ShaderSetDescription([| vertexLayout|], shaders)

        //And finally the actual pipeline
        let pipelineDesc =
            GraphicsPipelineDescription(
                blendStateDesc,
                DepthStencilStateDescription(
                    depthTestEnabled = true,
                    depthWriteEnabled = true,
                    comparisonKind = ComparisonKind.LessEqual
                ),
                RasterizerStateDescription(
                    cullMode = FaceCullMode.None,
                    fillMode = PolygonFillMode.Solid,
                    frontFace = FrontFace.CounterClockwise,
                    depthClipEnabled = false,
                    scissorTestEnabled = false
                ),
                PrimitiveTopology.TriangleList,
                shaderSetDesc,
                [| mvpLayout; texLayout; boneLayout |],
                framebuffer.OutputDescription
            )

        //Now to set the actual pipeline itself
        pipeline <- factory.CreateGraphicsPipeline(pipelineDesc)


    // Initialize the render
    do
        createSizeDependantResources ()
        createPipeline ()

    member _.Width = int width
    member _.Height = int height

    member _.Resize(w: int, h: int) =
        let w' = uint32 (max 1 w)
        let h' = uint32 (max 1 h)
        if w' <> width || h' <> height then
            width <- w'
            height <- h'
            createSizeDependantResources ()
            createPipeline ()
            true
        else
            false


    //Render offscreen to a texture that can be displayed in Avalonia
    member _.RenderAndReadback () : byte[] =
        //Build the MVP (I can't stand matrix math, please let this work)
        let model = Matrix4x4.CreateScale(-2.5f, 2.5f, 2.5f)
        let aspect = float32 width / float32 (max 1u height)
        let view = camera.GetViewMatrix()
        let proj = camera.GetProjectionMatrix(aspect)

        let mvp = model * view * proj
        let worldView = model * view

        let transformsData = [| mvp; worldView |]

        //Time for the commands
        device.WaitForFence(fence)
        device.ResetFence(fence)

        device.UpdateBuffer(uBuff, 0u, transformsData)

        commandList.Begin()
        commandList.SetFramebuffer(framebuffer)
        commandList.ClearColorTarget(0u, RgbaFloat.Grey)
        commandList.ClearDepthStencil(1.0f)

        commandList.SetPipeline(pipeline)
        commandList.SetVertexBuffer(0u, vBuff)
        commandList.SetIndexBuffer(iBuff, IndexFormat.UInt16)
        commandList.SetGraphicsResourceSet(0u, mvpSet)
        commandList.SetGraphicsResourceSet(1u, texSet)
        commandList.SetGraphicsResourceSet(2u, boneSet)
        commandList.DrawIndexed(uint32 currentIndexCount)

        //Copy the color target into the staging texture
        commandList.CopyTexture(
            colorTarget, 0u, 0u, 0u, 0u, 0u,
            staging, 0u, 0u, 0u, 0u, 0u,
            width, height, 1u, 1u
        )

        commandList.End()
        device.SubmitCommands(commandList, fence)
        device.WaitForFence(fence)

        //Read the rendered image back
        let map = device.Map(staging, MapMode.Read)
        let rowPitch = int map.RowPitch
        let pixelWidth = int width * 4
        let totalBytes = int height * pixelWidth
        let pixels : byte[] = Array.zeroCreate<byte> totalBytes

        //Copy row-by-row to handle row pitch padding
        for row in 0 .. int height - 1 do
            let src = nativeint map.Data + nativeint (row * rowPitch)
            Marshal.Copy(src, pixels, row * pixelWidth, pixelWidth)

        device.Unmap(staging)
        pixels


    member _.UpdateGeometry(verts: HCVertex[], indices: int16[], bones: Matrix4x4[]) =
        let reqVSize = uint32 (verts.Length * sizeof<HCVertex>)
        vBuff.Dispose()
        vBuff <- factory.CreateBuffer(BufferDescription(reqVSize, BufferUsage.VertexBuffer))
        device.UpdateBuffer(vBuff, 0u, verts)

        let reqISize = uint32 (indices.Length * sizeof<uint16>)
        iBuff.Dispose()
        iBuff <- factory.CreateBuffer(BufferDescription(reqISize, BufferUsage.IndexBuffer))
        device.UpdateBuffer(iBuff, 0u, indices)

        device.UpdateBuffer(bBuff, 0u, bones)

        currentIndexCount <- indices.Length

    interface IDisposable with
        member _.Dispose() =
            pipeline.Dispose()
            for s in shaders do s.Dispose()
            mvpSet.Dispose()
            mvpLayout.Dispose()
            texLayout.Dispose()
            texSet.Dispose()
            boneLayout.Dispose()
            boneSet.Dispose()
            uBuff.Dispose()
            iBuff.Dispose()
            bBuff.Dispose()
            vBuff.Dispose()
            commandList.Dispose()
            fence.Dispose()
            staging.Dispose()
            framebuffer.Dispose()
            depthTarget.Dispose()
            colorTarget.Dispose()
            dummyMatBuf.Dispose()
            dummySampler.Dispose()
            dummyTexture.Dispose()
            device.Dispose()