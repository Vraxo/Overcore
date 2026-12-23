using Overcore.Animation;
using Overcore.Components;
using Overcore.Rendering;
using Overcore.Rendering.Culling;
using Overcore.Rendering.Pipeline;
using Overcore.Rendering.Shadows;
using System.Numerics;
using System.Text;
using Veldrid;
using Veldrid.SPIRV;

namespace Overcore.Core;

/// <summary>Veldrid directional cascaded depth pass. It shares the scene mesh buffers and material alpha data.</summary>
public sealed class VeldridShadowRenderer : IDisposable
{
    private readonly GraphicsDevice _device;
    private readonly VertexLayoutDescription _vertexLayout;
    private readonly ResourceLayout _textureLayout;
    private readonly ResourceLayout _materialLayout;
    private readonly ResourceLayout _mvpLayout;
    private readonly ResourceLayout _boneLayout;
    private readonly DeviceBuffer _mvpBuffer;
    private readonly ResourceSet _mvpSet;
    private readonly Shader _vertexShader;
    private readonly Shader _fragmentShader;
    private readonly Shader _skinnedVertexShader;
    private readonly Shader _skinnedFragmentShader;
    private readonly Sampler _sampler;
    private Pipeline? _pipeline;
    private Pipeline? _twoSidedPipeline;
    private Pipeline? _skinnedPipeline;
    private Pipeline? _skinnedTwoSidedPipeline;
    private Veldrid.Texture? _depthTexture;
    private TextureView? _depthView;
    private Framebuffer[] _layerFramebuffers = [];
    private Veldrid.Texture? _localDepthTexture;
    private TextureView? _localDepthView;
    private Framebuffer[] _localFramebuffers = [];
    private ResourceFactory Factory => _device.ResourceFactory;

    public TextureView? ShadowMapView => _depthView;
    public TextureView? LocalShadowMapView => _localDepthView;

    public VeldridShadowRenderer(GraphicsDevice device, VertexLayoutDescription vertexLayout,
        ResourceLayout textureLayout, ResourceLayout materialLayout)
    {
        _device = device;
        _vertexLayout = vertexLayout;
        _textureLayout = textureLayout;
        _materialLayout = materialLayout;
        _sampler = device.ResourceFactory.CreateSampler(new SamplerDescription
        {
            AddressModeU = SamplerAddressMode.Wrap,
            AddressModeV = SamplerAddressMode.Wrap,
            AddressModeW = SamplerAddressMode.Wrap,
            Filter = SamplerFilter.MinLinear_MagLinear_MipPoint
        });
        _mvpBuffer = device.ResourceFactory.CreateBuffer(new BufferDescription(128, BufferUsage.UniformBuffer | BufferUsage.Dynamic));
        _mvpLayout = device.ResourceFactory.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("ShadowMvp", ResourceKind.UniformBuffer, ShaderStages.Vertex)));
        _mvpSet = device.ResourceFactory.CreateResourceSet(new ResourceSetDescription(_mvpLayout, _mvpBuffer));
        _boneLayout = device.ResourceFactory.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("BoneTexture", ResourceKind.TextureReadOnly, ShaderStages.Vertex),
            new ResourceLayoutElementDescription("BoneSampler", ResourceKind.Sampler, ShaderStages.Vertex)));
        (_vertexShader, _fragmentShader, _skinnedVertexShader, _skinnedFragmentShader) = CreateShaders(device.ResourceFactory);
    }

    public TextureView? Render(CommandList commandList, ShadowFrame frame, IEnumerable<GameObject> gameObjects,
        Func<MeshRenderer, VeldridMeshRendererData> rendererData, IResourceManager resources)
    {
        if (!frame.Enabled || (frame.Cascades.Count == 0 && frame.LocalLights.Count == 0))
            return null;

        if (frame.Cascades.Count > 0)
            EnsureTarget(frame.Resolution, frame.Cascades.Count);
        int localLayerCount = frame.LocalLights.Sum(light => light.FaceCount);
        if (localLayerCount > 0)
            EnsureLocalTarget(frame.LocalResolution, localLayerCount);
        EnsurePipeline(_layerFramebuffers.FirstOrDefault() ?? _localFramebuffers.First());

        // §4.8: the casters are the render list's subset — the same builder the OpenGL depth pass consumes, so
        // colour and depth cannot disagree about what exists. Per-light mask and per-cascade fit still apply.
        IReadOnlyList<ShadowCasterInstance> casters =
            RenderList.BuildShadowCasters(gameObjects.ToList(), frame.Culler ?? ViewCuller.Everything);
        commandList.SetGraphicsResourceSet(0, _mvpSet);

        for (int layer = 0; layer < frame.Cascades.Count; layer++)
        {
            commandList.SetFramebuffer(_layerFramebuffers[layer]);
            commandList.SetViewport(0, new Viewport(0, 0, frame.Resolution, frame.Resolution, 0, 1));
            commandList.ClearDepthStencil(1f, 0);
            DrawCasters(commandList, frame.Cascades[layer].LightViewProjection, layer, frame, frame.Light,
                casters, rendererData, resources);
        }

        foreach (LocalShadowLight light in frame.LocalLights)
        for (int face = 0; face < light.FaceCount; face++)
        {
            int layer = light.FirstLayer + face;
            commandList.SetFramebuffer(_localFramebuffers[layer]);
            commandList.SetViewport(0, new Viewport(0, 0, frame.LocalResolution, frame.LocalResolution, 0, 1));
            commandList.ClearDepthStencil(1f, 0);
            DrawCasters(commandList, light.ViewProjections[face], null, frame, light.Light,
                casters, rendererData, resources);
        }

        return frame.Cascades.Count > 0 ? _depthView : null;
    }

    private void DrawCasters(CommandList commandList, Matrix4x4 lightViewProjection, int? cascade,
        ShadowFrame frame, Light? light, IReadOnlyList<ShadowCasterInstance> casters,
        Func<MeshRenderer, VeldridMeshRendererData> rendererData, IResourceManager resources)
    {
        foreach (ShadowCasterInstance caster in casters)
        {
            GameObject gameObject = caster.GameObject;
            MeshRenderer renderer = caster.Renderer;

            // The subset already guarantees a live caster renderer; what remains per map is this light's mask
            // and this cascade's slice.
            if (!ShadowCasters.IsVisibleToLight(gameObject, light) ||
                !ShadowCasters.IsVisibleToCascade(gameObject, cascade, frame, frame.Culler))
                continue;

            VeldridMeshRendererData data = rendererData(renderer);
            Matrix4x4 model = caster.Model;
            SkinnedMesh? skinnedMesh = gameObject.GetComponent<SkinnedMesh>();
            bool skinned = skinnedMesh?.Skeleton is { BoneCount: > 0 };
            data.UpdateBlendShapes(commandList, skinnedMesh);
            if (skinned)
                data.UpdatePalette(skinnedMesh!.Skeleton!, model, _device);
            commandList.UpdateBuffer(_mvpBuffer, 0, ref lightViewProjection);
            commandList.UpdateBuffer(_mvpBuffer, 64, ref model);
            commandList.SetVertexBuffer(0, data.VertexBuffer);
            commandList.SetIndexBuffer(data.IndexBuffer, IndexFormat.UInt32);

            foreach (MeshSubmesh submesh in renderer.Mesh.Submeshes)
            {
                Material material = renderer.GetMaterial(submesh.MaterialIndex);
                if (material.AlphaMode == MaterialAlphaMode.Blend)
                    continue;

                bool cullFront = !material.DoubleSided && ShadowCasters.CullsFrontFaces(gameObject);
                commandList.SetPipeline(cullFront
                    ? (skinned ? _skinnedPipeline! : _pipeline!)
                    : (skinned ? _skinnedTwoSidedPipeline! : _twoSidedPipeline!));
                VeldridMeshRendererData.MaterialSlot slot = data.GetMaterialSlot(_device, commandList,
                    submesh.MaterialIndex, material, _textureLayout, _materialLayout, _sampler, resources);
                commandList.SetGraphicsResourceSet(1, slot.TextureSet);
                commandList.SetGraphicsResourceSet(2, slot.PropertiesSet);
                if (skinned)
                    commandList.SetGraphicsResourceSet(3, data.GetBoneSet(Factory, _boneLayout));
                commandList.DrawIndexed((uint)submesh.IndexCount, 1, (uint)submesh.IndexStart, 0, 0);
            }
        }
    }

    private void EnsureTarget(int resolution, int layers)
    {
        int side = Math.Max(1, resolution);
        if (_depthTexture is not null && _depthTexture.Width == (uint)side && _depthTexture.ArrayLayers == (uint)layers)
            return;

        DisposeTarget();
        _depthTexture = Factory.CreateTexture(TextureDescription.Texture2D((uint)side, (uint)side, 1, (uint)layers,
            PixelFormat.D24_UNorm_S8_UInt, TextureUsage.DepthStencil | TextureUsage.Sampled));
        _depthView = Factory.CreateTextureView(new TextureViewDescription(_depthTexture));
        _layerFramebuffers = new Framebuffer[layers];
        for (int layer = 0; layer < layers; layer++)
        {
            FramebufferAttachmentDescription depth = new(_depthTexture, (uint)layer);
            _layerFramebuffers[layer] = Factory.CreateFramebuffer(
                new FramebufferDescription(depth, Array.Empty<FramebufferAttachmentDescription>()));
        }
    }

    private void EnsureLocalTarget(int resolution, int layers)
    {
        int side = Math.Max(1, resolution);
        if (_localDepthTexture is not null && _localDepthTexture.Width == (uint)side && _localDepthTexture.ArrayLayers == (uint)layers)
            return;

        DisposeLocalTarget();
        _localDepthTexture = Factory.CreateTexture(TextureDescription.Texture2D((uint)side, (uint)side, 1, (uint)layers,
            PixelFormat.D24_UNorm_S8_UInt, TextureUsage.DepthStencil | TextureUsage.Sampled));
        _localDepthView = Factory.CreateTextureView(new TextureViewDescription(_localDepthTexture));
        _localFramebuffers = new Framebuffer[layers];
        for (int layer = 0; layer < layers; layer++)
        {
            FramebufferAttachmentDescription depth = new(_localDepthTexture, (uint)layer);
            _localFramebuffers[layer] = Factory.CreateFramebuffer(
                new FramebufferDescription(depth, Array.Empty<FramebufferAttachmentDescription>()));
        }
    }

    private void EnsurePipeline(Framebuffer output)
    {
        if (_pipeline is not null)
            return;
        DepthStencilStateDescription depth = new(true, true, ComparisonKind.LessEqual, false,
            new StencilBehaviorDescription(StencilOperation.Keep, StencilOperation.Keep, StencilOperation.Keep, ComparisonKind.Always),
            new StencilBehaviorDescription(StencilOperation.Keep, StencilOperation.Keep, StencilOperation.Keep, ComparisonKind.Always),
            0, 0, 0);
        GraphicsPipelineDescription description = new()
        {
            BlendState = BlendStateDescription.SingleOverrideBlend,
            DepthStencilState = depth,
            RasterizerState = new RasterizerStateDescription(FaceCullMode.Front, PolygonFillMode.Solid, FrontFace.Clockwise, true, false),
            PrimitiveTopology = PrimitiveTopology.TriangleList,
            ResourceLayouts = [_mvpLayout, _textureLayout, _materialLayout],
            ShaderSet = new ShaderSetDescription([_vertexLayout], [_vertexShader, _fragmentShader]),
            Outputs = output.OutputDescription
        };
        _pipeline = Factory.CreateGraphicsPipeline(description);
        description.RasterizerState = new RasterizerStateDescription(FaceCullMode.None, PolygonFillMode.Solid, FrontFace.Clockwise, true, false);
        _twoSidedPipeline = Factory.CreateGraphicsPipeline(description);

        // The skinned twins: the shadow pass draws the same buffer the scene pass does, so without these an
        // animated character's shadow falls in the bind pose.
        GraphicsPipelineDescription skinned = description;
        skinned.ResourceLayouts = [_mvpLayout, _textureLayout, _materialLayout, _boneLayout];
        skinned.ShaderSet = new ShaderSetDescription([_vertexLayout], [_skinnedVertexShader, _skinnedFragmentShader]);
        skinned.RasterizerState = new RasterizerStateDescription(FaceCullMode.Front, PolygonFillMode.Solid, FrontFace.Clockwise, true, false);
        _skinnedPipeline = Factory.CreateGraphicsPipeline(skinned);
        skinned.RasterizerState = new RasterizerStateDescription(FaceCullMode.None, PolygonFillMode.Solid, FrontFace.Clockwise, true, false);
        _skinnedTwoSidedPipeline = Factory.CreateGraphicsPipeline(skinned);
    }

    private static (Shader Vertex, Shader Fragment, Shader SkinnedVertex, Shader SkinnedFragment) CreateShaders(ResourceFactory factory)
    {
        const string vertex = @"
            #version 450
            layout(location = 0) in vec3 Position;
            layout(location = 2) in vec4 Color;
            layout(location = 3) in vec2 TexCoord;
            layout(location = 4) in vec2 TexCoord1;
            layout(set = 0, binding = 0) uniform ShadowMvp { mat4 lightViewProjection; mat4 model; };
            layout(location = 0) out vec4 fsin_Color;
            layout(location = 1) out vec2 fsin_Uv0;
            layout(location = 2) out vec2 fsin_Uv1;
            void main()
            {
                gl_Position = lightViewProjection * model * vec4(Position, 1.0);
                fsin_Color = Color;
                fsin_Uv0 = TexCoord;
                fsin_Uv1 = TexCoord1;
            }";
        const string fragment = @"
            #version 450
            layout(location = 0) in vec4 fsin_Color;
            layout(location = 1) in vec2 fsin_Uv0;
            layout(location = 2) in vec2 fsin_Uv1;
            layout(set = 1, binding = 0) uniform texture2D BaseColorTexture;
            layout(set = 1, binding = 1) uniform sampler BaseColorSampler;
            layout(set = 2, binding = 0) uniform MaterialProperties
            {
                vec4 BaseColorFactor;
                vec4 PbrFactors;
                vec4 EmissiveColorStrength;
                vec4 BaseUvScaleOffset;
                vec4 BaseUvSettings;
            };
            vec2 PickUv(float selector) { return int(selector + 0.5) == 1 ? fsin_Uv1 : fsin_Uv0; }
            vec2 UvTransform(vec2 uv)
            {
                vec2 scaled = uv * BaseUvScaleOffset.xy;
                float c = cos(BaseUvSettings.x);
                float s = sin(BaseUvSettings.x);
                return vec2(c * scaled.x + s * scaled.y, -s * scaled.x + c * scaled.y) + BaseUvScaleOffset.zw;
            }
            void main()
            {
                vec4 base = texture(sampler2D(BaseColorTexture, BaseColorSampler), UvTransform(PickUv(BaseUvSettings.y)))
                          * fsin_Color * BaseColorFactor;
                int alphaMode = int(BaseUvSettings.w + 0.5);
                if ((alphaMode == 1 || (alphaMode == 0 && BaseUvSettings.z > 0.0)) && base.a < BaseUvSettings.z)
                    discard;
            }";
        Shader[] shaders = factory.CreateFromSpirv(
            new ShaderDescription(ShaderStages.Vertex, Encoding.UTF8.GetBytes(vertex), "main"),
            new ShaderDescription(ShaderStages.Fragment, Encoding.UTF8.GetBytes(fragment), "main"));
        Shader[] skinned = factory.CreateFromSpirv(
            new ShaderDescription(ShaderStages.Vertex, Encoding.UTF8.GetBytes(VeldridSkinShaders.ShadowVertex), "main"),
            new ShaderDescription(ShaderStages.Fragment, Encoding.UTF8.GetBytes(fragment), "main"));
        return (shaders[0], shaders[1], skinned[0], skinned[1]);
    }

    private void DisposeTarget()
    {
        foreach (Framebuffer framebuffer in _layerFramebuffers)
            framebuffer.Dispose();
        _layerFramebuffers = [];
        _depthView?.Dispose();
        _depthTexture?.Dispose();
        _depthView = null;
        _depthTexture = null;
    }

    private void DisposeLocalTarget()
    {
        foreach (Framebuffer framebuffer in _localFramebuffers)
            framebuffer.Dispose();
        _localFramebuffers = [];
        _localDepthView?.Dispose();
        _localDepthTexture?.Dispose();
        _localDepthView = null;
        _localDepthTexture = null;
    }

    public void Dispose()
    {
        _pipeline?.Dispose();
        _twoSidedPipeline?.Dispose();
        _skinnedPipeline?.Dispose();
        _skinnedTwoSidedPipeline?.Dispose();
        _vertexShader.Dispose();
        _fragmentShader.Dispose();
        _skinnedVertexShader.Dispose();
        _skinnedFragmentShader.Dispose();
        _mvpSet.Dispose();
        _mvpLayout.Dispose();
        _boneLayout.Dispose();
        _mvpBuffer.Dispose();
        _sampler.Dispose();
        DisposeTarget();
        DisposeLocalTarget();
    }
}
