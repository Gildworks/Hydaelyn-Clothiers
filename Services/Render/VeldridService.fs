namespace Hydaelyn_Clothiers.Services.Render

open Veldrid
open Veldrid.SPIRV

open ResourceLoader
open CameraService

open Hydaelyn_Clothiers.Services.Materials
open Hydaelyn_Clothiers.Services.EquipSlot

open System
open System.Collections.Generic
open System.IO
open System.Numerics
open System.Runtime.InteropServices

open xivModdingFramework.Materials.DataContainers
open xivModdingFramework.Models.DataContainers


type VeldridMaterialSet =
    {
        ResourceSet         : ResourceSet
        Textures            : Texture list
        ParamBuffer         : DeviceBuffer
        Sampler             : Sampler
    }
    member this.Dispose() =
        for tex in this.Textures do tex.Dispose()
        this.ParamBuffer.Dispose()
        this.Sampler.Dispose()
        this.ResourceSet.Dispose()


type SkeletonState = {
    Skeleton                : SkeletonData list
    BoneLookup              : IDictionary<string, int>
    BoneTransforms          : Matrix4x4[]
}


type RenderBatch =
    {
        MaterialPath        : string
        VertexBuffer        : DeviceBuffer
        IndexBuffer         : DeviceBuffer
        IndexCount          : int
        Material            : VeldridMaterialSet
    }
    member this.Dispose() =
        this.VertexBuffer.Dispose()
        this.IndexBuffer.Dispose()
        this.Material.Dispose()


type SlotRenderState = {
    Slot                    : GearItemSlot
    Batches                 : RenderBatch list
    MaterialPaths           : string list
    BaseMaterials           : IDictionary<string, XivMtrl>
}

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

//Okay, so this is the basic render pipeline. Eventually, I'm going to break this up into even more modules, most likely, becauise this file is a bit long.
// Still, it's a damn sight better than it was before, so cleanup can kinda take a back seat to feature reintegration.
type VeldridRenderer (initWidth: int, initHeight: int, boneTransformations: Matrix4x4[] option, camera: CameraController) =
    let mutable width = uint32 (max 1 initWidth)
    let mutable height = uint32 (max 1 initHeight)

    let device = GraphicsDevice.CreateVulkan(GraphicsDeviceOptions(PreferStandardClipSpaceYDirection = true, PreferDepthRangeZeroToOne = true, Debug = true))
    let factory = device.ResourceFactory

    let mutable slotBatches = Dictionary<GearItemSlot, SlotRenderState>()
    let boneTransforms =
        boneTransformations
        |> Option.defaultValue [| Matrix4x4.Identity |]

    let mutable bBuff =
        let buf = factory.CreateBuffer(BufferDescription(uint32 (256*sizeof<Matrix4x4>), BufferUsage.UniformBuffer ||| BufferUsage.Dynamic))
        device.UpdateBuffer(buf, 0u, boneTransforms)
        buf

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

    let boneLayout = factory.CreateResourceLayout(ResourceLayoutDescription(ResourceLayoutElementDescription("BoneTransforms", ResourceKind.UniformBuffer, ShaderStages.Vertex)))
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
    member _.TextureLayout = texLayout
    member _.Device = device
    member _.Factory = factory
    
    member _.GetSlotState (slot: GearItemSlot) : SlotRenderState option =
        match slotBatches.TryGetValue slot with
        | true, st -> Some st
        | _ -> None


    member _.SetSlotBatches (slot: GearItemSlot) (batches: RenderBatch list) (baseMaterials: IDictionary<string, XivMtrl>) =
        match slotBatches.TryGetValue slot with
        | true, existing -> for b in existing.Batches do b.Dispose()
        | _ -> ()
        slotBatches.[slot] <-
            {   Slot = slot
                Batches = batches
                MaterialPaths = batches |> List.map (fun b -> b.MaterialPath)
                BaseMaterials = baseMaterials
            }


    member _.UpdateSlotMaterials (slot: GearItemSlot) (newMaterials: VeldridMaterialSet list) =
        match slotBatches.TryGetValue slot with
        | true, st when List.length newMaterials = List.length st.Batches ->
            let updated =
                List.zip st.Batches newMaterials
                |> List.map (fun (b, newMat) ->
                    b.Material.Dispose()
                    { b with Material = newMat }
                )
            slotBatches.[slot] <- { st with Batches = updated }
        | _ -> ()


    member _.UpdateBones (bones: Matrix4x4[]) =
        device.UpdateBuffer(bBuff, 0u, bones)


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

        commandList.SetGraphicsResourceSet(0u, mvpSet)
        commandList.SetGraphicsResourceSet(2u, boneSet)

        for kvp in slotBatches do
            for batch in kvp.Value.Batches do
                commandList.SetVertexBuffer(0u, batch.VertexBuffer)
                commandList.SetIndexBuffer(batch.IndexBuffer, IndexFormat.UInt16)
                commandList.SetGraphicsResourceSet(1u, batch.Material.ResourceSet)
                commandList.DrawIndexed(uint32 batch.IndexCount)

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


    interface IDisposable with
        member _.Dispose() =
            for kvp in slotBatches do
                for batch in kvp.Value.Batches do batch.Dispose()
            slotBatches.Clear()
            pipeline.Dispose()
            for s in shaders do s.Dispose()
            mvpSet.Dispose()
            mvpLayout.Dispose()
            texLayout.Dispose()
            boneLayout.Dispose()
            boneSet.Dispose()
            uBuff.Dispose()
            bBuff.Dispose()
            commandList.Dispose()
            fence.Dispose()
            staging.Dispose()
            framebuffer.Dispose()
            depthTarget.Dispose()
            colorTarget.Dispose()
            device.Dispose()

module VeldridMaterialBuilder =
    let private createTexture (factory: ResourceFactory) (gd: GraphicsDevice) (map: TextureMap) : Texture =
        let format =
            match map.ColorSpace with
            | ColorSpace.SRgb -> PixelFormat.R8_G8_B8_A8_UNorm_SRgb
            | ColorSpace.Linear -> PixelFormat.R8_G8_B8_A8_UNorm
        let desc =
            TextureDescription(
                uint32 map.Width, uint32 map.Height,
                1u, 1u, 1u,
                format, TextureUsage.Sampled, TextureType.Texture2D,
                TextureSampleCount.Count1
            )
        let tex = factory.CreateTexture(desc)
        gd.UpdateTexture(tex, map.TextureBytes, 0u, 0u, 0u, uint32 map.Width, uint32 map.Height, 1u, 0u, 0u)
        tex

    let build (factory: ResourceFactory) (gd: GraphicsDevice) (layout: ResourceLayout) (mat: MaterialTextures) : VeldridMaterialSet =
        let diffuse = createTexture factory gd mat.Diffuse
        let normal = createTexture factory gd mat.Normal
        let specular = createTexture factory gd mat.Specular
        let emission = createTexture factory gd mat.Emission
        let alpha = createTexture factory gd mat.Alpha
        let roughness = createTexture factory gd mat.Roughness
        let metalness = createTexture factory gd mat.Metalness
        let occlusion = createTexture factory gd mat.AO
        let subsurface = createTexture factory gd mat.SSS

        let sampler = factory.CreateSampler(SamplerDescription.Linear)

        let paramBuf = 
            factory.CreateBuffer(
                BufferDescription(uint32 (4*sizeof<float32>), BufferUsage.UniformBuffer)
            )
        let paramData = [| 0.0f; 0.0f; 0.0f; 16.0f |]
        gd.UpdateBuffer(paramBuf, 0u, paramData)

        let resourceSet = 
            factory.CreateResourceSet(
                ResourceSetDescription(
                    layout,
                    diffuse     :> BindableResource,
                    normal      :> BindableResource,
                    specular    :> BindableResource,
                    emission    :> BindableResource,
                    alpha       :> BindableResource,
                    roughness   :> BindableResource,
                    metalness   :> BindableResource,
                    occlusion   :> BindableResource,
                    subsurface  :> BindableResource,
                    sampler     :> BindableResource,
                    paramBuf    :> BindableResource
                )
            )

        {
            ResourceSet = resourceSet
            Textures = [diffuse; normal; specular; emission; alpha; roughness; metalness; occlusion; subsurface]
            ParamBuffer = paramBuf
            Sampler = sampler
        }