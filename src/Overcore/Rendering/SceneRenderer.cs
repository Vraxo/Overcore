using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using Overcore.Rendering.Culling;
using Overcore.Rendering.Shadows;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Veldrid;
using Veldrid.SPIRV;

namespace Overcore;

public class SceneRenderer : IDisposable
{
    private readonly DeviceBuffer _mvpBuffer;
    private readonly DeviceBuffer _lightingBuffer;
    private readonly DeviceBuffer _shadowPropertiesBuffer;
    private readonly DeviceBuffer _localShadowPropertiesBuffer;
    private Pipeline _pipeline;
    private Pipeline _doubleSidedPipeline;
    private Pipeline _transparentPipeline;
    private Pipeline _transparentDoubleSidedPipeline;
    private readonly ResourceSet _mvpResourceSet;
    private readonly GraphicsDevice _graphicsDevice;
    private readonly VertexLayoutDescription _vertexLayout;
    private readonly Shader _vertexShader;
    private readonly Shader _fragmentShader;
    private readonly ResourceLayout _mvpLayout;
    private readonly ResourceLayout _environmentLayout;
    private readonly ResourceLayout _shadowLayout;
    private readonly Veldrid.Texture _brdfLutTexture;
    private readonly TextureView _brdfLutView;
    private readonly Texture _fallbackEnvironment;
    private readonly Veldrid.Texture _fallbackShadowTexture;
    private readonly TextureView _fallbackShadowView;
    private readonly Veldrid.Texture _fallbackLocalShadowTexture;
    private readonly TextureView _fallbackLocalShadowView;
    private readonly Sampler _shadowSampler;
    private ResourceSet? _shadowSet;
    private object? _shadowHandle;
    private object? _localShadowHandle;
    private ResourceSet? _environmentSet;
    private readonly Dictionary<(object Local, object Secondary, object Global), ResourceSet> _environmentSets = [];

    // Outline rendering resources
    private readonly Shader _outlineVertexShader;
    private readonly Shader _outlineFragmentShader;
    private Pipeline _outlinePipeline;

    // Skinned variants: the same states with the joint palette bound at the last slot. Four material pipelines,
    // an outline, and their shaders — the static ones stay exactly as they are.
    private readonly Shader _skinnedVertexShader;
    private readonly Shader _skinnedFragmentShader;
    private readonly Shader _skinnedOutlineVertexShader;
    private readonly Shader _skinnedOutlineFragmentShader;
    private readonly ResourceLayout _boneLayout;
    private Pipeline _skinnedPipeline;
    private Pipeline _skinnedDoubleSidedPipeline;
    private Pipeline _skinnedTransparentPipeline;
    private Pipeline _skinnedTransparentDoubleSidedPipeline;
    private Pipeline _skinnedOutlinePipeline;

    private readonly record struct TransparentDraw(
        float ViewDepth,
        GameObject GameObject,
        MeshSubmesh Submesh,
        Material Material,
        VeldridMeshRendererData BackendData,
        EnvironmentProbeBinding Environment,
        bool Skinned);

    public ResourceLayout TextureLayout { get; }
    public ResourceLayout MaterialLayout { get; }

    public SceneRenderer(GraphicsDevice gd, VertexLayoutDescription vertexLayout)
    {
        _graphicsDevice = gd;
        _vertexLayout = vertexLayout;
        ResourceFactory factory = gd.ResourceFactory;

        _mvpBuffer = factory.CreateBuffer(new BufferDescription(128, BufferUsage.UniformBuffer | BufferUsage.Dynamic));
        _lightingBuffer = factory.CreateBuffer(new BufferDescription(28 * 16, BufferUsage.UniformBuffer | BufferUsage.Dynamic));
        _shadowPropertiesBuffer = factory.CreateBuffer(new BufferDescription(22 * 16, BufferUsage.UniformBuffer | BufferUsage.Dynamic));
        _localShadowPropertiesBuffer = factory.CreateBuffer(new BufferDescription((24 * 4 + 4 + 4 + 1) * 16,
            BufferUsage.UniformBuffer | BufferUsage.Dynamic));

        _mvpLayout = factory.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("MvpBuffer", ResourceKind.UniformBuffer, ShaderStages.Vertex),
            new ResourceLayoutElementDescription("LightingProperties", ResourceKind.UniformBuffer, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("ShadowProperties", ResourceKind.UniformBuffer, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("LocalShadowProperties", ResourceKind.UniformBuffer, ShaderStages.Fragment)));
        _environmentLayout = factory.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("IrradianceTexture", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("IrradianceSampler", ResourceKind.Sampler, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("PrefilteredEnvironment", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("PrefilteredSampler", ResourceKind.Sampler, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("BrdfLutTexture", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("BrdfLutSampler", ResourceKind.Sampler, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("SecondaryIrradianceTexture", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("SecondaryIrradianceSampler", ResourceKind.Sampler, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("SecondaryPrefilteredEnvironment", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("SecondaryPrefilteredSampler", ResourceKind.Sampler, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("GlobalIrradianceTexture", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("GlobalIrradianceSampler", ResourceKind.Sampler, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("GlobalPrefilteredEnvironment", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("GlobalPrefilteredSampler", ResourceKind.Sampler, ShaderStages.Fragment)));
        _brdfLutTexture = factory.CreateTexture(TextureDescription.Texture2D(BrdfIntegrationLut.Size,
            BrdfIntegrationLut.Size, 1, 1, PixelFormat.R16_G16_Float, TextureUsage.Sampled));
        byte[] brdfData = MemoryMarshal.AsBytes(BrdfIntegrationLut.Data.Span).ToArray();
        gd.UpdateTexture(_brdfLutTexture, brdfData, 0, 0, 0, BrdfIntegrationLut.Size, BrdfIntegrationLut.Size, 1, 0, 0);
        _brdfLutView = factory.CreateTextureView(_brdfLutTexture);
        _shadowLayout = factory.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("ShadowTexture", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("ShadowSampler", ResourceKind.Sampler, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("LocalShadowTexture", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("LocalShadowSampler", ResourceKind.Sampler, ShaderStages.Fragment)));
        _fallbackShadowTexture = factory.CreateTexture(TextureDescription.Texture2D(1, 1, 1, 4,
            PixelFormat.D24_UNorm_S8_UInt, TextureUsage.DepthStencil | TextureUsage.Sampled));
        _fallbackShadowView = factory.CreateTextureView(_fallbackShadowTexture);
        _fallbackLocalShadowTexture = factory.CreateTexture(TextureDescription.Texture2D(1, 1, 1, 24,
            PixelFormat.D24_UNorm_S8_UInt, TextureUsage.DepthStencil | TextureUsage.Sampled));
        _fallbackLocalShadowView = factory.CreateTextureView(_fallbackLocalShadowTexture);
        _shadowSampler = factory.CreateSampler(new SamplerDescription
        {
            AddressModeU = SamplerAddressMode.Clamp,
            AddressModeV = SamplerAddressMode.Clamp,
            AddressModeW = SamplerAddressMode.Clamp,
            Filter = SamplerFilter.MinPoint_MagPoint_MipPoint
        });
        _fallbackEnvironment = CreateFallbackEnvironment(gd);

        TextureLayout = factory.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("BaseColorTexture", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("BaseColorSampler", ResourceKind.Sampler, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("MetallicRoughnessTexture", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("MetallicRoughnessSampler", ResourceKind.Sampler, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("NormalTexture", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("NormalSampler", ResourceKind.Sampler, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("OcclusionTexture", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("OcclusionSampler", ResourceKind.Sampler, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("EmissiveTexture", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("EmissiveSampler", ResourceKind.Sampler, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("LightmapTexture", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("LightmapSampler", ResourceKind.Sampler, ShaderStages.Fragment)));

        MaterialLayout = factory.CreateResourceLayout(
            new ResourceLayoutDescription(
                new ResourceLayoutElementDescription("MaterialProperties", ResourceKind.UniformBuffer, ShaderStages.Fragment)));

        _mvpResourceSet = factory.CreateResourceSet(new ResourceSetDescription(_mvpLayout,
            _mvpBuffer, _lightingBuffer, _shadowPropertiesBuffer, _localShadowPropertiesBuffer));

        _boneLayout = factory.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("BoneTexture", ResourceKind.TextureReadOnly, ShaderStages.Vertex),
            new ResourceLayoutElementDescription("BoneSampler", ResourceKind.Sampler, ShaderStages.Vertex)));

        (_vertexShader, _fragmentShader, _skinnedVertexShader, _skinnedFragmentShader) = LoadShaders(factory);
        (_outlineVertexShader, _outlineFragmentShader, _skinnedOutlineVertexShader, _skinnedOutlineFragmentShader) = LoadOutlineShaders(factory);
    }

    public void SetFramebuffer(Framebuffer framebuffer)
    {
        _pipeline?.Dispose();
        _doubleSidedPipeline?.Dispose();
        _transparentPipeline?.Dispose();
        _transparentDoubleSidedPipeline?.Dispose();
        _skinnedPipeline?.Dispose();
        _skinnedDoubleSidedPipeline?.Dispose();
        _skinnedTransparentPipeline?.Dispose();
        _skinnedTransparentDoubleSidedPipeline?.Dispose();
        _outlinePipeline?.Dispose();
        _skinnedOutlinePipeline?.Dispose();

        ResourceFactory factory = _graphicsDevice.ResourceFactory;

        // Pipeline for standard objects: writes to the stencil buffer.
        var mainDepthStencilState = new DepthStencilStateDescription(
            depthTestEnabled: true,
            depthWriteEnabled: true,
            comparisonKind: ComparisonKind.LessEqual,
            stencilTestEnabled: true,
            stencilFront: new StencilBehaviorDescription(
                fail: StencilOperation.Keep,
                pass: StencilOperation.Replace,
                depthFail: StencilOperation.Keep,
                comparison: ComparisonKind.Always),
            stencilBack: new StencilBehaviorDescription(StencilOperation.Keep, StencilOperation.Keep, StencilOperation.Keep, ComparisonKind.Always),
            stencilReadMask: 0xff,
            stencilWriteMask: 0xff,
            stencilReference: 1);

        DepthStencilStateDescription transparentDepthStencilState = new(
            depthTestEnabled: true,
            depthWriteEnabled: false,
            comparisonKind: ComparisonKind.LessEqual,
            stencilTestEnabled: false,
            stencilFront: new StencilBehaviorDescription(StencilOperation.Keep, StencilOperation.Keep, StencilOperation.Keep, ComparisonKind.Always),
            stencilBack: new StencilBehaviorDescription(StencilOperation.Keep, StencilOperation.Keep, StencilOperation.Keep, ComparisonKind.Always),
            stencilReadMask: 0,
            stencilWriteMask: 0,
            stencilReference: 0);
        BlendStateDescription transparentBlend = new(RgbaFloat.Black, new BlendAttachmentDescription(
            blendEnabled: true,
            sourceColorFactor: BlendFactor.SourceAlpha,
            destinationColorFactor: BlendFactor.InverseSourceAlpha,
            colorFunction: BlendFunction.Add,
            sourceAlphaFactor: BlendFactor.One,
            destinationAlphaFactor: BlendFactor.InverseSourceAlpha,
            alphaFunction: BlendFunction.Add));

        GraphicsPipelineDescription MakeMaterialPipeline(DepthStencilStateDescription depthState,
            BlendStateDescription blendState, FaceCullMode cullMode, bool skinned = false) => new()
        {
            BlendState = blendState,
            DepthStencilState = depthState,
            RasterizerState = new RasterizerStateDescription(cullMode, PolygonFillMode.Solid, FrontFace.Clockwise, true, false),
            PrimitiveTopology = PrimitiveTopology.TriangleList,
            ResourceLayouts = skinned
                ? new[] { _mvpLayout, TextureLayout, MaterialLayout, _environmentLayout, _shadowLayout, _boneLayout }
                : new[] { _mvpLayout, TextureLayout, MaterialLayout, _environmentLayout, _shadowLayout },
            ShaderSet = new ShaderSetDescription(new[] { _vertexLayout },
                skinned ? new[] { _skinnedVertexShader, _skinnedFragmentShader } : new[] { _vertexShader, _fragmentShader }),
            Outputs = framebuffer.OutputDescription
        };

        _pipeline = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
            mainDepthStencilState, BlendStateDescription.SingleOverrideBlend, FaceCullMode.Back));
        _doubleSidedPipeline = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
            mainDepthStencilState, BlendStateDescription.SingleOverrideBlend, FaceCullMode.None));
        _transparentPipeline = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
            transparentDepthStencilState, transparentBlend, FaceCullMode.Back));
        _transparentDoubleSidedPipeline = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
            transparentDepthStencilState, transparentBlend, FaceCullMode.None));
        _skinnedPipeline = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
            mainDepthStencilState, BlendStateDescription.SingleOverrideBlend, FaceCullMode.Back, skinned: true));
        _skinnedDoubleSidedPipeline = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
            mainDepthStencilState, BlendStateDescription.SingleOverrideBlend, FaceCullMode.None, skinned: true));
        _skinnedTransparentPipeline = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
            transparentDepthStencilState, transparentBlend, FaceCullMode.Back, skinned: true));
        _skinnedTransparentDoubleSidedPipeline = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
            transparentDepthStencilState, transparentBlend, FaceCullMode.None, skinned: true));

        // Pipeline for outlines: tests against the stencil buffer.
        var outlineDepthStencilState = new DepthStencilStateDescription(
            depthTestEnabled: true,
            depthWriteEnabled: false,
            comparisonKind: ComparisonKind.LessEqual,
            stencilTestEnabled: true,
            stencilFront: new StencilBehaviorDescription(
                fail: StencilOperation.Keep,
                pass: StencilOperation.Keep,
                depthFail: StencilOperation.Keep,
                comparison: ComparisonKind.NotEqual),
            stencilBack: new StencilBehaviorDescription(StencilOperation.Keep, StencilOperation.Keep, StencilOperation.Keep, ComparisonKind.Always),
            stencilReadMask: 0xff,
            stencilWriteMask: 0x00,
            stencilReference: 1);

        _outlinePipeline = factory.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            BlendState = BlendStateDescription.SingleOverrideBlend,
            DepthStencilState = outlineDepthStencilState,
            RasterizerState = new RasterizerStateDescription(FaceCullMode.None, PolygonFillMode.Solid, FrontFace.Clockwise, true, false),
            PrimitiveTopology = PrimitiveTopology.TriangleList,
            ResourceLayouts = new[] { _mvpLayout },
            ShaderSet = new ShaderSetDescription(new[] { _vertexLayout }, new[] { _outlineVertexShader, _outlineFragmentShader }),
            Outputs = framebuffer.OutputDescription
        });
        _skinnedOutlinePipeline = factory.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            BlendState = BlendStateDescription.SingleOverrideBlend,
            DepthStencilState = outlineDepthStencilState,
            RasterizerState = new RasterizerStateDescription(FaceCullMode.None, PolygonFillMode.Solid, FrontFace.Clockwise, true, false),
            PrimitiveTopology = PrimitiveTopology.TriangleList,
            ResourceLayouts = new[] { _mvpLayout, _boneLayout },
            ShaderSet = new ShaderSetDescription(new[] { _vertexLayout }, new[] { _skinnedOutlineVertexShader, _skinnedOutlineFragmentShader }),
            Outputs = framebuffer.OutputDescription
        });
    }

    private static Texture CreateFallbackEnvironment(GraphicsDevice gd)
    {
        Veldrid.Texture cube = gd.ResourceFactory.CreateTexture(TextureDescription.Texture2D(
            1, 1, 1, 6, PixelFormat.R8_G8_B8_A8_UNorm_SRgb, TextureUsage.Cubemap | TextureUsage.Sampled));
        byte[] white = [255, 255, 255, 255];
        for (uint face = 0; face < 6; face++)
            gd.UpdateTexture(cube, white, 0, 0, 0, 1, 1, 1, 0, face);
        TextureView view = gd.ResourceFactory.CreateTextureView(new TextureViewDescription(cube));
        return new Texture(cube, view);
    }

    private void EnsureEnvironment(ITexture? localEnvironment, ITexture? secondaryEnvironment,
        ITexture? globalEnvironment, Sampler sampler)
    {
        Texture globalTexture = globalEnvironment?.GetBackendHandle() as Texture ?? _fallbackEnvironment;
        Texture localTexture = localEnvironment?.GetBackendHandle() as Texture ?? globalTexture;
        Texture secondaryTexture = secondaryEnvironment?.GetBackendHandle() as Texture ?? localTexture;
        IBakedEnvironmentMap localBaked = localTexture;
        IBakedEnvironmentMap secondaryBaked = secondaryTexture;
        IBakedEnvironmentMap globalBaked = globalTexture;
        Texture localIrradiance = localBaked.DiffuseIrradianceMap.GetBackendHandle() as Texture ?? localTexture;
        Texture localPrefiltered = localBaked.SpecularPrefilteredMap.GetBackendHandle() as Texture ?? localTexture;
        Texture secondaryIrradiance = secondaryBaked.DiffuseIrradianceMap.GetBackendHandle() as Texture ?? secondaryTexture;
        Texture secondaryPrefiltered = secondaryBaked.SpecularPrefilteredMap.GetBackendHandle() as Texture ?? secondaryTexture;
        Texture globalIrradiance = globalBaked.DiffuseIrradianceMap.GetBackendHandle() as Texture ?? globalTexture;
        Texture globalPrefiltered = globalBaked.SpecularPrefilteredMap.GetBackendHandle() as Texture ?? globalTexture;
        object localHandle = localTexture.GetBackendHandle();
        object secondaryHandle = secondaryTexture.GetBackendHandle();
        object globalHandle = globalTexture.GetBackendHandle();
        (object Local, object Secondary, object Global) key = (localHandle, secondaryHandle, globalHandle);
        if (!_environmentSets.TryGetValue(key, out ResourceSet? environmentSet))
        {
            environmentSet = _graphicsDevice.ResourceFactory.CreateResourceSet(new ResourceSetDescription(
                _environmentLayout,
                localIrradiance.VeldridTextureView, sampler,
                localPrefiltered.VeldridTextureView, sampler,
                _brdfLutView, sampler,
                secondaryIrradiance.VeldridTextureView, sampler,
                secondaryPrefiltered.VeldridTextureView, sampler,
                globalIrradiance.VeldridTextureView, sampler,
                globalPrefiltered.VeldridTextureView, sampler));
            _environmentSets.Add(key, environmentSet);
        }
        _environmentSet = environmentSet;
    }

    private static EnvironmentProbeBinding GetEnvironmentBinding(IEnumerable<GameObject> scene, Vector3 worldPosition,
        ITexture? globalEnvironment, IResourceManager resources) =>
        ReflectionProbe.Resolve(scene, worldPosition, globalEnvironment, resources);

    private void EnsureShadowSet(TextureView? shadowView, TextureView? localShadowView)
    {
        TextureView view = shadowView ?? _fallbackShadowView;
        TextureView localView = localShadowView ?? _fallbackLocalShadowView;
        if (_shadowSet is null || !ReferenceEquals(view, _shadowHandle) || !ReferenceEquals(localView, _localShadowHandle))
        {
            _shadowSet?.Dispose();
            _shadowSet = _graphicsDevice.ResourceFactory.CreateResourceSet(
                new ResourceSetDescription(_shadowLayout, view, _shadowSampler, localView, _shadowSampler));
            _shadowHandle = view;
            _localShadowHandle = localView;
        }
    }

    private void UploadShadowProperties(CommandList commandList, ShadowFrame frame, Vector3 cameraForward)
    {
        Vector4[] data = new Vector4[22];
        for (int cascade = 0; cascade < 4; cascade++)
        {
            Matrix4x4 matrix = cascade < frame.Cascades.Count
                ? frame.Cascades[cascade].LightViewProjection
                : Matrix4x4.Identity;
            int offset = cascade * 4;
            data[offset] = new Vector4(matrix.M11, matrix.M12, matrix.M13, matrix.M14);
            data[offset + 1] = new Vector4(matrix.M21, matrix.M22, matrix.M23, matrix.M24);
            data[offset + 2] = new Vector4(matrix.M31, matrix.M32, matrix.M33, matrix.M34);
            data[offset + 3] = new Vector4(matrix.M41, matrix.M42, matrix.M43, matrix.M44);
        }

        int count = frame.Enabled ? Math.Min(4, frame.Cascades.Count) : 0;
        for (int i = 0; i < count; i++)
            SetComponent(ref data[16], i, frame.Ranges[i].Far);

        Light? light = frame.Enabled ? frame.Light : null;
        data[17] = light is null
            ? Vector4.Zero
            : new Vector4(frame.Settings.Distance, light.ShadowStrength, light.ShadowBias, light.ShadowNormalBias);
        float resolution = Math.Max(1, frame.Resolution);
        data[18] = new Vector4(1f / resolution, count, resolution, 0f);
        for (int i = 0; i < count; i++)
            SetComponent(ref data[19], i, frame.Cascades[i].TexelSize);
        data[20] = new Vector4(cameraForward, 0f);
        bool soft = light?.Shadows == ShadowType.Soft;
        data[21] = new Vector4(light?.ShadowNearPlane ?? 0f,
            soft ? Shadows.PcfTexels : 0f,
            soft ? Shadows.BlendBand : 0f,
            0f);
        commandList.UpdateBuffer(_shadowPropertiesBuffer, 0, data);

        static void SetComponent(ref Vector4 vector, int index, float value)
        {
            switch (index)
            {
                case 0: vector.X = value; break;
                case 1: vector.Y = value; break;
                case 2: vector.Z = value; break;
                case 3: vector.W = value; break;
            }
        }
    }

    private void UploadLocalShadowProperties(CommandList commandList, ShadowFrame frame)
    {
        Vector4[] data = new Vector4[105];
        for (int matrixIndex = 0; matrixIndex < 24; matrixIndex++)
        {
            Matrix4x4 matrix = Matrix4x4.Identity;
            foreach (LocalShadowLight light in frame.LocalLights)
            {
                int face = matrixIndex - light.FirstLayer;
                if (face >= 0 && face < light.FaceCount)
                {
                    matrix = light.ViewProjections[face];
                    break;
                }
            }
            int offset = matrixIndex * 4;
            data[offset] = new Vector4(matrix.M11, matrix.M12, matrix.M13, matrix.M14);
            data[offset + 1] = new Vector4(matrix.M21, matrix.M22, matrix.M23, matrix.M24);
            data[offset + 2] = new Vector4(matrix.M31, matrix.M32, matrix.M33, matrix.M34);
            data[offset + 3] = new Vector4(matrix.M41, matrix.M42, matrix.M43, matrix.M44);
        }

        for (int index = 0; index < frame.LocalLights.Count && index < 4; index++)
        {
            LocalShadowLight light = frame.LocalLights[index];
            data[96 + index] = new Vector4(light.Type == LightType.Point ? 0f : 1f,
                light.LightIndex, light.FirstLayer, light.FaceCount);
            data[100 + index] = new Vector4(light.Strength, light.Bias, light.NormalBias,
                light.ShadowType == ShadowType.Soft ? 1f : 0f);
        }

        float resolution = Math.Max(1, frame.LocalResolution);
        data[104] = new Vector4(Math.Min(frame.LocalLights.Count, 4), 1f / resolution, resolution, 0f);
        commandList.UpdateBuffer(_localShadowPropertiesBuffer, 0, data);
    }

    public void Render(
        CommandList commandList,
        Matrix4x4 view,
        Matrix4x4 projection,
        IEnumerable<GameObject> scene,
        Func<MeshRenderer, VeldridMeshRendererData> backendDataProvider,
        IEnumerable<Light> lights,
        Vector3 cameraPosition,
        Vector3 cameraForward,
        IResourceManager resources,
        Sampler sampler,
        Skybox? skybox,
        ShadowFrame shadowFrame,
        TextureView? shadowMap,
        TextureView? localShadowMap,
        ViewCuller? culler = null)
    {
        ViewCuller visible = culler ?? ViewCuller.Everything;
        commandList.SetPipeline(_pipeline);
        EnsureShadowSet(shadowMap, localShadowMap);
        UploadLighting(commandList, lights, cameraPosition);
        UploadShadowProperties(commandList, shadowFrame, cameraForward);
        UploadLocalShadowProperties(commandList, shadowFrame);
        commandList.SetGraphicsResourceSet(4, _shadowSet!);
        List<TransparentDraw> transparentDraws = [];
        List<GameObject> sceneObjects = [.. scene];

        foreach (GameObject gameObject in sceneObjects)
        {
            MeshRenderer? meshRenderer = gameObject.GetComponent<MeshRenderer>();
            if (!gameObject.ActiveInHierarchy || gameObject.GetComponent<Skybox>() is not null ||
                meshRenderer?.Mesh is null || !meshRenderer.Enabled || !ShadowCasters.IsVisible(gameObject))
                continue;

            Matrix4x4 worldMatrix = gameObject.Transform.GetModelMatrix();
            if (!visible.IsVisible(gameObject, meshRenderer.Mesh.AABB, worldMatrix))
                continue;

            VeldridMeshRendererData data = backendDataProvider(meshRenderer);
            SkinnedMesh? skinnedMesh = gameObject.GetComponent<SkinnedMesh>();
            bool skinned = skinnedMesh?.Skeleton is { BoneCount: > 0 };
            data.UpdateBlendShapes(commandList, skinnedMesh);
            if (skinned)
                data.UpdatePalette(skinnedMesh!.Skeleton!, gameObject.Transform.GetModelMatrix(), _graphicsDevice);
            foreach (MeshSubmesh submesh in meshRenderer.Mesh.Submeshes)
            {
                SubmeshBounds submeshBounds = meshRenderer.Mesh.GetSubmeshBounds(submesh);
                if (!visible.IsSubmeshVisible(gameObject, submeshBounds.Center, submeshBounds.Radius, worldMatrix))
                    continue;

                Material material = meshRenderer.GetMaterial(submesh.MaterialIndex);
                Vector3 worldCenter = Vector3.Transform(submeshBounds.Center, worldMatrix);
                EnvironmentProbeBinding environment = GetEnvironmentBinding(sceneObjects, worldCenter, skybox?.CubeMapTexture, resources);
                if (material.AlphaMode == MaterialAlphaMode.Blend)
                {
                    float viewDepth = Vector3.Dot(worldCenter - cameraPosition, Vector3.Normalize(cameraForward));
                    transparentDraws.Add(new TransparentDraw(viewDepth, gameObject, submesh, material, data, environment, skinned));
                }
                else
                {
                    DrawMaterial(commandList, view, projection, gameObject, submesh, material, data, resources, sampler, environment: environment, skinned: skinned);
                }
            }
        }

        foreach (TransparentDraw draw in transparentDraws.OrderByDescending(draw => draw.ViewDepth))
            DrawMaterial(commandList, view, projection, draw.GameObject, draw.Submesh, draw.Material, draw.BackendData, resources, sampler,
                transparent: true, environment: draw.Environment, skinned: draw.Skinned);
    }

    private void DrawMaterial(
        CommandList commandList,
        Matrix4x4 view,
        Matrix4x4 projection,
        GameObject gameObject,
        MeshSubmesh submesh,
        Material material,
        VeldridMeshRendererData data,
        IResourceManager resources,
        Sampler sampler,
        bool transparent = false,
        EnvironmentProbeBinding environment = default,
        bool skinned = false)
    {
        commandList.SetPipeline(transparent
            ? material.DoubleSided
                ? skinned ? _skinnedTransparentDoubleSidedPipeline : _transparentDoubleSidedPipeline
                : skinned ? _skinnedTransparentPipeline : _transparentPipeline
            : material.DoubleSided
                ? skinned ? _skinnedDoubleSidedPipeline : _doubleSidedPipeline
                : skinned ? _skinnedPipeline : _pipeline);
        EnsureEnvironment(environment.Local, environment.Secondary, environment.Global, sampler);
        commandList.SetGraphicsResourceSet(3, _environmentSet!);
        commandList.SetGraphicsResourceSet(4, _shadowSet!);
        if (skinned)
            commandList.SetGraphicsResourceSet(5, data.GetBoneSet(_graphicsDevice.ResourceFactory, _boneLayout));
        Matrix4x4 model = gameObject.Transform.GetModelMatrix();
        commandList.UpdateBuffer(_mvpBuffer, 0, new[] { model * view * projection, model });
        commandList.SetVertexBuffer(0, data.VertexBuffer);
        commandList.SetIndexBuffer(data.IndexBuffer, IndexFormat.UInt32);
        commandList.SetGraphicsResourceSet(0, _mvpResourceSet);
        VeldridMeshRendererData.MaterialSlot materialSlot = data.GetMaterialSlot(
            _graphicsDevice, commandList, submesh.MaterialIndex, material, TextureLayout, MaterialLayout, sampler, resources,
            gameObject.GetComponent<MeshRenderer>()?.ReceiveShadows ?? true, environment.Parameters,
            gameObject.GetComponent<MeshRenderer>()?.LightmapTextureName ?? string.Empty,
            gameObject.GetComponent<MeshRenderer>()?.LightmapRealtime ?? false);
        commandList.SetGraphicsResourceSet(1, materialSlot.TextureSet);
        commandList.SetGraphicsResourceSet(2, materialSlot.PropertiesSet);
        commandList.DrawIndexed((uint)submesh.IndexCount, 1, (uint)submesh.IndexStart, 0, 0);
    }

    private void UploadLighting(CommandList commandList, IEnumerable<Light> lights, Vector3 cameraPosition)
    {
        Vector4[] data = new Vector4[28];
        data[0] = new Vector4(cameraPosition, 1f);
        Light[] activeLights = lights.Where(light => light.Enabled && light.GameObject is { ActiveInHierarchy: true }).ToArray();
        Light? directional = activeLights.FirstOrDefault(light => light.Type == LightType.Directional);
        if (directional is not null)
        {
            data[1] = new Vector4(-directional.Transform.Forward, directional.Intensity);
            data[2] = new Vector4(directional.Color, directional.AmbientStrength);
        }

        Light[] points = activeLights.Where(light => light.Type == LightType.Point).Take(4).ToArray();
        Light[] spots = activeLights.Where(light => light.Type == LightType.Spot).Take(4).ToArray();
        data[3] = new Vector4(directional is null ? 0f : 1f, points.Length, spots.Length,
            directional?.ContributeToLightmap == true ? 1f : 0f);
        for (int i = 0; i < points.Length; i++)
        {
            Light light = points[i];
            data[4 + i] = new Vector4(light.Transform.WorldPosition, light.Range);
            data[8 + i] = new Vector4(light.Color, light.ContributeToLightmap ? -MathF.Abs(light.Intensity) : MathF.Abs(light.Intensity));
        }
        for (int i = 0; i < spots.Length; i++)
        {
            Light light = spots[i];
            data[12 + i] = new Vector4(light.Transform.WorldPosition, light.Range);
            data[16 + i] = new Vector4(light.Transform.Forward, MathF.Cos(light.OuterConeAngle * MathF.PI / 180f));
            data[20 + i] = new Vector4(light.Color, light.ContributeToLightmap ? -MathF.Abs(light.Intensity) : MathF.Abs(light.Intensity));
            data[24 + i] = new Vector4(MathF.Cos(light.InnerConeAngle * MathF.PI / 180f), 0f, 0f, 0f);
        }

        commandList.UpdateBuffer(_lightingBuffer, 0, data);
    }

    public void RenderOutline(CommandList commandList, Matrix4x4 view, Matrix4x4 projection, GameObject gameObject, dynamic backendData)
    {
        if (backendData is null) return;

        var transform = gameObject.Transform;
        const float outlineFactor = 1.05f;
        var outlineModelMatrix =
            Matrix4x4.CreateScale(transform.Scale * outlineFactor) *
            Matrix4x4.CreateFromQuaternion(transform.Rotation) *
            Matrix4x4.CreateTranslation(transform.Position);

        Matrix4x4 mvp = outlineModelMatrix * view * projection;
        commandList.UpdateBuffer(_mvpBuffer, 0, ref mvp);

        // A skinned mesh's buffer carries the bind pose now that the skinning runs on the GPU, so the outline
        // takes the skinned stage too — otherwise the selection silhouette stands in the bind pose.
        SkinnedMesh? skinnedMesh = gameObject.GetComponent<SkinnedMesh>();
        if (skinnedMesh?.Skeleton is { BoneCount: > 0 } skeleton && backendData is VeldridMeshRendererData typed)
        {
            typed.UpdatePalette(skeleton, gameObject.Transform.GetModelMatrix(), _graphicsDevice);
            commandList.SetPipeline(_skinnedOutlinePipeline);
            commandList.SetVertexBuffer(0, typed.VertexBuffer);
            commandList.SetIndexBuffer(typed.IndexBuffer, IndexFormat.UInt32);
            commandList.SetGraphicsResourceSet(0, _mvpResourceSet);
            commandList.SetGraphicsResourceSet(1, typed.GetBoneSet(_graphicsDevice.ResourceFactory, _boneLayout));
            commandList.DrawIndexed(typed.IndexCount, 1, 0, 0, 0);
            return;
        }

        commandList.SetPipeline(_outlinePipeline);
        commandList.SetVertexBuffer(0, backendData.VertexBuffer);
        commandList.SetIndexBuffer(backendData.IndexBuffer, IndexFormat.UInt32);
        commandList.SetGraphicsResourceSet(0, _mvpResourceSet);
        commandList.DrawIndexed(backendData.IndexCount, 1, 0, 0, 0);
    }

    private (Shader, Shader, Shader, Shader) LoadShaders(ResourceFactory factory)
    {
        const string vertexCode = @"
                #version 450
                layout(location = 0) in vec3 Position;
                layout(location = 1) in vec3 Normal;
                layout(location = 2) in vec4 Color;
                layout(location = 3) in vec2 TexCoord;
                layout(location = 4) in vec2 TexCoord1;
                layout(set = 0, binding = 0) uniform MvpBuffer { mat4 mvp; mat4 model; };
                layout(location = 0) out vec4 fsin_Color;
                layout(location = 1) out vec2 fsin_Uv0;
                layout(location = 2) out vec2 fsin_Uv1;
                layout(location = 3) out vec3 fsin_WorldPosition;
                layout(location = 4) out vec3 fsin_WorldNormal;
                void main()
                {
                    vec4 worldPosition = model * vec4(Position, 1.0);
                    gl_Position = mvp * vec4(Position, 1.0);
                    fsin_Color = Color;
                    fsin_Uv0 = TexCoord;
                    fsin_Uv1 = TexCoord1;
                    fsin_WorldPosition = worldPosition.xyz;
                    fsin_WorldNormal = normalize(mat3(transpose(inverse(model))) * Normal);
                }";

        const string fragmentCode = @"
                #version 450
                #define PI 3.14159265359
                layout(location = 0) in vec4 fsin_Color;
                layout(location = 1) in vec2 fsin_Uv0;
                layout(location = 2) in vec2 fsin_Uv1;
                layout(location = 3) in vec3 fsin_WorldPosition;
                layout(location = 4) in vec3 fsin_WorldNormal;
                layout(set = 0, binding = 1) uniform LightingProperties
                {
                    vec4 CameraPosition;
                    vec4 DirectionalDirectionIntensity;
                    vec4 DirectionalColorAmbient;
                    vec4 Counts;
                    vec4 PointPositionRange[4];
                    vec4 PointColorIntensity[4];
                    vec4 SpotPositionRange[4];
                    vec4 SpotDirectionOuter[4];
                    vec4 SpotColorIntensity[4];
                    vec4 SpotInner[4];
                };
                layout(set = 0, binding = 2) uniform ShadowProperties
                {
                    mat4 ShadowMatrices[4];
                    vec4 CascadeSplits;
                    vec4 ShadowParameters;
                    vec4 ShadowInfo;
                    vec4 CascadeTexels;
                    vec4 ShadowCameraForward;
                    vec4 ShadowFilter;
                };
                layout(set = 0, binding = 3) uniform LocalShadowProperties
                {
                    mat4 LocalShadowMatrices[24];
                    vec4 LocalShadowInfo[4];
                    vec4 LocalShadowParameters[4];
                    vec4 LocalShadowMeta;
                };
                layout(set = 1, binding = 0) uniform texture2D BaseColorTexture;
                layout(set = 1, binding = 1) uniform sampler BaseColorSampler;
                layout(set = 1, binding = 2) uniform texture2D MetallicRoughnessTexture;
                layout(set = 1, binding = 3) uniform sampler MetallicRoughnessSampler;
                layout(set = 1, binding = 4) uniform texture2D NormalTexture;
                layout(set = 1, binding = 5) uniform sampler NormalSampler;
                layout(set = 1, binding = 6) uniform texture2D OcclusionTexture;
                layout(set = 1, binding = 7) uniform sampler OcclusionSampler;
                layout(set = 1, binding = 8) uniform texture2D EmissiveTexture;
                layout(set = 1, binding = 9) uniform sampler EmissiveSampler;
                layout(set = 1, binding = 10) uniform texture2D LightmapTexture;
                layout(set = 1, binding = 11) uniform sampler LightmapSampler;
                layout(set = 3, binding = 0) uniform textureCube IrradianceTexture;
                layout(set = 3, binding = 1) uniform sampler IrradianceSampler;
                layout(set = 3, binding = 2) uniform textureCube PrefilteredEnvironment;
                layout(set = 3, binding = 3) uniform sampler PrefilteredSampler;
                layout(set = 3, binding = 4) uniform texture2D BrdfLutTexture;
                layout(set = 3, binding = 5) uniform sampler BrdfLutSampler;
                layout(set = 3, binding = 6) uniform textureCube SecondaryIrradianceTexture;
                layout(set = 3, binding = 7) uniform sampler SecondaryIrradianceSampler;
                layout(set = 3, binding = 8) uniform textureCube SecondaryPrefilteredEnvironment;
                layout(set = 3, binding = 9) uniform sampler SecondaryPrefilteredSampler;
                layout(set = 3, binding = 10) uniform textureCube GlobalIrradianceTexture;
                layout(set = 3, binding = 11) uniform sampler GlobalIrradianceSampler;
                layout(set = 3, binding = 12) uniform textureCube GlobalPrefilteredEnvironment;
                layout(set = 3, binding = 13) uniform sampler GlobalPrefilteredSampler;
                layout(set = 4, binding = 0) uniform texture2DArray ShadowTexture;
                layout(set = 4, binding = 1) uniform sampler ShadowSampler;
                layout(set = 4, binding = 2) uniform texture2DArray LocalShadowTexture;
                layout(set = 4, binding = 3) uniform sampler LocalShadowSampler;
                layout(set = 2, binding = 0) uniform MaterialProperties
                {
                    vec4 BaseColorFactor;
                    vec4 PbrFactors;
                    vec4 EmissiveColorStrength;
                    vec4 BaseUvScaleOffset;
                    vec4 BaseUvSettings;
                    vec4 MrUvScaleOffset;
                    vec4 MrUvSettings;
                    vec4 NormalUvScaleOffset;
                    vec4 NormalUvSettings;
                    vec4 OcclusionUvScaleOffset;
                    vec4 OcclusionUvSettings;
                    vec4 EmissiveUvScaleOffset;
                    vec4 EmissiveUvSettings;
                    vec4 AlphaSettings;
                    vec4 EnvironmentSettings;
                    vec4 ProbeCenter;
                    vec4 ProbeBoxMin;
                    vec4 ProbeBoxMax;
                    vec4 SecondaryProbeCenter;
                    vec4 SecondaryProbeBoxMin;
                    vec4 SecondaryProbeBoxMax;
                    vec4 ProbeWeights;
                    vec4 SecondaryProbeLod;
                    vec4 LightmapSettings;
                };
                layout(location = 0) out vec4 fsout_Color;

                vec2 SelectUv(float setIndex)
                {
                    return int(setIndex + 0.5) == 1 ? fsin_Uv1 : fsin_Uv0;
                }
                vec2 MaterialUv(vec2 uv, vec4 scaleOffset, vec4 settings)
                {
                    vec2 scaled = uv * scaleOffset.xy;
                    float c = cos(settings.x);
                    float s = sin(settings.x);
                    return vec2(c * scaled.x + s * scaled.y, -s * scaled.x + c * scaled.y) + scaleOffset.zw;
                }
                float DistributionGGX(vec3 n, vec3 h, float roughness)
                {
                    float a = roughness * roughness;
                    float a2 = a * a;
                    float nDotH = max(dot(n, h), 0.0);
                    float d = nDotH * nDotH * (a2 - 1.0) + 1.0;
                    return a2 / max(PI * d * d, 0.0001);
                }
                float GeometrySchlickGGX(float nDotV, float roughness)
                {
                    float r = roughness + 1.0;
                    float k = r * r / 8.0;
                    return nDotV / max(nDotV * (1.0 - k) + k, 0.0001);
                }
                vec3 FresnelSchlick(float cosine, vec3 f0)
                {
                    return f0 + (1.0 - f0) * pow(clamp(1.0 - cosine, 0.0, 1.0), 5.0);
                }
                vec3 BoxProjectedReflection(vec3 worldPosition, vec3 reflectionDirection,
                                            vec3 probeCenter, vec3 probeMin, vec3 probeMax)
                {
                    if (any(lessThan(worldPosition, probeMin)) || any(greaterThan(worldPosition, probeMax)))
                        return reflectionDirection;
                    vec3 d = reflectionDirection;
                    vec3 safeD = vec3(abs(d.x) < 1e-5 ? (d.x < 0.0 ? -1e-5 : 1e-5) : d.x,
                                      abs(d.y) < 1e-5 ? (d.y < 0.0 ? -1e-5 : 1e-5) : d.y,
                                      abs(d.z) < 1e-5 ? (d.z < 0.0 ? -1e-5 : 1e-5) : d.z);
                    vec3 boundary = vec3(d.x >= 0.0 ? probeMax.x : probeMin.x,
                                         d.y >= 0.0 ? probeMax.y : probeMin.y,
                                         d.z >= 0.0 ? probeMax.z : probeMin.z);
                    vec3 distances = (boundary - worldPosition) / safeD;
                    float distance = min(distances.x, min(distances.y, distances.z));
                    if (distance <= 0.0) return reflectionDirection;
                    return normalize(worldPosition + reflectionDirection * distance - probeCenter);
                }
                float CascadeVisibility(int cascade, vec3 worldPosition, vec3 normal, float nDotL)
                {
                    vec3 biasedPosition = worldPosition + normal * ShadowParameters.w * CascadeTexels[cascade];
                    vec4 clip = ShadowMatrices[cascade] * vec4(biasedPosition, 1.0);
                    vec3 projected = clip.xyz / max(clip.w, 1e-6);
                    vec2 uv = projected.xy * 0.5 + 0.5;
                    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0 ||
                        projected.z < 0.0 || projected.z > 1.0)
                        return 1.0;
                    float slope = min(tan(acos(clamp(nDotL, 0.0, 1.0))), 6.0);
                    float bias = ShadowParameters.z * max(slope, 0.2);
                    vec3 coord = vec3(uv, float(cascade));
                    if (ShadowFilter.y <= 0.0)
                        return step(projected.z - bias, texture(sampler2DArray(ShadowTexture, ShadowSampler), coord).r);
                    float sum = 0.0;
                    float total = 0.0;
                    for (int y = -1; y <= 1; ++y)
                        for (int x = -1; x <= 1; ++x)
                        {
                            float weight = (x == 0 ? 2.0 : 1.0) * (y == 0 ? 2.0 : 1.0);
                            float storedDepth = texture(sampler2DArray(ShadowTexture, ShadowSampler),
                                coord + vec3(vec2(x, y) * ShadowInfo.x * ShadowFilter.y, 0.0)).r;
                            sum += weight * step(projected.z - bias, storedDepth);
                            total += weight;
                        }
                    return sum / total;
                }
                float LocalShadowFactor(int type, int lightIndex, vec3 worldPosition, vec3 normal,
                                        vec3 lightPosition, float lightRange, float nDotL)
                {
                    if (AlphaSettings.y < 0.5 || LocalShadowMeta.x < 0.5) return 1.0;
                    for (int i = 0; i < int(LocalShadowMeta.x); ++i)
                    {
                        vec4 info = LocalShadowInfo[i];
                        if (int(info.x + 0.5) != type || int(info.y + 0.5) != lightIndex) continue;
                        vec4 parameters = LocalShadowParameters[i];
                        int face = 0;
                        if (type == 0)
                        {
                            vec3 d = worldPosition - lightPosition;
                            vec3 a = abs(d);
                            if (a.x >= a.y && a.x >= a.z) face = d.x >= 0.0 ? 0 : 1;
                            else if (a.y >= a.x && a.y >= a.z) face = d.y >= 0.0 ? 2 : 3;
                            else face = d.z >= 0.0 ? 4 : 5;
                        }
                        int layer = int(info.z + 0.5) + face;
                        vec3 biasedPosition = worldPosition + normal * parameters.z * lightRange * LocalShadowMeta.y;
                        vec4 clip = LocalShadowMatrices[layer] * vec4(biasedPosition, 1.0);
                        if (clip.w <= 0.0) return 1.0;
                        vec3 projected = clip.xyz / clip.w;
                        vec2 uv = projected.xy * 0.5 + 0.5;
                        if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0 ||
                            projected.z < 0.0 || projected.z > 1.0) return 1.0;
                        float slope = min(tan(acos(clamp(nDotL, 0.0, 1.0))), 6.0);
                        float bias = (parameters.y / max(lightRange, 0.01)) * max(slope, 0.2);
                        vec3 coord = vec3(uv, float(layer));
                        float visibility = 1.0;
                        if (parameters.w > 0.5)
                        {
                            float sum = 0.0;
                            float total = 0.0;
                            for (int y = -1; y <= 1; ++y)
                                for (int x = -1; x <= 1; ++x)
                                {
                                    float weight = (x == 0 ? 2.0 : 1.0) * (y == 0 ? 2.0 : 1.0);
                                    float stored = texture(sampler2DArray(LocalShadowTexture, LocalShadowSampler),
                                        coord + vec3(vec2(x, y) * LocalShadowMeta.y, 0.0)).r;
                                    sum += weight * step(projected.z - bias, stored);
                                    total += weight;
                                }
                            visibility = sum / total;
                        }
                        else
                        {
                            float stored = texture(sampler2DArray(LocalShadowTexture, LocalShadowSampler), coord).r;
                            visibility = step(projected.z - bias, stored);
                        }
                        return mix(1.0, visibility, clamp(parameters.x, 0.0, 1.0));
                    }
                    return 1.0;
                }
                float ShadowFactor(vec3 worldPosition, vec3 normal)
                {
                    int cascadeCount = int(ShadowInfo.y + 0.5);
                    if (cascadeCount <= 0 || AlphaSettings.y < 0.5) return 1.0;
                    float viewDepth = dot(worldPosition - CameraPosition.xyz, normalize(ShadowCameraForward.xyz));
                    if (viewDepth < ShadowFilter.x || viewDepth > ShadowParameters.x) return 1.0;
                    int cascade = 0;
                    if (cascadeCount > 1 && viewDepth > CascadeSplits.x) cascade = 1;
                    if (cascadeCount > 2 && viewDepth > CascadeSplits.y) cascade = 2;
                    if (cascadeCount > 3 && viewDepth > CascadeSplits.z) cascade = 3;
                    float nDotL = max(dot(normal, normalize(DirectionalDirectionIntensity.xyz)), 0.0);
                    float visibility = CascadeVisibility(cascade, worldPosition, normal, nDotL);
                    float inner = cascade == 0 ? ShadowFilter.x : CascadeSplits[cascade - 1];
                    float outer = CascadeSplits[cascade];
                    float band = (outer - inner) * ShadowFilter.z;
                    if (cascade + 1 < cascadeCount && band > 0.0 && viewDepth > outer - band)
                    {
                        float blend = smoothstep(outer - band, outer, viewDepth);
                        float nextVisibility = CascadeVisibility(cascade + 1, worldPosition, normal, nDotL);
                        visibility = mix(visibility, nextVisibility, blend);
                    }
                    return mix(1.0, visibility, clamp(ShadowParameters.y, 0.0, 1.0));
                }
                vec3 DirectPbr(vec3 lightColor, float intensity, vec3 n, vec3 v, vec3 l,
                               vec3 albedo, float metallic, float roughness)
                {
                    float nDotL = max(dot(n, l), 0.0);
                    float nDotV = max(dot(n, v), 0.0);
                    if (nDotL <= 0.0 || nDotV <= 0.0) return vec3(0.0);
                    vec3 h = normalize(v + l);
                    vec3 f0 = mix(vec3(0.04), albedo, metallic);
                    vec3 f = FresnelSchlick(max(dot(h, v), 0.0), f0);
                    float d = DistributionGGX(n, h, roughness);
                    float g = GeometrySchlickGGX(nDotV, roughness) * GeometrySchlickGGX(nDotL, roughness);
                    vec3 specular = d * g * f / max(4.0 * nDotV * nDotL, 0.001);
                    vec3 diffuse = (1.0 - f) * (1.0 - metallic) * albedo / PI;
                    return (diffuse + specular) * lightColor * intensity * nDotL;
                }
                vec3 ApplyNormalMap(vec3 normal, vec2 uv)
                {
                    if (NormalUvSettings.z < 0.5) return normalize(normal);
                    vec3 dp1 = dFdx(fsin_WorldPosition);
                    vec3 dp2 = dFdy(fsin_WorldPosition);
                    vec2 duv1 = dFdx(uv);
                    vec2 duv2 = dFdy(uv);
                    float determinant = duv1.x * duv2.y - duv1.y * duv2.x;
                    if (abs(determinant) < 1e-8) return normalize(normal);
                    vec3 tangent = (dp1 * duv2.y - dp2 * duv1.y) / determinant;
                    tangent -= normal * dot(normal, tangent);
                    float tangentLengthSquared = dot(tangent, tangent);
                    if (tangentLengthSquared < 1e-12) return normalize(normal);
                    tangent *= inversesqrt(tangentLengthSquared);
                    vec3 bitangent = normalize(cross(normal, tangent)) * (determinant < 0.0 ? -1.0 : 1.0);
                    vec3 mapNormal = texture(sampler2D(NormalTexture, NormalSampler), uv).xyz * 2.0 - 1.0;
                    mapNormal.xy *= PbrFactors.z;
                    return normalize(mat3(tangent, bitangent, normal) * mapNormal);
                }
                void main()
                {
                    bool doubleSided = MrUvSettings.w > 0.5;
                    if (!gl_FrontFacing && !doubleSided) discard;
                    vec2 baseUv = MaterialUv(SelectUv(BaseUvSettings.y), BaseUvScaleOffset, BaseUvSettings);
                    vec4 base = texture(sampler2D(BaseColorTexture, BaseColorSampler), baseUv) * fsin_Color * BaseColorFactor;
                    int alphaMode = int(BaseUvSettings.w + 0.5);
                    if ((alphaMode == 1 || (alphaMode == 0 && BaseUvSettings.z > 0.0)) && base.a < BaseUvSettings.z) discard;
                    bool hasLightmap = LightmapSettings.x > 0.5;
                    bool mixedLightmap = hasLightmap && LightmapSettings.y > 0.5;
                    vec3 bakedContribution = vec3(0.0);
                    if (hasLightmap)
                    {
                        vec3 baked = texture(sampler2D(LightmapTexture, LightmapSampler), fsin_Uv1).rgb;
                        vec2 aoUv = MaterialUv(SelectUv(OcclusionUvSettings.y), OcclusionUvScaleOffset, OcclusionUvSettings);
                        float aoSample = OcclusionUvSettings.z > 0.5
                            ? texture(sampler2D(OcclusionTexture, OcclusionSampler), aoUv).r : 1.0;
                        baked *= mix(1.0, aoSample, clamp(PbrFactors.w, 0.0, 1.0));
                        if (!mixedLightmap)
                        {
                            vec2 emissiveUv = MaterialUv(SelectUv(EmissiveUvSettings.y), EmissiveUvScaleOffset, EmissiveUvSettings);
                            vec3 emissive = EmissiveColorStrength.rgb;
                            if (EmissiveUvSettings.z > 0.5)
                                emissive *= texture(sampler2D(EmissiveTexture, EmissiveSampler), emissiveUv).rgb;
                            fsout_Color = vec4(base.rgb * baked + emissive * EmissiveColorStrength.w, base.a);
                            return;
                        }
                        bakedContribution = base.rgb * baked;
                    }

                    float metallic = clamp(PbrFactors.x, 0.0, 1.0);
                    float roughness = clamp(PbrFactors.y, 0.04, 1.0);
                    if (MrUvSettings.z > 0.5)
                    {
                        vec2 uv = MaterialUv(SelectUv(MrUvSettings.y), MrUvScaleOffset, MrUvSettings);
                        vec4 packed = texture(sampler2D(MetallicRoughnessTexture, MetallicRoughnessSampler), uv);
                        roughness = clamp(roughness * packed.g, 0.04, 1.0);
                        metallic = clamp(metallic * packed.b, 0.0, 1.0);
                    }
                    vec3 n = normalize(fsin_WorldNormal);
                    if (!gl_FrontFacing && doubleSided) n = -n;
                    vec2 normalUv = MaterialUv(SelectUv(NormalUvSettings.y), NormalUvScaleOffset, NormalUvSettings);
                    n = ApplyNormalMap(n, normalUv);
                    vec3 v = normalize(CameraPosition.xyz - fsin_WorldPosition);
                    vec3 f0 = mix(vec3(0.04), base.rgb, metallic);
                    vec3 result = vec3(0.0);
                    vec3 ambientLighting = vec3(0.0);
                    if (EnvironmentSettings.w > 0.5)
                    {
                        vec3 environmentFresnel = FresnelSchlick(max(dot(n, v), 0.0), f0);
                        vec3 diffuseWeight = (1.0 - environmentFresnel) * (1.0 - metallic);
                        float primaryRaw = 0.0;
                        float secondaryRaw = 0.0;
                        if (ProbeWeights.x > 0.5)
                        {
                            vec3 outsideDistance = max(max(ProbeBoxMin.xyz - fsin_WorldPosition,
                                fsin_WorldPosition - ProbeBoxMax.xyz), vec3(0.0));
                            float distanceOutside = length(outsideDistance);
                            primaryRaw = ProbeBoxMax.w > 1e-5
                                ? clamp(1.0 - distanceOutside / ProbeBoxMax.w, 0.0, 1.0)
                                : distanceOutside <= 1e-5 ? 1.0 : 0.0;
                        }
                        if (ProbeWeights.y > 0.5)
                        {
                            vec3 outsideDistance = max(max(SecondaryProbeBoxMin.xyz - fsin_WorldPosition,
                                fsin_WorldPosition - SecondaryProbeBoxMax.xyz), vec3(0.0));
                            float distanceOutside = length(outsideDistance);
                            secondaryRaw = SecondaryProbeBoxMax.w > 1e-5
                                ? clamp(1.0 - distanceOutside / SecondaryProbeBoxMax.w, 0.0, 1.0)
                                : distanceOutside <= 1e-5 ? 1.0 : 0.0;
                        }
                        float rawTotal = primaryRaw + secondaryRaw;
                        float localTotal = ProbeWeights.z > 0.5 ? min(rawTotal, 1.0) : (rawTotal > 1e-5 ? 1.0 : 0.0);
                        float primaryWeight = rawTotal > 1e-5 ? localTotal * primaryRaw / rawTotal : 0.0;
                        float secondaryWeight = rawTotal > 1e-5 ? localTotal * secondaryRaw / rawTotal : 0.0;
                        float globalWeight = ProbeWeights.z > 0.5 ? 1.0 - localTotal : 0.0;
                        vec3 primaryIrradiance = texture(samplerCube(IrradianceTexture, IrradianceSampler), n).rgb;
                        vec3 secondaryIrradiance = texture(samplerCube(SecondaryIrradianceTexture, SecondaryIrradianceSampler), n).rgb;
                        vec3 globalIrradiance = texture(samplerCube(GlobalIrradianceTexture, GlobalIrradianceSampler), n).rgb;
                        vec3 irradiance = globalIrradiance * globalWeight +
                            primaryIrradiance * primaryWeight + secondaryIrradiance * secondaryWeight;
                        vec3 reflection = reflect(-v, n);
                        vec3 primaryReflection = BoxProjectedReflection(fsin_WorldPosition, reflection,
                            ProbeCenter.xyz, ProbeBoxMin.xyz, ProbeBoxMax.xyz);
                        vec3 secondaryReflection = BoxProjectedReflection(fsin_WorldPosition, reflection,
                            SecondaryProbeCenter.xyz, SecondaryProbeBoxMin.xyz, SecondaryProbeBoxMax.xyz);
                        vec3 primaryPrefiltered = textureLod(samplerCube(PrefilteredEnvironment, PrefilteredSampler),
                            primaryReflection, roughness * EnvironmentSettings.y).rgb;
                        vec3 secondaryPrefiltered = textureLod(samplerCube(SecondaryPrefilteredEnvironment, SecondaryPrefilteredSampler),
                            secondaryReflection, roughness * SecondaryProbeLod.x).rgb;
                        vec3 globalPrefiltered = textureLod(samplerCube(GlobalPrefilteredEnvironment, GlobalPrefilteredSampler),
                            reflection, roughness * EnvironmentSettings.z).rgb;
                        vec3 prefiltered = globalPrefiltered * globalWeight +
                            primaryPrefiltered * primaryWeight + secondaryPrefiltered * secondaryWeight;
                        vec2 brdf = texture(sampler2D(BrdfLutTexture, BrdfLutSampler),
                                            vec2(max(dot(n, v), 0.0), roughness)).rg;
                        vec3 specularIbl = prefiltered * (f0 * brdf.x + brdf.y);
                        if (!mixedLightmap)
                            ambientLighting += diffuseWeight * irradiance * base.rgb;
                        ambientLighting += specularIbl;
                    }
                    if (Counts.x > 0.5)
                    {
                        vec3 l = normalize(DirectionalDirectionIntensity.xyz);
                        if (EnvironmentSettings.w < 0.5 && !mixedLightmap)
                            ambientLighting += DirectionalColorAmbient.rgb * DirectionalDirectionIntensity.w *
                                               DirectionalColorAmbient.w * base.rgb * (1.0 - metallic);
                        if (!mixedLightmap || Counts.w < 0.5)
                            result += DirectPbr(DirectionalColorAmbient.rgb, DirectionalDirectionIntensity.w,
                                                n, v, l, base.rgb, metallic, roughness) * ShadowFactor(fsin_WorldPosition, n);
                    }
                    for (int i = 0; i < int(Counts.y); ++i)
                    {
                        float packedIntensity = PointColorIntensity[i].w;
                        if (mixedLightmap && packedIntensity < 0.0) continue;
                        vec3 delta = PointPositionRange[i].xyz - fsin_WorldPosition;
                        float distanceToLight = length(delta);
                        float attenuation = pow(clamp(1.0 - distanceToLight / max(PointPositionRange[i].w, 0.001), 0.0, 1.0), 2.0);
                        float localShadow = LocalShadowFactor(0, i, fsin_WorldPosition, n,
                            PointPositionRange[i].xyz, PointPositionRange[i].w, max(dot(n, normalize(delta)), 0.0));
                        result += DirectPbr(PointColorIntensity[i].rgb, abs(packedIntensity) * attenuation,
                                            n, v, normalize(delta), base.rgb, metallic, roughness) * localShadow;
                    }
                    for (int i = 0; i < int(Counts.z); ++i)
                    {
                        float packedIntensity = SpotColorIntensity[i].w;
                        if (mixedLightmap && packedIntensity < 0.0) continue;
                        vec3 delta = SpotPositionRange[i].xyz - fsin_WorldPosition;
                        float distanceToLight = length(delta);
                        vec3 l = normalize(delta);
                        float theta = dot(-l, normalize(SpotDirectionOuter[i].xyz));
                        float cone = clamp((theta - SpotDirectionOuter[i].w) /
                                           max(SpotInner[i].x - SpotDirectionOuter[i].w, 0.0001), 0.0, 1.0);
                        float attenuation = pow(clamp(1.0 - distanceToLight / max(SpotPositionRange[i].w, 0.001), 0.0, 1.0), 2.0);
                        float localShadow = LocalShadowFactor(1, i, fsin_WorldPosition, n,
                            SpotPositionRange[i].xyz, SpotPositionRange[i].w, max(dot(n, l), 0.0));
                        result += DirectPbr(SpotColorIntensity[i].rgb, abs(packedIntensity) * attenuation * cone,
                                            n, v, l, base.rgb, metallic, roughness) * localShadow;
                    }
                    if (Counts.x < 0.5 && Counts.y < 0.5 && Counts.z < 0.5 && EnvironmentSettings.w < 0.5)
                        result = mixedLightmap ? vec3(0.0) : base.rgb;
                    vec2 aoUv = MaterialUv(SelectUv(OcclusionUvSettings.y), OcclusionUvScaleOffset, OcclusionUvSettings);
                    float aoSample = OcclusionUvSettings.z > 0.5
                        ? texture(sampler2D(OcclusionTexture, OcclusionSampler), aoUv).r : 1.0;
                    float ao = mix(1.0, aoSample, clamp(PbrFactors.w, 0.0, 1.0));
                    result += ambientLighting * ao;
                    vec2 emissiveUv = MaterialUv(SelectUv(EmissiveUvSettings.y), EmissiveUvScaleOffset, EmissiveUvSettings);
                    vec3 emissive = EmissiveColorStrength.rgb;
                    if (EmissiveUvSettings.z > 0.5)
                        emissive *= texture(sampler2D(EmissiveTexture, EmissiveSampler), emissiveUv).rgb;
                    result += emissive * EmissiveColorStrength.w;
                    result += bakedContribution;
                    fsout_Color = vec4(result, base.a);
                }";

        ShaderDescription vertexShaderDesc = new(ShaderStages.Vertex, Encoding.UTF8.GetBytes(vertexCode), "main");
        ShaderDescription fragmentShaderDesc = new(ShaderStages.Fragment, Encoding.UTF8.GetBytes(fragmentCode), "main");
        Shader[] shaders = factory.CreateFromSpirv(vertexShaderDesc, fragmentShaderDesc);

        // The skinned twin: the same fragment over VeldridSkinShaders' scene stage, which applies the joint
        // palette before the model matrix.
        ShaderDescription skinnedVertexDesc = new(ShaderStages.Vertex, Encoding.UTF8.GetBytes(VeldridSkinShaders.SceneVertex), "main");
        Shader[] skinned = factory.CreateFromSpirv(skinnedVertexDesc, fragmentShaderDesc);
        return (shaders[0], shaders[1], skinned[0], skinned[1]);
    }

    private (Shader, Shader, Shader, Shader) LoadOutlineShaders(ResourceFactory factory)
    {
        const string vertexCode = @"
                #version 450
                layout(location = 0) in vec3 Position;
                layout(location = 1) in vec4 Color;
                layout(location = 2) in vec2 TexCoord;

                layout(set = 0, binding = 0) uniform MvpBuffer { mat4 mvp; };

                void main() 
                { 
                    gl_Position = mvp * vec4(Position, 1); 
                }";

        const string fragmentCode = @"
                #version 450
                layout(location = 0) out vec4 fsout_Color;

                void main() 
                { 
                    fsout_Color = vec4(1.0, 0.8, 0.0, 1.0); // Yellow
                }";

        ShaderDescription vertexShaderDesc = new ShaderDescription(
            ShaderStages.Vertex, Encoding.UTF8.GetBytes(vertexCode), "main");
        ShaderDescription fragmentShaderDesc = new ShaderDescription(
            ShaderStages.Fragment, Encoding.UTF8.GetBytes(fragmentCode), "main");

        Shader[] shaders = factory.CreateFromSpirv(vertexShaderDesc, fragmentShaderDesc);
        ShaderDescription skinnedVertexDesc = new ShaderDescription(
            ShaderStages.Vertex, Encoding.UTF8.GetBytes(VeldridSkinShaders.OutlineVertex), "main");
        Shader[] skinned = factory.CreateFromSpirv(skinnedVertexDesc, fragmentShaderDesc);
        return (shaders[0], shaders[1], skinned[0], skinned[1]);
    }

    public void Dispose()
    {
        _pipeline?.Dispose();
        _doubleSidedPipeline?.Dispose();
        _transparentPipeline?.Dispose();
        _transparentDoubleSidedPipeline?.Dispose();
        _skinnedPipeline?.Dispose();
        _skinnedDoubleSidedPipeline?.Dispose();
        _skinnedTransparentPipeline?.Dispose();
        _skinnedTransparentDoubleSidedPipeline?.Dispose();
        _outlinePipeline?.Dispose();
        _skinnedOutlinePipeline?.Dispose();
        _vertexShader.Dispose();
        _fragmentShader.Dispose();
        _skinnedVertexShader.Dispose();
        _skinnedFragmentShader.Dispose();
        _outlineVertexShader.Dispose();
        _outlineFragmentShader.Dispose();
        _skinnedOutlineVertexShader.Dispose();
        _skinnedOutlineFragmentShader.Dispose();
        foreach (ResourceSet environmentSet in _environmentSets.Values)
            environmentSet.Dispose();
        _environmentSets.Clear();
        _environmentSet = null;
        _brdfLutView.Dispose();
        _brdfLutTexture.Dispose();
        _fallbackEnvironment.Dispose();
        _environmentLayout.Dispose();
        _shadowSet?.Dispose();
        _shadowSampler.Dispose();
        _fallbackShadowView.Dispose();
        _fallbackShadowTexture.Dispose();
        _fallbackLocalShadowView.Dispose();
        _fallbackLocalShadowTexture.Dispose();
        _shadowLayout.Dispose();
        _shadowPropertiesBuffer.Dispose();
        _localShadowPropertiesBuffer.Dispose();
        TextureLayout.Dispose();
        MaterialLayout.Dispose();
        _mvpLayout.Dispose();
        _boneLayout.Dispose();
        _mvpResourceSet.Dispose();
        _mvpBuffer.Dispose();
        _lightingBuffer.Dispose();
    }
}