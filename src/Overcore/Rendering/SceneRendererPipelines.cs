using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Logging;
using Overcore.Rendering;
using Overcore.Rendering.Culling;
using Overcore.Rendering.Shadows;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Veldrid;
using Veldrid.SPIRV;

namespace Overcore;

internal sealed class SceneRendererPipelines
{
    private readonly SceneRenderer _renderer;
    internal SceneRendererPipelines(SceneRenderer renderer) { _renderer = renderer; }

    /// <summary>The current target's size in pixels, retained for the Forward+ tile grid (see
    /// <see cref="SetFramebuffer"/>); 1×1 until the first target is set.</summary>
    internal uint FramebufferWidth { get; private set; } = 1;
    internal uint FramebufferHeight { get; private set; } = 1;

    public void SetFramebuffer(Framebuffer framebuffer)
    {
        FramebufferWidth = Math.Max(1u, framebuffer.Width);
        FramebufferHeight = Math.Max(1u, framebuffer.Height);
        _renderer._pipeline?.Dispose();
        _renderer._doubleSidedPipeline?.Dispose();
        _renderer._transparentPipeline?.Dispose();
        _renderer._transparentDoubleSidedPipeline?.Dispose();
        _renderer._skinnedPipeline?.Dispose();
        _renderer._skinnedDoubleSidedPipeline?.Dispose();
        _renderer._skinnedTransparentPipeline?.Dispose();
        _renderer._skinnedTransparentDoubleSidedPipeline?.Dispose();
        _renderer._outlinePipeline?.Dispose();
        _renderer._skinnedOutlinePipeline?.Dispose();
        _renderer._instancedPipeline?.Dispose();
        _renderer._instancedDoubleSidedPipeline?.Dispose();

        ResourceFactory factory = _renderer._graphicsDevice.ResourceFactory;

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
            BlendStateDescription blendState, FaceCullMode cullMode, PolygonFillMode fill = PolygonFillMode.Solid,
            bool skinned = false) => new()
        {
            BlendState = blendState,
            DepthStencilState = depthState,
            RasterizerState = new RasterizerStateDescription(cullMode, fill, FrontFace.Clockwise, true, false),
            PrimitiveTopology = PrimitiveTopology.TriangleList,
            ResourceLayouts = skinned
                ? new[] { _renderer._mvpLayout, _renderer.TextureLayout, _renderer.MaterialLayout, _renderer._environmentLayout, _renderer._shadowLayout, _renderer._boneLayout }
                : new[] { _renderer._mvpLayout, _renderer.TextureLayout, _renderer.MaterialLayout, _renderer._environmentLayout, _renderer._shadowLayout },
            ShaderSet = new ShaderSetDescription(new[] { _renderer._vertexLayout },
                skinned ? new[] { _renderer._skinnedVertexShader, _renderer._skinnedFragmentShader } : new[] { _renderer._vertexShader, _renderer._fragmentShader }),
            Outputs = framebuffer.OutputDescription
        };

        _renderer._pipeline = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
            mainDepthStencilState, BlendStateDescription.SingleOverrideBlend, FaceCullMode.Back));
        _renderer._doubleSidedPipeline = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
            mainDepthStencilState, BlendStateDescription.SingleOverrideBlend, FaceCullMode.None));
        _renderer._transparentPipeline = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
            transparentDepthStencilState, transparentBlend, FaceCullMode.Back));
        _renderer._transparentDoubleSidedPipeline = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
            transparentDepthStencilState, transparentBlend, FaceCullMode.None));
        // The instanced twins: the opaque states over the static fragment stage, with the per-vertex layout and
        // the per-instance layout side by side. Transparent instancing is not built in this increment — the
        // render list never marks a blended run instanced, so no pipeline exists for it to need.
        GraphicsPipelineDescription MakeInstancedPipeline(FaceCullMode cullMode, PolygonFillMode fill = PolygonFillMode.Solid) => new()
        {
            BlendState = BlendStateDescription.SingleOverrideBlend,
            DepthStencilState = mainDepthStencilState,
            RasterizerState = new RasterizerStateDescription(cullMode, fill, FrontFace.Clockwise, true, false),
            PrimitiveTopology = PrimitiveTopology.TriangleList,
            ResourceLayouts = new[] { _renderer._mvpLayout, _renderer.TextureLayout, _renderer.MaterialLayout, _renderer._environmentLayout, _renderer._shadowLayout },
            ShaderSet = new ShaderSetDescription(
                new[] { _renderer._vertexLayout, _renderer._instanceLayout },
                new[] { _renderer._instancedVertexShader, _renderer._fragmentShader }),
            Outputs = framebuffer.OutputDescription
        };

        _renderer._instancedPipeline = factory.CreateGraphicsPipeline(MakeInstancedPipeline(FaceCullMode.Back));
        _renderer._instancedDoubleSidedPipeline = factory.CreateGraphicsPipeline(MakeInstancedPipeline(FaceCullMode.None));

        _renderer._skinnedPipeline = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
            mainDepthStencilState, BlendStateDescription.SingleOverrideBlend, FaceCullMode.Back, skinned: true));
        _renderer._skinnedDoubleSidedPipeline = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
            mainDepthStencilState, BlendStateDescription.SingleOverrideBlend, FaceCullMode.None, skinned: true));
        _renderer._skinnedTransparentPipeline = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
            transparentDepthStencilState, transparentBlend, FaceCullMode.Back, skinned: true));
        _renderer._skinnedTransparentDoubleSidedPipeline = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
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

        _renderer._outlinePipeline = factory.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            BlendState = BlendStateDescription.SingleOverrideBlend,
            DepthStencilState = outlineDepthStencilState,
            RasterizerState = new RasterizerStateDescription(FaceCullMode.None, PolygonFillMode.Solid, FrontFace.Clockwise, true, false),
            PrimitiveTopology = PrimitiveTopology.TriangleList,
            ResourceLayouts = new[] { _renderer._mvpLayout },
            ShaderSet = new ShaderSetDescription(new[] { _renderer._vertexLayout }, new[] { _renderer._outlineVertexShader, _renderer._outlineFragmentShader }),
            Outputs = framebuffer.OutputDescription
        });
        _renderer._skinnedOutlinePipeline = factory.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            BlendState = BlendStateDescription.SingleOverrideBlend,
            DepthStencilState = outlineDepthStencilState,
            RasterizerState = new RasterizerStateDescription(FaceCullMode.None, PolygonFillMode.Solid, FrontFace.Clockwise, true, false),
            PrimitiveTopology = PrimitiveTopology.TriangleList,
            ResourceLayouts = new[] { _renderer._mvpLayout, _renderer._boneLayout },
            ShaderSet = new ShaderSetDescription(new[] { _renderer._vertexLayout }, new[] { _renderer._skinnedOutlineVertexShader, _renderer._skinnedOutlineFragmentShader }),
            Outputs = framebuffer.OutputDescription
        });

        // The wireframe twins are a recipe here, not ten pipelines: a pipeline is a device call and most sessions
        // never open that channel, so they are cooked on first use (EnsureWireframe) and dropped with the target they
        // were built against. Only the colour pass has them — the shadow prepass, the §4.4 prepass and the outline
        // passes draw in views that are never wireframe, and a wireframe outline would be a line drawn inside a line.
        _renderer._wireframe?.Dispose();
        _renderer._wireframe = null;
        if (_renderer._graphicsDevice.Features.FillModeWireframe)
        {
            _renderer._wireframeFactory = () =>
            {
                WireframePipelines wireframe = new()
                {
                    Opaque = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
                        mainDepthStencilState, BlendStateDescription.SingleOverrideBlend, FaceCullMode.Back, PolygonFillMode.Wireframe)),
                    DoubleSided = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
                        mainDepthStencilState, BlendStateDescription.SingleOverrideBlend, FaceCullMode.None, PolygonFillMode.Wireframe)),
                    Transparent = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
                        transparentDepthStencilState, transparentBlend, FaceCullMode.Back, PolygonFillMode.Wireframe)),
                    TransparentDoubleSided = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
                        transparentDepthStencilState, transparentBlend, FaceCullMode.None, PolygonFillMode.Wireframe)),
                    Skinned = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
                        mainDepthStencilState, BlendStateDescription.SingleOverrideBlend, FaceCullMode.Back, PolygonFillMode.Wireframe, skinned: true)),
                    SkinnedDoubleSided = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
                        mainDepthStencilState, BlendStateDescription.SingleOverrideBlend, FaceCullMode.None, PolygonFillMode.Wireframe, skinned: true)),
                    SkinnedTransparent = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
                        transparentDepthStencilState, transparentBlend, FaceCullMode.Back, PolygonFillMode.Wireframe, skinned: true)),
                    SkinnedTransparentDoubleSided = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
                        transparentDepthStencilState, transparentBlend, FaceCullMode.None, PolygonFillMode.Wireframe, skinned: true)),
                    Instanced = factory.CreateGraphicsPipeline(MakeInstancedPipeline(FaceCullMode.Back, PolygonFillMode.Wireframe)),
                    InstancedDoubleSided = factory.CreateGraphicsPipeline(MakeInstancedPipeline(FaceCullMode.None, PolygonFillMode.Wireframe)),
                };
                return wireframe;
            };
        }
        else
        {
            _renderer._wireframeFactory = null;
            if (!_warnedNoLineFill)
            {
                _warnedNoLineFill = true;
                Logger.Warning("[Render] This device cannot fill a polygon as lines, so the wireframe channel draws the lit frame.");
            }
        }
    }

    /// <summary>Whether the "no line fill" warning has been said once, so a resize does not repeat it every frame.</summary>
    private bool _warnedNoLineFill;

    /// <summary>
    /// Builds the wireframe twins on first use. Cheap to call every frame: it returns immediately once built, when the
    /// view is not <see cref="DebugView.Wireframe"/>, or when this device has no line fill to switch to.
    /// </summary>
    internal void EnsureWireframe()
    {
        if (_renderer._wireframe is not null || _renderer._wireframeFactory is null || RenderDiagnostics.View != DebugView.Wireframe)
        {
            return;
        }

        _renderer._wireframe = _renderer._wireframeFactory();
    }

    /// <summary>
    /// The §4.4 prepass pipelines against the depth+normal target: the scene vertex stages (static,
    /// instanced, skinning) over the prepass fragment stage, which writes only the world normal — depth
    /// comes from the attachment. Opaque states only; transparent geometry never enters the prepass.
    /// </summary>
    public void SetPrepassFramebuffer(Framebuffer framebuffer)
    {
        _renderer._prepassPipeline?.Dispose();
        _renderer._prepassDoubleSidedPipeline?.Dispose();
        _renderer._prepassInstancedPipeline?.Dispose();
        _renderer._prepassInstancedDoubleSidedPipeline?.Dispose();
        _renderer._prepassSkinnedPipeline?.Dispose();
        _renderer._prepassSkinnedDoubleSidedPipeline?.Dispose();

        ResourceFactory factory = _renderer._graphicsDevice.ResourceFactory;
        var depthState = new DepthStencilStateDescription(
            depthTestEnabled: true,
            depthWriteEnabled: true,
            comparisonKind: ComparisonKind.LessEqual,
            stencilTestEnabled: false,
            stencilFront: new StencilBehaviorDescription(StencilOperation.Keep, StencilOperation.Keep, StencilOperation.Keep, ComparisonKind.Always),
            stencilBack: new StencilBehaviorDescription(StencilOperation.Keep, StencilOperation.Keep, StencilOperation.Keep, ComparisonKind.Always),
            stencilReadMask: 0,
            stencilWriteMask: 0,
            stencilReference: 0);

        GraphicsPipelineDescription MakePrepassPipeline(FaceCullMode cullMode, bool skinned = false, bool instanced = false) => new()
        {
            BlendState = BlendStateDescription.SingleOverrideBlend,
            DepthStencilState = depthState,
            RasterizerState = new RasterizerStateDescription(cullMode, PolygonFillMode.Solid, FrontFace.Clockwise, true, false),
            PrimitiveTopology = PrimitiveTopology.TriangleList,
            ResourceLayouts = skinned
                ? new[] { _renderer._mvpLayout, _renderer._boneLayout }
                : new[] { _renderer._mvpLayout },
            ShaderSet = new ShaderSetDescription(
                instanced
                    ? new[] { _renderer._vertexLayout, _renderer._instanceLayout }
                    : new[] { _renderer._vertexLayout },
                skinned
                    ? new[] { _renderer._skinnedVertexShader, _renderer._prepassFragmentShader }
                    : instanced
                        ? new[] { _renderer._instancedVertexShader, _renderer._prepassFragmentShader }
                        : new[] { _renderer._vertexShader, _renderer._prepassFragmentShader }),
            Outputs = framebuffer.OutputDescription
        };

        _renderer._prepassPipeline = factory.CreateGraphicsPipeline(MakePrepassPipeline(FaceCullMode.Back));
        _renderer._prepassDoubleSidedPipeline = factory.CreateGraphicsPipeline(MakePrepassPipeline(FaceCullMode.None));
        _renderer._prepassInstancedPipeline = factory.CreateGraphicsPipeline(MakePrepassPipeline(FaceCullMode.Back, instanced: true));
        _renderer._prepassInstancedDoubleSidedPipeline = factory.CreateGraphicsPipeline(MakePrepassPipeline(FaceCullMode.None, instanced: true));
        _renderer._prepassSkinnedPipeline = factory.CreateGraphicsPipeline(MakePrepassPipeline(FaceCullMode.Back, skinned: true));
        _renderer._prepassSkinnedDoubleSidedPipeline = factory.CreateGraphicsPipeline(MakePrepassPipeline(FaceCullMode.None, skinned: true));
    }
}

/// <summary>
/// The colour pass's pipelines with the fill mode switched to lines: Veldrid bakes the fill into the pipeline the way
/// OpenGL keeps it in a global polygon mode, so the debug channel costs ten pipelines here and one state change there.
/// </summary>
internal sealed class WireframePipelines : IDisposable
{
    internal Pipeline Opaque = null!;
    internal Pipeline DoubleSided = null!;
    internal Pipeline Transparent = null!;
    internal Pipeline TransparentDoubleSided = null!;
    internal Pipeline Skinned = null!;
    internal Pipeline SkinnedDoubleSided = null!;
    internal Pipeline SkinnedTransparent = null!;
    internal Pipeline SkinnedTransparentDoubleSided = null!;
    internal Pipeline Instanced = null!;
    internal Pipeline InstancedDoubleSided = null!;

    public void Dispose()
    {
        Opaque?.Dispose();
        DoubleSided?.Dispose();
        Transparent?.Dispose();
        TransparentDoubleSided?.Dispose();
        Skinned?.Dispose();
        SkinnedDoubleSided?.Dispose();
        SkinnedTransparent?.Dispose();
        SkinnedTransparentDoubleSided?.Dispose();
        Instanced?.Dispose();
        InstancedDoubleSided?.Dispose();
    }
}
