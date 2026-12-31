using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using Overcore.Rendering.Culling;
using Overcore.Rendering.Pipeline;
using Overcore.Rendering.Shadows;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Veldrid;
using Veldrid.SPIRV;

namespace Overcore;

public class SceneRenderer : IDisposable
{
    /// <summary>Vec4 entries the tiled-light structured buffer holds: table (budget-capped), tile table and
    /// tile lists together. Lists past this capacity truncate with a warning, as on the OpenGL texture.</summary>
    internal const int TiledLightCapacity = 1_048_576;

    internal readonly DeviceBuffer _mvpBuffer;
    internal readonly DeviceBuffer _lightingBuffer;
    internal readonly DeviceBuffer _tiledLightBuffer;
    internal readonly DeviceBuffer _shadowPropertiesBuffer;
    internal readonly DeviceBuffer _localShadowPropertiesBuffer;
    internal Pipeline _pipeline;
    internal Pipeline _doubleSidedPipeline;
    internal Pipeline _transparentPipeline;
    internal Pipeline _transparentDoubleSidedPipeline;
    internal readonly ResourceSet _mvpResourceSet;
    internal readonly GraphicsDevice _graphicsDevice;
    internal readonly VertexLayoutDescription _vertexLayout;
    internal readonly Shader _vertexShader;
    internal readonly Shader _fragmentShader;
    internal readonly ResourceLayout _mvpLayout;
    internal readonly ResourceLayout _environmentLayout;
    internal readonly ResourceLayout _shadowLayout;
    internal readonly Veldrid.Texture _brdfLutTexture;
    internal readonly TextureView _brdfLutView;
    internal readonly Texture _fallbackEnvironment;
    internal readonly Veldrid.Texture _fallbackShadowTexture;
    internal readonly TextureView _fallbackShadowView;
    internal readonly Veldrid.Texture _fallbackLocalShadowTexture;
    internal readonly TextureView _fallbackLocalShadowView;
    internal readonly Sampler _shadowSampler;
    internal ResourceSet? _shadowSet;
    internal object? _shadowHandle;
    internal object? _localShadowHandle;
    internal ResourceSet? _environmentSet;
    internal readonly Dictionary<(object Local, object Secondary, object Global), ResourceSet> _environmentSets = [];

    // Mesh-keyed backend data for script runs (§8 increment 6): script instances have no MeshRenderer to
    // cache on (BackendData lives there), so the draw creates its data by mesh and keeps it here.
    private readonly Dictionary<Mesh, VeldridMeshRendererData> _scriptMeshData = [];

    /// <summary>Returns the mesh-keyed backend data for a script run's mesh, creating it on first use
    /// (§8 increment 6). The MeshRenderer-keyed cache cannot serve script instances — they have no
    /// MeshRenderer to cache on — so their data lives in <see cref="_scriptMeshData"/> for the renderer's
    /// lifetime.</summary>
    internal VeldridMeshRendererData GetOrCreateMeshData(Mesh mesh)
    {
        if (!_scriptMeshData.TryGetValue(mesh, out VeldridMeshRendererData? data))
        {
            data = new VeldridMeshRendererData(_graphicsDevice, mesh);
            _scriptMeshData.Add(mesh, data);
        }

        return data;
    }

    // Outline rendering resources
    internal readonly Shader _outlineVertexShader;
    internal readonly Shader _outlineFragmentShader;
    internal Pipeline _outlinePipeline;

    // Skinned variants: the same states with the joint palette bound at the last slot. Four material pipelines,
    // an outline, and their shaders — the static ones stay exactly as they are.
    internal readonly Shader _skinnedVertexShader;
    internal readonly Shader _skinnedFragmentShader;
    internal readonly Shader _skinnedOutlineVertexShader;
    internal readonly Shader _skinnedOutlineFragmentShader;
    internal readonly ResourceLayout _boneLayout;
    internal Pipeline _skinnedPipeline;
    internal Pipeline _skinnedDoubleSidedPipeline;
    internal Pipeline _skinnedTransparentPipeline;
    internal Pipeline _skinnedTransparentDoubleSidedPipeline;
    internal Pipeline _skinnedOutlinePipeline;

    // Wireframe twins of the colour-pass pipelines: built the first time the Wireframe channel is drawn against a
    // given target (a Veldrid pipeline bakes its fill mode) and dropped with that target. Null when the view is not
    // wireframe or this device cannot fill a polygon as lines, which is what the selection helpers below test.
    internal WireframePipelines? _wireframe;
    internal Func<WireframePipelines>? _wireframeFactory;

    // Instanced static pipelines: the opaque states with a second, per-instance vertex layout bound at slot 1.
    internal readonly Shader _instancedVertexShader;
    internal readonly VertexLayoutDescription _instanceLayout;
    internal Pipeline _instancedPipeline;
    internal Pipeline _instancedDoubleSidedPipeline;

    /// <summary>
    /// The colour-pass pipeline for a material draw: its wireframe twin when the frame is drawn in that channel and
    /// the device fills lines, the solid pipeline otherwise. Every draw asks here rather than reading a field, so the
    /// channel is one decision per draw and never a second code path that drifts from the first.
    /// </summary>
    internal Pipeline MaterialPipeline(bool transparent, bool doubleSided, bool skinned)
    {
        if (_wireframe is { } wireframe)
        {
            if (transparent)
            {
                return skinned
                    ? doubleSided ? wireframe.SkinnedTransparentDoubleSided : wireframe.SkinnedTransparent
                    : doubleSided ? wireframe.TransparentDoubleSided : wireframe.Transparent;
            }

            return skinned
                ? doubleSided ? wireframe.SkinnedDoubleSided : wireframe.Skinned
                : doubleSided ? wireframe.DoubleSided : wireframe.Opaque;
        }

        return transparent
            ? skinned
                ? doubleSided ? _skinnedTransparentDoubleSidedPipeline : _skinnedTransparentPipeline
                : doubleSided ? _transparentDoubleSidedPipeline : _transparentPipeline
            : skinned
                ? doubleSided ? _skinnedDoubleSidedPipeline : _skinnedPipeline
                : doubleSided ? _doubleSidedPipeline : _pipeline;
    }

    /// <summary>The instanced twin of <see cref="MaterialPipeline"/>, for a run submitted as instances.</summary>
    internal Pipeline InstancedPipeline(bool doubleSided) =>
        _wireframe is { } wireframe
            ? doubleSided ? wireframe.InstancedDoubleSided : wireframe.Instanced
            : doubleSided ? _instancedDoubleSidedPipeline : _instancedPipeline;

    // §4.4 prepass: the scene vertex stages over a normal-only fragment stage, against the depth+normal
    // target (see SceneRendererPipelines.SetPrepassFramebuffer). Opaque states only.
    internal readonly Shader _prepassFragmentShader;
    internal Pipeline _prepassPipeline;
    internal Pipeline _prepassDoubleSidedPipeline;
    internal Pipeline _prepassInstancedPipeline;
    internal Pipeline _prepassInstancedDoubleSidedPipeline;
    internal Pipeline _prepassSkinnedPipeline;
    internal Pipeline _prepassSkinnedDoubleSidedPipeline;

    internal readonly record struct TransparentDraw(
        float ViewDepth,
        GameObject GameObject,
        MeshSubmesh Submesh,
        Material Material,
        VeldridMeshRendererData BackendData,
        EnvironmentProbeBinding Environment,
        bool Skinned);

    public ResourceLayout TextureLayout { get; }
    public ResourceLayout MaterialLayout { get; }


    internal SceneRendererPipelines Pipelines { get; }
    internal SceneRendererEnvironment Environment { get; }
    internal SceneRendererShadows Shadows { get; }
    internal SceneRendererRenderPass RenderPass { get; }
    public SceneRenderer(GraphicsDevice gd, VertexLayoutDescription vertexLayout)
    {
        _graphicsDevice = gd;
        _vertexLayout = vertexLayout;
        ResourceFactory factory = gd.ResourceFactory;

        _mvpBuffer = factory.CreateBuffer(new BufferDescription(128, BufferUsage.UniformBuffer | BufferUsage.Dynamic));
        // Seven vec4s of lighting and one of debug settings (docs/render-diagnostics.md): the block the fragment
        // stage declares, in the order it declares them.
        _lightingBuffer = factory.CreateBuffer(new BufferDescription(11 * 16, BufferUsage.UniformBuffer | BufferUsage.Dynamic));
        _tiledLightBuffer = factory.CreateBuffer(new BufferDescription(TiledLightCapacity * 16,
            BufferUsage.StructuredBufferReadOnly | BufferUsage.Dynamic));
        _shadowPropertiesBuffer = factory.CreateBuffer(new BufferDescription(22 * 16, BufferUsage.UniformBuffer | BufferUsage.Dynamic));
        _localShadowPropertiesBuffer = factory.CreateBuffer(new BufferDescription(
            ((LocalShadowMatrixData.MatrixCount * 4) + (LocalShadowAtlas.MaxLights * 2) + LocalShadowAtlas.MaxFaces + 1) * 16,
            BufferUsage.UniformBuffer | BufferUsage.Dynamic));

        _mvpLayout = factory.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("MvpBuffer", ResourceKind.UniformBuffer, ShaderStages.Vertex),
            new ResourceLayoutElementDescription("LightingProperties", ResourceKind.UniformBuffer, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("ShadowProperties", ResourceKind.UniformBuffer, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("LocalShadowProperties", ResourceKind.UniformBuffer, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("TiledLights", ResourceKind.StructuredBufferReadOnly, ShaderStages.Fragment)));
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
        _fallbackLocalShadowTexture = factory.CreateTexture(TextureDescription.Texture2D(1, 1, 1, 1,
            PixelFormat.D24_UNorm_S8_UInt, TextureUsage.DepthStencil | TextureUsage.Sampled));
        _fallbackLocalShadowView = factory.CreateTextureView(_fallbackLocalShadowTexture);
        _shadowSampler = factory.CreateSampler(new SamplerDescription
        {
            AddressModeU = SamplerAddressMode.Clamp,
            AddressModeV = SamplerAddressMode.Clamp,
            AddressModeW = SamplerAddressMode.Clamp,
            Filter = SamplerFilter.MinPoint_MagPoint_MipPoint
        });
        _fallbackEnvironment = SceneRendererEnvironment.CreateFallbackEnvironment(gd);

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
            _mvpBuffer, _lightingBuffer, _shadowPropertiesBuffer, _localShadowPropertiesBuffer, _tiledLightBuffer));

        _boneLayout = factory.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("BoneTexture", ResourceKind.TextureReadOnly, ShaderStages.Vertex),
            new ResourceLayoutElementDescription("BoneSampler", ResourceKind.Sampler, ShaderStages.Vertex)));

        (_vertexShader, _fragmentShader, _skinnedVertexShader, _skinnedFragmentShader) = SceneRendererShaders.LoadShaders(factory);
        _instancedVertexShader = SceneRendererShaders.LoadInstancedVertexShader(factory);
        _prepassFragmentShader = SceneRendererShaders.LoadPrepassFragmentShader(factory);
        // The per-instance slot: five Float4 lanes (four matrix columns, one tint) at an instance step rate of 1.
        // Locations 7–11 follow the per-vertex layout's seven elements, which is what the instanced stage declares.
        _instanceLayout = new VertexLayoutDescription((uint)InstanceData.SizeInBytes, 1,
            new VertexElementDescription("InstanceColumn0", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float4),
            new VertexElementDescription("InstanceColumn1", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float4),
            new VertexElementDescription("InstanceColumn2", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float4),
            new VertexElementDescription("InstanceColumn3", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float4),
            new VertexElementDescription("InstanceTint", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float4));
        (_outlineVertexShader, _outlineFragmentShader, _skinnedOutlineVertexShader, _skinnedOutlineFragmentShader) = SceneRendererShaders.LoadOutlineShaders(factory);

        Pipelines = new SceneRendererPipelines(this);
        Environment = new SceneRendererEnvironment(this);
        Shadows = new SceneRendererShadows(this);
        RenderPass = new SceneRendererRenderPass(this);
    }


    public void SetFramebuffer(Framebuffer framebuffer) => Pipelines.SetFramebuffer(framebuffer);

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
        SceneFog? fog,
        ShadowFrame shadowFrame,
        TextureView? shadowMap,
        TextureView? localShadowMap,
        ViewCuller? culler = null,
        OcclusionGrid? occlusion = null,
        SceneStorm? storm = null,
        float stormTime = 0f) =>
        RenderPass.Render(commandList, view, projection, scene, backendDataProvider, lights, cameraPosition, cameraForward,
            resources, sampler, skybox, fog, shadowFrame, shadowMap, localShadowMap, culler, occlusion, storm, stormTime);

    /// <summary>
    /// Draws the §4.4 prepass (depth + world normal) for the frame's opaque geometry into whatever
    /// target the caller bound. Returns false when no prepass pipeline could be built — GTAO/DOF then
    /// stay off for the frame rather than sampling a stale target.
    /// </summary>
    public bool RenderPrepass(
        CommandList commandList,
        Matrix4x4 view,
        Matrix4x4 projection,
        IEnumerable<GameObject> scene,
        Func<MeshRenderer, VeldridMeshRendererData> backendDataProvider,
        ViewCuller? culler = null,
        OcclusionGrid? occlusion = null) =>
        RenderPass.RenderPrepass(commandList, view, projection, scene, backendDataProvider, culler, occlusion);

    public void RenderOutline(CommandList commandList, Matrix4x4 view, Matrix4x4 projection, GameObject gameObject, dynamic backendData) =>
        RenderPass.RenderOutline(commandList, view, projection, gameObject, backendData);

    public void Dispose()
    {
        _wireframe?.Dispose();
        _wireframe = null;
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
        _instancedPipeline?.Dispose();
        _instancedDoubleSidedPipeline?.Dispose();
        _prepassPipeline?.Dispose();
        _prepassDoubleSidedPipeline?.Dispose();
        _prepassInstancedPipeline?.Dispose();
        _prepassInstancedDoubleSidedPipeline?.Dispose();
        _prepassSkinnedPipeline?.Dispose();
        _prepassSkinnedDoubleSidedPipeline?.Dispose();
        _vertexShader.Dispose();
        _instancedVertexShader.Dispose();
        _prepassFragmentShader.Dispose();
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
        _tiledLightBuffer.Dispose();
        RenderPass.DisposeInstanceBuffer();
        foreach (VeldridMeshRendererData data in _scriptMeshData.Values)
        {
            data.Dispose();
        }

        _scriptMeshData.Clear();
    }
}
