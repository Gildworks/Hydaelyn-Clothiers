namespace Hydaelyn_Clothiers.Services.Render

open Veldrid
open Veldrid.SPIRV

open CameraService

open Hydaelyn_Clothiers.Services.Materials
open Hydaelyn_Clothiers.Services.EquipSlot

open System
open System.Collections.Generic
open System.Numerics
open System.Runtime.InteropServices

open xivModdingFramework.Materials.DataContainers
open xivModdingFramework.Models.DataContainers


type LiveMaterialSet =
    {
        ResourceSet         : ResourceSet
        Textures            : Texture list
        ColorSetBuffer      : DeviceBuffer
        ParamBuffer         : DeviceBuffer
    }
    member this.Dispose() =
        for tex in this.Textures do tex.Dispose()
        this.ColorSetBuffer.Dispose()
        this.ParamBuffer.Dispose()
        this.ResourceSet.Dispose()


type LiveCharacterSet =
    {
        ResourceSet         : ResourceSet
        Textures            : Texture list
        ParamBuffer         : DeviceBuffer
    }
    member this.Dispose() =
        for tex in this.Textures do tex.Dispose()
        this.ParamBuffer.Dispose()
        this.ResourceSet.Dispose()


type BatchMaterial =
    | Live of LiveMaterialSet
    | Colored of LiveCharacterSet
    member this.ResourceSet =
        match this with
        | Live set -> set.ResourceSet
        | Colored set -> set.ResourceSet
    member this.Dispose() =
        match this with
        | Live set -> set.Dispose()
        | Colored set -> set.Dispose()


type SkeletonState = {
    Skeleton                : SkeletonData list
    BoneLookup              : IDictionary<string, int>
    BoneTransforms          : Matrix4x4[]
    BoneWorlds              : Matrix4x4[]
}


type RenderBatch =
    {
        MaterialPath        : string
        ShaderPack          : ShaderHelpers.EShaderPack
        VertexBuffer        : DeviceBuffer
        IndexBuffer         : DeviceBuffer
        IndexCount          : int
        Material            : BatchMaterial
    }
    member this.Dispose() =
        this.VertexBuffer.Dispose()
        this.IndexBuffer.Dispose()
        this.Material.Dispose()


type SlotRenderState =
    {
        Slot            : GearItemSlot
        Batches         : RenderBatch list
        MaterialPaths   : string list
        BaseMaterials   : IDictionary<string, XivMtrl>
    }
    
[<Struct; StructLayout(LayoutKind.Sequential)>]
type TransformsUniform =
    val mutable Mvp         : Matrix4x4
    val mutable WorldView   : Matrix4x4
    val mutable LightDirVS  : Vector4
    
[<Struct; StructLayout(LayoutKind.Sequential)>]
type GridUniform =
    val mutable ViewProjection  : Matrix4x4
    val mutable LineColor       : Vector4
    val mutable Params          : Vector4
    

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

    let ssaaFactor = 2u
    
    let mutable clearColor = RgbaFloat.Grey
    let mutable gridSpacing = 2.5f
    let mutable gridLineColor = Vector4(0.0f, 0.0f, 0.0f, 0.22f)
    let mutable gridVisible = true
    let mutable gridBuff : DeviceBuffer = Unchecked.defaultof<DeviceBuffer>
    let mutable gridSet : ResourceSet = Unchecked.defaultof<ResourceSet>
    let mutable gridPipeline : Pipeline = Unchecked.defaultof<Pipeline>

    let enableValidation =
#if DEBUG
        true
#else
        false
#endif

    let device = 
        GraphicsDevice.CreateVulkan(
            GraphicsDeviceOptions(
                PreferStandardClipSpaceYDirection = true, 
                PreferDepthRangeZeroToOne = true, 
                Debug = enableValidation))
    let factory = device.ResourceFactory

    let mutable slotBatches = Dictionary<GearItemSlot, SlotRenderState>()
    let boneTransforms =
        boneTransformations
        |> Option.defaultValue [| Matrix4x4.Identity |]

    let mutable bBuff =
        let buf = factory.CreateBuffer(BufferDescription(uint32 (Constants.cBonePaletteSize*sizeof<Matrix4x4>), BufferUsage.UniformBuffer ||| BufferUsage.Dynamic))
        device.UpdateBuffer(buf, 0u, boneTransforms)
        buf

    let mutable colorTarget : Texture = Unchecked.defaultof<Texture>
    let mutable depthTarget : Texture = Unchecked.defaultof<Texture>
    let mutable framebuffer : Framebuffer = Unchecked.defaultof<Framebuffer>
    let mutable staging : Texture = Unchecked.defaultof<Texture>

    //Weighted Blended OIT for nicer hair
    let mutable accumTarget : Texture = Unchecked.defaultof<Texture>
    let mutable revealTarget : Texture = Unchecked.defaultof<Texture>
    let mutable oitFramebuffer : Framebuffer = Unchecked.defaultof<Framebuffer>
    let mutable compositeSet : ResourceSet = Unchecked.defaultof<ResourceSet>

    let mutable presentTarget : Texture = Unchecked.defaultof<Texture>
    let mutable presentFramebuffer : Framebuffer = Unchecked.defaultof<Framebuffer>
    let mutable downsampleSet : ResourceSet = Unchecked.defaultof<ResourceSet>
    
    let mutable sceneCopy : Texture = Unchecked.defaultof<Texture>
    let mutable glassFramebuffer : Framebuffer = Unchecked.defaultof<Framebuffer>
    let mutable sceneSet : ResourceSet = Unchecked.defaultof<ResourceSet>
    let mutable occlusionTarget : Texture = Unchecked.defaultof<Texture>
    let mutable occlusionDepthTarget : Texture = Unchecked.defaultof<Texture>
    let mutable occlusionFramebuffer : Framebuffer = Unchecked.defaultof<Framebuffer>
    let mutable occlusionSet : ResourceSet = Unchecked.defaultof<ResourceSet>

    let mutable tileNormArray : Texture option = None
    let mutable tileOrbArray : Texture option = None

    let fence : Fence = factory.CreateFence(true)
    let commandList : CommandList = factory.CreateCommandList()
    
    let compositeLayout =
        factory.CreateResourceLayout(ResourceLayoutDescription(
            ResourceLayoutElementDescription("tex_Accum", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            ResourceLayoutElementDescription("tex_Revealage", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            ResourceLayoutElementDescription("PointSampler", ResourceKind.Sampler, ShaderStages.Fragment)
        ))
        
    let gridLayout =
        factory.CreateResourceLayout(ResourceLayoutDescription(
            ResourceLayoutElementDescription("GridBuffer", ResourceKind.UniformBuffer, ShaderStages.Vertex ||| ShaderStages.Fragment)
        ))

    let downsampleLayout =
        factory.CreateResourceLayout(ResourceLayoutDescription(
            ResourceLayoutElementDescription("tex_Scene", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            ResourceLayoutElementDescription("PointSampler", ResourceKind.Sampler, ShaderStages.Fragment)
        ))
        
    let sceneLayout =
        factory.CreateResourceLayout(ResourceLayoutDescription(
            ResourceLayoutElementDescription("tex_Scene", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            ResourceLayoutElementDescription("SceneSampler", ResourceKind.Sampler, ShaderStages.Fragment)
        ))
        
    let occlusionLayout =
        factory.CreateResourceLayout(ResourceLayoutDescription(
            ResourceLayoutElementDescription("tex_Occlusion", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            ResourceLayoutElementDescription("tex_OcclusionDepth", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            ResourceLayoutElementDescription("OcclusionSampler", ResourceKind.Sampler, ShaderStages.Fragment)
        ))

    let liveGearTexLayout =
        factory.CreateResourceLayout(ResourceLayoutDescription(
            ResourceLayoutElementDescription("tex_Diffuse", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            ResourceLayoutElementDescription("tex_Normal", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            ResourceLayoutElementDescription("tex_Mask", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            ResourceLayoutElementDescription("tex_Index", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            ResourceLayoutElementDescription("tex_TileNorm", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            ResourceLayoutElementDescription("tex_TileOrb", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            ResourceLayoutElementDescription("SharedSampler", ResourceKind.Sampler, ShaderStages.Fragment),
            ResourceLayoutElementDescription("IndexSampler", ResourceKind.Sampler, ShaderStages.Fragment),
            ResourceLayoutElementDescription("LiveParams", ResourceKind.UniformBuffer, ShaderStages.Fragment),
            ResourceLayoutElementDescription("ColorSetRows", ResourceKind.UniformBuffer, ShaderStages.Fragment)
        ))

    let liveCharTexLayout =
        factory.CreateResourceLayout(ResourceLayoutDescription(
            ResourceLayoutElementDescription("tex_Diffuse", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            ResourceLayoutElementDescription("tex_Normal", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            ResourceLayoutElementDescription("tex_Mask", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            ResourceLayoutElementDescription("tex_TileNorm", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            ResourceLayoutElementDescription("tex_TileOrb", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            ResourceLayoutElementDescription("SharedSampler", ResourceKind.Sampler, ShaderStages.Fragment),
            ResourceLayoutElementDescription("CharParams", ResourceKind.UniformBuffer, ShaderStages.Fragment),
            ResourceLayoutElementDescription("tex_Decal", ResourceKind.TextureReadOnly, ShaderStages.Fragment)
        ))

    let paletteLayout =
        factory.CreateResourceLayout(ResourceLayoutDescription(
            ResourceLayoutElementDescription("CharacterPalette", ResourceKind.UniformBuffer, ShaderStages.Fragment)
        ))

    let paletteBuffer =
        factory.CreateBuffer(BufferDescription(144u, BufferUsage.UniformBuffer ||| BufferUsage.Dynamic))

    let paletteSet = factory.CreateResourceSet(ResourceSetDescription(paletteLayout, paletteBuffer))

    let compositeSampler = factory.CreateSampler(SamplerDescription.Point)

    let anisoSampler = factory.CreateSampler(SamplerDescription.Aniso4x)

    let createSizeDependantResources () =
        //Dispose previous resources if they exist
        if framebuffer <> Unchecked.defaultof<Framebuffer> then framebuffer.Dispose()
        if oitFramebuffer <> Unchecked.defaultof<Framebuffer> then oitFramebuffer.Dispose()
        if presentFramebuffer <> Unchecked.defaultof<Framebuffer> then presentFramebuffer.Dispose()
        if occlusionFramebuffer <> Unchecked.defaultof<Framebuffer> then occlusionFramebuffer.Dispose()
        if glassFramebuffer <> Unchecked.defaultof<Framebuffer> then glassFramebuffer.Dispose()
        if compositeSet <> Unchecked.defaultof<ResourceSet> then compositeSet.Dispose()
        if downsampleSet <> Unchecked.defaultof<ResourceSet> then downsampleSet.Dispose()
        if occlusionSet <> Unchecked.defaultof<ResourceSet> then occlusionSet.Dispose()
        if sceneSet <> Unchecked.defaultof<ResourceSet> then sceneSet.Dispose()
        if sceneCopy <> Unchecked.defaultof<Texture> then sceneCopy.Dispose()
        if occlusionTarget <> Unchecked.defaultof<Texture> then occlusionTarget.Dispose()
        if occlusionDepthTarget <> Unchecked.defaultof<Texture> then occlusionDepthTarget.Dispose()
        if colorTarget <> Unchecked.defaultof<Texture> then colorTarget.Dispose()
        if depthTarget <> Unchecked.defaultof<Texture> then depthTarget.Dispose()
        if staging <> Unchecked.defaultof<Texture> then staging.Dispose()
        if accumTarget <> Unchecked.defaultof<Texture> then accumTarget.Dispose()
        if revealTarget <> Unchecked.defaultof<Texture> then revealTarget.Dispose()
        if presentTarget <> Unchecked.defaultof<Texture> then presentTarget.Dispose()

        let renderWidth = width * ssaaFactor
        let renderHeight = height * ssaaFactor
            
        colorTarget <- factory.CreateTexture(TextureDescription(
            Width = renderWidth,
            Height = renderHeight,
            Depth = 1u,
            MipLevels = 1u,
            ArrayLayers = 1u,
            Format = PixelFormat.R8_G8_B8_A8_UNorm,
            Usage = (TextureUsage.RenderTarget ||| TextureUsage.Sampled),
            Type = TextureType.Texture2D,
            SampleCount = TextureSampleCount.Count1
        ))

        depthTarget <- factory.CreateTexture(TextureDescription(
            Width = renderWidth, Height = renderHeight, Depth = 1u,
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
        
        sceneCopy <- factory.CreateTexture(TextureDescription(
            Width = renderWidth, Height = renderHeight, Depth = 1u,
            MipLevels = 1u, ArrayLayers = 1u,
            Format = PixelFormat.R8_G8_B8_A8_UNorm,
            Usage = TextureUsage.Sampled,
            Type = TextureType.Texture2D,
            SampleCount = TextureSampleCount.Count1
        ))
        
        glassFramebuffer <- factory.CreateFramebuffer(
            FramebufferDescription(
                FramebufferAttachmentDescription(depthTarget, 0u),
                [| FramebufferAttachmentDescription(colorTarget, 0u) |]
            ))
        
        sceneSet <- factory.CreateResourceSet(
            ResourceSetDescription(
                sceneLayout,
                sceneCopy :> BindableResource,
                compositeSampler :> BindableResource
            ))
        
        occlusionTarget <- factory.CreateTexture(TextureDescription(
            Width = renderWidth, Height = renderHeight, Depth = 1u,
            MipLevels = 1u, ArrayLayers = 1u,
            Format = PixelFormat.R8_G8_B8_A8_UNorm,
            Usage = (TextureUsage.RenderTarget ||| TextureUsage.Sampled),
            Type = TextureType.Texture2D,
            SampleCount = TextureSampleCount.Count1
        ))

        occlusionDepthTarget <- factory.CreateTexture(TextureDescription(
            Width = renderWidth, Height = renderHeight, Depth = 1u,
            MipLevels = 1u, ArrayLayers = 1u,
            Format = PixelFormat.R32_Float,
            Usage = (TextureUsage.RenderTarget ||| TextureUsage.Sampled),
            Type = TextureType.Texture2D,
            SampleCount = TextureSampleCount.Count1
        ))

        occlusionFramebuffer <- factory.CreateFramebuffer(
            FramebufferDescription(
                FramebufferAttachmentDescription(depthTarget, 0u),
                [| FramebufferAttachmentDescription(occlusionTarget, 0u); FramebufferAttachmentDescription(occlusionDepthTarget, 0u) |]
            ))

        occlusionSet <- factory.CreateResourceSet(
            ResourceSetDescription(
                occlusionLayout,
                occlusionTarget :> BindableResource,
                occlusionDepthTarget :> BindableResource,
                compositeSampler :> BindableResource
            ))
  
        staging <- factory.CreateTexture(TextureDescription(
            Width = width, Height = height, Depth = 1u,
            MipLevels = 1u, ArrayLayers = 1u,
            Format = PixelFormat.R8_G8_B8_A8_UNorm,
            Usage = TextureUsage.Staging,
            Type = TextureType.Texture2D,
            SampleCount = TextureSampleCount.Count1
        ))

        //OIT Stuff
        accumTarget <- factory.CreateTexture(TextureDescription(
            Width = renderWidth, Height = renderHeight, Depth = 1u,
            MipLevels = 1u, ArrayLayers = 1u,
            Format = PixelFormat.R16_G16_B16_A16_Float,
            Usage = (TextureUsage.RenderTarget ||| TextureUsage.Sampled),
            Type = TextureType.Texture2D,
            SampleCount = TextureSampleCount.Count1
        ))

        revealTarget <- factory.CreateTexture(TextureDescription(
            Width = renderWidth, Height = renderHeight, Depth = 1u,
            MipLevels = 1u, ArrayLayers = 1u,
            Format = PixelFormat.R16_Float,
            Usage = (TextureUsage.RenderTarget ||| TextureUsage.Sampled),
            Type = TextureType.Texture2D,
            SampleCount = TextureSampleCount.Count1
        ))
        
        oitFramebuffer <- factory.CreateFramebuffer(
            FramebufferDescription(
                FramebufferAttachmentDescription(depthTarget, 0u),
                [| FramebufferAttachmentDescription(accumTarget, 0u); FramebufferAttachmentDescription(revealTarget, 0u) |]
            ))

        compositeSet <- factory.CreateResourceSet(
            ResourceSetDescription(
                compositeLayout,
                accumTarget :> BindableResource,
                revealTarget :> BindableResource,
                compositeSampler :> BindableResource
            ))

        presentTarget <- factory.CreateTexture(TextureDescription(
            Width = width, Height = height, Depth = 1u,
            MipLevels = 1u, ArrayLayers = 1u,
            Format = PixelFormat.R8_G8_B8_A8_UNorm,
            Usage = TextureUsage.RenderTarget,
            Type = TextureType.Texture2D,
            SampleCount = TextureSampleCount.Count1
        ))

        presentFramebuffer <- factory.CreateFramebuffer(
            FramebufferDescription((null: Texture), [| presentTarget |])
        )

        downsampleSet <- factory.CreateResourceSet(
            ResourceSetDescription(
                downsampleLayout,
                colorTarget :> BindableResource,
                compositeSampler :> BindableResource
            ))

    //Uniform Buffer
    let uBuff =
        factory.CreateBuffer(BufferDescription(uint32 sizeof<TransformsUniform>, BufferUsage.UniformBuffer ||| BufferUsage.Dynamic))

    //MVP layout and set
    let mvpLayout =
        factory.CreateResourceLayout(ResourceLayoutDescription(
            ResourceLayoutElementDescription("MVP", ResourceKind.UniformBuffer, ShaderStages.Vertex ||| ShaderStages.Fragment)
        ))

    let mvpSet =
        factory.CreateResourceSet(ResourceSetDescription(mvpLayout, uBuff))

    let boneLayout = factory.CreateResourceLayout(ResourceLayoutDescription(ResourceLayoutElementDescription("BoneTransforms", ResourceKind.UniformBuffer, ShaderStages.Vertex)))
    let boneSet = factory.CreateResourceSet(ResourceSetDescription(boneLayout, bBuff))

       
    let characterShaders (fragPath: string) (defines: (string * string) list) : Shader[] =
        let vertSpv = ShaderCompiler.compileGLSL "Shaders/character.vert" ShaderStages.Vertex []
        let fragSpv = ShaderCompiler.compileGLSL fragPath ShaderStages.Fragment defines
        factory.CreateFromSpirv(
            ShaderDescription(ShaderStages.Vertex, vertSpv, "main"),
            ShaderDescription(ShaderStages.Fragment, fragSpv, "main"),
            CrossCompileOptions(false, true)
        )

    let fullscreenShaders (fragPath: string) : Shader[] =
        let vertSpv = ShaderCompiler.compileGLSL "Shaders/composite.vert" ShaderStages.Vertex []
        let fragSpv = ShaderCompiler.compileGLSL fragPath ShaderStages.Fragment []
        factory.CreateFromSpirv(
            ShaderDescription(ShaderStages.Vertex, vertSpv, "main"),
            ShaderDescription(ShaderStages.Fragment, fragSpv, "main"),
            CrossCompileOptions(false, true)
        )

    let hairCoreShaders : Shader[] = characterShaders "Shaders/hair.frag" [ "HAIR_CORE", "1" ]
    let hairOitShaders : Shader[] = characterShaders "Shaders/hair.frag" [ "OIT_PASS", "1" ]
    let liveShaders : Shader[] = characterShaders "Shaders/character_live.frag" []
    let glassShaders : Shader[] = characterShaders "Shaders/character_live.frag" [ "GLASS", "1" ]
    let coloredShaders : Shader[] = characterShaders "Shaders/character_colored.frag" []
    let occlusionShaders : Shader[] = characterShaders "Shaders/occlusion.frag" []
    let compositeShaders : Shader[] = fullscreenShaders "Shaders/composite.frag"
    let downsampleShaders : Shader[] = fullscreenShaders "Shaders/downsample.frag"
    let gridShaders : Shader[] =
        let vertSpv = ShaderCompiler.compileGLSL "Shaders/grid.vert" ShaderStages.Vertex []
        let fragSpv = ShaderCompiler.compileGLSL "Shaders/grid.frag" ShaderStages.Fragment [ "LINE_WIDTH", $"{float ssaaFactor}" ]
        factory.CreateFromSpirv(
            ShaderDescription(ShaderStages.Vertex, vertSpv, "main"),
            ShaderDescription(ShaderStages.Fragment, fragSpv, "main"),
            CrossCompileOptions(false, true)
        )


    let livePipelines = Dictionary<int, Pipeline>()
    let coloredPipelines = Dictionary<int, Pipeline>()
    let mutable glassPipeline       : Pipeline = Unchecked.defaultof<Pipeline>
    let mutable occlusionPipeline   : Pipeline = Unchecked.defaultof<Pipeline>
    let mutable hairCorePipeline    : Pipeline = Unchecked.defaultof<Pipeline>
    let mutable hairOitPipeline     : Pipeline = Unchecked.defaultof<Pipeline>
    let mutable compositePipeline   : Pipeline = Unchecked.defaultof<Pipeline>
    let mutable downsamplePipeline  : Pipeline = Unchecked.defaultof<Pipeline>
    
    let createPipelines () =
        for kvp in livePipelines do kvp.Value.Dispose()
        livePipelines.Clear()
        for kvp in coloredPipelines do kvp.Value.Dispose()
        coloredPipelines.Clear()
        if glassPipeline <> Unchecked.defaultof<Pipeline> then glassPipeline.Dispose()
        if occlusionPipeline <> Unchecked.defaultof<Pipeline> then occlusionPipeline.Dispose()
        if hairCorePipeline <> Unchecked.defaultof<Pipeline> then hairCorePipeline.Dispose()
        if hairOitPipeline <> Unchecked.defaultof<Pipeline> then hairOitPipeline.Dispose()
        if compositePipeline <> Unchecked.defaultof<Pipeline> then compositePipeline.Dispose()
        if gridPipeline <> Unchecked.defaultof<Pipeline> then gridPipeline.Dispose()
        if downsamplePipeline <> Unchecked.defaultof<Pipeline> then downsamplePipeline.Dispose()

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

        let standardRasterizer =
            RasterizerStateDescription(
                cullMode = FaceCullMode.Back,
                fillMode = PolygonFillMode.Solid,
                frontFace = FrontFace.CounterClockwise,
                depthClipEnabled = false,
                scissorTestEnabled = false
            )

        let hairRasterizer =
            RasterizerStateDescription(
                cullMode = FaceCullMode.None,
                fillMode = PolygonFillMode.Solid,
                frontFace = FrontFace.CounterClockwise,
                depthClipEnabled = false,
                scissorTestEnabled = false
            )

        let depthReadWrite =
            DepthStencilStateDescription(
                depthTestEnabled = true,
                depthWriteEnabled = true,
                comparisonKind = ComparisonKind.LessEqual
            )

        let depthReadOnly =
            DepthStencilStateDescription(
                depthTestEnabled = true,
                depthWriteEnabled = false,
                comparisonKind = ComparisonKind.LessEqual
            )

        let opaqueBlend = BlendStateDescription(
            RgbaFloat(0.0f, 0.0f, 0.0f, 0.0f),
            true,
            BlendAttachmentDescription(
                true,
                BlendFactor.One,
                BlendFactor.InverseSourceAlpha,
                BlendFunction.Add,
                BlendFactor.One,
                BlendFactor.InverseSourceAlpha,
                BlendFunction.Add
            )
        )

        let oitBlend = BlendStateDescription(
            RgbaFloat(0.0f, 0.0f, 0.0f, 0.0f),
            false,
            BlendAttachmentDescription(
                true,
                BlendFactor.One,
                BlendFactor.One,
                BlendFunction.Add,
                BlendFactor.One,
                BlendFactor.One,
                BlendFunction.Add
            ),
            BlendAttachmentDescription(
                true,
                BlendFactor.Zero,
                BlendFactor.InverseSourceColor,
                BlendFunction.Add,
                BlendFactor.Zero,
                BlendFactor.InverseSourceColor,
                BlendFunction.Add
            )
        )

        let compositeBlend = BlendStateDescription(
            RgbaFloat(0.0f, 0.0f, 0.0f, 0.0f),
            false,
            BlendAttachmentDescription(
                true,
                BlendFactor.SourceAlpha,
                BlendFactor.InverseSourceAlpha,
                BlendFunction.Add,
                BlendFactor.SourceAlpha,
                BlendFactor.InverseSourceAlpha,
                BlendFunction.Add
            )
        )

        for variant in MaterialParams.colorsetVariants do
            livePipelines.[variant] <-
                factory.CreateGraphicsPipeline(
                    GraphicsPipelineDescription(
                        opaqueBlend,
                        depthReadWrite,
                        standardRasterizer,
                        PrimitiveTopology.TriangleList,
                        ShaderSetDescription(
                            [| vertexLayout |],
                            liveShaders,
                            [| SpecializationConstant(0u, variant) |]),
                        [| mvpLayout; liveGearTexLayout; boneLayout |],
                        framebuffer.OutputDescription
                    ))
                
        glassPipeline <-
            factory.CreateGraphicsPipeline(
                GraphicsPipelineDescription(
                    opaqueBlend,
                    depthReadWrite,
                    standardRasterizer,
                    PrimitiveTopology.TriangleList,
                    ShaderSetDescription(
                        [| vertexLayout |],
                        glassShaders,
                        [| SpecializationConstant(0u, Constants.cColorsetModern) |]),
                    [| mvpLayout; liveGearTexLayout; boneLayout; sceneLayout |],
                    framebuffer.OutputDescription
                ))

        for packId in MaterialParams.coloredPackIds do
            coloredPipelines[packId] <-
                factory.CreateGraphicsPipeline(
                    GraphicsPipelineDescription(
                        opaqueBlend,
                        depthReadWrite,
                        standardRasterizer,
                        PrimitiveTopology.TriangleList,
                        ShaderSetDescription(
                            [| vertexLayout |],
                            coloredShaders,
                            [| SpecializationConstant(0u, packId) |]),
                        [| mvpLayout; liveCharTexLayout; boneLayout; paletteLayout; occlusionLayout |],
                        framebuffer.OutputDescription
                    ))
                
        let factorBlend = BlendStateDescription(
            RgbaFloat(0.0f, 0.0f, 0.0f, 0.0f),
            false,
            BlendAttachmentDescription.OverrideBlend,
            BlendAttachmentDescription.OverrideBlend
        )

        occlusionPipeline <-
            factory.CreateGraphicsPipeline(
                GraphicsPipelineDescription(
                    factorBlend,
                    depthReadWrite,
                    standardRasterizer,
                    PrimitiveTopology.TriangleList,
                    ShaderSetDescription([| vertexLayout |], occlusionShaders),
                    [| mvpLayout; liveCharTexLayout; boneLayout |],
                    occlusionFramebuffer.OutputDescription
                ))

        hairCorePipeline <-
            factory.CreateGraphicsPipeline(
                GraphicsPipelineDescription(
                    BlendStateDescription.SingleDisabled,
                    depthReadWrite,
                    hairRasterizer,
                    PrimitiveTopology.TriangleList,
                    ShaderSetDescription([| vertexLayout |], hairCoreShaders),
                    [| mvpLayout; liveCharTexLayout; boneLayout; paletteLayout |],
                    framebuffer.OutputDescription
                ))

        hairOitPipeline <-
            factory.CreateGraphicsPipeline(
                GraphicsPipelineDescription(
                    oitBlend,
                    depthReadOnly,
                    hairRasterizer,
                    PrimitiveTopology.TriangleList,
                    ShaderSetDescription([| vertexLayout |], hairOitShaders),
                    [| mvpLayout; liveCharTexLayout; boneLayout; paletteLayout |],
                    oitFramebuffer.OutputDescription
                ))

        let fullscreenRasterizer =
            RasterizerStateDescription(
                cullMode = FaceCullMode.None,
                fillMode = PolygonFillMode.Solid,
                frontFace = FrontFace.CounterClockwise,
                depthClipEnabled = false,
                scissorTestEnabled = false
            )

        compositePipeline <-
            factory.CreateGraphicsPipeline(
                GraphicsPipelineDescription(
                    compositeBlend,
                    DepthStencilStateDescription.Disabled,
                    fullscreenRasterizer,
                    PrimitiveTopology.TriangleList,
                    ShaderSetDescription(Array.empty<VertexLayoutDescription>, compositeShaders),
                    [| compositeLayout |],
                    framebuffer.OutputDescription
                ))
            
        gridPipeline <-
            factory.CreateGraphicsPipeline(
                GraphicsPipelineDescription(
                    compositeBlend,
                    depthReadOnly,
                    hairRasterizer,
                    PrimitiveTopology.TriangleList,
                    ShaderSetDescription(Array.empty<VertexLayoutDescription>, gridShaders),
                    [| gridLayout |],
                    framebuffer.OutputDescription
            ))

        downsamplePipeline <-
            factory.CreateGraphicsPipeline(
                GraphicsPipelineDescription(
                    BlendStateDescription.SingleOverrideBlend,
                    DepthStencilStateDescription.Disabled,
                    fullscreenRasterizer,
                    PrimitiveTopology.TriangleList,
                    ShaderSetDescription(Array.empty<VertexLayoutDescription>, downsampleShaders),
                    [| downsampleLayout |],
                    presentFramebuffer.OutputDescription
                ))

    let uploadPreparedTexture (prepared: PreparedTexture) : Texture =
        let format = if prepared.SRgb then PixelFormat.R8_G8_B8_A8_UNorm_SRgb else PixelFormat.R8_G8_B8_A8_UNorm
        let (w0, h0, _) = List.head prepared.Levels
        let tex = factory.CreateTexture(TextureDescription(
                    Width = uint32 w0, Height = uint32 h0, Depth = 1u,
                    MipLevels = uint32 (List.length prepared.Levels), ArrayLayers = 1u,
                    Format = format, Usage = TextureUsage.Sampled,
                    Type = TextureType.Texture2D,
                    SampleCount = TextureSampleCount.Count1))
        prepared.Levels
        |> List.iteri (fun level (w, h, pixels) ->
            device.UpdateTexture(tex, pixels, 0u, 0u, 0u, uint32 w, uint32 h, 1u, uint32 level, 0u))
        tex

    let createSolidTexture (rgba: byte[]) (srgb: bool) : Texture =
        uploadPreparedTexture { Levels = [ (1, 1, rgba) ]; SRgb = srgb }

    let createTileArray (layers: RawTexture[]) : Texture =
        let w = layers.[0].Width
        let h = layers.[0].Height
        let tex = factory.CreateTexture(TextureDescription(
                    Width = uint32 w, Height = uint32 h, Depth = 1u,
                    MipLevels = uint32 (MipMapBuilder.mipLevelCount w h),
                    ArrayLayers = uint32 layers.Length,
                    Format = PixelFormat.R8_G8_B8_A8_UNorm,
                    Usage = TextureUsage.Sampled,
                    Type = TextureType.Texture2D,
                    SampleCount = TextureSampleCount.Count1))
        layers |> Array.iteri (fun layer raw ->
            MipMapBuilder.buildChain raw.Width raw.Height raw.Pixels
            |> List.iteri (fun level (lw, lh, pixels) ->
                device.UpdateTexture(tex, pixels, 0u, 0u, 0u, uint32 lw, uint32 lh, 1u, uint32 level, uint32 layer)))
        tex

    // Initialize the render
    do
        createSizeDependantResources ()
        gridBuff <- factory.CreateBuffer(BufferDescription(uint32 sizeof<GridUniform>, BufferUsage.UniformBuffer ||| BufferUsage.Dynamic))
        gridSet <- factory.CreateResourceSet(ResourceSetDescription(gridLayout, gridBuff))
        createPipelines ()
        
    member _.ClearColor
        with get () = clearColor
        and set v = clearColor <- v
        
    member _.GridSpacing
        with get () = gridSpacing
        and set v = gridSpacing <- v
        
    member _.GridLineColor
        with get () = gridLineColor
        and set v = gridLineColor <- v
        
    member _.GridVisible
        with get () = gridVisible
        and set v = gridVisible <- v

    member _.Width = int width
    member _.Height = int height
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

    member _.ClearSlot (slot: GearItemSlot) =
        match slotBatches.TryGetValue slot with
        | true, existing ->
            for b in existing.Batches do b.Dispose()
            slotBatches.Remove(slot) |> ignore
        | _ -> ()

    // Live material construction section
    member _.EnsureTileArrays (tiles: TileSet) =
        if tileNormArray.IsNone then
            tileNormArray <- Some (createTileArray tiles.NormalLayers)
            tileOrbArray <- Some (createTileArray tiles.OrbLayers)

    member _.HasTileArrays = tileNormArray.IsSome

    member _.BuildLiveMaterial (data: PreparedLiveGearMaterial) : LiveMaterialSet =
        match tileNormArray, tileOrbArray with
        | Some tileNorm, Some tileOrb ->
            let diffuse =
                match data.Diffuse with
                | Some prepared -> uploadPreparedTexture prepared
                | None -> createSolidTexture [| 255uy; 255uy; 255uy; 255uy |] true
            let normal = uploadPreparedTexture data.Normal
            let mask =
                match data.Mask with
                | Some prepared -> uploadPreparedTexture prepared
                | None -> createSolidTexture [| 255uy; 255uy; 255uy; 255uy |] true
            let index =
                match data.Index with
                | Some prepared -> uploadPreparedTexture prepared
                | None -> createSolidTexture [| 255uy; 255uy; 0uy; 255uy |] false

            let paramData = [|
                data.EmissiveMultiplier.[0]; data.EmissiveMultiplier.[1]; data.EmissiveMultiplier.[2]
                data.NormalScale
                data.AlphaMultiplier
                (if data.AllowTranslucency then 1.0f else 0.0f)
                (if data.Diffuse.IsSome then 1.0f else 0.0f)
                data.TileLodBias
                data.OcclusionFloor; data.GlassNormalBlend
                (if data.LegacyCompat then 1.0f else 0.0f); data.SpecularMapGloss
                float32 data.Through
                data.GrazePower; data.GrazeStrength; data.VertexAlphaBlend
            |]
            let paramBuf = factory.CreateBuffer(BufferDescription(uint32 (paramData.Length * sizeof<float32>), BufferUsage.UniformBuffer))
            device.UpdateBuffer(paramBuf, 0u, paramData)

            let colorSetBuf = factory.CreateBuffer(BufferDescription(uint32 (data.ColorSet.Length * sizeof<float32>), BufferUsage.UniformBuffer))
            device.UpdateBuffer(colorSetBuf, 0u, data.ColorSet)

            let resourceSet =
                factory.CreateResourceSet(
                    ResourceSetDescription(
                        liveGearTexLayout,
                        diffuse     :> BindableResource,
                        normal      :> BindableResource,
                        mask        :> BindableResource,
                        index       :> BindableResource,
                        tileNorm    :> BindableResource,
                        tileOrb     :> BindableResource,
                        anisoSampler :> BindableResource,
                        compositeSampler :> BindableResource,
                        paramBuf    :> BindableResource,
                        colorSetBuf :> BindableResource
                    ))

            {
                ResourceSet = resourceSet
                Textures = [ diffuse; normal; mask; index ]
                ColorSetBuffer = colorSetBuf
                ParamBuffer = paramBuf
            }
        | _ ->
            failwith "Tile arrays are not initialized; call EnsureTileArrays before building live materials"

    member _.BuildCharacterMaterial (prepared: PreparedLiveCharacterMaterial) : LiveCharacterSet =
        let tileNorm, tileOrb =
            match tileNormArray, tileOrbArray with
            | Some n, Some o -> n, o
            | _ -> failwith "Tile arrays are not initialized, call EnsureTileArrays before building character materials"
        let diffuse =
            match prepared.Diffuse with
            | Some p -> uploadPreparedTexture p
            | None -> createSolidTexture [| 255uy; 255uy; 255uy; 255uy |] true
        let normal = uploadPreparedTexture prepared.Normal
        let mask =
            match prepared.Mask with
            | Some p -> uploadPreparedTexture p
            | None -> createSolidTexture [| 255uy; 128uy; 128uy; 255uy |] false
        let decal =
            match prepared.Decal with
            | Some p -> uploadPreparedTexture p
            | None -> createSolidTexture [| 0uy; 0uy; 0uy; 0uy |] false

        let paramData = [|
            prepared.DiffuseMultiplier.[0]; prepared.DiffuseMultiplier.[1]; prepared.DiffuseMultiplier.[2]; 0.0f
            prepared.EmissiveMultiplier.[0]; prepared.EmissiveMultiplier.[1]; prepared.EmissiveMultiplier.[2]; 0.0f
            prepared.SecondaryColor.[0]; prepared.SecondaryColor.[1]; prepared.SecondaryColor.[2]
            prepared.IrisSpecular
            prepared.AlphaMultiplier
            (if prepared.AllowTranslucency then 1.0f else 0.0f)
            (if prepared.Diffuse.IsSome then 1.0f else 0.0f)
            prepared.MetalnessConstant
            float32 prepared.BonusRole
            (if prepared.BonusBlends then 1.0f else 0.0f)
            float32 prepared.SecondBonusRole
            (if prepared.IsHrothgar then 1.0f else 0.0f)
            (if prepared.AlphaFromUv2 then 1.0f else 0.0f)
            prepared.LipRoughness
            prepared.TileScale.[0]; prepared.TileScale.[1]
            prepared.AlphaThreshold; prepared.NormalScale
            prepared.VertexAlphaBlend; prepared.LodBias
            prepared.IrisSize; prepared.IrisRingRadii.[0]
            prepared.IrisRingRadii.[1]; prepared.IrisOptionMix
            prepared.IrisRingSoftness.[0]; prepared.IrisRingSoftness.[1]
            prepared.IrisSkinTintRange.[0]; prepared.IrisSkinTintRange.[1]
            prepared.IrisRingColor.[0]; prepared.IrisRingColor.[1]
            prepared.IrisRingColor.[2]; prepared.IrisRingBlend
            prepared.TileLayer; prepared.TileStrength; prepared.TileLodBias; 0.0f
        |]
        let paramBuf =
            factory.CreateBuffer(
                BufferDescription(uint32 (paramData.Length * sizeof<float32>), BufferUsage.UniformBuffer))
        device.UpdateBuffer(paramBuf, 0u, paramData)

        let resourceSet =
            factory.CreateResourceSet(
                ResourceSetDescription(
                    liveCharTexLayout,
                    diffuse      :> BindableResource,
                    normal       :> BindableResource,
                    mask         :> BindableResource,
                    tileNorm     :> BindableResource,
                    tileOrb      :> BindableResource,
                    anisoSampler :> BindableResource,
                    paramBuf     :> BindableResource,
                    decal        :> BindableResource
                ))

        {
            ResourceSet = resourceSet
            Textures = [ diffuse; normal; mask; decal ]
            ParamBuffer = paramBuf
        }

    member this.RealizeMaterial (prepared: PreparedMaterial) : BatchMaterial =
        match prepared with
        | PreparedLive live -> Live (this.BuildLiveMaterial live)
        | PreparedColored colored -> Colored (this.BuildCharacterMaterial colored)


    member _.UpdateLiveColorSets (slot: GearItemSlot) (colorSetForPath: string -> float32[] option) =
        match slotBatches.TryGetValue slot with
        | true, st ->
            for batch in st.Batches do
                match batch.Material with
                | Live set ->
                    colorSetForPath batch.MaterialPath
                    |> Option.iter (fun floats -> device.UpdateBuffer(set.ColorSetBuffer, 0u, floats))
                | Colored _ -> ()
        | _ -> ()


    member _.UpdateCharacterPalette (colors: float32[]) =
        if colors.Length = 36 then device.UpdateBuffer(paletteBuffer, 0u, colors)

    member _.UpdateBones (bones: Matrix4x4[]) =
        if bones.Length > Constants.cBonePaletteSize then
            device.UpdateBuffer(bBuff, 0u, Array.sub bones 0 Constants.cBonePaletteSize)
        else
            device.UpdateBuffer(bBuff, 0u, bones)


    member _.Resize(w: int, h: int) =
        let w' = uint32 (max 1 w)
        let h' = uint32 (max 1 h)
        if w' <> width || h' <> height then
            width <- w'
            height <- h'
            createSizeDependantResources ()
            true
        else
            false


    //Render offscreen to a texture that can be displayed in Avalonia
    member _.RenderFrame () : unit =
        //Build the MVP (I can't stand matrix math, please let this work)
        let model = Matrix4x4.CreateScale(2.5f, 2.5f, 2.5f)
        let aspect = float32 width / float32 (max 1u height)
        let view = camera.GetViewMatrix()
        let proj = camera.GetProjectionMatrix(aspect)

        let mvp = model * view * proj
        let worldView = model * view

        let transformsData =
            [| TransformsUniform(
                    Mvp = mvp,
                    WorldView = worldView,
                    LightDirVS = Vector4(CameraState.lightDirection view, 0.0f)
                )                
            |]

        //Time for the commands
        device.WaitForFence(fence)
        device.ResetFence(fence)

        device.UpdateBuffer(uBuff, 0u, transformsData)

        commandList.Begin()
        
        let occlusionBatches, allBatches =
            slotBatches
            |> Seq.collect (fun kvp -> kvp.Value.Batches)
            |> List.ofSeq
            |> List.partition (fun batch -> batch.ShaderPack = ShaderHelpers.EShaderPack.CharacterOcclusion)

        let allHairBatches, nonHairBatches =
            allBatches
            |> List.partition (fun batch -> batch.ShaderPack = ShaderHelpers.EShaderPack.Hair)

        let hairBatches = allHairBatches

        let coloredBatches, liveBatches =
            nonHairBatches
            |> List.partition (fun batch -> match batch.Material with Colored _ -> true | Live _ -> false)

        let drawBatch (pipeline: Pipeline) (batch: RenderBatch) =
            commandList.SetPipeline(pipeline)
            commandList.SetGraphicsResourceSet(0u, mvpSet)
            commandList.SetGraphicsResourceSet(1u, batch.Material.ResourceSet)
            commandList.SetGraphicsResourceSet(2u, boneSet)
            commandList.SetVertexBuffer(0u, batch.VertexBuffer)
            commandList.SetIndexBuffer(batch.IndexBuffer, IndexFormat.UInt16)
            commandList.DrawIndexed(uint32 batch.IndexCount)

        let drawColored (pipeline: Pipeline) (underEyelids: bool) (batch: RenderBatch) =
            commandList.SetPipeline(pipeline)
            commandList.SetGraphicsResourceSet(0u, mvpSet)
            commandList.SetGraphicsResourceSet(1u, batch.Material.ResourceSet)
            commandList.SetGraphicsResourceSet(2u, boneSet)
            commandList.SetGraphicsResourceSet(3u, paletteSet)
            if underEyelids then commandList.SetGraphicsResourceSet(4u, occlusionSet)
            commandList.SetVertexBuffer(0u, batch.VertexBuffer)
            commandList.SetIndexBuffer(batch.IndexBuffer, IndexFormat.UInt16)
            commandList.DrawIndexed(uint32 batch.IndexCount)
            
        commandList.SetFramebuffer(occlusionFramebuffer)
        commandList.ClearColorTarget(0u, RgbaFloat(1.0f, 1.0f, 1.0f, 1.0f))
        commandList.ClearColorTarget(1u, RgbaFloat(1.0f, 0.0f, 0.0f, 0.0f))
        commandList.ClearDepthStencil(1.0f)
        for batch in occlusionBatches do drawBatch occlusionPipeline batch

        commandList.SetFramebuffer(framebuffer)
        commandList.ClearColorTarget(0u, clearColor)
        commandList.ClearDepthStencil(1.0f)

        for packId, batches in coloredBatches |> List.groupBy (fun b -> MaterialParams.shaderPackId b.ShaderPack) do
            match coloredPipelines.TryGetValue packId with
            | true, pipeline -> for batch in batches do drawColored pipeline true batch
            | _ -> ()
        
        let glassBatches, liveBatches =
            liveBatches
            |> List.partition (fun b -> b.ShaderPack = ShaderHelpers.EShaderPack.CharacterGlass)
            
        let blendedBatches, solidBatches =
            liveBatches
            |> List.partition (fun b -> b.ShaderPack = ShaderHelpers.EShaderPack.CharacterTransparency)
            
        let drawLive (batches: RenderBatch list) =
            for variant, group in batches |> List.groupBy (fun b -> MaterialParams.colorsetVariant b.ShaderPack) do
                match livePipelines.TryGetValue variant with
                | true, pipeline -> for batch in group do drawBatch pipeline batch
                | _ -> ()
        
        drawLive solidBatches        
        for batch in hairBatches do drawColored hairCorePipeline false batch
        
        if gridVisible then
            let extent = 4000.0f
            let gridData =
                [|
                    GridUniform(
                        ViewProjection = view * proj,
                        LineColor = gridLineColor,
                        Params = Vector4(gridSpacing, extent*0.05f, extent*0.35f, extent)
                    )
                |]
            device.UpdateBuffer(gridBuff, 0u, gridData)
            commandList.SetPipeline(gridPipeline)
            commandList.SetGraphicsResourceSet(0u, gridSet)
            commandList.Draw(6u)
            
        drawLive blendedBatches
        
        if not (List.isEmpty glassBatches) then
            commandList.CopyTexture(colorTarget, sceneCopy)
            commandList.SetFramebuffer(glassFramebuffer)
            for batch in glassBatches do
                commandList.SetPipeline(glassPipeline)
                commandList.SetGraphicsResourceSet(0u, mvpSet)
                commandList.SetGraphicsResourceSet(1u, batch.Material.ResourceSet)
                commandList.SetGraphicsResourceSet(2u, boneSet)
                commandList.SetGraphicsResourceSet(3u, sceneSet)
                commandList.SetVertexBuffer(0u, batch.VertexBuffer)
                commandList.SetIndexBuffer(batch.IndexBuffer, IndexFormat.UInt16)
                commandList.DrawIndexed(uint32 batch.IndexCount)

        if not (List.isEmpty hairBatches) then
            commandList.SetFramebuffer(oitFramebuffer)
            commandList.ClearColorTarget(0u, RgbaFloat(0.0f, 0.0f, 0.0f, 0.0f))
            commandList.ClearColorTarget(1u, RgbaFloat(1.0f, 0.0f, 0.0f, 0.0f))
            for batch in hairBatches do drawColored hairOitPipeline false batch

            commandList.SetFramebuffer(framebuffer)
            commandList.SetPipeline(compositePipeline)
            commandList.SetGraphicsResourceSet(0u, compositeSet)
            commandList.Draw(3u)

        commandList.SetFramebuffer(presentFramebuffer)
        commandList.ClearColorTarget(0u, RgbaFloat.Grey)
        commandList.SetPipeline(downsamplePipeline)
        commandList.SetGraphicsResourceSet(0u, downsampleSet)
        commandList.Draw(3u)

        commandList.CopyTexture(
            presentTarget, 0u, 0u, 0u, 0u, 0u,
            staging, 0u, 0u, 0u, 0u, 0u,
            width, height, 1u, 1u
        )

        commandList.End()
        device.SubmitCommands(commandList, fence)
        device.WaitForFence(fence)
        
    member _.CopyFrameTo (destination: nativeint, destinationRowBytes: int) : unit =
        let map = device.Map(staging, MapMode.Read)
        let rowPitch = int map.RowPitch
        let pixelWidth = int width * 4
        
        if rowPitch = pixelWidth && destinationRowBytes = pixelWidth then
            let total = int64 pixelWidth * int64 height
            Buffer.MemoryCopy(map.Data.ToPointer(), destination.ToPointer(), total, total)
        else
            for row in 0 .. int height - 1 do
                let source = map.Data + nativeint (row * rowPitch)
                let target = destination + nativeint (row * destinationRowBytes)
                Buffer.MemoryCopy(source.ToPointer(), target.ToPointer(), int64 pixelWidth, int64 pixelWidth)
        device.Unmap(staging)
        
    member this.RenderAndReadback () : byte[] =
        this.RenderFrame()
        let pixelWidth = int width * 4
        let pixels : byte[] = Array.zeroCreate<byte> (int height * pixelWidth)
        let pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned)
        try this.CopyFrameTo(pinned.AddrOfPinnedObject(), pixelWidth)
        finally pinned.Free()
        pixels


    interface IDisposable with
        member _.Dispose() =
            for kvp in slotBatches do
                for batch in kvp.Value.Batches do batch.Dispose()
            slotBatches.Clear()
            for kvp in livePipelines do kvp.Value.Dispose()
            livePipelines.Clear()
            for kvp in coloredPipelines do kvp.Value.Dispose()
            coloredPipelines.Clear()
            glassPipeline.Dispose()
            occlusionPipeline.Dispose()
            hairCorePipeline.Dispose()
            hairOitPipeline.Dispose()
            compositePipeline.Dispose()
            gridPipeline.Dispose()
            gridSet.Dispose()
            gridBuff.Dispose()
            gridLayout.Dispose()
            downsamplePipeline.Dispose()
            for s in liveShaders do s.Dispose()
            for s in glassShaders do s.Dispose()
            for s in coloredShaders do s.Dispose()
            for s in occlusionShaders do s.Dispose()
            for s in hairCoreShaders do s.Dispose()
            for s in hairOitShaders do s.Dispose()
            for s in compositeShaders do s.Dispose()
            for s in downsampleShaders do s.Dispose()
            mvpSet.Dispose()
            mvpLayout.Dispose()
            liveGearTexLayout.Dispose()
            liveCharTexLayout.Dispose()
            paletteSet.Dispose()
            paletteLayout.Dispose()
            paletteBuffer.Dispose()
            boneLayout.Dispose()
            boneSet.Dispose()
            compositeSet.Dispose()
            compositeLayout.Dispose()
            occlusionSet.Dispose()
            occlusionLayout.Dispose()
            sceneSet.Dispose()
            sceneLayout.Dispose()
            compositeSampler.Dispose()
            downsampleSet.Dispose()
            downsampleLayout.Dispose()
            anisoSampler.Dispose()
            tileNormArray |> Option.iter (fun t -> t.Dispose())
            tileOrbArray |> Option.iter (fun t -> t.Dispose())
            uBuff.Dispose()
            bBuff.Dispose()
            commandList.Dispose()
            fence.Dispose()
            staging.Dispose()
            oitFramebuffer.Dispose()
            occlusionFramebuffer.Dispose()
            glassFramebuffer.Dispose()
            presentFramebuffer.Dispose()
            framebuffer.Dispose()
            occlusionDepthTarget.Dispose()
            occlusionTarget.Dispose()
            sceneCopy.Dispose()
            revealTarget.Dispose()
            accumTarget.Dispose()
            presentTarget.Dispose()
            depthTarget.Dispose()
            colorTarget.Dispose()
            device.Dispose()