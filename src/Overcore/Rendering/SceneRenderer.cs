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

public partial class SceneRenderer : IDisposable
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
